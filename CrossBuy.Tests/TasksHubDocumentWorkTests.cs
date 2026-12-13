using System.Text.Json;
using System.Text.Json.Nodes;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub, vision item 1: sales, purchasing, manufacturing and CRM work becomes WorkDone tasks for the
	// person who did it, from the events those modules already record. A cashier sale is not a task.
	public class TasksHubDocumentWorkTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
		private static readonly DateTime At = new(2026, 12, 10, 9, 30, 0, DateTimeKind.Utc);

		private static OrchestrationFixture Fixture() => new(rules: new ITaskOrchestrationRule[] { new BusinessDocumentWorkRule() });

		private static BusinessEventEnvelope Event(string type, int entityId, object payload, int? actor)
		{
			int dot = type.IndexOf('.');
			return new BusinessEventEnvelope
			{
				EventUid = Guid.NewGuid(), EventType = type,
				Entity = new BusinessEventEntity { Code = type[..dot], Id = entityId },
				Actor = new BusinessEventActor { EmployeeId = actor },
				Context = new BusinessEventContext { CompanyId = Co },
				PayloadVersion = 1, Visibility = BusinessEventVisibility.Internal, OccurredAt = At,
				Payload = JsonNode.Parse(JsonSerializer.Serialize(payload, Web)),
			};
		}

		[Fact]
		public async Task A_back_office_invoice_is_work_done_for_its_author_once_and_a_cashier_sale_is_not()
		{
			using var f = Fixture();
			var clerk = f.AddEmployee(Co, "clerk");
			var ev = Event(SalesInvoiceEvents.Created, 12580, new SalesInvoiceEventPayload { ReferenceNumber = "SV-2026-12580", NewStatus = "Posted", TotalAfter = 5m }, clerk.ID);

			await f.Orchestration.ProjectAsync(ev);
			await f.Orchestration.ProjectAsync(ev);   // a redelivery
			await f.Orchestration.ProjectAsync(Event(SalesInvoiceEvents.Created, 12581,
				new SalesInvoiceEventPayload { ReferenceNumber = "SV-2026-12581", Channel = SalesInvoiceEventPayload.ChannelPos }, clerk.ID));

			var t = Assert.Single(f.TasksFor(Co));
			Assert.Equal("إصدار فاتورة بيع: SV-2026-12580", t.Title);
			Assert.Equal("Sales invoice issued: SV-2026-12580", t.TitleEn);
			Assert.Equal(clerk.ID, t.AssigneeEmployeeId);
			Assert.Equal(TaskStatuses.Done, t.Status);
			Assert.Equal(TaskOrigins.WorkDone, t.Origin);
			Assert.Equal(TaskTypeCatalogue.SalesInvoice, t.TaskTypeCode);
			Assert.Equal(At, t.CompletedAt);
			Assert.Null(t.DueDate);
			Assert.Equal(EntityRegistry.SalesInvoice, t.EntityType);
			Assert.Equal("Sales", Assert.Single(f.Db.TaskTypes.AsNoTracking().Where(x => x.Code == TaskTypeCatalogue.SalesInvoice)).Module);
		}

		[Fact]
		public async Task Every_mapped_event_makes_its_own_type_and_steps_system_jobs_and_approvals_make_none()
		{
			using var f = Fixture();
			var who = f.AddEmployee(Co, "doer");
			int id = 1;
			foreach (var (type, _) in BusinessDocumentWorkRule.Map)
				await f.Orchestration.ProjectAsync(Event(type, id++, new { opportunityTitle = "خط إنتاج", accountName = "فندق الواحة" }, who.ID));

			var tasks = f.TasksFor(Co);
			Assert.Equal(BusinessDocumentWorkRule.Map.Count, tasks.Count);
			Assert.Equal(BusinessDocumentWorkRule.Map.Values.Select(v => v.Type).OrderBy(x => x), tasks.Select(t => t.TaskTypeCode!).OrderBy(x => x));
			Assert.All(BusinessDocumentWorkRule.Map.Values, v => Assert.NotNull(TaskTypeCatalogue.Find(v.Type)));

			// Not work units: a step, a correction, an approval, and an event no person performed.
			await f.Orchestration.ProjectAsync(Event(ManufWorkOrderEvents.Released, 500, new { workOrderNumber = "WO-1" }, who.ID));
			await f.Orchestration.ProjectAsync(Event(JournalEntryEvents.Reversed, 501, new { }, who.ID));
			await f.Orchestration.ProjectAsync(Event("LeaveRequest.Approved", 502, new { leaveRequestId = 502 }, who.ID));
			await f.Orchestration.ProjectAsync(Event(PurchaseInvoiceEvents.Created, 503, new { invoiceNumber = "PI-1" }, null));
			Assert.Equal(BusinessDocumentWorkRule.Map.Count, f.TasksFor(Co).Count);
		}

		[Fact]
		public async Task A_manual_journal_entry_is_the_preparers_work_not_the_approvers()
		{
			using var f = Fixture();
			var preparer = f.AddEmployee(Co, "accountant");
			var chief = f.AddEmployee(Co, "chief");
			await f.Orchestration.ProjectAsync(Event(JournalEntryEvents.Posted, 9001,
				new JournalEntryPostedPayload { JournalNumber = "JV-2026-004100", Amount = 1500m, PreparedByEmployeeId = preparer.ID, PostedByEmployeeId = chief.ID }, chief.ID));

			var t = Assert.Single(f.TasksFor(Co));
			Assert.Equal(preparer.ID, t.AssigneeEmployeeId);
			Assert.Equal("قيد يومية يدوي: JV-2026-004100", t.Title);
			Assert.Equal(TaskTypeCatalogue.ManualJournal, t.TaskTypeCode);
		}

		[Fact]
		public async Task A_payroll_run_is_one_task_for_whoever_posted_it_titled_by_its_month()
		{
			using var f = Fixture();
			var officer = f.AddEmployee(Co, "payroll");
			await f.Orchestration.ProjectAsync(Event(JournalEntryEvents.PayrollPosted, 9100,
				new PayrollRunPostedPayload { Period = "2026-11", Employees = 42, TotalGross = 90000m, JournalNumber = "JV-2026-004200" }, officer.ID));

			var t = Assert.Single(f.TasksFor(Co));
			Assert.Equal(officer.ID, t.AssigneeEmployeeId);    // no byEmployeeId from the screen: the actor
			Assert.Equal("ترحيل مسير الرواتب: 2026-11", t.Title);
			Assert.Equal(TaskTypeCatalogue.PayrollRun, t.TaskTypeCode);
		}

		[Fact]
		public void A_lead_or_customer_title_never_carries_a_persons_name()
		{
			var lead = new BusinessDocumentWorkRule().Decide(Event(LeadEvents.Created, 1032, new LeadEventPayload { LeadName = "ريم الشمري" }, 5));
			Assert.Equal("تسجيل عميل محتمل: #1032", lead.Intent!.TitleAr);
			var customer = new BusinessDocumentWorkRule().Decide(Event(CustomerEvents.Created, 9052, new CustomerEventPayload { CustomerName = "أحمد علي" }, 5));
			Assert.Equal("إضافة عميل: #9052", customer.Intent!.TitleAr);
		}

		// The label fields are read by NAME from the producers' payloads; a rename there would quietly turn
		// every title into "#id". This pins the names against the real payload classes.
		[Theory]
		[InlineData(typeof(SalesInvoiceEventPayload), "referenceNumber")]
		[InlineData(typeof(SalesInvoiceEventPayload), "channel")]
		[InlineData(typeof(PurchaseInvoiceEventPayload), "invoiceNumber")]
		[InlineData(typeof(GoodsReceiptEventPayload), "receiptNumber")]
		[InlineData(typeof(ManufWorkOrderEventPayload), "workOrderNumber")]
		[InlineData(typeof(OpportunityEventPayload), "opportunityTitle")]
		[InlineData(typeof(CrmAccountEventPayload), "accountName")]
		[InlineData(typeof(JournalEntryPostedPayload), "journalNumber")]
		[InlineData(typeof(JournalEntryPostedPayload), "preparedByEmployeeId")]
		[InlineData(typeof(PayrollRunPostedPayload), "period")]
		[InlineData(typeof(PayrollRunPostedPayload), "byEmployeeId")]
		[InlineData(typeof(MoneyDocEventPayload), "docNo")]
		[InlineData(typeof(MoneyDocEventPayload), "channel")]
		[InlineData(typeof(ReturnDocEventPayload), "returnNo")]
		[InlineData(typeof(ReturnDocEventPayload), "channel")]
		[InlineData(typeof(CashTransferPayload), "journalNumber")]
		public void The_label_field_exists_on_the_producers_payload(Type payload, string field)
		{
			var json = JsonNode.Parse(JsonSerializer.Serialize(Activator.CreateInstance(payload), payload, Web))!.AsObject();
			Assert.True(json.ContainsKey(field), $"{payload.Name} has no '{field}'");
		}

		[Fact]
		public async Task A_voucher_is_work_for_its_author_but_not_one_a_till_or_a_progress_bill_raised()
		{
			using var f = Fixture();
			var cashier = f.AddEmployee(Co, "accountant");
			await f.Orchestration.ProjectAsync(Event(ReceiptEvents.Created, 501, new MoneyDocEventPayload { DocNo = "RC-2026-00501", Amount = 250m, Method = "Cash", PartyName = "شركة النور" }, cashier.ID));
			await f.Orchestration.ProjectAsync(Event(PaymentEvents.Created, 77, new MoneyDocEventPayload { DocNo = "PY-2026-00077", Amount = 900m, Method = "Bank" }, cashier.ID));
			await f.Orchestration.ProjectAsync(Event(ReceiptEvents.Created, 502, new MoneyDocEventPayload { DocNo = "RC-2026-00502", Channel = SalesInvoiceEventPayload.ChannelPos }, cashier.ID));
			await f.Orchestration.ProjectAsync(Event(ReceiptEvents.Created, 503, new MoneyDocEventPayload { DocNo = "RC-2026-00503", Channel = MoneyDocEventPayload.ChannelProjectBilling }, cashier.ID));
			await f.Orchestration.ProjectAsync(Event(ReceiptEvents.Allocated, 501, new MoneyDocEventPayload { DocNo = "RC-2026-00501", Amount = 100m, AppliedToNo = "SV-1" }, cashier.ID));
			await f.Orchestration.ProjectAsync(Event(ReceiptEvents.Reversed, 501, new MoneyDocEventPayload { DocNo = "RC-2026-00501" }, cashier.ID));

			var tasks = f.TasksFor(Co).OrderBy(t => t.TaskTypeCode).ToList();
			Assert.Equal(2, tasks.Count);
			Assert.Equal("سند دفع: PY-2026-00077", tasks[0].Title);
			Assert.Equal("سند قبض: RC-2026-00501", tasks[1].Title);
			Assert.Equal("Receipt voucher: RC-2026-00501", tasks[1].TitleEn);
			Assert.All(tasks, t => Assert.Equal(TaskOrigins.WorkDone, t.Origin));
			Assert.DoesNotContain(tasks, t => t.Title.Contains("النور"));   // the party never reaches a title
		}

		[Fact]
		public void A_voucher_timeline_names_the_voucher_and_its_reversal_and_an_old_payload_stays_generic()
		{
			var json = JsonSerializer.Serialize(new MoneyDocEventPayload { DocNo = "RC-2026-00501", Amount = 250m, Method = "Cash", PartyName = "شركة النور", JournalNumber = "JV-2026-000900" }, Web);
			Assert.True(TimelineEventPresenter.TryPresent(ReceiptEvents.Created, 1, json, out var created, out _));
			Assert.Equal("تسجيل سند قبض RC-2026-00501", created!.TitleAr);
			Assert.Contains("250.00", created.DescriptionAr);
			Assert.Contains("نقدي", created.DescriptionAr);
			Assert.Contains("شركة النور", created.DescriptionAr);

			var rev = JsonSerializer.Serialize(new MoneyDocEventPayload { DocNo = "PY-2026-00077", Amount = 900m, JournalNumber = "JV-2026-000901" }, Web);
			Assert.True(TimelineEventPresenter.TryPresent(PaymentEvents.Reversed, 1, rev, out var reversed, out _));
			Assert.Equal("عكس سند الدفع PY-2026-00077", reversed!.TitleAr);
			Assert.Equal("danger", reversed.Color);
			Assert.Contains("JV-2026-000901", reversed.DescriptionAr);

			var alloc = JsonSerializer.Serialize(new MoneyDocEventPayload { DocNo = "RC-2026-00501", Amount = 100m, AppliedToId = 9, AppliedToNo = "SV-2026-00009" }, Web);
			Assert.True(TimelineEventPresenter.TryPresent(ReceiptEvents.Allocated, 1, alloc, out var allocated, out _));
			Assert.Equal("تخصيص على فاتورة SV-2026-00009", allocated!.TitleAr);
			Assert.Contains("100.00", allocated.DescriptionAr);

			Assert.True(TimelineEventPresenter.TryPresent(ReceiptEvents.Created, 1, "{}", out var generic, out _));
			Assert.Equal("تسجيل سند قبض", generic!.TitleAr);
		}

		[Fact]
		public async Task A_back_office_return_is_work_and_a_cashier_return_or_an_edit_is_not()
		{
			using var f = Fixture();
			var clerk = f.AddEmployee(Co, "returns");
			await f.Orchestration.ProjectAsync(Event(SalesReturnEvents.Created, 41, new ReturnDocEventPayload { ReturnNo = "CN-2026-00041", Total = 80m }, clerk.ID));
			await f.Orchestration.ProjectAsync(Event(PurchaseReturnEvents.Created, 12, new ReturnDocEventPayload { ReturnNo = "DN-2026-00012", Total = 50m }, clerk.ID));
			await f.Orchestration.ProjectAsync(Event(SalesReturnEvents.Created, 42, new ReturnDocEventPayload { ReturnNo = "CN-2026-00042", Channel = SalesInvoiceEventPayload.ChannelPos }, clerk.ID));
			await f.Orchestration.ProjectAsync(Event(SalesReturnEvents.Updated, 41, new ReturnDocEventPayload { ReturnNo = "CN-2026-00041" }, clerk.ID));
			await f.Orchestration.ProjectAsync(Event(SalesReturnEvents.Reversed, 41, new ReturnDocEventPayload { ReturnNo = "CN-2026-00041" }, clerk.ID));

			var tasks = f.TasksFor(Co).OrderBy(t => t.TaskTypeCode).ToList();
			Assert.Equal(new[] { "مرتجع مشتريات: DN-2026-00012", "مرتجع مبيعات: CN-2026-00041" }, tasks.Select(t => t.Title));
			Assert.Equal(new[] { TaskTypeCatalogue.PurchaseReturn, TaskTypeCatalogue.SalesReturn }, tasks.Select(t => t.TaskTypeCode));
		}

		[Fact]
		public void A_return_timeline_names_the_return_its_edit_and_each_reversed_entry()
		{
			string J(ReturnDocEventPayload p) => JsonSerializer.Serialize(p, Web);
			Assert.True(TimelineEventPresenter.TryPresent(SalesReturnEvents.Created, 1, J(new() { ReturnNo = "CN-2026-00041", Total = 80m, PartyName = "شركة النور", AgainstInvoiceNo = "SV-2026-00009", JournalNumber = "JV-1" }), out var c, out _));
			Assert.Equal("تسجيل مرتجع مبيعات CN-2026-00041", c!.TitleAr);
			Assert.Contains("مقابل الفاتورة SV-2026-00009", c.DescriptionAr);
			Assert.Contains("80.00", c.DescriptionAr);
			Assert.True(TimelineEventPresenter.TryPresent(PurchaseReturnEvents.Updated, 1, J(new() { ReturnNo = "DN-2026-00012", Total = 50m, JournalNumber = "JV-2" }), out var u, out _));
			Assert.Equal("تعديل مرتجع مشتريات DN-2026-00012", u!.TitleAr);
			Assert.True(TimelineEventPresenter.TryPresent(SalesReturnEvents.Reversed, 1, J(new() { ReturnNo = "CN-2026-00041", JournalNumber = "JV-3", ReversedJournalNumber = "JV-1" }), out var r, out _));
			Assert.Equal("عُكس القيد JV-1 بالقيد JV-3", r!.DescriptionAr);
			Assert.Equal("danger", r.Color);

			// The service writes the reason in English; the Arabic line must not carry it raw.
			Assert.True(TimelineEventPresenter.TryPresent(SalesReturnEvents.Reversed, 1, J(new() { ReturnNo = "CN-2026-00041", JournalNumber = "JV-3", ReversedJournalNumber = "JV-1", Reason = "Edit of return CN-2026-00041" }), out var e, out _));
			Assert.Equal("عُكس القيد JV-1 بالقيد JV-3 — بسبب تعديل المرتجع", e!.DescriptionAr);
			Assert.EndsWith("Edit of return CN-2026-00041", e.DescriptionEn);
		}

		[Fact]
		public async Task A_cash_transfer_is_work_for_who_moved_the_money_and_its_timeline_names_both_accounts()
		{
			using var f = Fixture();
			var teller = f.AddEmployee(Co, "teller");
			var payload = new CashTransferPayload { JournalNumber = "JV-2026-004070", Amount = 500m, FromAccount = "110101 الخزينة الرئيسية", ToAccount = "110201 البنك الأهلي", FromAccountEn = "110101 Main cash", ToAccountEn = "110201 National Bank" };
			await f.Orchestration.ProjectAsync(Event(JournalEntryEvents.CashTransferred, 16700, payload, teller.ID));

			var t = Assert.Single(f.TasksFor(Co));
			Assert.Equal("تحويل نقدي: JV-2026-004070", t.Title);
			Assert.Equal(TaskTypeCatalogue.CashTransfer, t.TaskTypeCode);

			Assert.True(TimelineEventPresenter.TryPresent(JournalEntryEvents.CashTransferred, 1, JsonSerializer.Serialize(payload, Web), out var p, out _));
			Assert.Equal("حُوِّل مبلغ 500.00 من 110101 الخزينة الرئيسية إلى 110201 البنك الأهلي بالقيد JV-2026-004070", p!.DescriptionAr);
			Assert.Equal("Moved 500.00 from 110101 Main cash to 110201 National Bank (entry JV-2026-004070)", p.DescriptionEn);
		}
	}
}
