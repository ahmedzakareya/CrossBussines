using System.Globalization;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// BANK RECONCILIATION  (Tasks hub, accounting)
	//
	// BankService.ReconcileAsync records BankReconciliation.Completed for every saved reconciliation.
	//   * It is WORK DONE by whoever saved it (one task per reconciliation).
	//   * A reconciliation saved with a DIFFERENCE (Status Pending) leaves a problem somebody must chase:
	//     an unexplained gap between the bank statement and the books. One open «فرق مطابقة بنكية» task
	//     per BANK ACCOUNT in the team queue, due in three days. The next reconciliation of that account
	//     closes it: with no difference = settled (credited to whoever reconciled it), with a difference
	//     again = superseded (not-work) and a new one opens with the new amount.
	// Program.cs registers close before open. BankReconciliation has no timeline, so no presenter arm.
	// =============================================================================================
	public static class BankReconciliationEvents
	{
		public const string Completed = EntityRegistry.BankReconciliation + ".Completed";
	}

	public sealed class BankReconciliationPayload
	{
		public const int Version = 1;
		public int BankAccountId { get; init; }
		public string? BankName { get; init; }
		public string? BankNameEn { get; init; }
		public DateTime StatementDate { get; init; }
		public decimal StatementBalance { get; init; }
		public decimal Difference { get; init; }
		public string? Status { get; init; }
	}

	internal static class BankReconText
	{
		public const string DiffRule = "BankReconDiff";
		public static string DiffPrefix(int bankAccountId) => $"{TaskApprovalProjectionKeys.Prefix}{DiffRule}:{bankAccountId}:";
		public static (string ar, string en, string date) Names(BusinessEventEnvelope e)
		{
			string ar = HospitalWorkEvents.StringOf(e.Payload, "bankName") ?? "";
			string en = HospitalWorkEvents.StringOf(e.Payload, "bankNameEn") is { Length: > 0 } x ? x : ar;
			string date = HospitalWorkEvents.DateOf(e.Payload, "statementDate")?.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) ?? "";
			return (ar, en, date);
		}
		public static decimal Diff(BusinessEventEnvelope e) => KitchenWasteReviewRule.DecimalOf(e.Payload, "difference") ?? 0m;
	}

	public sealed class BankReconciliationWorkRule : ITaskOrchestrationRule
	{
		public const string Rule = "BankRecon";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.EventType != BankReconciliationEvents.Completed || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			int who = envelope.Actor.EmployeeId ?? 0;
			if (who <= 0) return TaskProjectionDecision.Ignore;   // nobody to credit, no task invented
			var (ar, en, date) = BankReconText.Names(envelope);
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.BankReconciliation)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{envelope.Entity.Id}",
				TitleAr = $"{spec.NameAr}: {ar} — {date}", TitleEn = $"{spec.NameEn}: {en} — {date}",
				AssigneeEmployeeId = who,
				EntityType = EntityRegistry.BankReconciliation, EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.BankReconciliation, Origin = TaskOrigins.WorkDone, CompletedAt = envelope.OccurredAt,
			});
		}
	}

	public sealed class BankReconDifferenceCloseRule : ITaskOrchestrationRule
	{
		public const string Rule = "BankReconDiffClose";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.EventType != BankReconciliationEvents.Completed) return TaskProjectionDecision.Ignore;
			int? bank = HospitalWorkEvents.IntOf(envelope.Payload, "bankAccountId");
			if (bank is not > 0) return TaskProjectionDecision.Ignore;
			bool settled = BankReconText.Diff(envelope) == 0m;
			return settled
				? TaskProjectionDecision.Complete(BankReconText.DiffPrefix(bank.Value), envelope.Actor.EmployeeId, envelope.OccurredAt)
				: TaskProjectionDecision.Complete(BankReconText.DiffPrefix(bank.Value), null, envelope.OccurredAt, notWork: true);
		}
	}

	public sealed class BankReconDifferenceOpenRule : ITaskOrchestrationRule
	{
		public const string Rule = BankReconText.DiffRule;
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.FromSource;

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (envelope.EventType != BankReconciliationEvents.Completed || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			int? bank = HospitalWorkEvents.IntOf(envelope.Payload, "bankAccountId");
			decimal diff = BankReconText.Diff(envelope);
			if (bank is not > 0 || diff == 0m) return TaskProjectionDecision.Ignore;
			var (ar, en, date) = BankReconText.Names(envelope);
			string amount = diff.ToString("#,0.###", CultureInfo.InvariantCulture);
			var spec = TaskTypeCatalogue.Find(TaskTypeCatalogue.BankReconDifference)!;
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = BankReconText.DiffPrefix(bank.Value) + envelope.Entity.Id,
				TitleAr = $"{spec.NameAr}: {ar} — {date} — الفرق {amount}",
				TitleEn = $"{spec.NameEn}: {en} — {date} — difference {amount}",
				AssigneeEmployeeId = 0,   // the type's team queue
				SourceDueDate = envelope.OccurredAt.Date.AddDays(3),
				EntityType = EntityRegistry.BankReconciliation, EntityId = envelope.Entity.Id,
				TaskTypeCode = TaskTypeCatalogue.BankReconDifference, Origin = TaskOrigins.Rule,
			});
		}
	}
}
