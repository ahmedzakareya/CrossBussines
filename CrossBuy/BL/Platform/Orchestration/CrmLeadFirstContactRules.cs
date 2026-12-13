using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// A NEW LEAD THAT NOBODY CONTACTED IS A SALE GOING COLD  (Tasks hub §9.40)
	//
	// The CRM follow-up rule (CrmFollowUpRule) opens work only when someone SCHEDULES a follow-up. A lead that arrives and
	// is never touched schedules nothing, so it waits for ever: on the live data nine owned leads had sat at "New" since
	// June and November with no task. A lead still "New" with no open follow-up task → «أول تواصل مع عميل محتمل: <name>»
	// for its owner (told once, NotifyAssignee), or the type's queue when it has none. Due the day after it arrived, or
	// FirstContactKeys.GraceDays from now for a lead that was already late when the rule first saw it.
	// Leaving "New" (Contacted / Qualified / Converted / Lost) completes it credited to the owner, since moving the lead on
	// is the work; a vanished lead closes as not-work. A follow-up that is scheduled later does NOT close it: the first
	// contact still has not happened until the status says so. A reconcile pass like §9.32: the CRM writers are untouched.
	// =============================================================================================
	public static class CrmLeadFirstContactKeys
	{
		public const string Rule = "CrmLeadFirstContact";
		public const int GraceDays = 2;
		public static string Base => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:";
		public static string KeyFor(int leadId) => $"{Base}{leadId}:";   // the colon: 5 must not match 50
	}

	public static class CrmLeadFirstContactFacts
	{
		public const string Untouched = EntityRegistry.Lead + ".AwaitingFirstContact";
		public const string MovedOn = EntityRegistry.Lead + ".LeftNew";
		public const string Gone = EntityRegistry.Lead + ".Gone";
	}

	public sealed record CrmLeadFirstContactPayload(string Name, string? NameEn, DateTime? CreatedAt, int OwnerEmployeeId);

	public sealed class CrmLeadFirstContactRule : ITaskOrchestrationRule
	{
		public const string Rule = CrmLeadFirstContactKeys.Rule;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			int id = envelope.Entity.Id;
			if (id <= 0) return TaskProjectionDecision.Ignore;
			string key = CrmLeadFirstContactKeys.KeyFor(id);
			if (envelope.EventType == CrmLeadFirstContactFacts.MovedOn)
				return TaskProjectionDecision.Complete(key, envelope.Actor?.EmployeeId, envelope.OccurredAt);
			if (envelope.EventType == CrmLeadFirstContactFacts.Gone)
				return TaskProjectionDecision.Complete(key, null, envelope.OccurredAt, notWork: true);
			if (envelope.EventType != CrmLeadFirstContactFacts.Untouched) return TaskProjectionDecision.Ignore;

			var p = envelope.Payload;
			string name = HospitalWorkEvents.StringOf(p, "name") is { Length: > 0 } n ? n : "#" + id;
			string nameEn = DisplayName.Or(HospitalWorkEvents.StringOf(p, "nameEn"), name);
			int owner = HospitalWorkEvents.IntOf(p, "ownerEmployeeId") is int o && o > 0 ? o : 0;
			var arrived = (HospitalWorkEvents.DateOf(p, "createdAt") ?? envelope.OccurredAt).Date.AddDays(1);
			var due = arrived > envelope.OccurredAt.Date ? arrived : envelope.OccurredAt.Date.AddDays(CrmLeadFirstContactKeys.GraceDays);
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.CrmLeadFirstContact)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = key,
				TitleAr = $"{spec.NameAr}: {name}",
				TitleEn = $"{spec.NameEn}: {nameEn}",
				AssigneeEmployeeId = owner,
				NotifyAssignee = owner > 0,   // nothing else tells the owner the lead is waiting on them
				SourceDueDate = due,
				EntityType = EntityRegistry.Lead,
				EntityId = id,
				TaskTypeCode = spec.Code,
				Origin = TaskOrigins.Rule,
			});
		}
	}

	public sealed record CrmLeadFirstContactResult(int Opened, int Closed);

	public static class CrmLeadFirstContactReconcile
	{
		public const int MaxPerPass = 300;
		private const string New = "New";

		public static async Task<CrmLeadFirstContactResult> RunAsync(CrossDbContext db, ITaskOrchestrationService orchestration, int companyId,
			Func<DateTime>? clock = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0, 0);
			DateTime now = (clock ?? (() => DateTime.UtcNow))();
			string b = CrmLeadFirstContactKeys.Base;
			var ledger = await StateReconcileKit.LedgerAsync(db, companyId, b, ct);

			var waiting = await db.Leads.AsNoTracking()
				.Where(l => l.CompanyID == companyId && l.Status == New)
				.OrderBy(l => l.ID).Take(MaxPerPass)
				.Select(l => new { l.ID, l.Name, l.NameEn, l.CreatedAt, l.OwnerEmployeeId }).ToListAsync(ct);

			// A lead with an OPEN follow-up task is already someone's work: no second task beside it.
			string fp = $"TaskProjection:{CrmFollowUpRule.Rule}:{EntityRegistry.Lead}:";
			var followed = (await (from l in db.TaskAutoLogs.AsNoTracking()
								   join t in db.TaskItems.AsNoTracking() on l.TaskId equals t.ID
								   where l.CompanyId == companyId && l.RuleKey.StartsWith(fp) && t.Status != TaskStatuses.Done
								   select l.RuleKey).ToListAsync(ct))
				.Select(k => int.TryParse(k[fp.Length..].Split(':')[0], out int x) ? x : 0).ToHashSet();

			int opened = 0, closed = 0;
			foreach (var l in waiting)
			{
				if (followed.Contains(l.ID) || ledger.ContainsKey(CrmLeadFirstContactKeys.KeyFor(l.ID))) continue;
				var r = await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.Lead, l.ID, CrmLeadFirstContactFacts.Untouched, null, now,
					new CrmLeadFirstContactPayload(l.Name, l.NameEn, l.CreatedAt, l.OwnerEmployeeId ?? 0)), ct);
				if (StateReconcileKit.Opened(r)) opened++;
			}

			var stillNew = waiting.Select(l => CrmLeadFirstContactKeys.KeyFor(l.ID)).ToHashSet(StringComparer.Ordinal);
			foreach (var (key, row) in ledger)
			{
				if (row.Status == TaskStatuses.Done || stillNew.Contains(key)) continue;
				if (!int.TryParse(key[b.Length..].TrimEnd(':'), out int id)) continue;
				var cur = await db.Leads.AsNoTracking().Where(l => l.ID == id && l.CompanyID == companyId)
					.Select(l => new { l.Status, l.OwnerEmployeeId }).FirstOrDefaultAsync(ct);
				if (cur?.Status == New) continue;   // beyond the cap, not proof of contact
				await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.Lead, id,
					cur != null ? CrmLeadFirstContactFacts.MovedOn : CrmLeadFirstContactFacts.Gone, cur?.OwnerEmployeeId, now,
					new CrmLeadFirstContactPayload("#" + id, null, null, 0)), ct);
				closed++;
			}
			return new(opened, closed);
		}
	}
}
