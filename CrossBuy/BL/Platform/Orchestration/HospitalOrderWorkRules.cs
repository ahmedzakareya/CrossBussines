using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// LAB AND RADIOLOGY WORK IS WORK  (Tasks hub §9.30, vision items 2 and 4)
	//
	// A lab order and an imaging order each pass through several hands. Until now the hub saw none of
	// them: the lab technician who entered a result, the pathologist who verified it, the technologist
	// who ran a scan and the radiologist who signed the report did work that no task and no event
	// recorded. Each of those steps is a UNIT of work with one person behind it, so each becomes one
	// fact and one work-done task credited to that person (the same shape as a pharmacy dispense):
	//
	//   HospitalLabOrder.Resulted   -> «إدخال نتيجة تحليل»     for the person who entered every result
	//   HospitalLabOrder.Verified   -> «اعتماد نتيجة تحليل»     for the person who verified (not autoverification)
	//   HospitalRadOrder.Scanned    -> «إجراء فحص أشعة»         for the technologist who ran the scan
	//   HospitalRadOrder.Signed     -> «كتابة تقرير أشعة»       for the radiologist who signed
	//
	// The task carries the ORDER's accession number and test name, never the patient's name: a task
	// title is read in lists by people who do not treat the patient.
	// Times come from the order row (received → resulted, resulted → verified, scan start → scan end,
	// scan end → signed), so a duration is measured, never the time the dispatcher happened to run.
	// Each step happens once per order; a lab result corrected later is the same unit of work.
	// =============================================================================================
	public static class HospitalOrderWorkEvents
	{
		public const string LabResulted = EntityRegistry.HospitalLabOrder + ".Resulted";
		public const string LabVerified = EntityRegistry.HospitalLabOrder + ".Verified";
		public const string RadScanned = EntityRegistry.HospitalRadOrder + ".Scanned";
		public const string RadSigned = EntityRegistry.HospitalRadOrder + ".Signed";
		/// p114 B1b: the imaging machine itself marked the patient arrived (its start of an exam on a scheduled order), and
		/// returned an order it had moved to scanning to waiting (it stopped the exam). No task rule takes them; the order's
		/// trail reads them, naming the machine (the order's own columns keep no person).
		public const string RadDeviceArrived = EntityRegistry.HospitalRadOrder + ".DeviceArrived";
		public const string RadDeviceReturned = EntityRegistry.HospitalRadOrder + ".DeviceReturned";
	}

	/// p114 B1b: what a machine did to an imaging order - which machine (AE title), its step, the stop reason it gave
	/// (code), and when.
	public sealed record HospitalRadDevicePayload(string AccessionNo, string Device, string Step, string? ReasonCode, DateTime At);

	/// Payload of every HospitalLabOrder / HospitalRadOrder work event: the order's own labels and the step's two times.
	/// p114: Device names the imaging machine (its AE title) when the machine itself reported the step, not a person.
	public sealed record HospitalOrderWorkPayload(string AccessionNo, string Name, string? NameEn, DateTime? StartedAt, DateTime At, string? Device = null);

	public abstract class HospitalOrderWorkRule : ITaskOrchestrationRule
	{
		protected abstract string EventType { get; }
		protected abstract string EntityCode { get; }
		protected abstract string TypeCode { get; }
		public abstract string RuleType { get; }
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;
		public string KeyFor(int orderId) => $"{TaskApprovalProjectionKeys.Prefix}{RuleType}:{orderId}";

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (!string.Equals(envelope.EventType, EventType, StringComparison.Ordinal) || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			int who = envelope.Actor.EmployeeId ?? 0;
			if (who <= 0) return TaskProjectionDecision.Ignore;   // autoverification and system steps are nobody's work
			var p = envelope.Payload;
			string no = HospitalWorkEvents.StringOf(p, "accessionNo") is { Length: > 0 } a ? a : "#" + envelope.Entity.Id;
			string name = HospitalWorkEvents.StringOf(p, "name") ?? "";
			string nameEn = HospitalWorkEvents.StringOf(p, "nameEn") is { Length: > 0 } en ? en : name;
			var spec = TaskTypeCatalogue.Find(TypeCode)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = RuleType,
				RuleKey = KeyFor(envelope.Entity.Id),
				TitleAr = $"{spec.NameAr}: {no}" + (name.Length > 0 ? $" — {name}" : ""),
				TitleEn = $"{spec.NameEn}: {no}" + (nameEn.Length > 0 ? $" — {nameEn}" : ""),
				AssigneeEmployeeId = who,
				EntityType = EntityCode,
				EntityId = envelope.Entity.Id,
				TaskTypeCode = TypeCode,
				Origin = TaskOrigins.WorkDone,
				StartedAt = HospitalWorkEvents.DateOf(p, "startedAt"),
				CompletedAt = HospitalWorkEvents.DateOf(p, "at") ?? envelope.OccurredAt,
			});
		}
	}

	public sealed class LabResultWorkRule : HospitalOrderWorkRule
	{
		public const string Rule = "LabResult";
		public override string RuleType => Rule;
		protected override string EventType => HospitalOrderWorkEvents.LabResulted;
		protected override string EntityCode => EntityRegistry.HospitalLabOrder;
		protected override string TypeCode => TaskTypeCatalogue.LabResult;
	}

	public sealed class LabVerifyWorkRule : HospitalOrderWorkRule
	{
		public const string Rule = "LabVerify";
		public override string RuleType => Rule;
		protected override string EventType => HospitalOrderWorkEvents.LabVerified;
		protected override string EntityCode => EntityRegistry.HospitalLabOrder;
		protected override string TypeCode => TaskTypeCatalogue.LabVerify;
	}

	public sealed class RadScanWorkRule : HospitalOrderWorkRule
	{
		public const string Rule = "RadScan";
		public override string RuleType => Rule;
		protected override string EventType => HospitalOrderWorkEvents.RadScanned;
		protected override string EntityCode => EntityRegistry.HospitalRadOrder;
		protected override string TypeCode => TaskTypeCatalogue.RadScan;
	}

	public sealed class RadReportWorkRule : HospitalOrderWorkRule
	{
		public const string Rule = "RadReport";
		public override string RuleType => Rule;
		protected override string EventType => HospitalOrderWorkEvents.RadSigned;
		protected override string EntityCode => EntityRegistry.HospitalRadOrder;
		protected override string TypeCode => TaskTypeCatalogue.RadReport;
	}
}
