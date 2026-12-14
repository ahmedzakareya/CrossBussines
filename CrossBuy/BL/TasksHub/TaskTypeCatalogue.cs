using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// =============================================================================================
	// SYSTEM TASK TYPES  (Tasks Hub step 4)
	//
	// A task type is the unit duration statistics group by (TaskDurationStats) and the thing that
	// says whether finished work counts toward a person's productivity. The SYSTEM types - the ones
	// a module's event creates - are declared here, once, in code.
	//
	// SEEDED ON FIRST USE, NOT BY A DATA SLICE. A company gets its row the first time one of its
	// events needs the type. That covers every company that exists today and every one onboarded
	// tomorrow, and it needs no DDL: TaskTypes already exists (slice 001). A manager may then edit
	// the row (default team, manual target, productivity flag, active); this file never overwrites a
	// row that is already there - it only creates a missing one.
	//
	// RACE-SAFE. Two events for the same company can arrive together. TaskTypes has a unique index on
	// (CompanyId, Code); the loser of the insert catches the violation and re-reads the winner's row.
	// =============================================================================================
	public sealed record TaskTypeSpec(string Code, string NameAr, string NameEn, string Module, bool CountsForProductivity = true);

	public static class TaskTypeCatalogue
	{
		public const string HospitalConsultation = "Hospital.Consultation";
		public const string HospitalConsultRequest = "Hospital.ConsultRequest";
		public const string PharmacyDispense = "Pharmacy.Dispense";
		public const string HospitalReferral = "Hospital.Referral";
		public const string PharmacyReturn = "Pharmacy.Return";
		public const string LabResult = "Lab.Result";
		public const string LabVerify = "Lab.Verify";
		public const string RadScan = "Radiology.Scan";
		public const string RadReport = "Radiology.Report";
		public const string HospitalAdmit = "Hospital.Admit";
		public const string HospitalDischarge = "Hospital.Discharge";
		public const string HospitalDischargeSummary = "Hospital.DischargeSummary";
		public const string InsurancePreauth = "Insurance.Preauth";
		public const string SalesOrderDelivery = "Sales.OrderDelivery";
		public const string PurchaseOrderReceipt = "Purchasing.OrderReceipt";
		public const string CrmDiscountApproval = "Crm.DiscountApproval";
		public const string InsuranceClaimSubmit = "Insurance.ClaimSubmit";
		public const string InsuranceClaimAnswer = "Insurance.ClaimAnswer";
		public const string SalesDeliveryInvoicing = "Sales.DeliveryInvoicing";
		public const string CrmDealPastClose = "Crm.DealPastClose";
		public const string AccountingVatFiling = "Accounting.VatFiling";
		public const string AccountingVatSettlement = "Accounting.VatSettlement";
		public const string PosSyncConflictReview = "Pos.SyncConflictReview";
		public const string AccountingPeriodClose = "Accounting.PeriodClose";
		public const string AccountingInstrumentExpiry = "Accounting.InstrumentExpiry";   // accounting item 12: bank guarantees / letters of credit
		public const string CrmLeadFirstContact = "Crm.LeadFirstContact";
		public const string CrmConversationReply = "Crm.ConversationReply";
		public const string PosShiftLeftOpen = "Pos.ShiftLeftOpen";
		public const string ExpiringStock = "Inventory.ExpiringStock";
		public const string InventoryTransfer = "Inventory.Transfer";
		public const string InventoryCount = "Inventory.Count";
		public const string InventoryWriteOff = "Inventory.WriteOff";
		public const string SalesInvoice = "Sales.Invoice";
		public const string PurchaseInvoice = "Purchasing.Invoice";
		public const string GoodsReceipt = "Purchasing.GoodsReceipt";
		public const string WorkOrderCompleted = "Manufacturing.WorkOrder";
		public const string CrmCustomer = "Crm.Customer";
		public const string CrmLead = "Crm.Lead";
		public const string CrmLeadConverted = "Crm.LeadConverted";
		public const string CrmOpportunity = "Crm.Opportunity";
		public const string CrmOpportunityWon = "Crm.OpportunityWon";
		public const string CrmAccount = "Crm.Account";
		public const string PosShift = "Pos.Shift";
		public const string SiteReport = "Projects.SiteReport";
		public const string SiteReportReview = "Projects.SiteReportReview";
		public const string SiteReportApproval = "Projects.SiteReportApproval";
		public const string ManualJournal = "Accounting.ManualJournal";
		public const string PayrollRun = "Hr.PayrollRun";
		public const string ReceiptVoucher = "Accounting.Receipt";
		public const string PaymentVoucher = "Accounting.Payment";
		public const string SalesReturn = "Sales.Return";
		public const string PurchaseReturn = "Purchasing.Return";
		public const string CashTransfer = "Accounting.CashTransfer";
		public const string DepreciationRun = "Accounting.DepreciationRun";
		public const string AssetAcquired = "Assets.Acquired";
		public const string AssetDisposed = "Assets.Disposed";
		public const string AssetMaintained = "Assets.Maintenance";
		public const string MaintenanceDue = "Assets.MaintenanceDue";
		public const string KitchenShortage = "Pos.KitchenShortage";
		public const string KitchenWaste = "Pos.KitchenWaste";
		public const string DocumentRenewal = "Hr.DocumentRenewal";
		public const string ContractRenewal = "Hr.ContractRenewal";
		public const string ProbationReview = "Hr.ProbationReview";
		public const string CrmTicket = "Crm.Ticket";
		public const string CrmTicketFirstReply = "Crm.TicketFirstReply";
		public const string BankReconciliation = "Accounting.BankReconciliation";
		public const string BankReconDifference = "Accounting.BankReconDifference";
		public const string WorkOrderProduction = "Manufacturing.WorkOrderProduction";
		// The legacy auto-task generator (TaskGeneratorService, TM-7): its five rules, typed so a team can take them over.
		public const string OverdueCollection = "Sales.OverdueCollection";
		public const string WorkOrderQc = "Manufacturing.WorkOrderQc";
		public const string LowStockReorder = "Inventory.LowStockReorder";
		public const string DeliveryReady = "Pos.DeliveryReady";
		public const string NewEmployeeOnboard = "Hr.NewEmployeeOnboard";

		public static IReadOnlyList<TaskTypeSpec> System { get; } = new[]
		{
			new TaskTypeSpec(HospitalConsultation, "كشف طبي", "Consultation", "Hospital"),
			new TaskTypeSpec(HospitalConsultRequest, "طلب استشارة تخصصية", "Specialty consult request", "Hospital"),
			new TaskTypeSpec(PharmacyDispense, "صرف دواء", "Medicine dispense", "Pharmacy"),
			new TaskTypeSpec(HospitalReferral, "إحالة بين الأطباء", "Referral between doctors", "Hospital"),
			new TaskTypeSpec(PharmacyReturn, "مرتجع صيدلية", "Pharmacy return", "Pharmacy"),
			new TaskTypeSpec(LabResult, "إدخال نتيجة تحليل", "Lab result entered", "Hospital"),
			new TaskTypeSpec(LabVerify, "اعتماد نتيجة تحليل", "Lab result verified", "Hospital"),
			new TaskTypeSpec(RadScan, "إجراء فحص أشعة", "Imaging scan performed", "Hospital"),
			new TaskTypeSpec(RadReport, "كتابة تقرير أشعة", "Imaging report signed", "Hospital"),
			new TaskTypeSpec(HospitalAdmit, "قبول مريض للتنويم", "Patient admitted", "Hospital"),
			new TaskTypeSpec(HospitalDischarge, "إخراج مريض", "Patient discharged", "Hospital"),
			new TaskTypeSpec(HospitalDischargeSummary, "كتابة ملخص الخروج", "Discharge summary signed", "Hospital"),
			new TaskTypeSpec(InsurancePreauth, "متابعة موافقة التأمين المسبقة", "Follow up an insurance pre-authorization", "Hospital"),
			// §9.32: reminders that close as not-work; the delivery, receipt or invoice carries the credit
			new TaskTypeSpec(SalesOrderDelivery, "تسليم أمر بيع", "Deliver a sales order", "Sales", CountsForProductivity: false),
			new TaskTypeSpec(PurchaseOrderReceipt, "استلام أمر شراء", "Receive a purchase order", "Purchasing", CountsForProductivity: false),
			// §9.33: the decision is the work, credited to whoever decided
			new TaskTypeSpec(CrmDiscountApproval, "اعتماد خصم", "Approve a discount", "Crm"),
			// §9.34: sending the batch is work (credited to the sender); chasing the payer is work for whoever holds it
			new TaskTypeSpec(InsuranceClaimSubmit, "إرسال دفعة مطالبات للتأمين", "Submit an insurance claim batch", "Hospital"),
			new TaskTypeSpec(InsuranceClaimAnswer, "متابعة رد التأمين على دفعة مطالبات", "Follow up a payer's answer on a claim batch", "Hospital"),
			// §9.35: a reminder; the invoice carries the credit
			new TaskTypeSpec(SalesDeliveryInvoicing, "فوترة إذن تسليم", "Invoice a delivery note", "Sales", CountsForProductivity: false),
			// §9.36: revising the forecast is the owner's work
			new TaskTypeSpec(CrmDealPastClose, "مراجعة صفقة تجاوزت موعد إغلاقها", "Review a deal past its close date", "Crm"),
			// §9.37: a tax period with no return, and a filed return not yet settled
			new TaskTypeSpec(AccountingVatFiling, "تقديم إقرار ضريبة القيمة المضافة", "File the VAT return", "Accounting"),
			new TaskTypeSpec(AccountingVatSettlement, "تسوية إقرار ضريبة القيمة المضافة", "Settle the VAT return", "Accounting"),
			// §9.38: an offline sale that replayed with a conflict; §9.39: a month that ended and is not closed
			new TaskTypeSpec(PosSyncConflictReview, "مراجعة تعارض مزامنة نقطة البيع", "Review a POS sync conflict", "Pos"),
			new TaskTypeSpec(AccountingPeriodClose, "إقفال الفترة المحاسبية", "Close the accounting period", "Accounting"),
			new TaskTypeSpec(AccountingInstrumentExpiry, "متابعة خطاب ضمان أو اعتماد قبل انتهائه", "Follow up a bank guarantee or letter of credit before it expires", "Accounting"),
			// §9.40: a new lead nobody has contacted yet
			new TaskTypeSpec(CrmLeadFirstContact, "أول تواصل مع عميل محتمل", "First contact with a lead", "Crm"),
			// §9.41: a customer wrote in the inbox and nobody answered
			new TaskTypeSpec(CrmConversationReply, "الرد على محادثة عميل", "Reply to a customer conversation", "Crm"),
			// §9.43: a cashier shift still open long after it started; the close itself is the credited work
			new TaskTypeSpec(PosShiftLeftOpen, "إقفال وردية مفتوحة", "Close a shift left open", "Pos", CountsForProductivity: false),
			new TaskTypeSpec(ExpiringStock, "التصرف في دفعة تنتهي صلاحيتها", "Act on an expiring batch", "Inventory", CountsForProductivity: false),
			new TaskTypeSpec(InventoryTransfer, "تحويل بين المخازن", "Warehouse transfer", "Inventory"),
			new TaskTypeSpec(InventoryCount, "جرد مخزني", "Stock count", "Inventory"),
			new TaskTypeSpec(InventoryWriteOff, "إعدام أصناف", "Stock write-off", "Inventory"),
			new TaskTypeSpec(SalesInvoice, "إصدار فاتورة بيع", "Sales invoice issued", "Sales"),
			new TaskTypeSpec(PurchaseInvoice, "تسجيل فاتورة شراء", "Purchase invoice recorded", "Purchasing"),
			new TaskTypeSpec(GoodsReceipt, "استلام بضاعة", "Goods received", "Purchasing"),
			new TaskTypeSpec(WorkOrderCompleted, "إنجاز أمر تشغيل", "Work order completed", "Manufacturing"),
			new TaskTypeSpec(CrmCustomer, "إضافة عميل", "Customer added", "Crm"),
			new TaskTypeSpec(CrmLead, "تسجيل عميل محتمل", "Lead recorded", "Crm"),
			new TaskTypeSpec(CrmLeadConverted, "تحويل عميل محتمل إلى عميل", "Lead converted", "Crm"),
			new TaskTypeSpec(CrmOpportunity, "فتح فرصة بيع", "Opportunity opened", "Crm"),
			new TaskTypeSpec(CrmOpportunityWon, "كسب صفقة", "Deal won", "Crm"),
			new TaskTypeSpec(CrmAccount, "إضافة حساب عميل", "Account added", "Crm"),
			new TaskTypeSpec(PosShift, "وردية كاشير", "Cashier shift", "Pos"),
			new TaskTypeSpec(SiteReport, "تقرير موقع يومي", "Daily site report", "Projects"),
			new TaskTypeSpec(SiteReportReview, "مراجعة تقرير موقع", "Site report review", "Projects"),
			new TaskTypeSpec(SiteReportApproval, "اعتماد تقرير موقع", "Site report approval", "Projects"),
			new TaskTypeSpec(ManualJournal, "قيد يومية يدوي", "Manual journal entry", "Accounting"),
			new TaskTypeSpec(PayrollRun, "ترحيل مسير الرواتب", "Payroll run posted", "Hr"),
			new TaskTypeSpec(ReceiptVoucher, "سند قبض", "Receipt voucher", "Accounting"),
			new TaskTypeSpec(PaymentVoucher, "سند دفع", "Payment voucher", "Accounting"),
			new TaskTypeSpec(SalesReturn, "مرتجع مبيعات", "Sales return", "Sales"),
			new TaskTypeSpec(PurchaseReturn, "مرتجع مشتريات", "Purchase return", "Purchasing"),
			new TaskTypeSpec(CashTransfer, "تحويل نقدي", "Cash transfer", "Accounting"),
			new TaskTypeSpec(DepreciationRun, "ترحيل الإهلاك الشهري", "Monthly depreciation run", "Accounting"),
			new TaskTypeSpec(AssetAcquired, "تسجيل أصل ثابت", "Fixed asset registered", "Accounting"),
			new TaskTypeSpec(AssetDisposed, "استبعاد أصل ثابت", "Fixed asset disposed", "Accounting"),
			new TaskTypeSpec(AssetMaintained, "صيانة أصل", "Asset maintenance", "Accounting"),
			new TaskTypeSpec(MaintenanceDue, "صيانة مستحقة", "Maintenance due", "Accounting"),
			new TaskTypeSpec(KitchenShortage, "نقص مكوّن في المطبخ", "Kitchen ingredient shortage", "Pos"),
			new TaskTypeSpec(KitchenWaste, "مراجعة هدر المطبخ", "Kitchen waste review", "Pos"),
			new TaskTypeSpec(DocumentRenewal, "تجديد وثيقة موظف", "Employee document renewal", "Hr"),
			new TaskTypeSpec(ContractRenewal, "تجديد عقد موظف", "Employee contract renewal", "Hr"),
			new TaskTypeSpec(ProbationReview, "تقييم فترة التجربة", "Probation review", "Hr"),
			new TaskTypeSpec(CrmTicket, "تذكرة دعم", "Support ticket", "Crm"),
			new TaskTypeSpec(CrmTicketFirstReply, "الرد الأول على تذكرة", "First reply to ticket", "Crm"),
			new TaskTypeSpec(BankReconciliation, "مطابقة حساب بنكي", "Bank reconciliation", "Accounting"),
			new TaskTypeSpec(BankReconDifference, "فرق مطابقة بنكية", "Bank reconciliation difference", "Accounting"),
			new TaskTypeSpec(WorkOrderProduction, "تنفيذ أمر تشغيل", "Produce work order", "Manufacturing"),
			new TaskTypeSpec(OverdueCollection, "تحصيل فاتورة متأخرة", "Collect an overdue invoice", "Sales"),
			new TaskTypeSpec(WorkOrderQc, "مراجعة جودة أمر تشغيل", "Work order quality review", "Manufacturing"),
			new TaskTypeSpec(LowStockReorder, "إعادة طلب صنف ناقص", "Reorder a low-stock item", "Inventory"),
			new TaskTypeSpec(DeliveryReady, "توصيل طلب", "Deliver an order", "Pos"),
			new TaskTypeSpec(NewEmployeeOnboard, "تجهيز أوراق موظف جديد", "New employee paperwork", "Hr"),
		};

		public static TaskTypeSpec? Find(string? code) =>
			code == null ? null : System.FirstOrDefault(s => string.Equals(s.Code, code, StringComparison.Ordinal));

		/// The company's row for this code, created from the catalogue when it is missing.
		/// Null when the code is neither in the company nor in the system catalogue: an unknown type
		/// is reported, never invented.
		public static async Task<TaskType?> EnsureAsync(CrossDbContext db, int companyId, string code, DateTime nowUtc, CancellationToken ct = default)
		{
			var row = await db.TaskTypes.AsNoTracking().FirstOrDefaultAsync(t => t.CompanyId == companyId && t.Code == code, ct);
			if (row != null) return row;
			var spec = Find(code);
			if (spec == null) return null;

			var fresh = new TaskType
			{
				CompanyId = companyId, Code = spec.Code, NameAr = spec.NameAr, NameEn = spec.NameEn, Module = spec.Module,
				CountsForProductivity = spec.CountsForProductivity, IsActive = true, CreatedAt = nowUtc,
			};
			db.TaskTypes.Add(fresh);
			try
			{
				await db.SaveChangesAsync(ct);
				db.Entry(fresh).State = EntityState.Detached;
				return fresh;
			}
			catch (DbUpdateException)
			{
				db.Entry(fresh).State = EntityState.Detached;
				return await db.TaskTypes.AsNoTracking().FirstOrDefaultAsync(t => t.CompanyId == companyId && t.Code == code, ct);
			}
		}
	}
}
