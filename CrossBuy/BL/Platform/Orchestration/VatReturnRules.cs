using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// A TAX PERIOD THAT ENDED WITH NO RETURN IS A DEADLINE NOBODY OWNS  (Tasks hub §9.37)
	//
	// Two steps, one rule, the reconcile pattern of §9.32 (TaxService is not touched):
	//   F (file)   - the company's filing CYCLE is read from its own latest return (a whole-month period: 1, 2, 3, 6 or
	//                12 months). Every period of that length that has ENDED since the latest return and has no return is
	//                one queue task «تقديم إقرار ضريبة القيمة المضافة», due the last day of the month after the period.
	//                No return at all means no known cycle: nothing is guessed. When a return covering the period is
	//                filed the task completes as work; if the period stops being "next" any other way (the cycle
	//                changed) it closes as NOT-WORK.
	//   S (settle) - a return still "Filed" is one queue task «تسوية إقرار ضريبة القيمة المضافة» on the return, due the
	//                same deadline. "Settled" completes it as work; a vanished return closes it as not-work.
	// The settle screen records no user (AccountingController passes null), so neither step names a doer the source
	// does not know: the task's own assignee keeps the credit.
	// =============================================================================================
	public static class VatReturnKeys
	{
		public const string Rule = "VatReturn";
		public const string File = "F";
		public const string Settle = "S";
		public static string Base => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:";
		public static string StepBase(string step) => $"{Base}{step}:";
		public static string FileKey(DateTime periodStart) => $"{StepBase(File)}{periodStart:yyyyMMdd}:";
		public static string SettleKey(int returnId) => $"{StepBase(Settle)}{returnId}:";   // the colon: 5 must not match 50
		/// A tax period's entity id is its first day as yyyyMMdd - the period has no row until it is filed.
		public static int PeriodId(DateTime periodStart) => periodStart.Year * 10000 + periodStart.Month * 100 + periodStart.Day;
		public static DateTime? PeriodStartOf(int id) =>
			id is >= 19000101 and <= 99991231 && DateTime.TryParseExact(id.ToString(), "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
	}

	public static class VatReturnFacts
	{
		public const string PeriodUnfiled = EntityRegistry.VatPeriod + ".AwaitingReturn";
		public const string PeriodFiled = EntityRegistry.VatPeriod + ".Filed";
		public const string PeriodDropped = EntityRegistry.VatPeriod + ".NoLongerDue";
		public const string AwaitingSettlement = EntityRegistry.VatReturn + ".AwaitingSettlement";
		public const string Settled = EntityRegistry.VatReturn + ".Settled";
		public const string Gone = EntityRegistry.VatReturn + ".Gone";
	}

	public sealed record VatReturnPayload(DateTime PeriodStart, DateTime PeriodEnd, decimal? NetDue);

	public static class VatPeriods
	{
		/// Whole months from the first of a month to the last of a month; null for an irregular period.
		public static int? MonthsOf(DateTime start, DateTime end)
		{
			if (start.Day != 1 || end.AddDays(1).Day != 1 || end < start) return null;
			int months = (end.Year * 12 + end.Month) - (start.Year * 12 + start.Month) + 1;
			return months is 1 or 2 or 3 or 6 or 12 ? months : null;
		}

		/// The period a new return form offers (sg58 B4): the day after the latest return's end, for the same length (the
		/// company's own cycle, as MonthsOf reads it above). No return, or an irregular latest period, offers the half-year
		/// that contains today - six months is the length the form always offered. Only a default: the user may change both.
		public static (DateTime Start, DateTime End) NextOf(IEnumerable<(DateTime Start, DateTime End)> returns, DateTime today)
		{
			var latest = returns.OrderByDescending(r => r.End).Select(r => ((DateTime Start, DateTime End)?)r).FirstOrDefault();
			if (latest is { } l)
			{
				var start = l.End.Date.AddDays(1);
				int months = MonthsOf(l.Start.Date, l.End.Date) ?? 6;
				return (start, start.AddMonths(months).AddDays(-1));
			}
			var half = new DateTime(today.Year, today.Month <= 6 ? 1 : 7, 1);
			return (half, half.AddMonths(6).AddDays(-1));
		}

		/// File and pay by the last day of the month after the period ends.
		public static DateTime DueOf(DateTime periodEnd) => new DateTime(periodEnd.Year, periodEnd.Month, 1).AddMonths(2).AddDays(-1);

		// Built by hand with month NAMES: an ISO date inside Arabic text rendered reversed on the live task page
		// («30-06-2026 إلى 01-04-2026»). Words between the numbers keep each one its own run. Culture-independent.
		private static readonly string[] MonthsAr = { "يناير", "فبراير", "مارس", "أبريل", "مايو", "يونيو", "يوليو", "أغسطس", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر" };
		private static readonly string[] MonthsEn = { "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec" };
		public static string MonthAr(DateTime d) => $"{MonthsAr[d.Month - 1]} {d.Year}";
		public static string MonthEn(DateTime d) => $"{MonthsEn[d.Month - 1]} {d.Year}";
		public static string DayAr(DateTime d) => $"{d.Day} {MonthsAr[d.Month - 1]} {d.Year}";
		public static string DayEn(DateTime d) => $"{d.Day} {MonthsEn[d.Month - 1]} {d.Year}";
		public static string Ar(DateTime s, DateTime e) => $"من {DayAr(s)} إلى {DayAr(e)}";
		public static string En(DateTime s, DateTime e) => $"{DayEn(s)} to {DayEn(e)}";
	}

	public sealed class VatReturnRule : ITaskOrchestrationRule
	{
		public const string Rule = VatReturnKeys.Rule;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			int id = envelope.Entity.Id;
			if (id <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			var start = HospitalWorkEvents.DateOf(p, "periodStart");
			var end = HospitalWorkEvents.DateOf(p, "periodEnd");

			switch (envelope.EventType)
			{
				case VatReturnFacts.PeriodFiled:
					return TaskProjectionDecision.Complete(FileKeyOf(id), null, envelope.OccurredAt);
				case VatReturnFacts.PeriodDropped:
					return TaskProjectionDecision.Complete(FileKeyOf(id), null, envelope.OccurredAt, notWork: true);
				case VatReturnFacts.Settled:
					return TaskProjectionDecision.Complete(VatReturnKeys.SettleKey(id), null, envelope.OccurredAt);
				case VatReturnFacts.Gone:
					return TaskProjectionDecision.Complete(VatReturnKeys.SettleKey(id), null, envelope.OccurredAt, notWork: true);
			}

			bool file = envelope.EventType == VatReturnFacts.PeriodUnfiled;
			if (!file && envelope.EventType != VatReturnFacts.AwaitingSettlement) return TaskProjectionDecision.Ignore;
			if (start == null || end == null) return TaskProjectionDecision.Ignore;
			if (file && VatReturnKeys.PeriodStartOf(id) != start.Value.Date) return TaskProjectionDecision.Ignore;

			var spec = TaskTypeCatalogue.Find(file ? TaskTypeCatalogue.AccountingVatFiling : TaskTypeCatalogue.AccountingVatSettlement)!;
			decimal? net = KitchenWasteReviewRule.DecimalOf(p, "netDue");
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = file ? VatReturnKeys.FileKey(start.Value) : VatReturnKeys.SettleKey(id),
				TitleAr = $"{spec.NameAr} {VatPeriods.Ar(start.Value, end.Value)}",
				TitleEn = $"{spec.NameEn}: {VatPeriods.En(start.Value, end.Value)}",
				Description = net is decimal n ? $"صافي الضريبة {n:N2} / Net VAT {n:N2}" : null,
				AssigneeEmployeeId = 0,   // the type's team queue
				SourceDueDate = VatPeriods.DueOf(end.Value),
				EntityType = file ? EntityRegistry.VatPeriod : EntityRegistry.VatReturn,
				EntityId = id,
				TaskTypeCode = spec.Code,
				Origin = TaskOrigins.Rule,
			});
		}

		private static string FileKeyOf(int periodId) =>
			VatReturnKeys.PeriodStartOf(periodId) is DateTime s ? VatReturnKeys.FileKey(s) : VatReturnKeys.StepBase(VatReturnKeys.File) + "?:";
	}

	public sealed record VatReturnResult(int Opened, int Closed);

	public static class VatReturnReconcile
	{
		public const int MaxPeriods = 12;
		public const int MaxPerPass = 100;
		private const string Filed = "Filed";
		private const string SettledStatus = "Settled";

		public static async Task<VatReturnResult> RunAsync(CrossDbContext db, ITaskOrchestrationService orchestration, int companyId,
			Func<DateTime>? clock = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0, 0);
			DateTime now = (clock ?? (() => DateTime.UtcNow))();
			int opened = 0, closed = 0;

			var returns = await db.VatReturns.AsNoTracking().Where(r => r.CompanyID == companyId)
				.Select(r => new { r.ID, r.PeriodStart, r.PeriodEnd, r.NetDue, r.Status, r.FiledAt }).ToListAsync(ct);

			// ---- F: periods that ended since the latest return and have none -------------------------------
			string fb = VatReturnKeys.StepBase(VatReturnKeys.File);
			var fileLedger = await StateReconcileKit.LedgerAsync(db, companyId, fb, ct);
			var due = new Dictionary<string, (DateTime S, DateTime E)>(StringComparer.Ordinal);
			var latest = returns.OrderByDescending(r => r.PeriodEnd).FirstOrDefault();
			if (latest != null && VatPeriods.MonthsOf(latest.PeriodStart.Date, latest.PeriodEnd.Date) is int months)
			{
				var s = latest.PeriodEnd.Date.AddDays(1);
				for (int i = 0; i < MaxPeriods; i++, s = s.AddMonths(months))
				{
					var e = s.AddMonths(months).AddDays(-1);
					if (e >= now.Date) break;   // the period has not ended yet
					if (returns.Any(r => r.PeriodStart.Date <= s && r.PeriodEnd.Date >= s)) continue;
					due[VatReturnKeys.FileKey(s)] = (s, e);
				}
			}
			foreach (var (key, (s, e)) in due)
			{
				if (fileLedger.ContainsKey(key)) continue;
				var r = await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.VatPeriod, VatReturnKeys.PeriodId(s),
					VatReturnFacts.PeriodUnfiled, null, now, new VatReturnPayload(s, e, null)), ct);
				if (StateReconcileKit.Opened(r)) opened++;
			}
			foreach (var (key, row) in fileLedger)
			{
				if (row.Status == TaskStatuses.Done || due.ContainsKey(key)) continue;
				if (!DateTime.TryParseExact(key[fb.Length..].TrimEnd(':'), "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var s)) continue;
				var cover = returns.Where(x => x.PeriodStart.Date <= s && x.PeriodEnd.Date >= s).OrderBy(x => x.ID).FirstOrDefault();
				await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.VatPeriod, VatReturnKeys.PeriodId(s),
					cover != null ? VatReturnFacts.PeriodFiled : VatReturnFacts.PeriodDropped, null, cover?.FiledAt ?? now,
					new VatReturnPayload(s, cover?.PeriodEnd ?? s, null)), ct);
				closed++;
			}

			// ---- S: filed returns not settled yet ---------------------------------------------------------
			string sb = VatReturnKeys.StepBase(VatReturnKeys.Settle);
			var settleLedger = await StateReconcileKit.LedgerAsync(db, companyId, sb, ct);
			var waiting = returns.Where(r => r.Status == Filed).OrderBy(r => r.ID).Take(MaxPerPass).ToList();
			foreach (var w in waiting)
			{
				if (settleLedger.ContainsKey(VatReturnKeys.SettleKey(w.ID))) continue;
				var r = await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.VatReturn, w.ID,
					VatReturnFacts.AwaitingSettlement, null, now, new VatReturnPayload(w.PeriodStart.Date, w.PeriodEnd.Date, w.NetDue)), ct);
				if (StateReconcileKit.Opened(r)) opened++;
			}
			var stillWaiting = waiting.Select(w => VatReturnKeys.SettleKey(w.ID)).ToHashSet(StringComparer.Ordinal);
			foreach (var (key, row) in settleLedger)
			{
				if (row.Status == TaskStatuses.Done || stillWaiting.Contains(key)) continue;
				if (!int.TryParse(key[sb.Length..].TrimEnd(':'), out int id)) continue;
				var ret = returns.FirstOrDefault(x => x.ID == id);
				if (ret?.Status == Filed) continue;   // beyond the cap, not proof of settlement
				await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.VatReturn, id,
					ret?.Status == SettledStatus ? VatReturnFacts.Settled : VatReturnFacts.Gone, null, now,
					new VatReturnPayload(ret?.PeriodStart ?? now, ret?.PeriodEnd ?? now, null)), ct);
				closed++;
			}
			return new(opened, closed);
		}
	}
}
