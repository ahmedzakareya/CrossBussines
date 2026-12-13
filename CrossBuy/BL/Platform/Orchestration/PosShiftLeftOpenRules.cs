using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// A SHIFT LEFT OPEN IS A CASH DRAWER NOBODY COUNTED  (Tasks hub §9.43)
	//
	// Closing a cashier shift counts the drawer, posts the variance and prints the Z report (PosShiftWorkRule credits it).
	// A shift that is never closed does none of that: on the live data four shifts had been Open since July and November.
	// A shift still Open more than OpenLimit after it opened → «إقفال وردية مفتوحة: <terminal> — <date>» for whoever opened
	// it (told once), or the type's queue. Due a day after it opened, or GraceDays from now when that is already past.
	// Closing the shift closes the task as NOT-WORK: the close already yields its own credited work-done task (PosShiftWorkRule),
	// and crediting this reminder too would count one close twice. A vanished shift closes as not-work too.
	// The company comes from the terminal's branch: PosShifts carries no CompanyId. A reconcile pass: the POS writers are untouched.
	// =============================================================================================
	public static class PosShiftLeftOpenKeys
	{
		public const string Rule = "PosShiftLeftOpen";
		public const int GraceDays = 1;
		public static readonly TimeSpan OpenLimit = TimeSpan.FromHours(24);
		public static string Base => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:";
		public static string KeyFor(int shiftId) => $"{Base}{shiftId}:";   // the colon: 5 must not match 50
	}

	public static class PosShiftLeftOpenFacts
	{
		public const string StillOpen = EntityRegistry.PosShift + ".LeftOpen";
		public const string ClosedOrGone = EntityRegistry.PosShift + ".ClosedOrGone";
	}

	public sealed record PosShiftLeftOpenPayload(string? Terminal, string? TerminalEn, DateTime OpenedAt, int OpenedByEmployeeId);

	public sealed class PosShiftLeftOpenRule : ITaskOrchestrationRule
	{
		public const string Rule = PosShiftLeftOpenKeys.Rule;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			int id = envelope.Entity.Id;
			if (id <= 0) return TaskProjectionDecision.Ignore;
			string key = PosShiftLeftOpenKeys.KeyFor(id);
			if (envelope.EventType == PosShiftLeftOpenFacts.ClosedOrGone)
				return TaskProjectionDecision.Complete(key, null, envelope.OccurredAt, notWork: true);
			if (envelope.EventType != PosShiftLeftOpenFacts.StillOpen) return TaskProjectionDecision.Ignore;

			var p = envelope.Payload;
			string terminal = HospitalWorkEvents.StringOf(p, "terminal") is { Length: > 0 } t ? t : "#" + id;
			string terminalEn = DisplayName.Or(HospitalWorkEvents.StringOf(p, "terminalEn"), terminal);
			var opened = HospitalWorkEvents.DateOf(p, "openedAt") ?? envelope.OccurredAt;
			int opener = HospitalWorkEvents.IntOf(p, "openedByEmployeeId") is int o && o > 0 ? o : 0;
			var due = opened.AddDays(1) > envelope.OccurredAt ? opened.AddDays(1) : envelope.OccurredAt.AddDays(PosShiftLeftOpenKeys.GraceDays);
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.PosShiftLeftOpen)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = key,
				TitleAr = $"{spec.NameAr}: {terminal} — {VatPeriods.DayAr(opened)}",
				TitleEn = $"{spec.NameEn}: {terminalEn} — {VatPeriods.DayEn(opened)}",
				AssigneeEmployeeId = opener,
				NotifyAssignee = opener > 0,   // nothing else reminds the cashier the drawer is still open
				SourceDueDate = due,
				EntityType = EntityRegistry.PosShift,
				EntityId = id,
				TaskTypeCode = spec.Code,
				Origin = TaskOrigins.Rule,
			});
		}
	}

	public sealed record PosShiftLeftOpenResult(int Opened, int Closed);

	public static class PosShiftLeftOpenReconcile
	{
		public const int MaxPerPass = 300;
		private const string Open = "Open";

		public static async Task<PosShiftLeftOpenResult> RunAsync(CrossDbContext db, ITaskOrchestrationService orchestration, int companyId,
			Func<DateTime>? clock = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0, 0);
			DateTime now = (clock ?? (() => DateTime.UtcNow))();
			DateTime cutoff = now - PosShiftLeftOpenKeys.OpenLimit;
			string b = PosShiftLeftOpenKeys.Base;
			var ledger = await StateReconcileKit.LedgerAsync(db, companyId, b, ct);

			// The company is the terminal's branch's: a shift has no CompanyId of its own.
			var shifts = from s in db.PosShifts.AsNoTracking()
						 join t in db.PosTerminals.AsNoTracking() on s.TerminalId equals t.ID
						 join br in db.Branches.AsNoTracking() on t.BranchId equals br.ID
						 where br.CompanyID == companyId
						 select new { s, t };
			var waiting = await shifts.Where(x => x.s.Status == Open && x.s.OpenedAt < cutoff)
				.OrderBy(x => x.s.ID).Take(MaxPerPass)
				.Select(x => new { x.s.ID, x.s.OpenedAt, x.s.OpenedByEmployeeId, x.t.Name, x.t.NameEn }).ToListAsync(ct);

			int opened = 0, closed = 0;
			foreach (var w in waiting)
			{
				if (ledger.ContainsKey(PosShiftLeftOpenKeys.KeyFor(w.ID))) continue;
				var r = await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.PosShift, w.ID, PosShiftLeftOpenFacts.StillOpen, null, now,
					new PosShiftLeftOpenPayload(w.Name, w.NameEn, w.OpenedAt, w.OpenedByEmployeeId ?? 0)), ct);
				if (StateReconcileKit.Opened(r)) opened++;
			}

			var still = waiting.Select(w => PosShiftLeftOpenKeys.KeyFor(w.ID)).ToHashSet(StringComparer.Ordinal);
			foreach (var (key, row) in ledger)
			{
				if (row.Status == TaskStatuses.Done || still.Contains(key)) continue;
				if (!int.TryParse(key[b.Length..].TrimEnd(':'), out int id)) continue;
				if (await shifts.AnyAsync(x => x.s.ID == id && x.s.Status == Open, ct)) continue;   // beyond the cap
				await orchestration.ProjectAsync(StateReconcileKit.Envelope(companyId, EntityRegistry.PosShift, id, PosShiftLeftOpenFacts.ClosedOrGone, null, now,
					new PosShiftLeftOpenPayload(null, null, now, 0)), ct);
				closed++;
			}
			return new(opened, closed);
		}
	}
}
