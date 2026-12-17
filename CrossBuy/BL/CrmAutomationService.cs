using CrossBuy.BL.CrmIdentity;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Crm;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using A = CrossBuy.BL.CrmIdentity.CrmAutomationLogic;

namespace CrossBuy.BL
{
	// CRM automation engine. 3-7b(ii) built two triggers × two actions; CRM C10 grows it in place (no second engine):
	// eight triggers (raised at every door that creates or changes the record, plus the worker's sweep for the timed
	// ones), AND-conditions on the record, up to five actions, and four guarantees the owner asked for:
	//   1. a rule's actions run with its OWNER's CRM rights, checked per action against the record's owner — never with
	//      the rights of whoever happened to raise the trigger, and never with a worker's;
	//   2. every run is written to CrmAutomationRuns (rule, record, run-as, caused-by, depth, result, detail);
	//   3. a loop guard: chain depth, the same rule on the same record twice in one chain, and a storm cap per hour;
	//   4. no direct sends — a message goes through a sequence, which checks consent itself — and no money: no action
	//      writes a stage, an amount or a won/converted state (CrmAutomationLogic.WritableOf).
	public interface ICrmAutomationService
	{
		Task<List<CrmAutomationRule>> GetRulesAsync(int companyId);
		Task<(bool ok, string? error, int id)> SaveRuleAsync(CrmAutomationRule dto);
		Task DeleteRuleAsync(int companyId, int id);
		/// 3-7b(ii) signature, kept for its callers: fires the trigger on the lead or the deal.
		Task<int> RunAsync(int companyId, string triggerType, string? stage, int? leadId, int? oppId, int? ownerEmployeeId);
		/// C10: fire a trigger on one record. Returns how many rules ran (whatever their result). Never throws for a
		/// rule's failure — the failure is the run's recorded result; the save that raised the trigger stands.
		Task<int> FireAsync(int companyId, string triggerType, int entityId, CancellationToken ct = default);
		/// C10: the worker's pass for the timed triggers (lead not contacted, deal idle).
		Task<int> SweepAsync(int companyId, DateTime nowUtc, CancellationToken ct = default);
		/// ruleIds null = every rule; entityId narrows to one record number.
		Task<(List<CrmAutomationRun> rows, int total)> RunsAsync(int companyId, IReadOnlyCollection<int>? ruleIds, int? entityId, string? result, int page, int pageSize);
		Task<Dictionary<int, int>> RunCountsAsync(int companyId, DateTime sinceUtc);
	}

	public class CrmAutomationService : ICrmAutomationService
	{
		private readonly CrossDbContext _db;
		private readonly INotificationService _notifications;
		private readonly IServiceProvider? _sp;
		public CrmAutomationService(CrossDbContext db, INotificationService notifications, IServiceProvider? sp = null)
		{ _db = db; _notifications = notifications; _sp = sp; }

		// the chain a run belongs to: flows into the actions' own awaited calls, so a rule that fires a rule sees it
		sealed class Chain { public int Depth; public readonly HashSet<(int rule, string entity, int id)> Seen = new(); }
		static readonly AsyncLocal<Chain?> Current = new();

		// ---------------- rules ----------------
		public Task<List<CrmAutomationRule>> GetRulesAsync(int companyId) =>
			_db.CrmAutomationRules.AsNoTracking().Where(r => r.CompanyID == companyId).OrderBy(r => r.SortOrder).ThenBy(r => r.ID).ToListAsync();

		/// The caller passes OwnerEmployeeId = the employee saving the rule: whoever saves a rule answers for it, and it
		/// runs with that person's rights from then on.
		public async Task<(bool ok, string? error, int id)> SaveRuleAsync(CrmAutomationRule dto)
		{
			if (string.IsNullOrWhiteSpace(dto.Name)) return (false, "Rule name is required", 0);
			if (!A.IsTrigger(dto.TriggerType)) return (false, "auto:trigger", 0);
			if (dto.OwnerEmployeeId is not > 0) return (false, "auto:owner", 0);
			var entity = A.EntityOf(dto.TriggerType);
			if (A.IsTimed(dto.TriggerType) && dto.TriggerAfter is not (> 0 and <= 720)) return (false, "auto:after", 0);
			var conds = A.ParseConds(dto.ConditionsJson);
			if (conds.Count > A.MaxConditions) return (false, "auto:too-many-conditions", 0);
			foreach (var c in conds) if (A.CheckCond(entity, c) is string ce) return (false, ce, 0);
			var acts = A.ParseActs(dto.ActionsJson);
			if (acts.Count == 0) return (false, "auto:no-action", 0);
			if (acts.Count > A.MaxActions) return (false, "auto:too-many-actions", 0);
			foreach (var a in acts) if (A.CheckAct(entity, a) is string ae) return (false, ae, 0);
			foreach (var a in acts.Where(a => a.Kind == "StartSequence"))
				if (!await _db.Set<CrmSequence>().AsNoTracking().AnyAsync(s => s.CompanyId == dto.CompanyID && s.ID == a.N && s.Target == "Lead")) return (false, "act:sequence", 0);
			foreach (var a in acts.Where(a => a.Kind == "AddTag"))
				if (!await _db.Set<CrossBuy.Models.Context.Platform.Tag>().AsNoTracking().AnyAsync(t => t.CompanyID == dto.CompanyID && t.ID == a.N)) return (false, "act:tag", 0);

			CrmAutomationRule e;
			if (dto.ID > 0)
			{
				e = await _db.CrmAutomationRules.FirstOrDefaultAsync(r => r.ID == dto.ID && r.CompanyID == dto.CompanyID) ?? throw new InvalidOperationException("القاعدة غير موجودة");
			}
			else { e = new CrmAutomationRule { CompanyID = dto.CompanyID }; _db.CrmAutomationRules.Add(e); }
			e.Name = dto.Name.Trim(); e.NameEn = string.IsNullOrWhiteSpace(dto.NameEn) ? null : dto.NameEn.Trim();
			e.TriggerType = dto.TriggerType; e.TriggerAfter = A.IsTimed(dto.TriggerType) ? dto.TriggerAfter : null;
			e.ConditionsJson = A.Write(conds); e.ActionsJson = A.Write(acts);
			// the legacy single-action columns are NOT NULL; they keep a harmless mirror of the first action
			e.StageFilter = null; e.ActionType = acts[0].Kind == "Notify" ? "Notify" : "CreateActivity";
			e.IsActive = dto.IsActive; e.SortOrder = dto.SortOrder; e.OwnerEmployeeId = dto.OwnerEmployeeId;
			await _db.SaveChangesAsync();
			return (true, null, e.ID);
		}

		public async Task DeleteRuleAsync(int companyId, int id)
		{
			var e = await _db.CrmAutomationRules.FirstOrDefaultAsync(r => r.ID == id && r.CompanyID == companyId);
			if (e != null) { _db.CrmAutomationRules.Remove(e); await _db.SaveChangesAsync(); }
		}

		/// A rule written before C10 keeps working through its single action columns and its stage filter.
		public static List<A.Cond> ConditionsOf(CrmAutomationRule r)
		{
			var list = A.ParseConds(r.ConditionsJson);
			if (r.ConditionsJson == null && r.TriggerType == "OpportunityStageChanged" && !string.IsNullOrWhiteSpace(r.StageFilter))
				list.Add(new A.Cond("Stage", "eq", r.StageFilter.Trim()));
			return list;
		}

		public static List<A.Act> ActionsOf(CrmAutomationRule r)
		{
			if (r.ActionsJson != null) return A.ParseActs(r.ActionsJson);
			return r.ActionType == "Notify"
				? new() { new A.Act("Notify", "owner", string.IsNullOrWhiteSpace(r.NotifyTitle) ? r.Name : r.NotifyTitle, r.NotifyBody, 0) }
				: new() { new A.Act("Task", string.IsNullOrWhiteSpace(r.ActivityType) ? "Task" : r.ActivityType, string.IsNullOrWhiteSpace(r.Subject) ? r.Name : r.Subject, r.SubjectEn ?? r.NameEn, r.DueInDays) };
		}

		// ---------------- firing ----------------
		public Task<int> RunAsync(int companyId, string triggerType, string? stage, int? leadId, int? oppId, int? ownerEmployeeId) =>
			(leadId ?? oppId) is int id ? FireAsync(companyId, triggerType, id) : Task.FromResult(0);

		public Task<int> FireAsync(int companyId, string triggerType, int entityId, CancellationToken ct = default) =>
			FireCoreAsync(companyId, triggerType, entityId, null, ct);

		async Task<int> FireCoreAsync(int cid, string trigger, int entityId, int? onlyRuleId, CancellationToken ct)
		{
			if (!A.IsTrigger(trigger) || entityId <= 0) return 0;
			var rules = await _db.CrmAutomationRules.AsNoTracking()
				.Where(r => r.CompanyID == cid && r.IsActive && r.TriggerType == trigger && (onlyRuleId == null || r.ID == onlyRuleId))
				.OrderBy(r => r.SortOrder).ThenBy(r => r.ID).ToListAsync(ct);
			if (rules.Count == 0) return 0;
			var entity = A.EntityOf(trigger);

			var outer = Current.Value;
			var chain = outer ?? new Chain();
			if (outer == null) Current.Value = chain;
			chain.Depth++;
			int ran = 0;
			try
			{
				foreach (var rule in rules)
				{
					// read fresh for every rule: an earlier rule's action may have changed the record
					var rec = await ReadAsync(cid, entity, entityId, ct);
					if (rec == null) break;
					if (!A.Holds(rec.Value.values, ConditionsOf(rule))) continue;
					ran++;
					var key = (rule.ID, entity, entityId);
					var since = DateTime.UtcNow - A.StormWindow;
					int recent = await _db.Set<CrmAutomationRun>().AsNoTracking().CountAsync(x => x.CompanyId == cid && x.RuleId == rule.ID && x.EntityType == entity
						&& x.EntityId == entityId && x.At >= since && x.Result != "Stopped", ct);
					var stop = A.Guard(chain.Depth, chain.Seen.Contains(key), recent);
					if (stop != null) { await LogAsync(cid, rule, trigger, entity, entityId, chain.Depth, "Stopped", 0, "loop-guard:" + stop, ct); continue; }
					chain.Seen.Add(key);
					await RunRuleAsync(cid, rule, trigger, entity, entityId, rec.Value.owner, chain.Depth, ct);
				}
			}
			finally { chain.Depth--; }
			return ran;
		}

		async Task RunRuleAsync(int cid, CrmAutomationRule rule, string trigger, string entity, int entityId, int? recordOwner, int depth, CancellationToken ct)
		{
			if (A.RunAs(rule.OwnerEmployeeId) is not int owner) { await LogAsync(cid, rule, trigger, entity, entityId, depth, "Refused", 0, "no-owner", ct); return; }
			var contexts = _sp?.GetService<IBusinessContextFactory>();
			var access = _sp?.GetService<ICrmAccessService>() as IModuleAccessService;
			// No orphan-company fallback: an owner row without a company is not this company's employee, and the rules
			// screen (active employees of this company only) already shows such a rule as not running.
			var ctx = contexts == null ? null : await contexts.ForEmployeeAsync(owner, null, ct);
			if (ctx == null || access == null || ctx.CompanyId != cid) { await LogAsync(cid, rule, trigger, entity, entityId, depth, "Refused", 0, "owner-gone", ct); return; }

			var acts = ActionsOf(rule);
			int done = 0, refused = 0, failed = 0;
			var notes = new List<string>();
			for (int i = 0; i < acts.Count; i++)
			{
				var a = acts[i];
				var tag = (i + 1) + ":" + a.Kind;
				if (A.CheckAct(entity, a) is string bad) { failed++; notes.Add(tag + "=" + bad); continue; }
				var target = recordOwner is int ro ? PermissionTarget.ForOwner(ro) : null;
				if (!await access.CanAsync(ctx, A.RightFor(a.Kind), target, ct)) { refused++; notes.Add(tag + "=refused:" + A.RightFor(a.Kind)); continue; }
				try
				{
					var (ok, note) = await DoAsync(cid, rule, owner, ctx, access, entity, entityId, recordOwner, a, ct);
					if (ok) done++; else failed++;
					if (note != null) notes.Add(tag + "=" + note);
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					// undo only what this action left pending; the caller's own rows are already saved and stay tracked
					foreach (var entry in _db.ChangeTracker.Entries().Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList())
						entry.State = entry.State == EntityState.Added ? EntityState.Detached : EntityState.Unchanged;
					failed++; notes.Add(tag + "=error:" + (ex.Message.Length > 120 ? ex.Message[..120] : ex.Message));
				}
			}
			var result = done == acts.Count ? "Done" : done > 0 ? "Partial" : refused > 0 && failed == 0 ? "Refused" : "Failed";
			await LogAsync(cid, rule, trigger, entity, entityId, depth, result, done, notes.Count == 0 ? null : string.Join(" | ", notes), ct);
		}

		async Task<(bool ok, string? note)> DoAsync(int cid, CrmAutomationRule rule, int owner, BusinessContext ctx, IModuleAccessService access,
			string entity, int entityId, int? recordOwner, A.Act a, CancellationToken ct)
		{
			switch (a.Kind)
			{
				case "Task":
					_db.Activities.Add(new Activity
					{
						CompanyID = cid, Type = string.IsNullOrWhiteSpace(a.A) ? "Task" : a.A!, Subject = a.B!.Trim(), SubjectEn = string.IsNullOrWhiteSpace(a.C) ? null : a.C!.Trim(),
						DueDate = DateTime.UtcNow.AddDays(a.N),
						LeadId = entity == "Lead" ? entityId : null, OpportunityId = entity == "Opportunity" ? entityId : null,
						EntityType = entity, EntityId = entityId,
						OwnerEmployeeId = recordOwner ?? owner, Done = false, CreatedAt = DateTime.UtcNow, CreatedBy = "automation:" + rule.ID,
					});
					await _db.SaveChangesAsync(ct);
					return (true, null);

				case "Notify":
					int? to = a.A == "ruleOwner" ? owner : recordOwner;
					if (to is not int who) return (false, "no-recipient");
					await _notifications.NotifyAsync(who, a.B, a.B, a.C ?? "", a.C ?? "", "crm_automation", entityId, companyId: cid, actorEmployeeId: owner,
						dedupKey: "crm-auto:" + rule.ID + ":" + entity + ":" + entityId + ":" + DateTime.UtcNow.ToString("yyyyMMddHH"));
					return (true, null);

				case "SetField":
					return await SetFieldAsync(cid, entity, entityId, a, ct);

				case "AddTag":
					var tags = _sp?.GetService<ITagService>();
					if (tags == null) return (false, "no-tag-service");
					var code = entity switch { "Lead" => EntityRegistry.Lead, "Opportunity" => EntityRegistry.Opportunity, _ => EntityRegistry.CrmTicket };
					var (tok, terr) = await tags.AssignAsync(cid, a.N, code, entityId, owner, ct);
					return (tok, terr);

				case "StartSequence":
					if (_sp == null) return (false, "no-sequence-service");
					var seq = ActivatorUtilities.CreateInstance<CrmSequenceService>(_sp);
					// the owner's own visibility: a rule cannot enrol a lead its owner could not enrol by hand
					var visible = access is CrmAccessService cas ? await cas.VisibleOwnerIdsAsync(ctx, ct) : new HashSet<int>();
					var (sok, serr, enrolled, _) = await seq.EnrollAsync(cid, visible, owner, a.N, new[] { entityId });
					return sok && enrolled == 1 ? (true, null) : (false, serr ?? "not-enrolled");
			}
			return (false, "act:kind");
		}

		async Task<(bool ok, string? note)> SetFieldAsync(int cid, string entity, int id, A.Act a, CancellationToken ct)
		{
			var v = a.B!.Trim();
			string? raises = null;
			switch (entity, a.A)
			{
				case ("Lead", "Status"):
					var l = await _db.Leads.FirstOrDefaultAsync(x => x.CompanyID == cid && x.ID == id, ct);
					if (l == null) return (false, "gone");
					if (l.Status == "Converted") return (false, "converted");     // a converted lead's status is history
					if (l.Status == v) return (true, "unchanged");
					l.Status = v; raises = A.RaisesTrigger(entity, a);
					break;
				case ("Lead", "Segment"):
					var ls = await _db.Leads.FirstOrDefaultAsync(x => x.CompanyID == cid && x.ID == id, ct);
					if (ls == null) return (false, "gone");
					ls.Segment = v;
					break;
				case ("Opportunity", "Probability"):
					var o = await _db.Opportunities.FirstOrDefaultAsync(x => x.CompanyID == cid && x.ID == id, ct);
					if (o == null) return (false, "gone");
					if (o.Stage is "Won" or "Lost") return (false, "closed");
					o.Probability = int.Parse(v, System.Globalization.CultureInfo.InvariantCulture);
					break;
				case ("Ticket", "Priority"):
					var t = await _db.CrmTickets.FirstOrDefaultAsync(x => x.CompanyID == cid && x.ID == id, ct);
					if (t == null) return (false, "gone");
					t.Priority = v;
					break;
				default:
					return (false, "act:field");
			}
			await _db.SaveChangesAsync(ct);
			// the change is a trigger of its own: raised INSIDE this chain, so the loop guard sees it
			if (raises != null) await FireCoreAsync(cid, raises, id, null, ct);
			return (true, null);
		}

		/// The record's owner and the values a condition may read (CrmAutomationLogic.FieldsOf). Null = gone.
		async Task<(int? owner, Dictionary<string, object?> values)?> ReadAsync(int cid, string entity, int id, CancellationToken ct)
		{
			switch (entity)
			{
				case "Lead":
					var l = await _db.Leads.AsNoTracking().Where(x => x.CompanyID == cid && x.ID == id)
						.Select(x => new { x.Status, x.Source, x.Segment, x.EstimatedValue, x.Score, x.OwnerEmployeeId }).FirstOrDefaultAsync(ct);
					return l == null ? null : (l.OwnerEmployeeId, new Dictionary<string, object?> { ["Status"] = l.Status, ["Source"] = l.Source, ["Segment"] = l.Segment,
						["EstimatedValue"] = l.EstimatedValue, ["Score"] = l.Score, ["Owner"] = l.OwnerEmployeeId });
				case "Opportunity":
					var o = await _db.Opportunities.AsNoTracking().Where(x => x.CompanyID == cid && x.ID == id)
						.Select(x => new { x.Stage, x.Amount, x.Probability, x.OwnerEmployeeId }).FirstOrDefaultAsync(ct);
					return o == null ? null : (o.OwnerEmployeeId, new Dictionary<string, object?> { ["Stage"] = o.Stage, ["Amount"] = o.Amount, ["Probability"] = o.Probability, ["Owner"] = o.OwnerEmployeeId });
				case "Ticket":
					var t = await _db.CrmTickets.AsNoTracking().Where(x => x.CompanyID == cid && x.ID == id)
						.Select(x => new { x.Priority, x.Status, x.Category, x.Channel, x.OwnerEmployeeId }).FirstOrDefaultAsync(ct);
					return t == null ? null : (t.OwnerEmployeeId, new Dictionary<string, object?> { ["Priority"] = t.Priority, ["Status"] = t.Status, ["Category"] = t.Category,
						["Channel"] = t.Channel, ["Owner"] = t.OwnerEmployeeId });
			}
			return null;
		}

		async Task LogAsync(int cid, CrmAutomationRule rule, string trigger, string entity, int id, int depth, string result, int done, string? detail, CancellationToken ct)
		{
			var http = _sp?.GetService<IHttpContextAccessor>()?.HttpContext;
			_db.Set<CrmAutomationRun>().Add(new CrmAutomationRun
			{
				CompanyId = cid, RuleId = rule.ID, TriggerType = trigger, EntityType = entity, EntityId = id, RunAsEmployeeId = rule.OwnerEmployeeId,
				// the person on the staff screen, as an employee (the run log shows them with photo and name); the sign-in
				// name only if no employee resolves; "worker" for the scheduled pass, "rule" for a chain
				CausedBy = depth > 1 ? "rule"
					: http?.User?.Identity?.IsAuthenticated != true ? "worker"
					: (_sp?.GetService<ICrmAccessService>()?.CurrentEmployeeId() is int me && me > 0) ? A.ActorOf(me)
					: http.User.Identity?.Name is string u && u.Length > 0 ? (u.Length > 256 ? u[..256] : u) : "worker",
				Depth = (byte)Math.Min(depth, 255), Result = result, ActionsRun = (byte)Math.Min(done, 255),
				Detail = detail == null ? null : (detail.Length > 1000 ? detail[..1000] : detail), At = DateTime.UtcNow,
			});
			await _db.SaveChangesAsync(ct);
		}

		// ---------------- the worker's pass ----------------
		/// How far back the worker looks for new records and customer replies. It runs every five minutes, so a record
		/// is seen up to three times; the run log keeps a rule from acting on the same record twice.
		public static readonly TimeSpan RecentWindow = TimeSpan.FromMinutes(15);

		public async Task<int> SweepAsync(int companyId, DateTime nowUtc, CancellationToken ct = default)
		{
			int fired = await RecentAsync(companyId, nowUtc, ct);
			return fired + await TimedAsync(companyId, nowUtc, ct);
		}

		/// Records created and customer replies in the last RecentWindow. This is the door for everything that does not
		/// arrive through a staff screen — website forms, the inbox, booking links, the client portal, chat and WhatsApp
		/// replies — and the net under the staff doors: any creation path, present or future, is seen within minutes.
		async Task<int> RecentAsync(int cid, DateTime nowUtc, CancellationToken ct)
		{
			var triggers = new[] { "LeadCreated", "TicketCreated", "LeadReplied", "TicketReplied" };
			var rules = await _db.CrmAutomationRules.AsNoTracking().Where(r => r.CompanyID == cid && r.IsActive && triggers.Contains(r.TriggerType)).ToListAsync(ct);
			if (rules.Count == 0) return 0;
			var since = nowUtc - RecentWindow;
			// a record younger than a minute is left to the screen that created it, which fires inline
			var settled = nowUtc.AddMinutes(-1);
			int fired = 0;
			foreach (var r in rules)
			{
				List<(int id, DateTime at)> seen = r.TriggerType switch
				{
					"LeadCreated" => (await _db.Leads.AsNoTracking().Where(l => l.CompanyID == cid && l.CreatedAt >= since && l.CreatedAt <= settled).Select(l => new { l.ID, At = l.CreatedAt!.Value }).Take(500).ToListAsync(ct))
						.Select(x => (x.ID, x.At)).ToList(),
					"TicketCreated" => (await _db.CrmTickets.AsNoTracking().Where(t => t.CompanyID == cid && t.CreatedAt >= since && t.CreatedAt <= settled).Select(t => new { t.ID, At = t.CreatedAt!.Value }).Take(500).ToListAsync(ct))
						.Select(x => (x.ID, x.At)).ToList(),
					"LeadReplied" => (await (from m in _db.Set<CrmConversationMessage>().AsNoTracking()
											 join c in _db.Set<CrmConversation>().AsNoTracking() on m.ConversationId equals c.ID
											 where m.CompanyId == cid && c.CompanyId == cid && m.Direction == "In" && m.At >= since && c.LeadId != null
											 group m by c.LeadId into g
											 select new { Id = g.Key!.Value, At = g.Max(x => x.At) }).Take(500).ToListAsync(ct)).Select(x => (x.Id, x.At)).ToList(),
					_ => (await _db.Set<CrmTicketMessage>().AsNoTracking().Where(m => m.CompanyId == cid && m.Direction == "In" && m.At >= since)
							.GroupBy(m => m.TicketId).Select(g => new { Id = g.Key, At = g.Max(x => x.At) }).Take(500).ToListAsync(ct)).Select(x => (x.Id, x.At)).ToList(),
				};
				var entity = A.EntityOf(r.TriggerType);
				bool once = r.TriggerType is "LeadCreated" or "TicketCreated";
				foreach (var (id, at) in seen)
				{
					// a creation is acted on once; a reply once per reply (a run after the latest reply means it was handled)
					var handled = once
						? await _db.Set<CrmAutomationRun>().AsNoTracking().AnyAsync(x => x.CompanyId == cid && x.RuleId == r.ID && x.EntityType == entity && x.EntityId == id, ct)
						: await _db.Set<CrmAutomationRun>().AsNoTracking().AnyAsync(x => x.CompanyId == cid && x.RuleId == r.ID && x.EntityType == entity && x.EntityId == id && x.At >= at, ct);
					if (!handled) fired += await FireCoreAsync(cid, r.TriggerType, id, r.ID, ct);
				}
			}
			return fired;
		}

		async Task<int> TimedAsync(int companyId, DateTime nowUtc, CancellationToken ct)
		{
			var rules = await _db.CrmAutomationRules.AsNoTracking()
				.Where(r => r.CompanyID == companyId && r.IsActive && (r.TriggerType == "LeadNotContacted" || r.TriggerType == "DealIdle") && r.TriggerAfter > 0)
				.ToListAsync(ct);
			int fired = 0;
			foreach (var r in rules)
			{
				var after = r.TriggerAfter!.Value;
				var cutoff = A.AfterInHours(r.TriggerType) ? nowUtc.AddHours(-after) : nowUtc.AddDays(-after);
				// the last touch is the latest activity on the record, or its creation when it has none; a rule fires once
				// per quiet spell — a run on that record after the last touch means this spell was already handled
				List<(int id, DateTime touch)> due;
				if (r.TriggerType == "LeadNotContacted")
					due = (await _db.Leads.AsNoTracking().Where(l => l.CompanyID == companyId && l.Status == "New" && l.CreatedAt != null && l.CreatedAt <= cutoff)
						.Select(l => new { l.ID, Touch = _db.Activities.Where(x => x.CompanyID == companyId && x.LeadId == l.ID).Max(x => x.CreatedAt) ?? l.CreatedAt!.Value })
						.Where(x => x.Touch <= cutoff).OrderBy(x => x.Touch).Take(200).ToListAsync(ct)).Select(x => (x.ID, x.Touch)).ToList();
				else
					due = (await _db.Opportunities.AsNoTracking().Where(o => o.CompanyID == companyId && o.Stage != "Won" && o.Stage != "Lost" && o.CreatedAt != null && o.CreatedAt <= cutoff)
						.Select(o => new { o.ID, Touch = _db.Activities.Where(x => x.CompanyID == companyId && x.OpportunityId == o.ID).Max(x => x.CreatedAt) ?? o.CreatedAt!.Value })
						.Where(x => x.Touch <= cutoff).OrderBy(x => x.Touch).Take(200).ToListAsync(ct)).Select(x => (x.ID, x.Touch)).ToList();
				var entity = A.EntityOf(r.TriggerType);
				foreach (var (id, touch) in due)
				{
					if (!A.TimedDue(r.TriggerType, after, touch, nowUtc)) continue;
					if (await _db.Set<CrmAutomationRun>().AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.RuleId == r.ID && x.EntityType == entity && x.EntityId == id && x.At >= touch, ct)) continue;
					fired += await FireCoreAsync(companyId, r.TriggerType, id, r.ID, ct);
				}
			}
			return fired;
		}

		// ---------------- the log ----------------
		public async Task<(List<CrmAutomationRun> rows, int total)> RunsAsync(int companyId, IReadOnlyCollection<int>? ruleIds, int? entityId, string? result, int page, int pageSize)
		{
			var q = _db.Set<CrmAutomationRun>().AsNoTracking().Where(x => x.CompanyId == companyId);
			if (ruleIds != null) q = q.Where(x => ruleIds.Contains(x.RuleId));
			if (entityId is > 0) q = q.Where(x => x.EntityId == entityId);
			if (!string.IsNullOrWhiteSpace(result)) q = q.Where(x => x.Result == result);
			pageSize = Math.Clamp(pageSize, 10, 100); page = Math.Max(1, page);
			var total = await q.CountAsync();
			return (await q.OrderByDescending(x => x.At).ThenByDescending(x => x.ID).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(), total);
		}

		public async Task<Dictionary<int, int>> RunCountsAsync(int companyId, DateTime sinceUtc) =>
			await _db.Set<CrmAutomationRun>().AsNoTracking().Where(x => x.CompanyId == companyId && x.At >= sinceUtc)
				.GroupBy(x => x.RuleId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
	}
}
