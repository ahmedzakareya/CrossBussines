using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// A CASHIER'S WORK IS THE SHIFT  (Tasks hub, vision item 1)
	//
	// A cashier sale is not a task: a shift has hundreds (BusinessDocumentWorkRule skips Channel "Pos").
	// The unit of work is the SHIFT: one WorkDone task per closed shift for the cashier who OPENED it,
	// measured from opening to closing. The title carries the number of sales so the hub shows the
	// volume without a task per sale. PosSetupService.CloseShiftAsync records the event inside the
	// close transaction, so the cashier screen, the hypermarket lane and an offline-synced close all
	// produce it.
	// =============================================================================================
	public static class PosWorkEvents
	{
		public const string ShiftClosed = EntityRegistry.PosShift + ".Closed";
	}

	public sealed record PosShiftClosedPayload(string? Terminal, string? ShiftType, int? OpenedByEmployeeId, int? ClosedByEmployeeId,
		DateTime OpenedAt, DateTime ClosedAt, int Sales, decimal SalesTotal, decimal CashVariance)
	{
		public const int Version = 1;
	}

	public sealed class PosShiftWorkRule : ITaskOrchestrationRule
	{
		public const string Rule = "PosShift";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;
		public static string KeyFor(int shiftId) => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{shiftId}";

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.EventType != PosWorkEvents.ShiftClosed || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			int who = HospitalWorkEvents.IntOf(p, "openedByEmployeeId") ?? HospitalWorkEvents.IntOf(p, "closedByEmployeeId") ?? envelope.Actor.EmployeeId ?? 0;
			if (who <= 0) return TaskProjectionDecision.Ignore;

			string terminal = HospitalWorkEvents.StringOf(p, "terminal") ?? ("#" + envelope.Entity.Id);
			string? type = HospitalWorkEvents.StringOf(p, "shiftType");
			int sales = HospitalWorkEvents.IntOf(p, "sales") ?? 0;
			string typeAr = ShiftTypeAr(type), typeEn = type ?? "";
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.PosShift)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = KeyFor(envelope.Entity.Id),
				TitleAr = $"{spec.NameAr}: {terminal}{(typeAr.Length > 0 ? " · " + typeAr : "")} — {SalesAr(sales)}",
				TitleEn = $"{spec.NameEn}: {terminal}{(typeEn.Length > 0 ? " · " + typeEn : "")} — {sales} sale{(sales == 1 ? "" : "s")}",
				AssigneeEmployeeId = who,
				EntityType = envelope.Entity.Code,
				EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.PosShift,
				Origin = TaskOrigins.WorkDone,
				StartedAt = HospitalWorkEvents.DateOf(p, "openedAt"),
				CompletedAt = HospitalWorkEvents.DateOf(p, "closedAt") ?? envelope.OccurredAt,
			});
		}

		public static string ShiftTypeAr(string? type) => type switch
		{
			null or "" => "",
			"Morning" => "صباحية", "Evening" => "مسائية", "Night" => "ليلية", "Afternoon" => "ظهيرة", "Full" or "FullDay" => "يوم كامل",
			_ => type,
		};

		/// Arabic counted noun: 0 → لا مبيعات، 1 → فاتورة واحدة، 2 → فاتورتان، 3–10 → فواتير، 11+ → فاتورة.
		public static string SalesAr(int n) =>
			n == 0 ? "لا مبيعات" : n == 1 ? "فاتورة واحدة" : n == 2 ? "فاتورتان" : (n % 100 >= 3 && n % 100 <= 10) ? $"{n} فواتير" : $"{n} فاتورة";
	}
}
