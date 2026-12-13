using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// WORK DONE IN THE OTHER MODULES  (Tasks hub, owner's vision item 1: "every module works through tasks")
	//
	// Sales, purchasing, manufacturing and CRM already record their facts as BusinessEvents. This rule
	// turns each finished UNIT OF WORK into a WorkDone task for the person who did it. No new producer
	// and no second log: the event is the record, the task is what the hub and productivity count.
	//
	// WHAT IS A UNIT OF WORK HERE: a back-office sales invoice, a purchase invoice, a goods receipt, a
	// completed work order, a new customer / lead / opportunity / account, a converted lead, a won deal.
	// WHAT IS NOT:
	//   - A cashier sale or collection (Channel = "Pos"). A shift has hundreds; one task per sale
	//     would bury every other task. Nor a voucher a progress bill raised (Channel = "ProjectBilling").
	//   - Edits, status steps and reversals (Updated, Released, StageChanged, JournalEntry.Reversed).
	//     They are steps of a unit already counted, or corrections.
	//   - Approvals. LeaveApprovalRule, EmployeeRequestApprovalRule and InventoryApprovalRule already
	//     give the approver a task, so another one here would count the work twice.
	// The person credited is the ACTOR of the event; an event with no actor (a system job) makes no task.
	// The company can switch this rule off on the auto-rules screen (RuleType "DocumentWork").
	// =============================================================================================
	public sealed class BusinessDocumentWorkRule : ITaskOrchestrationRule
	{
		public const string Rule = "DocumentWork";
		public string RuleType => Rule;
		public DueDatePolicy DefaultDueDatePolicy => DueDatePolicy.None;

		/// Event type → (task type, the payload field that names the document, or null to use "#id").
		/// A person's name (a lead, a customer who may be an individual) is never put in a title.
		public static IReadOnlyDictionary<string, (string Type, string? LabelField)> Map { get; } = new Dictionary<string, (string, string?)>(StringComparer.Ordinal)
		{
			[SalesInvoiceEvents.Created] = (TaskTypeCatalogue.SalesInvoice, "referenceNumber"),
			[PurchaseInvoiceEvents.Created] = (TaskTypeCatalogue.PurchaseInvoice, "invoiceNumber"),
			[GoodsReceiptEvents.Posted] = (TaskTypeCatalogue.GoodsReceipt, "receiptNumber"),
			[ManufWorkOrderEvents.Completed] = (TaskTypeCatalogue.WorkOrderCompleted, "workOrderNumber"),
			[CustomerEvents.Created] = (TaskTypeCatalogue.CrmCustomer, null),
			[LeadEvents.Created] = (TaskTypeCatalogue.CrmLead, null),
			[LeadEvents.Converted] = (TaskTypeCatalogue.CrmLeadConverted, null),
			[OpportunityEvents.Created] = (TaskTypeCatalogue.CrmOpportunity, "opportunityTitle"),
			[OpportunityEvents.Won] = (TaskTypeCatalogue.CrmOpportunityWon, "opportunityTitle"),
			[CrmAccountEvents.Created] = (TaskTypeCatalogue.CrmAccount, "accountName"),
			[JournalEntryEvents.Posted] = (TaskTypeCatalogue.ManualJournal, "journalNumber"),
			[JournalEntryEvents.PayrollPosted] = (TaskTypeCatalogue.PayrollRun, "period"),
			[ReceiptEvents.Created] = (TaskTypeCatalogue.ReceiptVoucher, "docNo"),
			[PaymentEvents.Created] = (TaskTypeCatalogue.PaymentVoucher, "docNo"),
			[SalesReturnEvents.Created] = (TaskTypeCatalogue.SalesReturn, "returnNo"),
			[PurchaseReturnEvents.Created] = (TaskTypeCatalogue.PurchaseReturn, "returnNo"),
			[JournalEntryEvents.CashTransferred] = (TaskTypeCatalogue.CashTransfer, "journalNumber"),
			[JournalEntryEvents.DepreciationPosted] = (TaskTypeCatalogue.DepreciationRun, "period"),
		};

		/// Where the credit goes when it is not the event's actor: a manual journal entry is the work of
		/// the accountant who PREPARED it; the one who approved and posted it is recorded in the event.
		public static IReadOnlyDictionary<string, string> CreditField { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			[JournalEntryEvents.Posted] = "preparedByEmployeeId",
			[JournalEntryEvents.PayrollPosted] = "byEmployeeId",
		};

		public static string KeyFor(string eventType, int id) => $"{TaskApprovalProjectionKeys.Prefix}{Rule}:{eventType}:{id}";

		public TaskProjectionDecision Decide(BusinessEventEnvelope envelope)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (!Map.TryGetValue(envelope.EventType, out var m) || envelope.Entity.Id <= 0) return TaskProjectionDecision.Ignore;
			var p = envelope.Payload;
			// A document another flow raised by itself — a cashier's sale or collection (counted with the shift),
			// a progress bill's retention voucher — is that flow's work, never a unit of its own.
			var channel = HospitalWorkEvents.StringOf(p, "channel");
			if (channel == SalesInvoiceEventPayload.ChannelPos || channel == MoneyDocEventPayload.ChannelProjectBilling)
				return TaskProjectionDecision.Ignore;
			int who = (CreditField.TryGetValue(envelope.EventType, out var cf) ? HospitalWorkEvents.IntOf(p, cf) : null)
				?? envelope.Actor.EmployeeId ?? 0;
			if (who <= 0) return TaskProjectionDecision.Ignore;   // a system job: nobody to credit

			var spec = TaskTypeCatalogue.Find(m.Type)!;
			string label = (m.LabelField == null ? null : HospitalWorkEvents.StringOf(p, m.LabelField)) ?? ("#" + envelope.Entity.Id);
			return TaskProjectionDecision.Create(new TaskIntent
			{
				CompanyId = envelope.Context.CompanyId,
				RuleType = Rule,
				RuleKey = KeyFor(envelope.EventType, envelope.Entity.Id),
				TitleAr = spec.NameAr + ": " + label,
				TitleEn = spec.NameEn + ": " + label,
				AssigneeEmployeeId = who,
				EntityType = envelope.Entity.Code,
				EntityId = envelope.Entity.Id,
				TaskTypeCode = m.Type,
				Origin = TaskOrigins.WorkDone,
				CompletedAt = envelope.OccurredAt,
			});
		}
	}
}
