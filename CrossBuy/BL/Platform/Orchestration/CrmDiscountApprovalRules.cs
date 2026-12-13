using System.Text.Json;
using CrossBuy.BL.CrmIdentity;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Crm;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// A DISCOUNT WAITING FOR A DECISION IS SOMEBODY'S WORK  (Tasks hub §9.33)
	//
	// A salesperson above their own discount limit asks for approval (CrmDealService.RequestDiscountAsync). The product
	// sent the approvers a notice and nothing else: the deal cannot become a quotation until somebody decides, yet no
	// list showed who owed the decision or for how long it had waited. So each request is one task:
	//
	//   Pending                -> «اعتماد خصم 18%: <deal>» for the one person who may decide it, or the queue when
	//                             several may (the type's team, else the managers' routing) - due the next day
	//   Approved / Rejected    -> the task closes, CREDITED to the person who decided, at the time they decided
	//   Withdrawn (or gone)    -> the task closes as not-work: nobody decided anything
	//
	// The approver set comes from CrmDiscountApprovers - the same home the request's notice reads.
	// A RECONCILE PASS, like §9.32: it reads CrmDiscountApprovals every 15 minutes and hands this rule in-memory,
	// never-stored facts; the decision's own columns (DecidedBy, DecidedAt) carry the credit, so nothing is invented.
	// =============================================================================================
	public static class CrmDiscountApprovalKeys
	{
		public const string Rule = "CrmDiscountApproval";
		public static string Base => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:";
		public static string KeyFor(int approvalId) => $"{Base}{approvalId}:";   // the colon: 5 must not match 50
	}

	/// In-memory facts about a discount request's CURRENT state. Never recorded.
	public static class CrmDiscountApprovalFacts
	{
		public const string Requested = EntityRegistry.Opportunity + ".DiscountAwaitingDecision";
		public const string Decided = EntityRegistry.Opportunity + ".DiscountDecided";
		public const string Withdrawn = EntityRegistry.Opportunity + ".DiscountWithdrawn";
	}

	public sealed record CrmDiscountApprovalPayload(int ApprovalId, string? DealTitle, string? DealTitleEn, decimal Percent, DateTime RequestedAt, int? ApproverEmployeeId, DateTime? DecidedAt);

	public sealed class CrmDiscountApprovalRule : ITaskOrchestrationRule
	{
		public const string Rule = CrmDiscountApprovalKeys.Rule;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			if (envelope.EventType is not (CrmDiscountApprovalFacts.Requested or CrmDiscountApprovalFacts.Decided or CrmDiscountApprovalFacts.Withdrawn))
				return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			int approvalId = HospitalWorkEvents.IntOf(p, "approvalId") ?? 0;
			if (approvalId <= 0) return TaskProjectionDecision.Ignore;
			string key = CrmDiscountApprovalKeys.KeyFor(approvalId);

			if (envelope.EventType == CrmDiscountApprovalFacts.Withdrawn)
				return TaskProjectionDecision.Complete(key, null, envelope.OccurredAt, notWork: true);
			if (envelope.EventType == CrmDiscountApprovalFacts.Decided)
			{
				// a decision with no decider recorded cannot be credited to anybody
				if (envelope.Actor.EmployeeId is not int decider || decider <= 0)
					return TaskProjectionDecision.Complete(key, null, envelope.OccurredAt, notWork: true);
				return TaskProjectionDecision.Complete(key, decider, HospitalWorkEvents.DateOf(p, "decidedAt") ?? envelope.OccurredAt);
			}

			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.CrmDiscountApproval)!;
			string deal = HospitalWorkEvents.StringOf(p, "dealTitle") is { Length: > 0 } t ? t : "#" + envelope.Entity.Id;
			if (deal.Length > 120) deal = deal[..120];
			// the English title reads the deal's English twin, falling back to the Arabic one (DisplayName.Or)
			string dealEn = DisplayName.Or(HospitalWorkEvents.StringOf(p, "dealTitleEn"), deal);
			if (dealEn.Length > 120) dealEn = dealEn[..120];
			decimal pct = p?["percent"] is { } n && decimal.TryParse(n.ToString(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0m;
			string pctText = pct.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "%";
			var requested = HospitalWorkEvents.DateOf(p, "requestedAt") ?? envelope.OccurredAt;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = key,
				TitleAr = $"{spec.NameAr} {pctText}: {deal}",
				TitleEn = $"{spec.NameEn} {pctText}: {dealEn}",
				AssigneeEmployeeId = HospitalWorkEvents.IntOf(p, "approverEmployeeId") is int a && a > 0 ? a : 0,
				SourceDueDate = requested.AddDays(1).Date,
				EntityType = EntityRegistry.Opportunity,
				EntityId = envelope.Entity.Id,
				TaskTypeCode = spec.Code,
				Origin = TaskOrigins.Rule,
			});
		}
	}

	public sealed record CrmDiscountApprovalResult(int Opened, int Closed);

	public static class CrmDiscountApprovalReconcile
	{
		public const int MaxPerPass = 300;
		private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);
		private const string Pending = "Pending";

		public static async Task<CrmDiscountApprovalResult> RunAsync(CrossDbContext db, ITaskOrchestrationService orchestration, int companyId,
			Func<DateTime>? clock = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0, 0);
			DateTime now = (clock ?? (() => DateTime.UtcNow))();

			var pending = await (from a in db.Set<CrmDiscountApproval>().AsNoTracking().Where(a => a.CompanyId == companyId && a.Status == Pending)
								 join o in db.Opportunities.AsNoTracking().Where(o => o.CompanyID == companyId) on a.OpportunityId equals o.ID
								 orderby a.ID
								 select new { a.ID, a.OpportunityId, a.RequestedPercent, a.RequestedAt, a.RequestedByEmployeeId, o.Title, o.TitleEn })
				.Take(MaxPerPass).ToListAsync(ct);

			string b = CrmDiscountApprovalKeys.Base;
			var ledger = await (from l in db.TaskAutoLogs.AsNoTracking()
								join t in db.TaskItems.AsNoTracking() on l.TaskId equals t.ID
								where l.CompanyId == companyId && l.RuleKey.StartsWith(b)
								select new { l.RuleKey, t.Status }).ToListAsync(ct);
			var byKey = ledger.GroupBy(x => x.RuleKey).ToDictionary(g => g.Key, g => g.First().Status, StringComparer.Ordinal);

			int opened = 0, closed = 0;
			foreach (var a in pending)
			{
				if (byKey.ContainsKey(CrmDiscountApprovalKeys.KeyFor(a.ID))) continue;
				var approvers = await CrmDiscountApprovers.ForAsync(db, companyId, a.RequestedByEmployeeId, a.RequestedPercent, ct);
				int? only = approvers.Count == 1 ? approvers[0] : null;
				var r = await orchestration.ProjectAsync(Envelope(companyId, a.OpportunityId, CrmDiscountApprovalFacts.Requested, null, now,
					new CrmDiscountApprovalPayload(a.ID, a.Title, a.TitleEn, a.RequestedPercent, a.RequestedAt, only, null)), ct);
				if (r.Action == TaskProjectionAction.Create && !r.AlreadyProjected && r.TaskId > 0) opened++;
			}

			// an open task whose request is no longer pending: decided (credit the decider) or withdrawn (not work)
			var openIds = byKey.Where(kv => kv.Value != TaskStatuses.Done)
				.Select(kv => int.TryParse(kv.Key[b.Length..].TrimEnd(':'), out int id) ? id : 0).Where(id => id > 0).ToList();
			if (openIds.Count == 0) return new(opened, closed);
			var states = await db.Set<CrmDiscountApproval>().AsNoTracking().Where(a => a.CompanyId == companyId && openIds.Contains(a.ID))
				.Select(a => new { a.ID, a.OpportunityId, a.Status, a.DecidedByEmployeeId, a.DecidedAt }).ToListAsync(ct);
			var byId = states.ToDictionary(s => s.ID);
			foreach (int id in openIds)
			{
				byId.TryGetValue(id, out var s);
				if (s?.Status == Pending) continue;
				bool decided = s is { Status: "Approved" or "Rejected" };
				await orchestration.ProjectAsync(Envelope(companyId, s?.OpportunityId ?? id,
					decided ? CrmDiscountApprovalFacts.Decided : CrmDiscountApprovalFacts.Withdrawn,
					decided ? s!.DecidedByEmployeeId : null, decided ? s!.DecidedAt ?? now : now,
					new CrmDiscountApprovalPayload(id, null, null, 0m, now, null, decided ? s!.DecidedAt : null)), ct);
				closed++;
			}
			return new(opened, closed);
		}

		private static BusinessEventEnvelope Envelope(int companyId, int opportunityId, string type, int? actor, DateTime at, CrmDiscountApprovalPayload payload) => new()
		{
			EventUid = Guid.NewGuid(),   // the ledger key is one per request: the uid plays no part in idempotency
			EventType = type,
			Entity = new BusinessEventEntity { Code = EntityRegistry.Opportunity, Id = opportunityId },
			Actor = new BusinessEventActor { EmployeeId = actor },
			Context = new BusinessEventContext { CompanyId = companyId },
			PayloadVersion = 1, Visibility = BusinessEventVisibility.Internal, OccurredAt = at,
			Payload = JsonSerializer.SerializeToNode(payload, PayloadJson),
		};
	}
}
