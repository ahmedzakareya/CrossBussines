using System.Text.Json.Nodes;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.Models.Platform;
using Xunit;

namespace CrossBuy.Tests
{
	// TaskAutoLogs.RuleKey is nvarchar(80) on SQL Server. SQLite (the orchestration fixture) does not enforce the
	// length, so an over-long key passed every unit test and then failed the live dispatch ("error while saving the
	// entity changes") - FixedAsset.Maintained, 2026-12-10, key 82 chars. Every rule here is driven with the
	// LARGEST ids it can see, and every ledger key must fit.
	public class TasksHubRuleKeyLengthTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private const int Max = int.MaxValue;
		private const int RuleKeyMax = 80;

		private static BusinessEventEnvelope Event(string type, string entity, int id, string json, int? actor) => new()
		{
			EventUid = Guid.NewGuid(), EventType = type,
			Entity = new BusinessEventEntity { Code = entity, Id = id },
			Actor = new BusinessEventActor { EmployeeId = actor },
			Context = new BusinessEventContext { CompanyId = Co },
			PayloadVersion = 1, Visibility = BusinessEventVisibility.Internal, OccurredAt = new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc),
			Payload = JsonNode.Parse(json),
		};

		[Fact]
		public async Task Every_ledger_key_my_rules_write_fits_the_80_character_column()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[]
				{ new AssetWorkRule(), new MaintenanceDueCloseRule(), new MaintenanceDueOpenRule(), new KitchenShortageRule(), new KitchenWasteReviewRule(),
				  new WorkOrderProductionCloseRule(), new WorkOrderProductionOpenRule(),
				  new LabResultWorkRule(), new LabVerifyWorkRule(), new RadScanWorkRule(), new RadReportWorkRule(),
				  new HospitalAdmitWorkRule(), new HospitalDischargeWorkRule(), new HospitalDischargeSummaryWorkRule(), new HospitalPreauthRule(), new OrderFollowUpRule(), new CrmDiscountApprovalRule(), new HospitalClaimBatchRule(), new DeliveryInvoicingRule(), new CrmDealPastCloseRule(), new VatReturnRule(), new PosSyncConflictRule(), new PeriodCloseRule(), new CrmLeadFirstContactRule(), new CrmConversationReplyRule(), new PosShiftLeftOpenRule(), new StockBatchExpiryRule(), new TaskRecurrenceRule(), new TaskRequestRule() });
			var who = f.AddEmployee(Co, "keylen");
			string asset = EntityRegistry.FixedAsset, order = EntityRegistry.PosOrder;
			await f.Orchestration.ProjectAsync(Event(FixedAssetEvents.Acquired, asset, Max, """{"assetNo":"FA-2026-99999","amount":1}""", who.ID));
			await f.Orchestration.ProjectAsync(Event(FixedAssetEvents.Disposed, asset, Max, """{"assetNo":"FA-2026-99999","amount":1}""", who.ID));
			await f.Orchestration.ProjectAsync(Event(FixedAssetEvents.Maintained, asset, Max, """{"assetNo":"FA-2026-99999","amount":1}""", who.ID));
			await f.Orchestration.ProjectAsync(Event(FixedAssetEvents.MaintenanceScheduled, asset, Max,
				"""{"assetNo":"X","scheduleId":2147483647,"nextDue":"2099-12-31T00:00:00","scheduleActive":true}""", who.ID));
			await f.Orchestration.ProjectAsync(Event(PosPrepEvents.ShortageRecorded, order, Max,
				"""{"orderId":2147483647,"itemId":2147483647,"warehouseId":2147483647}""", null));
			await f.Orchestration.ProjectAsync(Event(PosPrepEvents.WasteRecorded, order, Max, """{"orderId":2147483647,"value":1}""", null));

			await f.Orchestration.ProjectAsync(Event(ManufWorkOrderEvents.Released, EntityRegistry.ManufWorkOrder, Max,
				"""{"workOrderNumber":"WO-2147483647","plannedQuantity":1,"plannedEndDate":"2099-12-31T00:00:00"}""", who.ID));

			await f.Orchestration.ProjectAsync(Event(HospitalOrderWorkEvents.LabResulted, EntityRegistry.HospitalLabOrder, Max, """{"accessionNo":"LAB-2026-999999","name":"x","at":"2099-12-31T00:00:00"}""", who.ID));
			await f.Orchestration.ProjectAsync(Event(HospitalOrderWorkEvents.LabVerified, EntityRegistry.HospitalLabOrder, Max, """{"accessionNo":"LAB-2026-999999","name":"x","at":"2099-12-31T00:00:00"}""", who.ID));
			await f.Orchestration.ProjectAsync(Event(HospitalOrderWorkEvents.RadScanned, EntityRegistry.HospitalRadOrder, Max, """{"accessionNo":"LAB-2026-999999","name":"x","at":"2099-12-31T00:00:00"}""", who.ID));
			await f.Orchestration.ProjectAsync(Event(HospitalOrderWorkEvents.RadSigned, EntityRegistry.HospitalRadOrder, Max, """{"accessionNo":"LAB-2026-999999","name":"x","at":"2099-12-31T00:00:00"}""", who.ID));

			await f.Orchestration.ProjectAsync(Event(HospitalStayWorkEvents.Admitted, EntityRegistry.HospitalAdmission, Max, """{"at":"2099-12-31T00:00:00"}""", who.ID));
			await f.Orchestration.ProjectAsync(Event(HospitalStayWorkEvents.Discharged, EntityRegistry.HospitalAdmission, Max, """{"at":"2099-12-31T00:00:00"}""", who.ID));
			await f.Orchestration.ProjectAsync(Event(HospitalStayWorkEvents.SummarySigned, EntityRegistry.HospitalAdmission, Max, """{"at":"2099-12-31T00:00:00"}""", who.ID));
			await f.Orchestration.ProjectAsync(Event(HospitalStayWorkEvents.PreauthRequested, EntityRegistry.HospitalPreauth, Max, """{"requestNo":"PA-2147483647","at":"2099-12-30T00:00:00"}""", who.ID));

			await f.Orchestration.ProjectAsync(Event(OrderFollowUpFacts.SalesOpen, EntityRegistry.SalesOrder, Max, """{"orderNo":"X-2026-2147483647","orderDate":"2099-12-31T00:00:00","pct":0}""", null));
			await f.Orchestration.ProjectAsync(Event(OrderFollowUpFacts.PurchaseOpen, EntityRegistry.PurchaseOrder, Max, """{"orderNo":"X-2026-2147483647","orderDate":"2099-12-31T00:00:00","pct":0}""", null));

			await f.Orchestration.ProjectAsync(Event(CrmDiscountApprovalFacts.Requested, EntityRegistry.Opportunity, Max,
				"""{"approvalId":2147483647,"dealTitle":"x","percent":99.99,"requestedAt":"2099-12-31T00:00:00"}""", null));

			await f.Orchestration.ProjectAsync(Event(HospitalClaimBatchFacts.AwaitingSubmission, EntityRegistry.HospitalClaimBatch, Max, """{"batchNo":"CLB-209912-XXXXXXXX-99","period":"2099-12"}""", null));
			await f.Orchestration.ProjectAsync(Event(HospitalClaimBatchFacts.AwaitingAnswer, EntityRegistry.HospitalClaimBatch, Max, """{"batchNo":"CLB-209912-XXXXXXXX-99","submittedAt":"2099-12-31T00:00:00"}""", null));
			await f.Orchestration.ProjectAsync(Event(DeliveryInvoicingFacts.Uninvoiced, EntityRegistry.DeliveryNote, Max, """{"deliveryNo":"DN-2099-2147483647","deliveryDate":"2099-12-31T00:00:00"}""", null));

			await f.Orchestration.ProjectAsync(Event(CrmDealPastCloseFacts.PastClose, EntityRegistry.Opportunity, Max, """{"title":"x","closeDate":"2099-12-31T00:00:00","ownerEmployeeId":0}""", null));

			await f.Orchestration.ProjectAsync(Event(VatReturnFacts.PeriodUnfiled, EntityRegistry.VatPeriod, 20991001, """{"periodStart":"2099-10-01T00:00:00","periodEnd":"2099-12-31T00:00:00"}""", null));
			await f.Orchestration.ProjectAsync(Event(VatReturnFacts.AwaitingSettlement, EntityRegistry.VatReturn, Max, """{"periodStart":"2099-10-01T00:00:00","periodEnd":"2099-12-31T00:00:00","netDue":-99999999999.99}""", null));

			await f.Orchestration.ProjectAsync(Event(PosSyncConflictFacts.Open, EntityRegistry.PosSyncConflict, Max, """{"conflictType":"ReceiptNoDuplicate","receiptNo":"XXXXXXXX-2147483647","recordedAt":"2099-12-31T00:00:00"}""", null));
			await f.Orchestration.ProjectAsync(Event(PeriodCloseFacts.Unclosed, EntityRegistry.FiscalPeriod, Max, """{"periodNo":13,"startDate":"2099-12-31T00:00:00","endDate":"2099-12-31T00:00:00","reopenStamp":"20991231235959"}""", null));

			await f.Orchestration.ProjectAsync(Event(CrmLeadFirstContactFacts.Untouched, EntityRegistry.Lead, Max, """{"name":"x","createdAt":"2099-12-31T00:00:00","ownerEmployeeId":0}""", null));

			await f.Orchestration.ProjectAsync(Event(CrmConversationReplyFacts.Unanswered, EntityRegistry.CrmConversation, Max, """{"firstInboundId":9223372036854775807,"name":"x","wroteAt":"2099-12-31T00:00:00","ownerEmployeeId":0}""", null));

			await f.Orchestration.ProjectAsync(Event(PosShiftLeftOpenFacts.StillOpen, EntityRegistry.PosShift, Max, """{"terminal":"x","openedAt":"2099-12-31T00:00:00","openedByEmployeeId":0}""", null));

			await f.Orchestration.ProjectAsync(Event(StockBatchExpiryFacts.Expiring, EntityRegistry.StockBatch, Max, """{"warehouseId":2147483647,"item":"x","batchNo":"x","expiry":"2099-12-31T00:00:00","keeperEmployeeId":0}""", null));

			await f.Orchestration.ProjectAsync(Event(TaskRecurrenceFacts.Due, EntityRegistry.TaskRecurrence, Max, """{"day":"2099-12-31T00:00:00","title":"x","assigneeEmployeeId":0,"dueAfterDays":0}""", null));
			await f.Orchestration.ProjectAsync(Event(TaskRequestFacts.Submitted, EntityRegistry.TaskRequest, Max, """{"subject":"x","taskTypeCode":"Requests.ItSupport","channel":"Portal"}""", null));

			var keys = f.Ledger(Co).Select(l => l.RuleKey).ToList();
			Assert.Equal(32, keys.Count);
			Assert.All(keys, k => Assert.True(k.Length <= RuleKeyMax, $"{k.Length} chars: {k}"));
		}
	}
}
