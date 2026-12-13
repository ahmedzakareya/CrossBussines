using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// A MONTH THAT ENDED AND WAS NEVER CLOSED STAYS OPEN TO BACK-DATED POSTING  (Tasks hub §9.39)
	//
	// AccountingPeriodControlService closes a period (readiness check, then Closed with ClosedBy/ClosedAt) on
	// /Accounting/Periods. Nothing asked anyone to: on the live data every 2026 month that had ended was still Open.
	// A period whose EndDate is before today and is not Closed → one queue task «إقفال الفترة المحاسبية: <month>»,
	// due PeriodCloseKeys.GraceDays after it ends. SoftClosed ("closing") keeps the task open - closing is under way, not
	// done. Closed completes it credited to ClosedBy at ClosedAt; a vanished period closes as not-work.
	// A REOPEN starts a new close: the key carries ReopenedAt, so the reopened month gets a fresh task rather than
	// hiding behind the one already done. A reconcile pass like §9.32: the period control is not touched.
	// =============================================================================================
	public static class PeriodCloseKeys
	{
		public const string Rule = "PeriodClose";
		public const int GraceDays = 10;
		public static string Base => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:";
		public static string Stamp(DateTime? reopenedAt) => reopenedAt is DateTime r ? r.ToString("yyyyMMddHHmmss") : "0";
		public static string KeyFor(int periodId, DateTime? reopenedAt) => $"{Base}{periodId}:{Stamp(reopenedAt)}:";
	}

	public static class PeriodCloseFacts
	{
		public const string Unclosed = EntityRegistry.FiscalPeriod + ".AwaitingClose";
		public const string Closed = EntityRegistry.FiscalPeriod + ".Closed";
		public const string Gone = EntityRegistry.FiscalPeriod + ".Gone";
	}

	public sealed record PeriodClosePayload(int PeriodNo, DateTime StartDate, DateTime EndDate, string? ReopenStamp);

	public sealed class PeriodCloseRule : ITaskOrchestrationRule
	{
		public const string Rule = PeriodCloseKeys.Rule;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			int id = envelope.Entity.Id;
			if (id <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			string stamp = HospitalWorkEvents.StringOf(p, "reopenStamp") is { Length: > 0 } s ? s : "0";
			string key = $"{PeriodCloseKeys.Base}{id}:{stamp}:";
			if (envelope.EventType == PeriodCloseFacts.Closed)
				return TaskProjectionDecision.Complete(key, envelope.Actor?.EmployeeId, envelope.OccurredAt);
			if (envelope.EventType == PeriodCloseFacts.Gone)
				return TaskProjectionDecision.Complete(key, null, envelope.OccurredAt, notWork: true);
			if (envelope.EventType != PeriodCloseFacts.Unclosed) return TaskProjectionDecision.Ignore;

			var start = HospitalWorkEvents.DateOf(p, "startDate");
			var end = HospitalWorkEvents.DateOf(p, "endDate");
			if (start == null || end == null) return TaskProjectionDecision.Ignore;
			int no = (int)(KitchenWasteReviewRule.DecimalOf(p, "periodNo") ?? 0);
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.AccountingPeriodClose)!;
			// A whole calendar month is named by the month; the adjustment period (13) and any odd period by its number.
			bool month = start.Value.Day == 1 && end.Value.AddDays(1).Day == 1 && start.Value.Month == end.Value.Month;
			string ar = month ? VatPeriods.MonthAr(start.Value) : $"الفترة {no} ({VatPeriods.DayAr(start.Value)})";
			string en = month ? VatPeriods.MonthEn(start.Value) : $"period {no} ({VatPeriods.DayEn(start.Value)})";
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = key,
				TitleAr = $"{spec.NameAr}: {ar}",
				TitleEn = $"{spec.NameEn}: {en}",
				AssigneeEmployeeId = 0,   // the type's team queue
				SourceDueDate = end.Value.Date.AddDays(PeriodCloseKeys.GraceDays),
				EntityType = EntityRegistry.FiscalPeriod,
				EntityId = id,
				TaskTypeCode = spec.Code,
				Origin = TaskOrigins.Rule,
			});
		}
	}

	public sealed record PeriodCloseResult(int Opened, int Closed);

	public static class PeriodCloseReconcile
	{
		public const int MaxPerPass = 48;

		public static async Task<PeriodCloseResult> RunAsync(CrossDbContext db, ITaskOrchestrationService orchestration, int companyId,
			Func<DateTime>? clock = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0, 0);
			DateTime now = (clock ?? (() => DateTime.UtcNow))();
			DateTime today = now.Date;
			string b = PeriodCloseKeys.Base;
			var ledger = await StateReconcileKit.LedgerAsync(db, companyId, b, ct);

			// The company comes from the period's fiscal year: FiscalPeriods has no CompanyID of its own.
			var waiting = await (from p in db.FiscalPeriods.AsNoTracking()
								 join y in db.FiscalYears.AsNoTracking() on p.FiscalYearId equals y.ID
								 where y.CompanyID == companyId && p.EndDate < today && p.Status != AccountingPeriodStatuses.Closed
								 orderby p.StartDate, p.PeriodNo
								 select new { p.ID, p.PeriodNo, p.StartDate, p.EndDate, p.ReopenedAt })
								.Take(MaxPerPass).ToListAsync(ct);

			int opened = 0, closed = 0;
			foreach (var p in waiting)
			{
				if (ledger.ContainsKey(PeriodCloseKeys.KeyFor(p.ID, p.ReopenedAt))) continue;
				var r = await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.FiscalPeriod, p.ID, PeriodCloseFacts.Unclosed, null, now,
					new PeriodClosePayload(p.PeriodNo, p.StartDate, p.EndDate, PeriodCloseKeys.Stamp(p.ReopenedAt))), ct);
				if (StateReconcileKit.Opened(r)) opened++;
			}

			var stillWaiting = waiting.Select(p => PeriodCloseKeys.KeyFor(p.ID, p.ReopenedAt)).ToHashSet(StringComparer.Ordinal);
			foreach (var (key, row) in ledger)
			{
				if (row.Status == TaskStatuses.Done || stillWaiting.Contains(key)) continue;
				var parts = key[b.Length..].TrimEnd(':').Split(':');
				if (parts.Length != 2 || !int.TryParse(parts[0], out int id)) continue;
				var cur = await (from p in db.FiscalPeriods.AsNoTracking()
								 join y in db.FiscalYears.AsNoTracking() on p.FiscalYearId equals y.ID
								 where p.ID == id && y.CompanyID == companyId
								 select new { p.Status, p.ClosedBy, p.ClosedAt, p.EndDate, p.ReopenedAt }).FirstOrDefaultAsync(ct);
				if (cur != null && cur.Status != AccountingPeriodStatuses.Closed && PeriodCloseKeys.Stamp(cur.ReopenedAt) == parts[1]) continue;   // beyond the cap
				bool done = cur?.Status == AccountingPeriodStatuses.Closed;
				// Closed, or reopened since (the old close happened: the ledger key's stamp no longer matches) → work.
				bool closedThen = done || (cur != null && PeriodCloseKeys.Stamp(cur.ReopenedAt) != parts[1]);
				await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.FiscalPeriod, id,
					closedThen ? PeriodCloseFacts.Closed : PeriodCloseFacts.Gone, closedThen ? cur!.ClosedBy : null, (closedThen ? cur!.ClosedAt : null) ?? now,
					new PeriodClosePayload(0, now, now, parts[1])), ct);
				closed++;
			}
			return new(opened, closed);
		}
	}
}
