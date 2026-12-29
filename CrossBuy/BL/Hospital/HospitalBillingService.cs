using System.Text.Json;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL BILLING SERVICE — the catalogue, the bill, the cashier.
	//
	//   · A signed outpatient visit gets its bill at signing (consultation fee + the doctor's
	//     orders); an inpatient stay gets its bill at admission, and its accommodation is counted
	//     from the bed stays — one charge per night, to the bed the patient lay in at midnight.
	//   · Lines are snapshots (code, names, price, tax); a later price change never rewrites a bill.
	//   · Closing a bill posts it: Dr patient receivable / Cr revenue (per account) / Cr output VAT.
	//     A stay is closed only after discharge, a visit only once it is signed.
	//   · A payment is taken on the cashier's OPEN shift and posts at once: Dr cash or bank /
	//     Cr patient receivable. It never exceeds what the patient still owes.
	//   · Closing a shift counts the cash by the currency's own notes and coins; a difference posts
	//     to the cash over/short account.
	// The general ledger is reached only through IHospitalLedger (the accounting journal engine).
	// Catalogue and settings ask `manage`; bills, payments and shifts ask `bill`.
	// ==========================================================================================

	public sealed class HospitalServiceInput
	{
		public int? Id { get; set; }
		public string Code { get; set; } = "";
		public string Name { get; set; } = "";
		public string NameEn { get; set; } = "";
		public string Category { get; set; } = HospitalServiceCategories.Other;
		public int? DepartmentId { get; set; }
		public decimal Price { get; set; }
		public bool Taxable { get; set; }
		public int? RevenueAccountId { get; set; }
		public bool IsActive { get; set; } = true;
		public int? FreeRevisitDays { get; set; }   // SQL-196 (sg112): null = the company's window
		public string? FreeRevisitReason { get; set; }   // sg113: asked only when the service's own window changes
	}

	public sealed class HospitalBillingSettingsInput
	{
		public decimal VatRatePercent { get; set; }
		public int? CashAccountId { get; set; }
		public int? BankAccountId { get; set; }
		public int? ReceivableAccountId { get; set; }
		public int? RevenueAccountId { get; set; }
		public int? VatAccountId { get; set; }
		public int? CashOverShortAccountId { get; set; }
		public int? FxDifferenceAccountId { get; set; }
		public int? PatientDepositAccountId { get; set; }   // H143
		public int? DentalLabExpenseAccountId { get; set; }   // dental phase 0a
		public decimal? DentalDiscountLimitPct { get; set; }   // dental phase 3c
		public decimal? CashLimit { get; set; }   // SQL-122
		public bool NoCashAboveLimit { get; set; }   // SQL-143
		public bool DischargeNeedsCode { get; set; }   // SQL-152
		public byte? ErStatFromEsi { get; set; }   // SQL-178 (sg94b)
		public string? OrderCancelBy { get; set; }   // SQL-179 (sg94c)
		public bool RoundCash { get; set; }   // sg99
		public int? CashRoundingAccountId { get; set; }   // sg99
		public int? CardioEcgServiceId { get; set; }   // SQL-185 (sg103)
		public int FreeRevisitDays { get; set; }   // SQL-196 (sg112): 0 = off
		public bool FreeRevisitAnyDoctor { get; set; }   // SQL-196 (sg112)
		public string? FreeRevisitReason { get; set; }   // sg113: asked only when the window or the any-doctor choice changes
		public int? CardioEchoServiceId { get; set; }
		public int? CardioHolterServiceId { get; set; }
		public bool CardioStudiesFree { get; set; }
	}

	/// sg94c: one bill line about to be taken back, read before the caller's transaction (PlanLineReversalAsync): its bill,
	/// whether that bill is closed and, when it is, how much of the line is still uncredited and the books the credit note posts to.
	public sealed record HospitalLineReversal(HospitalBillLine Line, HospitalBill Bill, bool Closed, decimal CreditQty, HospitalBillingSettings? Books);

	/// A bill line as the screen shows it, with its money worked out. Accommodation lines of an open
	/// stay are "running": computed now, not yet stored.
	public sealed record HospitalBillLineView(int? Id, string Code, string Description, string DescriptionEn, string Category, decimal Quantity,
		decimal UnitPrice, decimal Gross, decimal Insurer, decimal Patient, decimal Vat, string Source, bool Running, int? RevenueAccountId, bool OutsideList = false,
		string? FreeRevisitOf = null);   // sg112: the paid bill's number when this consultation is its free revisit

	/// sg112: one free revisit as the assistant tells it - this bill, the paid bill it came from, the patient, and the window
	/// that applies to its consultation today (the service's own, else the company's).
	public sealed record HospitalFreeRevisitLine(string BillNo, string PaidBillNo, string Patient, string PatientEn, int WindowDays, DateTime AddedAt);

	/// H63: `Waived` = approved charity waivers on the bill — what the patient no longer owes, never collected.
	/// H148: `Credited` = credit notes issued on the bill after it closed (medicine brought back) — net + VAT.
	public sealed record HospitalBillTotals(decimal Gross, decimal Insurer, decimal Patient, decimal Vat, decimal Paid, decimal Waived = 0, decimal Credited = 0)
	{
		public decimal Due => Patient + Vat - Paid - Waived - Credited;
	}

	/// Currency is the bill's (its list's, or the facility's); List is the list that priced it (null = the main list).
	/// Who covers a bill (H18): the payer, its co-pay, and the contract discount neither side pays.
	public sealed record HospitalBillCover(string Payer, string PayerEn, decimal CopayPct, decimal Discount, bool Frozen, int PayerId = 0);

	public sealed record HospitalBillView(HospitalBill Bill, HospitalPatient Patient, IReadOnlyList<HospitalBillLineView> Lines,
		IReadOnlyList<HospitalPayment> Payments, HospitalBillTotals Totals, decimal VatRatePercent, HospitalPriceCurrency? Currency = null, HospitalPriceList? List = null,
		HospitalBillCover? Cover = null)
	{
		public bool Foreign => Bill.CurrencyId != null;
	}

	public sealed record HospitalBillRow(int Id, string BillNo, int PatientId, string PatientName, string PatientNameEn, string Mrn, string? PatientPhoto,
		bool Inpatient, string Status, DateTime OpenedAt, decimal Total, decimal Paid, HospitalPriceCurrency? Currency = null);

	/// sg114: Rounding is what cash rounding settled on this shift's receipts besides the coins, in the facility's currency
	/// (a foreign bill's at the day's rate). It is not in the drawer: Expected counts only the coins taken.
	public sealed record HospitalShiftSummary(HospitalCashierShift Shift, IReadOnlyDictionary<string, decimal> ByMethod, decimal CashReceipts, decimal Expected, int Receipts, decimal Rounding = 0m);

	public sealed class HospitalBillingService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly IHospitalLedger _ledger;
		private readonly HospitalPricingService? _pricing;

		public HospitalBillingService(CrossDbContext db, IHospitalAccessService access, IHospitalLedger ledger, HospitalPricingService? pricing = null)
		{ _db = db; _access = access; _ledger = ledger; _pricing = pricing; }

		/// H7: a new bill takes the patient's approved list valid on the day — and that list's currency.
		private async Task PriceBillAsync(BusinessContext ctx, HospitalBill bill, DateTime day, CancellationToken ct)
		{
			if (_pricing == null) return;
			var pl = await _pricing.ListForPatientAsync(ctx, bill.PatientId, day, ct);
			bill.PriceListId = pl?.ID; bill.CurrencyId = pl?.CurrencyId;
		}

		private async Task<HospitalPriceQuote> QuoteAsync(BusinessContext ctx, HospitalBill bill, HospitalService s, decimal? orderPrice, CancellationToken ct)
		{
			// The main list (or no pricing service): the card's price, or the price the doctor ordered at.
			if (bill.PriceListId == null || _pricing == null) return new HospitalPriceQuote(orderPrice ?? s.Price, null, null, false, "main");
			return await _pricing.QuoteServiceAsync(ctx, bill.PriceListId, s, ct);
		}

		private Task<bool> Can(BusinessContext ctx, string action, CancellationToken ct) => _access.CanAsync(ctx, action, null, ct);

		// ====================================================================================
		// SETTINGS
		// ====================================================================================

		public async Task<HospitalBillingSettings> SettingsAsync(BusinessContext ctx, CancellationToken ct = default)
			=> await _db.HospitalBillingSettings.AsNoTracking().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId, ct)
				?? new HospitalBillingSettings { CompanyId = ctx.CompanyId };

		public async Task<HospitalResult> SaveSettingsAsync(BusinessContext ctx, HospitalBillingSettingsInput input, int? employeeId, CancellationToken ct = default, string? ip = null)
		{
			if (!await Can(ctx, HospitalActions.Manage, ct)) return HospitalResult.Fail("forbidden");
			if (input.VatRatePercent is < 0 or > 100) return HospitalResult.Fail("The tax rate is 0 to 100%");
			if (HospitalDentalDiscountRules.LimitRefusal(input.DentalDiscountLimitPct) is string lim) return HospitalResult.Fail(lim);
			if (HospitalCashLimitRules.LimitRefusal(input.CashLimit) is string cap) return HospitalResult.Fail(cap);
			if (HospitalCashLimitRules.SwitchRefusal(input.CashLimit, input.NoCashAboveLimit) is string sw) return HospitalResult.Fail(sw);
			if (HospitalErOrderRules.EsiRefusal(input.ErStatFromEsi) is string esi) return HospitalResult.Fail(esi);   // sg94b
			if (HospitalOrderCancelRules.SettingRefusal(input.OrderCancelBy) is string who) return HospitalResult.Fail(who);   // sg94c
			if (HospitalFreeRevisitRules.DaysRefusal(input.FreeRevisitDays) is string days) return HospitalResult.Fail(days);   // sg112
			// sg99: rounding cash needs its own account (never the drawer's over/short) and a smallest coin on the facility's currency
			if (input.RoundCash)
			{
				if (input.CashRoundingAccountId == null) return HospitalResult.Fail("Choose the cash rounding account to round cash");
				if (input.CashRoundingAccountId == input.CashOverShortAccountId) return HospitalResult.Fail("Cash rounding has its own account, not the cash over/short account");
				if (await FacilityCashStepAsync(ctx, ct) == null) return HospitalResult.Fail("The facility's currency has no smallest coin yet; set it on the Currencies screen in Accounting");
			}
			// SQL-185 (sg103): a cardiology study's service is an active service of this company
			var cardio = new[] { input.CardioEcgServiceId, input.CardioEchoServiceId, input.CardioHolterServiceId }.Where(i => i != null).Select(i => i!.Value).Distinct().ToList();
			if (cardio.Count > 0 && await _db.HospitalServices.AsNoTracking().CountAsync(s => s.CompanyId == ctx.CompanyId && s.IsActive && cardio.Contains(s.ID), ct) != cardio.Count)
				return HospitalResult.Fail("Choose active services of this hospital for the cardiology studies");
			var ids = new[] { input.CashAccountId, input.BankAccountId, input.ReceivableAccountId, input.RevenueAccountId, input.VatAccountId, input.CashOverShortAccountId, input.FxDifferenceAccountId, input.PatientDepositAccountId, input.DentalLabExpenseAccountId, input.CashRoundingAccountId }
				.Where(i => i != null).Select(i => i!.Value).Distinct().ToList();
			var found = await _db.Accounts.AsNoTracking().Where(a => a.CompanyID == ctx.CompanyId && a.IsActive && a.IsPostable && ids.Contains(a.ID)).Select(a => a.ID).ToListAsync(ct);
			if (found.Count != ids.Count) return HospitalResult.Fail("Choose active posting accounts of this company");

			var row = await _db.HospitalBillingSettings.FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId, ct);
			// sg113: opening, widening or closing the free-revisit window waives revenue - a control change: a reason, one security-log row
			var inv = System.Globalization.CultureInfo.InvariantCulture;
			var freeChanges = CrossBuy.BL.Platform.ControlChangeAudit.Diff(
				new(HospitalFreeRevisitRules.FieldDays, (row?.FreeRevisitDays ?? 0).ToString(inv), input.FreeRevisitDays.ToString(inv)),
				new(HospitalFreeRevisitRules.FieldAnyDoctor, (row?.FreeRevisitAnyDoctor ?? false).ToString(), input.FreeRevisitAnyDoctor.ToString()));
			if (freeChanges.Count > 0 && HospitalFreeRevisitRules.ReasonRefusal(input.FreeRevisitReason) is string why) return HospitalResult.FailAt("freeRevisitReason", why);
			if (row == null) { row = new HospitalBillingSettings { CompanyId = ctx.CompanyId }; _db.HospitalBillingSettings.Add(row); }
			row.VatRatePercent = input.VatRatePercent; row.CashAccountId = input.CashAccountId; row.BankAccountId = input.BankAccountId;
			row.ReceivableAccountId = input.ReceivableAccountId; row.RevenueAccountId = input.RevenueAccountId; row.VatAccountId = input.VatAccountId;
			row.CashOverShortAccountId = input.CashOverShortAccountId; row.FxDifferenceAccountId = input.FxDifferenceAccountId; row.PatientDepositAccountId = input.PatientDepositAccountId; row.DentalLabExpenseAccountId = input.DentalLabExpenseAccountId; row.DentalDiscountLimitPct = input.DentalDiscountLimitPct; row.CashLimit = input.CashLimit is decimal cl ? Math.Round(cl, 3) : null; row.NoCashAboveLimit = input.NoCashAboveLimit; row.DischargeNeedsCode = input.DischargeNeedsCode; row.ErStatFromEsi = input.ErStatFromEsi; row.OrderCancelBy = input.OrderCancelBy; row.RoundCash = input.RoundCash; row.CashRoundingAccountId = input.CashRoundingAccountId;
			row.CardioEcgServiceId = input.CardioEcgServiceId; row.CardioEchoServiceId = input.CardioEchoServiceId; row.CardioHolterServiceId = input.CardioHolterServiceId; row.CardioStudiesFree = input.CardioStudiesFree;   // SQL-185
			row.FreeRevisitDays = input.FreeRevisitDays; row.FreeRevisitAnyDoctor = input.FreeRevisitAnyDoctor;   // SQL-196 (sg112)
			// sg112: the stamp had slid behind sg103's comment, so a saved setting never recorded when or by whom
			row.UpdatedAt = DateTime.UtcNow; row.UpdatedByEmployeeId = employeeId;
			if (freeChanges.Count > 0) _db.SecurityAuditLog.Add(CrossBuy.BL.Platform.ControlChangeAudit.Entry(ctx.CompanyId, HospitalFreeRevisitRules.AuditScope, employeeId, null, freeChanges, HospitalFreeRevisitRules.CleanReason(input.FreeRevisitReason), ip));   // sg113
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(row.ID);
		}

		/// sg113: one change to the free revisit, as the settings screen lists it: when (ward time), by whom, what changed, why.
		public sealed record HospitalFreeRevisitChange(DateTime AtWard, string? By, string? ByEn, IReadOnlyList<HospitalFreeRevisitRules.ChangeLine> Lines, string? Reason);

		/// sg113: the latest changes to the free-revisit window (the company's, the any-doctor choice and the services' own),
		/// newest first - for those who manage the hospital, who make them.
		public async Task<IReadOnlyList<HospitalFreeRevisitChange>> FreeRevisitChangesAsync(BusinessContext ctx, int take, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Manage, ct)) return Array.Empty<HospitalFreeRevisitChange>();
			var rows = await (from a in _db.SecurityAuditLog.AsNoTracking()
							  join e in _db.Employee.AsNoTracking() on a.ActorEmployeeId equals (int?)e.ID into ee
							  from e in ee.DefaultIfEmpty()
							  where a.CompanyID == ctx.CompanyId && a.Category == CrossBuy.BL.Platform.ControlChangeAudit.Category && a.Scope == HospitalFreeRevisitRules.AuditScope
							  orderby a.OccurredAt descending, a.ID descending
							  select new { a.OccurredAt, a.Detail, a.Reason, By = e == null ? null : e.FullName, ByEn = e == null ? null : e.FullNameEn })
							  .Take(Math.Clamp(take, 1, 50)).ToListAsync(ct);
			return rows.Select(r => new HospitalFreeRevisitChange(HospitalNursingService.UtcToWard(r.OccurredAt), r.By, r.ByEn, HospitalFreeRevisitRules.ParseChanges(r.Detail), r.Reason)).ToList();
		}

		// ====================================================================================
		// THE SERVICE CATALOGUE
		// ====================================================================================

		public async Task<IReadOnlyList<HospitalService>> ServicesAsync(BusinessContext ctx, string? category = null, bool activeOnly = false, CancellationToken ct = default)
		{
			var q = _db.HospitalServices.AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId);
			if (category != null) q = q.Where(s => s.Category == category);
			if (activeOnly) q = q.Where(s => s.IsActive);
			return await q.OrderBy(s => s.Category).ThenBy(s => s.SortOrder).ThenBy(s => s.Code).ToListAsync(ct);
		}

		public async Task<HospitalResult> SaveServiceAsync(BusinessContext ctx, HospitalServiceInput input, int? employeeId, CancellationToken ct = default, string? ip = null)
		{
			if (!await Can(ctx, HospitalActions.Manage, ct)) return HospitalResult.Fail("forbidden");
			var code = (input.Code ?? "").Trim();
			if (code.Length is 0 or > 40) return HospitalResult.Fail("Enter a code of up to 40 characters");
			if (string.IsNullOrWhiteSpace(input.Name)) return HospitalResult.Fail("Enter the Arabic name");
			if (string.IsNullOrWhiteSpace(input.NameEn)) return HospitalResult.Fail("Enter the English name");
			if (!HospitalServiceCategories.IsKnown(input.Category)) return HospitalResult.Fail("Unknown service category");
			if (input.Price < 0) return HospitalResult.Fail("A price cannot be negative");
			if (HospitalFreeRevisitRules.DaysRefusal(input.FreeRevisitDays) is string days) return HospitalResult.FailAt("freeRevisitDays", days);   // sg112
			int self = input.Id ?? 0;   // a local, not `input.Id ?? 0` inside the query: EF cannot translate that comparison
			if (await _db.HospitalServices.AnyAsync(s => s.CompanyId == ctx.CompanyId && s.Code == code && s.ID != self, ct))
				return HospitalResult.Fail("Another service already uses this code");
			if (input.DepartmentId is int dep && !await _db.HospitalDepartments.AnyAsync(d => d.ID == dep && d.CompanyId == ctx.CompanyId, ct)) return HospitalResult.Fail("not_found");
			if (input.RevenueAccountId is int acc && !await _db.Accounts.AnyAsync(a => a.ID == acc && a.CompanyID == ctx.CompanyId && a.IsPostable && a.IsActive, ct))
				return HospitalResult.Fail("Choose active posting accounts of this company");
			// sg113: a consultation's own free-revisit window is the same control as the company's: a reason, one security-log row
			var invariant = System.Globalization.CultureInfo.InvariantCulture;
			int? oldDays = input.Id is int eid ? await _db.HospitalServices.AsNoTracking().Where(s => s.ID == eid && s.CompanyId == ctx.CompanyId).Select(s => s.FreeRevisitDays).FirstOrDefaultAsync(ct) : null;
			var windowChange = CrossBuy.BL.Platform.ControlChangeAudit.Diff(new CrossBuy.BL.Platform.ControlChangeAudit.Change(HospitalFreeRevisitRules.ServiceField(code), oldDays?.ToString(invariant), input.FreeRevisitDays?.ToString(invariant)));
			if (windowChange.Count > 0 && HospitalFreeRevisitRules.ReasonRefusal(input.FreeRevisitReason) is string why) return HospitalResult.FailAt("freeRevisitReason", why);

			HospitalService? row;
			if (input.Id is int id)
			{
				row = await _db.HospitalServices.FirstOrDefaultAsync(s => s.ID == id && s.CompanyId == ctx.CompanyId, ct);
				if (row == null) return HospitalResult.Fail("not_found");
				row.UpdatedAt = DateTime.UtcNow; row.UpdatedByEmployeeId = employeeId;
			}
			else
			{
				row = new HospitalService { CompanyId = ctx.CompanyId, CreatedAt = DateTime.UtcNow, CreatedByEmployeeId = employeeId };
				_db.HospitalServices.Add(row);
			}
			row.Code = code; row.Name = input.Name.Trim(); row.NameEn = input.NameEn.Trim(); row.Category = input.Category;
			row.DepartmentId = input.DepartmentId; row.Price = Math.Round(input.Price, 4); row.Taxable = input.Taxable;
			row.RevenueAccountId = input.RevenueAccountId; row.IsActive = input.IsActive;
			row.FreeRevisitDays = input.FreeRevisitDays;   // SQL-196 (sg112)
			if (windowChange.Count > 0) _db.SecurityAuditLog.Add(CrossBuy.BL.Platform.ControlChangeAudit.Entry(ctx.CompanyId, HospitalFreeRevisitRules.AuditScope, employeeId, null, windowChange, HospitalFreeRevisitRules.CleanReason(input.FreeRevisitReason), ip));   // sg113
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(row.ID);
		}

		/// A starter catalogue: a consultation per department (and a general one), common lab tests,
		/// imaging and procedures. Prices are placeholders in the company's currency, edited after.
		public async Task<HospitalResult> SeedDefaultServicesAsync(BusinessContext ctx, int? employeeId, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Manage, ct)) return HospitalResult.Fail("forbidden");
			var have = (await _db.HospitalServices.Where(s => s.CompanyId == ctx.CompanyId).Select(s => s.Code).ToListAsync(ct)).ToHashSet();
			var depts = await _db.HospitalDepartments.AsNoTracking().Where(d => d.CompanyId == ctx.CompanyId && d.IsActive).ToListAsync(ct);
			var list = new List<HospitalService>
			{
				New("CONS-GEN", "كشف عام", "General consultation", HospitalServiceCategories.Consultation, 15m, null),
			};
			// batch 2b: the emergency department has its own consultation fee too — an ER visit note bills it at signing
			foreach (var d in depts)
				list.Add(New("CONS-" + d.Code, "كشف " + d.Name, "Consultation — " + (d.NameEn ?? d.Name), HospitalServiceCategories.Consultation, d.Code is "ER" ? 30m : d.Code is "CARD" or "OBG" or "ORTH" ? 25m : 20m, d.ID));
			var fixedOnes = new (string Code, string Ar, string En, string Cat, decimal Price)[]
			{
				("LAB-CBC", "صورة دم كاملة", "Complete blood count", HospitalServiceCategories.Lab, 6m),
				("LAB-HBA1C", "سكر تراكمي", "HbA1c", HospitalServiceCategories.Lab, 8m),
				("LAB-FBS", "سكر صائم", "Fasting blood sugar", HospitalServiceCategories.Lab, 3m),
				("LAB-LIPID", "دهون الدم", "Lipid profile", HospitalServiceCategories.Lab, 10m),
				("LAB-KFT", "وظائف الكلى", "Kidney function tests", HospitalServiceCategories.Lab, 9m),
				("LAB-LFT", "وظائف الكبد", "Liver function tests", HospitalServiceCategories.Lab, 9m),
				("LAB-TSH", "هرمون الغدة الدرقية", "TSH", HospitalServiceCategories.Lab, 9m),
				("LAB-URINE", "تحليل بول", "Urinalysis", HospitalServiceCategories.Lab, 3m),
				("LAB-CRP", "بروتين سي التفاعلي", "C-reactive protein", HospitalServiceCategories.Lab, 5m),
				("LAB-TROP", "إنزيم القلب (تروبونين)", "Troponin", HospitalServiceCategories.Lab, 12m),
				("RAD-CXR", "أشعة صدر", "Chest X-ray", HospitalServiceCategories.Radiology, 12m),
				("RAD-USAB", "موجات صوتية للبطن", "Abdominal ultrasound", HospitalServiceCategories.Radiology, 25m),
				("RAD-USPEL", "موجات صوتية للحوض", "Pelvic ultrasound", HospitalServiceCategories.Radiology, 25m),
				("RAD-CT", "أشعة مقطعية", "CT scan", HospitalServiceCategories.Radiology, 80m),
				("RAD-MRI", "رنين مغناطيسي", "MRI scan", HospitalServiceCategories.Radiology, 120m),
				("PROC-ECG", "رسم قلب", "ECG", HospitalServiceCategories.Procedure, 8m),
				("PROC-ECHO", "إيكو القلب", "Echocardiogram", HospitalServiceCategories.Procedure, 45m),
				("PROC-STRESS", "اختبار جهد", "Exercise stress test", HospitalServiceCategories.Procedure, 60m),
				("PROC-NEB", "جلسة بخار", "Nebuliser session", HospitalServiceCategories.Procedure, 4m),
				("PROC-DRESS", "غيار جرح", "Wound dressing", HospitalServiceCategories.Procedure, 5m),
				("PROC-IV", "تركيب محلول وريدي", "IV fluids", HospitalServiceCategories.Procedure, 7m),
				("NM-MEAL", "وجبة مرافق", "Companion meal", HospitalServiceCategories.Other, 3m),
			};
			foreach (var f in fixedOnes) list.Add(New(f.Code, f.Ar, f.En, f.Cat, f.Price, null, taxable: f.Cat == HospitalServiceCategories.Other));
			int order = 0, added = 0;
			foreach (var s in list) { s.SortOrder = order += 10; if (!have.Contains(s.Code)) { _db.HospitalServices.Add(s); added++; } }
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(added);   // H272: how many were missing - a clinic added later had no consultation service

			HospitalService New(string code, string ar, string en, string cat, decimal price, int? dept, bool taxable = false) => new()
			{ CompanyId = ctx.CompanyId, Code = code, Name = ar, NameEn = en, Category = cat, Price = price, DepartmentId = dept, Taxable = taxable, CreatedAt = DateTime.UtcNow, CreatedByEmployeeId = employeeId };
		}

		// ====================================================================================
		// BILLS
		// ====================================================================================

		private async Task<string> NextNumberAsync(IQueryable<string> issued, string prefix, CancellationToken ct)
		{
			var nums = await issued.Where(n => n.StartsWith(prefix)).ToListAsync(ct);
			int max = 0;
			foreach (var n in nums) if (int.TryParse(n.AsSpan(prefix.Length), out var v) && v > max) max = v;
			return prefix + (max + 1).ToString("000000");
		}

		/// A new bill saved with its number; a number another desk took in the same moment is replaced and saved again.
		private Task SaveNewBillAsync(BusinessContext ctx, HospitalBill bill, CancellationToken ct)
			=> HospitalNumberRetry.SaveAsync(_db, HospitalNumberRetry.BillNoIndex, async () =>
				bill.BillNo = await NextNumberAsync(_db.HospitalBills.Where(b => b.CompanyId == ctx.CompanyId).Select(b => b.BillNo), "BILL-", ct), ct);

		/// Adds a signed visit's charges to the context (no save): the bill, the doctor's consultation
		/// fee and the orders. Called by the consultation service inside its signing transaction.
		/// sg94c: returns each order with the line it was charged on, for the caller to link once saved (BillLineId).
		public async Task<IReadOnlyList<(HospitalEncounterOrder Order, HospitalBillLine Line)>> AddEncounterChargesAsync(BusinessContext ctx, HospitalEncounter e, IReadOnlyList<HospitalEncounterOrder> orders, int? employeeId, DateTime now, CancellationToken ct = default)
		{
			var charged = new List<(HospitalEncounterOrder, HospitalBillLine)>();
			// sg97: the visit's one bill, from the one opener; a closed bill keyed to the visit means it was billed and closed
			var bill = await EncounterBillAsync(ctx, e, employeeId, now, ct);
			if (bill == null) return charged;
			var settings = await SettingsAsync(ctx, ct);
			bool er = await IsErNoteAsync(ctx, e, ct);
			// sg97: idempotent by line - a dose given before signing may have opened the bill already; what is on it is not charged twice
			bool hasFee = bill.EncounterId == e.ID && await _db.HospitalBillLines.AnyAsync(l => l.CompanyId == ctx.CompanyId && l.BillId == bill.ID && l.Source == HospitalBillLineSources.Consultation, ct);

			var doc = await _db.HospitalPractitioners.AsNoTracking().FirstOrDefaultAsync(p => p.ID == e.PractitionerId && p.CompanyId == ctx.CompanyId, ct);
			HospitalService? fee = null;
			if (er)
				fee = await (from s in _db.HospitalServices.AsNoTracking()
							 join d in _db.HospitalDepartments.AsNoTracking() on s.DepartmentId equals (int?)d.ID
							 where s.CompanyId == ctx.CompanyId && s.IsActive && s.Category == HospitalServiceCategories.Consultation && d.CompanyId == ctx.CompanyId && d.Code == "ER"
							 orderby s.ID
							 select s).FirstOrDefaultAsync(ct);
			else if (doc?.ConsultationServiceId is int sid)
				fee = await _db.HospitalServices.AsNoTracking().FirstOrDefaultAsync(s => s.ID == sid && s.CompanyId == ctx.CompanyId, ct);
			if (!er) fee ??= await _db.HospitalServices.AsNoTracking().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId && s.IsActive && s.Category == HospitalServiceCategories.Consultation && s.DepartmentId == doc!.DepartmentId, ct);
			fee ??= await _db.HospitalServices.AsNoTracking().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId && s.IsActive && s.Code == "CONS-GEN", ct);
			if (fee != null && !hasFee)
			{
				var feeLine = Line(bill.ID, fee, 1, settings, HospitalBillLineSources.Consultation, employeeId, now, await QuoteAsync(ctx, bill, fee, null, ct));
				// sg112: a revisit within the window of a paid consultation is charged at 0, naming the paid bill (never the ER fee)
				if (!er && await FreeRevisitOfAsync(ctx, e.PatientId, e.PractitionerId, e.ID, fee, settings, now, ct) is { } paid)
				{ feeLine.UnitPrice = 0; feeLine.FreeRevisitOfBillId = paid.BillId; }
				_db.HospitalBillLines.Add(feeLine);
			}
			var ids = orders.Select(o => o.ServiceId).ToList();
			var services = await _db.HospitalServices.AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId && ids.Contains(s.ID)).ToDictionaryAsync(s => s.ID, ct);
			foreach (var o in orders)
				if (o.BillLineId == null && services.TryGetValue(o.ServiceId, out var s))
				{
					var line = Line(bill.ID, s, 1, settings, HospitalBillLineSources.Order, employeeId, now, await QuoteAsync(ctx, bill, s, o.Price, ct));
					_db.HospitalBillLines.Add(line);
					charged.Add((o, line));
				}
			return charged;
		}

		/// sg97: an emergency visit note - its appointment hangs on an ER visit.
		private Task<bool> IsErNoteAsync(BusinessContext ctx, HospitalEncounter e, CancellationToken ct)
			=> _db.Set<HospitalErVisit>().AnyAsync(v => v.CompanyId == ctx.CompanyId && v.AppointmentId == e.AppointmentId, ct);

		/// sg97: THE opener of a visit's bill, for the signature and for a dose given on the visit alike, so a dose given before
		/// the note is signed lands on the bill the signature then uses, never on a second one.
		///   (a) the bill keyed to the visit: returned while open; closed answers null - nothing reopens it;
		///   (b) an emergency note whose patient has an active stay: the stay's bill (batch 2b - the stay continues the visit's bill);
		///   (c) otherwise a new bill keyed to the visit (one per visit: UX_HospitalBills_Encounter).
		/// Saves the new bill (it needs its id for lines); the caller's transaction owns the commit.
		public async Task<HospitalBill?> EncounterBillAsync(BusinessContext ctx, HospitalEncounter e, int? employeeId, DateTime now, CancellationToken ct = default)
		{
			var keyed = await _db.HospitalBills.FirstOrDefaultAsync(b => b.CompanyId == ctx.CompanyId && b.EncounterId == e.ID, ct);
			if (keyed != null) return keyed.Status == HospitalBillStatus.Open ? keyed : null;
			if (await IsErNoteAsync(ctx, e, ct)
				&& await _db.HospitalAdmissions.AsNoTracking().Where(a => a.CompanyId == ctx.CompanyId && a.PatientId == e.PatientId && a.Status == HospitalAdmissionStatus.Active)
					.Select(a => (int?)a.ID).FirstOrDefaultAsync(ct) is int stayId
				&& (await EnsureAdmissionBillAsync(ctx, stayId, employeeId, now, ct)).Id is int stayBill
				&& await _db.HospitalBills.FirstOrDefaultAsync(b => b.ID == stayBill && b.CompanyId == ctx.CompanyId && b.Status == HospitalBillStatus.Open, ct) is { } stay)
				return stay;
			var bill = new HospitalBill
			{
				CompanyId = ctx.CompanyId, BillNo = await NextNumberAsync(_db.HospitalBills.Where(b => b.CompanyId == ctx.CompanyId).Select(b => b.BillNo), "BILL-", ct),
				PatientId = e.PatientId, EncounterId = e.ID, Status = HospitalBillStatus.Open, OpenedAt = now, CreatedByEmployeeId = employeeId,
			};
			await PriceBillAsync(ctx, bill, now, ct);
			_db.HospitalBills.Add(bill);
			try { await SaveNewBillAsync(ctx, bill, ct); return bill; }
			catch (DbUpdateException)
			{
				// another request opened the visit's bill at the same moment (the unique key): use that one
				_db.Entry(bill).State = EntityState.Detached;
				var other = await _db.HospitalBills.FirstOrDefaultAsync(b => b.CompanyId == ctx.CompanyId && b.EncounterId == e.ID, ct);
				// load test round 2: no such bill means the refusal was something else - never sign a visit without its bill
				if (other == null) throw;
				return other.Status == HospitalBillStatus.Open ? other : null;
			}
		}

		/// <summary>
		/// sg112: the paid consultation this visit is a free revisit of, or null (charged as usual). The candidates are the
		/// patient's consultation lines charged above 0 (a free one never grants another), of the fee's department, on a
		/// signed visit of the same doctor (any doctor when the company says so), in the window; HospitalFreeRevisitRules
		/// keeps the most recent one whose bill is paid in full and that no free revisit has used yet.
		/// </summary>
		public async Task<HospitalFreeRevisitRules.Candidate?> FreeRevisitOfAsync(BusinessContext ctx, int patientId, int practitionerId, int? encounterId, HospitalService fee, HospitalBillingSettings settings, DateTime atUtc, CancellationToken ct = default)
		{
			int n = HospitalFreeRevisitRules.Window(settings.FreeRevisitDays, fee.FreeRevisitDays);
			if (n <= 0) return null;
			var since = atUtc.AddDays(-(n + 2));   // a margin for the ward clock; Within decides the day exactly
			bool anyDoctor = settings.FreeRevisitAnyDoctor; int? dept = fee.DepartmentId;
			var rows = await (from l in _db.HospitalBillLines.AsNoTracking()
							  join b in _db.HospitalBills.AsNoTracking() on l.BillId equals b.ID
							  join v in _db.Set<HospitalEncounter>().AsNoTracking() on b.EncounterId equals (int?)v.ID
							  where l.CompanyId == ctx.CompanyId && b.CompanyId == ctx.CompanyId && v.CompanyId == ctx.CompanyId
								 && l.Source == HospitalBillLineSources.Consultation && l.UnitPrice > 0 && l.FreeRevisitOfBillId == null
								 && l.DepartmentId == dept && b.PatientId == patientId && v.ID != encounterId
								 && v.SignedAt != null && v.SignedAt >= since && (anyDoctor || v.PractitionerId == practitionerId)
							  orderby v.SignedAt descending
							  select new { b.ID, b.BillNo, v.SignedAt, v.PractitionerId }).Take(5).ToListAsync(ct);
			if (rows.Count == 0) return null;
			var ids = rows.Select(r => r.ID).ToList();
			var used = await _db.HospitalBillLines.AsNoTracking()
				.Where(l => l.CompanyId == ctx.CompanyId && l.FreeRevisitOfBillId != null && ids.Contains(l.FreeRevisitOfBillId.Value))
				.Select(l => l.FreeRevisitOfBillId!.Value).Distinct().ToListAsync(ct);
			var list = new List<HospitalFreeRevisitRules.Candidate>();
			foreach (var r in rows)
			{
				bool spent = used.Contains(r.ID);
				var paid = spent ? null : await BillAsync(ctx, r.ID, atUtc, ct);   // what is still due, as the bill screen computes it
				list.Add(new(r.ID, r.BillNo, HospitalNursingService.UtcToWard(r.SignedAt!.Value), r.PractitionerId, paid?.Totals.Due ?? decimal.MaxValue, spent));
			}
			return HospitalFreeRevisitRules.Pick(list, practitionerId, anyDoctor, HospitalNursingService.UtcToWard(atUtc), n);
		}

		/// sg112: the free revisits charged at 0, the latest first (one bill when its number is given) - read from the lines
		/// themselves, for «لماذا الكشف مجاني؟».
		public async Task<IReadOnlyList<HospitalFreeRevisitLine>> FreeRevisitsAsync(BusinessContext ctx, string? billNo, int take, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Read, ct)) return Array.Empty<HospitalFreeRevisitLine>();
			var settings = await SettingsAsync(ctx, ct);
			var rows = await (from l in _db.HospitalBillLines.AsNoTracking()
							  join b in _db.HospitalBills.AsNoTracking() on l.BillId equals b.ID
							  join pb in _db.HospitalBills.AsNoTracking() on l.FreeRevisitOfBillId equals (int?)pb.ID
							  join pt in _db.HospitalPatients.AsNoTracking() on b.PatientId equals pt.ID
							  join sv in _db.HospitalServices.AsNoTracking() on l.ServiceId equals (int?)sv.ID into svs
							  from sv in svs.DefaultIfEmpty()
							  where l.CompanyId == ctx.CompanyId && b.CompanyId == ctx.CompanyId && pb.CompanyId == ctx.CompanyId && pt.CompanyId == ctx.CompanyId
								 && l.FreeRevisitOfBillId != null && (billNo == null || b.BillNo == billNo)
							  orderby l.AddedAt descending
							  select new { b.BillNo, Paid = pb.BillNo, PatientId = pt.ID, pt.Name, pt.NameEn, Days = sv == null ? null : sv.FreeRevisitDays, l.AddedAt })
							  .Take(Math.Clamp(take, 1, 50)).ToListAsync(ct);
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);   // sg112: a restricted file the caller may not open shows by its number only
			return rows.Select(r => new HospitalFreeRevisitLine(r.BillNo, r.Paid, mask.Name(r.PatientId, r.Name), mask.NameEn(r.PatientId, r.NameEn), HospitalFreeRevisitRules.Window(settings.FreeRevisitDays, r.Days), r.AddedAt)).ToList();
		}

		private HospitalBillLine Line(int billId, HospitalService s, decimal qty, HospitalBillingSettings settings, string source, int? employeeId, DateTime now, HospitalPriceQuote quote) => new()
		{
			CompanyId = s.CompanyId, BillId = billId, ServiceId = s.ID, Code = s.Code, Description = s.Name, DescriptionEn = s.NameEn, Category = s.Category,
			DepartmentId = s.DepartmentId, Quantity = qty, UnitPrice = quote.Price, Taxable = s.Taxable, VatRatePercent = s.Taxable ? settings.VatRatePercent : 0,
			RevenueAccountId = s.RevenueAccountId, Source = source, AddedAt = now, AddedByEmployeeId = employeeId, OutsideList = quote.OutsideList,
		};

		/// H10: the bill a dispense is charged on — the visit's while it is open, otherwise the patient's own open
		/// pharmacy bill (no visit), created and priced like a visit bill the first time. Saves; the caller (the
		/// pharmacy, inside its dispensing transaction) authorizes.
		public async Task<HospitalBill> BillForDispenseAsync(BusinessContext ctx, int patientId, int? encounterId, int? employeeId, DateTime now, CancellationToken ct = default)
		{
			if (encounterId != null && await _db.HospitalBills.FirstOrDefaultAsync(b => b.CompanyId == ctx.CompanyId && b.EncounterId == encounterId && b.Status == HospitalBillStatus.Open, ct) is { } visit)
				return visit;
			var own = await _db.HospitalBills.FirstOrDefaultAsync(b => b.CompanyId == ctx.CompanyId && b.PatientId == patientId && b.EncounterId == null && b.AdmissionId == null && b.Status == HospitalBillStatus.Open, ct);
			if (own != null) return own;
			var bill = new HospitalBill
			{
				CompanyId = ctx.CompanyId, BillNo = await NextNumberAsync(_db.HospitalBills.Where(b => b.CompanyId == ctx.CompanyId).Select(b => b.BillNo), "BILL-", ct),
				PatientId = patientId, Status = HospitalBillStatus.Open, OpenedAt = now, CreatedByEmployeeId = employeeId,
			};
			await PriceBillAsync(ctx, bill, now, ct);
			_db.HospitalBills.Add(bill);
			await SaveNewBillAsync(ctx, bill, ct);
			return bill;
		}

		/// H10: an item's price on a bill priced by `listId` — what the pharmacy shows before it charges.
		public async Task<HospitalPriceQuote?> QuoteItemForBillAsync(BusinessContext ctx, int? listId, int itemId, CancellationToken ct = default)
			=> _pricing == null ? null : await _pricing.QuoteItemAsync(ctx, listId, itemId, ct);

		/// The patient's part of priced pharmacy items on an open bill, under the patient's cover today, as the bill will
		/// split them (contract discount, copay). Null = not covered: the patient pays the full price.
		public async Task<decimal?> PatientPartOfItemsAsync(BusinessContext ctx, HospitalBill bill, IReadOnlyList<(string Code, decimal Quantity, decimal UnitPrice, bool OutsideList)> items, DateTime nowUtc, CancellationToken ct = default)
		{
			if (bill.Status != HospitalBillStatus.Open || items.Count == 0) return null;
			var split = await HospitalCoverage.SplitAsync(_db, _pricing, ctx, bill.PatientId, bill.PriceListId, bill.CurrencyId,
				items.Select(i => new HospitalSplitLine(null, i.Code, HospitalServiceCategories.Pharmacy, i.Quantity, i.UnitPrice, i.OutsideList)).ToList(), nowUtc, null, ct);
			return split?.Split.PatientShare;
		}

		/// The label of a bill's currency (the facility's when the bill is null or in it).
		public async Task<string?> CurrencyLabelAsync(BusinessContext ctx, HospitalBill? bill, CancellationToken ct = default)
			=> _pricing == null ? null : (await _pricing.CurrencyOfAsync(ctx, bill?.CurrencyId, ct)).Label(DisplayName.IsArabic);

		/// H10: a dispensed inventory item as a bill line, priced through the bill's list (the main price
		/// otherwise). Adds without saving; the caller (the pharmacy) authorizes and saves.
		public async Task<HospitalBillLine> AddItemChargeAsync(BusinessContext ctx, HospitalBill bill, int itemId, string code, string name, string nameEn, decimal qty, int? employeeId, DateTime now, CancellationToken ct = default)
		{
			var quote = _pricing == null ? null : await _pricing.QuoteItemAsync(ctx, bill.PriceListId, itemId, ct);
			quote ??= new HospitalPriceQuote(await _db.Items.AsNoTracking().Where(i => i.ID == itemId && i.CompanyID == ctx.CompanyId).Select(i => i.SalesPrice ?? 0m).FirstOrDefaultAsync(ct), null, null, false, "main");
			var line = new HospitalBillLine
			{
				CompanyId = ctx.CompanyId, BillId = bill.ID, Code = code, Description = name, DescriptionEn = nameEn, Category = HospitalServiceCategories.Pharmacy,
				Quantity = qty, UnitPrice = quote.Price, Taxable = false, VatRatePercent = 0, Source = HospitalBillLineSources.Pharmacy, AddedAt = now, AddedByEmployeeId = employeeId,
				OutsideList = quote.OutsideList,
			};
			_db.HospitalBillLines.Add(line);
			return line;
		}

		/// H29: a catalogue service (an operation) as a bill line, priced through the bill's list like an order.
		/// Adds without saving; the caller (the theatre, closing the case) authorizes and saves.
		/// H51: `quantity` — the blood bank charges the bags issued on one line. H53: `agreedPrice` — the fee the patient
		/// accepted (a dental plan line); on a payer's price list the list still decides, exactly as an order's price does.
		public async Task<HospitalBillLine?> AddServiceChargeAsync(BusinessContext ctx, HospitalBill bill, int serviceId, int? employeeId, DateTime now, CancellationToken ct = default, decimal quantity = 1, decimal? agreedPrice = null)
		{
			var s = await _db.HospitalServices.AsNoTracking().FirstOrDefaultAsync(x => x.ID == serviceId && x.CompanyId == ctx.CompanyId, ct);
			if (s == null) return null;
			var line = Line(bill.ID, s, quantity, await SettingsAsync(ctx, ct), HospitalBillLineSources.Order, employeeId, now, await QuoteAsync(ctx, bill, s, agreedPrice, ct));
			_db.HospitalBillLines.Add(line);
			return line;
		}

		/// H121: the bill BillForWardChargeAsync would put a charge on, if there is one yet — read only, creates nothing (the
		/// pharmacy's preview prices by it and names it).
		public async Task<HospitalBill?> PeekWardChargeBillAsync(BusinessContext ctx, int patientId, CancellationToken ct = default)
		{
			var adm = await _db.HospitalAdmissions.AsNoTracking().Where(a => a.CompanyId == ctx.CompanyId && a.PatientId == patientId && a.Status == HospitalAdmissionStatus.Active).Select(a => (int?)a.ID).FirstOrDefaultAsync(ct);
			if (adm != null && await _db.HospitalBills.AsNoTracking().FirstOrDefaultAsync(b => b.CompanyId == ctx.CompanyId && b.AdmissionId == adm && b.Status == HospitalBillStatus.Open, ct) is { } stay)
				return stay;
			return await _db.HospitalBills.AsNoTracking().FirstOrDefaultAsync(b => b.CompanyId == ctx.CompanyId && b.PatientId == patientId && b.EncounterId == null && b.AdmissionId == null && b.Status == HospitalBillStatus.Open, ct);
		}

		/// H51/H52: the bill a charge made on the ward goes on — the stay's bill while the patient is admitted, otherwise the
		/// patient's own open bill (created if there is none). One answer for the blood bank and the ward's doses.
		public async Task<HospitalBill> BillForWardChargeAsync(BusinessContext ctx, int patientId, int? employeeId, DateTime now, CancellationToken ct = default)
		{
			var adm = await _db.HospitalAdmissions.AsNoTracking().Where(a => a.CompanyId == ctx.CompanyId && a.PatientId == patientId && a.Status == HospitalAdmissionStatus.Active).Select(a => (int?)a.ID).FirstOrDefaultAsync(ct);
			if (adm is int admId && (await EnsureAdmissionBillAsync(ctx, admId, employeeId, now, ct)).Id is int billId
				&& await _db.HospitalBills.FirstOrDefaultAsync(b => b.ID == billId && b.CompanyId == ctx.CompanyId && b.Status == HospitalBillStatus.Open, ct) is { } stay)
				return stay;
			return await BillForDispenseAsync(ctx, patientId, null, employeeId, now, ct);
		}

		/// The stay's bill, created the first time it is asked for (on admission, or for a stay that predates billing).
		public async Task<HospitalResult> EnsureAdmissionBillAsync(BusinessContext ctx, int admissionId, int? employeeId, DateTime now, CancellationToken ct = default)
		{
			var existing = await _db.HospitalBills.AsNoTracking().Where(b => b.CompanyId == ctx.CompanyId && b.AdmissionId == admissionId).Select(b => (int?)b.ID).FirstOrDefaultAsync(ct);
			if (existing != null) return HospitalResult.Success(existing);
			var a = await _db.HospitalAdmissions.AsNoTracking().FirstOrDefaultAsync(x => x.ID == admissionId && x.CompanyId == ctx.CompanyId, ct);
			if (a == null) return HospitalResult.Fail("not_found");
			// batch 2b: a patient admitted from the emergency department brings the ER visit's open bill into the stay —
			// one bill and one journey, opened when the patient came through the door (the visit still open, or closed
			// as admitted)
			var erBill = await (from b in _db.HospitalBills
								join en in _db.HospitalEncounters on b.EncounterId equals (int?)en.ID
								join v in _db.Set<HospitalErVisit>() on (int?)en.AppointmentId equals v.AppointmentId
								where b.CompanyId == ctx.CompanyId && b.PatientId == a.PatientId && b.AdmissionId == null && b.Status == HospitalBillStatus.Open
									&& en.CompanyId == ctx.CompanyId && v.CompanyId == ctx.CompanyId
									&& (v.Stage != HospitalErStage.Closed || v.Outcome == HospitalErOutcome.Admitted)
								orderby b.OpenedAt descending
								select b).FirstOrDefaultAsync(ct);
			if (erBill != null)
			{
				HospitalBillingRules.AdoptIntoStay(erBill, a.ID);
				try { await _db.SaveChangesAsync(ct); return HospitalResult.Success(erBill.ID); }
				catch (DbUpdateException) { _db.Entry(erBill).State = EntityState.Detached; }   // another request made the stay's bill: use that
				var made = await _db.HospitalBills.AsNoTracking().Where(b => b.CompanyId == ctx.CompanyId && b.AdmissionId == admissionId).Select(b => (int?)b.ID).FirstOrDefaultAsync(ct);
				if (made != null) return HospitalResult.Success(made);
			}
			var bill = new HospitalBill
			{
				CompanyId = ctx.CompanyId, BillNo = await NextNumberAsync(_db.HospitalBills.Where(b => b.CompanyId == ctx.CompanyId).Select(b => b.BillNo), "BILL-", ct),
				PatientId = a.PatientId, AdmissionId = a.ID, Status = HospitalBillStatus.Open, OpenedAt = a.AdmittedAt, CreatedByEmployeeId = employeeId,
			};
			await PriceBillAsync(ctx, bill, a.AdmittedAt, ct);
			_db.HospitalBills.Add(bill);
			try { await SaveNewBillAsync(ctx, bill, ct); }
			catch (DbUpdateException)
			{
				_db.Entry(bill).State = EntityState.Detached;
				var other = await _db.HospitalBills.AsNoTracking().Where(b => b.CompanyId == ctx.CompanyId && b.AdmissionId == admissionId).Select(b => (int?)b.ID).FirstOrDefaultAsync(ct);
				return other == null ? HospitalResult.Fail("The change could not be saved") : HospitalResult.Success(other);
			}
			return HospitalResult.Success(bill.ID);
		}

		/// Accommodation for a stay: one charge per night, to the bed the patient lay in at midnight
		/// (so a transfer day is charged once, to the later bed). A same-day stay is one day.
		public async Task<IReadOnlyList<(string RoomNumber, HospitalRoomType? Type, int Days)>> AccommodationAsync(BusinessContext ctx, int admissionId, DateTime nowUtc, CancellationToken ct = default)
		{
			var a = await _db.HospitalAdmissions.AsNoTracking().FirstOrDefaultAsync(x => x.ID == admissionId && x.CompanyId == ctx.CompanyId, ct);
			if (a == null) return Array.Empty<(string, HospitalRoomType?, int)>();
			var stays = await (from s in _db.HospitalBedStays.AsNoTracking()
							   join r in _db.HospitalRooms.AsNoTracking() on s.RoomId equals r.ID
							   join t0 in _db.HospitalRoomTypes.AsNoTracking() on r.RoomTypeId equals (int?)t0.ID into ts
							   from t in ts.DefaultIfEmpty()
							   where s.CompanyId == ctx.CompanyId && s.AdmissionId == a.ID
							   orderby s.StartedAt
							   select new { s.StartedAt, s.EndedAt, r.Number, Type = t }).ToListAsync(ct);
			if (stays.Count == 0) return Array.Empty<(string, HospitalRoomType?, int)>();
			var end = (a.DischargedAt ?? nowUtc).Date;
			var first = a.AdmittedAt.Date;
			var nights = new List<DateTime>();
			for (var d = first; d < end; d = d.AddDays(1)) nights.Add(d);
			if (nights.Count == 0) nights.Add(first);   // admitted and discharged the same day: one day
			var counts = new Dictionary<int, int>();
			foreach (var d in nights)
			{
				var idx = stays.FindLastIndex(s => s.StartedAt.Date <= d && (s.EndedAt == null || s.EndedAt.Value.Date > d || (nights.Count == 1)));
				if (idx < 0) idx = 0;
				counts[idx] = counts.GetValueOrDefault(idx) + 1;
			}
			return counts.OrderBy(k => k.Key).Select(k => (stays[k.Key].Number, stays[k.Key].Type, k.Value)).ToList();
		}

		private async Task<List<HospitalBillLineView>> RunningAccommodationAsync(BusinessContext ctx, HospitalBill bill, HospitalBillingSettings settings, DateTime nowUtc, CancellationToken ct)
		{
			var list = new List<HospitalBillLineView>();
			if (bill.AdmissionId is not int adm || bill.Status != HospitalBillStatus.Open) return list;
			foreach (var (room, type, days) in await AccommodationAsync(ctx, adm, nowUtc, ct))
			{
				decimal rate = type?.DailyRate ?? 0;
				if (bill.PriceListId != null && _pricing != null) rate = await _pricing.QuoteRoomRateAsync(ctx, bill.PriceListId, rate, ct);
				decimal gross = rate * days;
				list.Add(new HospitalBillLineView(null, "ACC-" + (type?.Code ?? room).ToUpperInvariant(), "إقامة — غرفة " + room + (type == null ? "" : " (" + type.Name + ")"),
					"Accommodation — room " + room + (type == null ? "" : " (" + (type.NameEn ?? type.Name) + ")"), HospitalServiceCategories.Accommodation,
					days, rate, gross, 0, gross, 0, HospitalBillLineSources.Accommodation, true, null));
			}
			return list;
		}

		private static HospitalBillLineView View(HospitalBillLine l)
		{
			decimal gross = Math.Round(l.Quantity * l.UnitPrice, 4);
			decimal insurer = 0;   // the payer's part is applied afterwards, by the bill's split (CoverAsync)
			decimal patient = gross - insurer;
			decimal vat = l.Taxable ? Math.Round(patient * l.VatRatePercent / 100m, 4) : 0;
			return new HospitalBillLineView(l.ID, l.Code, l.Description, l.DescriptionEn, l.Category, l.Quantity, l.UnitPrice, gross, insurer, patient, vat, l.Source, false, l.RevenueAccountId, l.OutsideList);
		}

		public Task<HospitalBillView?> BillAsync(BusinessContext ctx, int billId, DateTime nowUtc, CancellationToken ct = default)
			=> BillCoreAsync(ctx, billId, nowUtc, null, ct);

		/// What every bill of a list reads the same way, read once for the whole list (the load test of 2026-12-29: the bills
		/// list computed each bill on its own, about 12-15 queries a bill for up to 300 bills, on every open of the list and
		/// every page of its table). The bill is still computed by BillCoreAsync, the one copy of the arithmetic; only where
		/// its rows come from changes. What depends on the bill itself - running accommodation, the payer's split - is still
		/// read per bill.
		private sealed class BillBatch
		{
			public required HospitalBillingSettings Settings { get; init; }
			public required Dictionary<int, HospitalBill> Bills { get; init; }
			public required Dictionary<int, HospitalPatient> Patients { get; init; }
			public required ILookup<int, HospitalBillLine> Lines { get; init; }
			public required Dictionary<int, string> FreeRevisitBillNos { get; init; }
			public required ILookup<int, HospitalPayment> Payments { get; init; }
			public required Dictionary<int, decimal> Waived { get; init; }
			public required Dictionary<int, decimal> Credited { get; init; }
			public Dictionary<int, HospitalPriceCurrency?> Currencies { get; } = new();
			public Dictionary<int, HospitalPriceList?> PriceLists { get; } = new();
		}

		private async Task<BillBatch> BatchAsync(BusinessContext ctx, IReadOnlyList<HospitalBill> bills, IEnumerable<HospitalPatient> patients, CancellationToken ct)
		{
			int c = ctx.CompanyId;
			var ids = bills.Select(b => b.ID).ToList();
			var lines = await _db.HospitalBillLines.AsNoTracking().Where(l => l.CompanyId == c && ids.Contains(l.BillId)).ToListAsync(ct);
			var freeOf = lines.Where(l => l.FreeRevisitOfBillId != null).Select(l => l.FreeRevisitOfBillId!.Value).Distinct().ToList();
			var freeNo = freeOf.Count == 0 ? new Dictionary<int, string>()
				: await _db.HospitalBills.AsNoTracking().Where(b => b.CompanyId == c && freeOf.Contains(b.ID)).ToDictionaryAsync(b => b.ID, b => b.BillNo, ct);
			var payments = await _db.HospitalPayments.AsNoTracking().Where(p => p.CompanyId == c && ids.Contains(p.BillId)).ToListAsync(ct);
			// the same reads as HospitalCharityService.WaivedAsync and CreditedAsync, summed per bill (0 when not installed)
			Dictionary<int, decimal> waived, credited;
			try
			{
				waived = (await _db.Set<HospitalCharityGrant>().AsNoTracking().Where(g => g.CompanyId == c && ids.Contains(g.BillId) && g.Status == HospitalCharityStatus.Approved)
					.GroupBy(g => g.BillId).Select(g => new { g.Key, Sum = g.Sum(x => x.Amount) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Sum);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { waived = new(); }
			try
			{
				credited = (await _db.Set<HospitalCreditNote>().AsNoTracking().Where(n => n.CompanyId == c && ids.Contains(n.BillId))
					.GroupBy(n => n.BillId).Select(g => new { g.Key, Sum = g.Sum(x => x.Total) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Sum);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208) { credited = new(); }
			return new BillBatch
			{
				Settings = await SettingsAsync(ctx, ct),
				Bills = bills.ToDictionary(b => b.ID),
				Patients = patients.GroupBy(p => p.ID).ToDictionary(g => g.Key, g => g.First()),
				Lines = lines.ToLookup(l => l.BillId),
				FreeRevisitBillNos = freeNo,
				Payments = payments.ToLookup(p => p.BillId),
				Waived = waived,
				Credited = credited,
			};
		}

		private async Task<HospitalBillView?> BillCoreAsync(BusinessContext ctx, int billId, DateTime nowUtc, BillBatch? batch, CancellationToken ct)
		{
			var bill = batch != null ? batch.Bills.GetValueOrDefault(billId)
				: await _db.HospitalBills.AsNoTracking().FirstOrDefaultAsync(b => b.ID == billId && b.CompanyId == ctx.CompanyId, ct);
			if (bill == null) return null;
			var patient = batch != null ? batch.Patients.GetValueOrDefault(bill.PatientId)
				: await _db.HospitalPatients.AsNoTracking().FirstOrDefaultAsync(p => p.ID == bill.PatientId && p.CompanyId == ctx.CompanyId, ct);
			if (patient == null) return null;
			var settings = batch?.Settings ?? await SettingsAsync(ctx, ct);
			var stored = batch != null ? batch.Lines[bill.ID].OrderBy(l => l.ID).ToList()
				: await _db.HospitalBillLines.AsNoTracking().Where(l => l.CompanyId == ctx.CompanyId && l.BillId == bill.ID).OrderBy(l => l.ID).ToListAsync(ct);
			// sg112: a free revisit names the paid bill it came from
			var freeOf = stored.Where(l => l.FreeRevisitOfBillId != null).Select(l => l.FreeRevisitOfBillId!.Value).Distinct().ToList();
			var freeNo = freeOf.Count == 0 ? new Dictionary<int, string>()
				: batch != null ? freeOf.Where(batch.FreeRevisitBillNos.ContainsKey).ToDictionary(id => id, id => batch.FreeRevisitBillNos[id])
				: await _db.HospitalBills.AsNoTracking().Where(b => b.CompanyId == ctx.CompanyId && freeOf.Contains(b.ID)).ToDictionaryAsync(b => b.ID, b => b.BillNo, ct);
			var lines = stored.Select(l => View(l) with { FreeRevisitOf = l.FreeRevisitOfBillId is int fb ? freeNo.GetValueOrDefault(fb) : null }).ToList();
			// Accommodation is either running (computed now) or frozen (stored at closing) — never both,
			// or a stay being closed would be charged twice.
			if (!stored.Any(l => l.Source == HospitalBillLineSources.Accommodation))
				lines.AddRange(await RunningAccommodationAsync(ctx, bill, settings, nowUtc, ct));
			// H18: the payer's part. A bill split when it closed reads that split back; an open one is split live by the
			// patient's cover today (HospitalCoverage, the same split the claim uses). VAT is on the patient's part only.
			var rates = stored.Select(l => l.Taxable ? l.VatRatePercent : 0m).Concat(Enumerable.Repeat(0m, lines.Count - stored.Count)).ToList();
			var (cover, amounts, insurer) = await CoverAsync(ctx, bill, lines, nowUtc, ct);
			if (cover != null)
				lines = lines.Select((l, i) =>
				{
					decimal pat = amounts[i] - insurer[i];
					return l with { Insurer = insurer[i], Patient = pat, Vat = rates[i] == 0 ? 0 : Math.Round(pat * rates[i] / 100m, 4) };
				}).ToList();
			var payments = batch != null ? batch.Payments[bill.ID].OrderBy(p => p.ReceivedAt).ToList()
				: await _db.HospitalPayments.AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && p.BillId == bill.ID).OrderBy(p => p.ReceivedAt).ToListAsync(ct);
			decimal waived = batch != null ? batch.Waived.GetValueOrDefault(bill.ID)
				: await HospitalCharityService.WaivedAsync(_db, ctx.CompanyId, bill.ID, ct);   // H63
			var credited = batch != null ? batch.Credited.GetValueOrDefault(bill.ID) : await CreditedAsync(_db, ctx.CompanyId, bill.ID, ct);   // H148
			var totals = new HospitalBillTotals(lines.Sum(l => l.Gross), lines.Sum(l => l.Insurer), lines.Sum(l => l.Patient), lines.Sum(l => l.Vat), payments.Sum(p => p.Settled), waived, credited);   // sg99: a payment settles its cash and its rounding
			HospitalPriceCurrency? currency;
			if (_pricing == null) currency = null;
			else if (batch == null) currency = await _pricing.CurrencyOfAsync(ctx, bill.CurrencyId, ct);
			else if (!batch.Currencies.TryGetValue(bill.CurrencyId ?? 0, out currency)) batch.Currencies[bill.CurrencyId ?? 0] = currency = await _pricing.CurrencyOfAsync(ctx, bill.CurrencyId, ct);
			HospitalPriceList? list = null;
			if (bill.PriceListId is int lid && (batch == null || !batch.PriceLists.TryGetValue(lid, out list)))
			{
				list = await _db.HospitalPriceLists.AsNoTracking().FirstOrDefaultAsync(l => l.ID == lid && l.CompanyId == ctx.CompanyId, ct);
				if (batch != null) batch.PriceLists[lid] = list;
			}
			return new HospitalBillView(bill, patient, lines, payments, totals, settings.VatRatePercent, currency, list, cover);
		}

		/// H148: a closed bill's credit notes, oldest first (empty when the tables are not installed).
		public async Task<IReadOnlyList<HospitalCreditNote>> CreditNotesAsync(BusinessContext ctx, int billId, CancellationToken ct = default)
		{
			try { return await _db.Set<HospitalCreditNote>().AsNoTracking().Where(n => n.CompanyId == ctx.CompanyId && n.BillId == billId).OrderBy(n => n.ID).ToListAsync(ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208) { return Array.Empty<HospitalCreditNote>(); }
		}

		// ---- sg94c: one bill line taken back - extracted from the dental correction (H184), which calls it unchanged ----

		/// What taking this bill line back will do, read before the caller's transaction. Null plan when there is no line (or
		/// no bill). A refusal when its bill was closed in a foreign currency, when the insurer paid part of the line (the claim
		/// corrects it), or when the accounts a credit note posts to are not mapped.
		public async Task<(HospitalResult? Refusal, HospitalLineReversal? Plan)> PlanLineReversalAsync(BusinessContext ctx, HospitalBillLine? bl, DateTime nowUtc, CancellationToken ct = default)
		{
			HospitalBill? bill = bl == null ? null : await _db.HospitalBills.AsNoTracking().FirstOrDefaultAsync(b => b.ID == bl.BillId && b.CompanyId == ctx.CompanyId, ct);
			if (bl == null || bill == null) return (null, null);
			bool closed = bill.Status != HospitalBillStatus.Open;
			HospitalBillingSettings? books = null; decimal creditQty = 0;
			if (closed)
			{
				var view = (await BillAsync(ctx, bill.ID, nowUtc, ct))!;
				if (view.Foreign) return (HospitalResult.Fail("The bill was closed in a foreign currency: correct it at billing"), null);
				bool insured = await (from cl in _db.Set<HospitalBillCoverageLine>().AsNoTracking()
									  join cv in _db.Set<HospitalBillCoverage>().AsNoTracking() on cl.CoverageId equals cv.ID
									  where cv.CompanyId == ctx.CompanyId && cv.BillId == bill.ID && cl.BillLineId == bl.ID && cl.InsurerAmount > 0
									  select cl.ID).AnyAsync(ct);
				if (insured) return (HospitalResult.Fail("The insurer paid part of this work: correct it through the insurance claim"), null);
				var credited = await _db.Set<HospitalCreditNoteLine>().AsNoTracking().Where(c => c.CompanyId == ctx.CompanyId && c.BillLineId == bl.ID).SumAsync(c => (decimal?)c.Quantity, ct) ?? 0;
				creditQty = bl.Quantity - credited;
				books = await SettingsAsync(ctx, ct);
				if (books.ReceivableAccountId == null || books.RevenueAccountId == null) return (HospitalResult.Fail("Map the receivable and revenue accounts in billing settings"), null);
				if (bl.Taxable && books.VatAccountId == null) return (HospitalResult.Fail("Map the output VAT account in billing settings"), null);
			}
			return (null, new HospitalLineReversal(bl, bill, closed, creditQty, books));
		}

		/// Inside the caller's transaction: an OPEN bill has posted nothing, so its line goes; a CLOSED bill stays as posted
		/// and a credit note (H148) reverses what is left of the line's revenue and VAT against the receivable. `record` gets
		/// the amount reversed and the credit note (null when the line was removed) before the save, so the caller's own row is
		/// written in the same save. A ledger refusal comes back as the result: the caller rolls back and clears.
		public async Task<HospitalResult?> ReverseLineInTxAsync(BusinessContext ctx, HospitalLineReversal plan, string sourceType, int sourceId, int patientId, string reason, int byEmployeeId,
			DateTime nowUtc, Func<string, (string Ar, string En)> journal, Action<decimal, HospitalCreditNote?> record, CancellationToken ct = default)
		{
			var bl = plan.Line; var bill = plan.Bill;
			if (!plan.Closed)
			{
				// an open bill has posted nothing: its line goes
				record(Math.Round(bl.Quantity * bl.UnitPrice, 4), null);
				_db.HospitalBillLines.Remove(bl);
				await _db.SaveChangesAsync(ct);
				return null;
			}
			if (plan.CreditQty <= 0) return null;
			// H148: the closed bill stays as posted; a credit note reverses this line's revenue and VAT
			var (net, vat) = HospitalReturnRules.Money(plan.CreditQty, bl.UnitPrice, bl.Taxable, bl.VatRatePercent);
			string Next(IEnumerable<string> issued) { int max = 0; foreach (var x in issued) if (x.StartsWith("CN-") && int.TryParse(x.AsSpan(3), out var v) && v > max) max = v; return "CN-" + (max + 1).ToString("000000"); }
			var note = new HospitalCreditNote
			{
				CompanyId = ctx.CompanyId, BillId = bill.ID, PatientId = patientId, SourceType = sourceType, SourceId = sourceId,
				Net = net, Vat = vat, Total = net + vat, Reason = reason, At = nowUtc, ByEmployeeId = byEmployeeId,
				NoteNo = Next(await _db.Set<HospitalCreditNote>().Where(x => x.CompanyId == ctx.CompanyId).Select(x => x.NoteNo).ToListAsync(ct)),
			};
			if (note.Total > 0)
			{
				_db.Add(note);
				await _db.SaveChangesAsync(ct);
				var books = plan.Books!;
				var revenue = bl.RevenueAccountId ?? books.RevenueAccountId!.Value;
				_db.Add(new HospitalCreditNoteLine { CompanyId = ctx.CompanyId, CreditNoteId = note.ID, BillLineId = bl.ID, Quantity = plan.CreditQty, UnitPrice = bl.UnitPrice, Net = net, Vat = vat, RevenueAccountId = revenue });
				var je = new List<HospitalLedgerLine>();
				if (net > 0) je.Add(new HospitalLedgerLine(revenue, net, 0, note.NoteNo));
				if (vat > 0) je.Add(new HospitalLedgerLine(books.VatAccountId!.Value, vat, 0, note.NoteNo));
				je.Add(new HospitalLedgerLine(books.ReceivableAccountId!.Value, 0, note.Total, note.NoteNo));
				var (desc, descEn) = journal(note.NoteNo);
				var (ok, err, jid) = await _ledger.PostAsync(ctx, nowUtc, desc, descEn, "HospitalCreditNote", note.ID, je, ct);
				if (!ok) return HospitalResult.Fail("The ledger refused the posting: {0}", err ?? "");
				note.JournalEntryId = jid; record(note.Total, note);
				await _db.SaveChangesAsync(ct);
			}
			return null;
		}

		/// H148: what credit notes took off a closed bill (0 when the credit-note tables are not installed).
		public static async Task<decimal> CreditedAsync(CrossDbContext db, int companyId, int billId, CancellationToken ct)
		{
			try { return await db.Set<HospitalCreditNote>().AsNoTracking().Where(n => n.CompanyId == companyId && n.BillId == billId).SumAsync(n => (decimal?)n.Total, ct) ?? 0; }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208) { return 0; }
		}

		/// The split a bill is shown and posted on: frozen at closing if it was split then, live while open, none for a
		/// bill closed with no split (self-pay, or closed before H18 — the patient owed it all, as it was posted).
		private async Task<(HospitalBillCover? Cover, decimal[] Amounts, decimal[] Insurer)> CoverAsync(BusinessContext ctx, HospitalBill bill, IReadOnlyList<HospitalBillLineView> lines, DateTime nowUtc, CancellationToken ct)
		{
			var none = ((HospitalBillCover?)null, Array.Empty<decimal>(), Array.Empty<decimal>());
			var frozen = await HospitalCoverage.FrozenAsync(_db, ctx, bill.ID, ct);
			if (frozen is { } f)
			{
				var payer = await _db.Set<HospitalPayer>().AsNoTracking().FirstAsync(p => p.ID == f.Head.PayerId && p.CompanyId == ctx.CompanyId, ct);
				var amt = lines.Select(l => f.Lines.FirstOrDefault(x => x.BillLineId == l.Id)?.Amount ?? l.Gross).ToArray();
				var ins = lines.Select(l => f.Lines.FirstOrDefault(x => x.BillLineId == l.Id)?.InsurerAmount ?? 0).ToArray();
				return (new HospitalBillCover(payer.Name, payer.NameEn, f.Head.CopayPct, lines.Sum(l => l.Gross) - amt.Sum(), true, payer.ID), amt, ins);
			}
			if (bill.Status != HospitalBillStatus.Open) return none;
			var split = await HospitalCoverage.SplitAsync(_db, _pricing, ctx, bill.PatientId, bill.PriceListId, bill.CurrencyId,
				lines.Select(l => new HospitalSplitLine(l.Id, l.Code, l.Category, l.Quantity, l.UnitPrice, l.OutsideList)).ToList(), nowUtc, null, ct);
			if (split == null) return none;
			var amounts = split.Lines.Select(l => l.Amount).ToArray();
			return (new HospitalBillCover(split.Payer.Name, split.Payer.NameEn, split.Payer.CopayPct, lines.Sum(l => l.Gross) - amounts.Sum(), false, split.Payer.ID), amounts, split.Split.InsurerPerLine.ToArray());
		}

		public async Task<IReadOnlyList<HospitalBillRow>> BillsAsync(BusinessContext ctx, string? status, int? patientId, DateTime nowUtc, CancellationToken ct = default)
		{
			var q = from b in _db.HospitalBills.AsNoTracking()
					join p in _db.HospitalPatients.AsNoTracking() on b.PatientId equals p.ID
					where b.CompanyId == ctx.CompanyId && p.CompanyId == ctx.CompanyId
					select new { b, p };
			if (status != null) q = q.Where(x => x.b.Status == status);
			if (patientId != null) q = q.Where(x => x.b.PatientId == patientId);
			var rows = await q.OrderByDescending(x => x.b.ID).Take(300).ToListAsync(ct);
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);   // step 3: a restricted file the caller may not open shows by its number only
			var batch = await BatchAsync(ctx, rows.Select(x => x.b).ToList(), rows.Select(x => x.p), ct);
			var result = new List<HospitalBillRow>();
			foreach (var x in rows)
			{
				var v = await BillCoreAsync(ctx, x.b.ID, nowUtc, batch, ct);
				result.Add(new HospitalBillRow(x.b.ID, x.b.BillNo, x.p.ID, mask.Name(x.p.ID, x.p.Name), mask.NameEn(x.p.ID, x.p.NameEn), x.p.Mrn, mask.Detail(x.p.ID, x.p.PhotoPath), x.b.AdmissionId != null, x.b.Status, x.b.OpenedAt,
					v!.Totals.Patient + v.Totals.Vat - v.Totals.Waived - v.Totals.Credited, v.Totals.Paid, v.Currency));   // H63: net of charity (H148: and of credit notes)
			}
			return result;
		}

		public async Task<HospitalResult> AddLineAsync(BusinessContext ctx, int billId, int serviceId, decimal quantity, int? employeeId, DateTime now, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Bill, ct)) return HospitalResult.Fail("forbidden");
			if (quantity is <= 0 or > 1000) return HospitalResult.Fail("A quantity is 1 to 1000");
			var bill = await _db.HospitalBills.AsNoTracking().FirstOrDefaultAsync(b => b.ID == billId && b.CompanyId == ctx.CompanyId, ct);
			if (bill == null) return HospitalResult.Fail("not_found");
			if (bill.Status != HospitalBillStatus.Open) return HospitalResult.Fail("This bill is closed");
			var s = await _db.HospitalServices.AsNoTracking().FirstOrDefaultAsync(x => x.ID == serviceId && x.CompanyId == ctx.CompanyId && x.IsActive, ct);
			if (s == null) return HospitalResult.Fail("not_found");
			if (s.Category == HospitalServiceCategories.Accommodation) return HospitalResult.Fail("Accommodation is counted from the bed stays");
			var line = Line(bill.ID, s, quantity, await SettingsAsync(ctx, ct), HospitalBillLineSources.Manual, employeeId, now, await QuoteAsync(ctx, bill, s, null, ct));
			_db.HospitalBillLines.Add(line);
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(line.ID);
		}

		public async Task<HospitalResult> RemoveLineAsync(BusinessContext ctx, int lineId, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Bill, ct)) return HospitalResult.Fail("forbidden");
			var line = await _db.HospitalBillLines.FirstOrDefaultAsync(l => l.ID == lineId && l.CompanyId == ctx.CompanyId, ct);
			if (line == null) return HospitalResult.Fail("not_found");
			var bill = await _db.HospitalBills.AsNoTracking().FirstAsync(b => b.ID == line.BillId && b.CompanyId == ctx.CompanyId, ct);
			if (bill.Status != HospitalBillStatus.Open) return HospitalResult.Fail("This bill is closed");
			if (line.Source != HospitalBillLineSources.Manual) return HospitalResult.Fail("Only a line added at the desk can be removed here");
			_db.HospitalBillLines.Remove(line);
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(bill.ID);
		}

		/// What closing the bill would post, line by line (the screen's journal preview), in the FACILITY's
		/// currency: a foreign-currency bill is converted at `rate` (bill → facility; its closing rate once closed,
		/// today's for a preview), and a rounding cent lands on the receivable so the entry balances.
		public async Task<(IReadOnlyList<HospitalLedgerLine> Lines, string? Missing)> PreviewAsync(BusinessContext ctx, HospitalBillView v, CancellationToken ct = default)
		{
			if (!v.Foreign) return await PreviewInBillCurrencyAsync(ctx, v, null, ct);
			decimal rate;
			if (v.Bill.ExchangeRate is decimal fixedRate) rate = fixedRate;
			else
			{
				var (ok, r) = _pricing == null ? (false, 0m) : await _pricing.RateToFacilityAsync(ctx, v.Bill.CurrencyId, DateTime.UtcNow, ct);
				if (!ok) return (Array.Empty<HospitalLedgerLine>(), "There is no exchange rate for the bill's currency. Enter one in Accounting first");
				rate = r;
			}
			return await PreviewAtRateAsync(ctx, v, rate, null, ct);
		}

		private async Task<(IReadOnlyList<HospitalLedgerLine> Lines, string? Missing)> PreviewAtRateAsync(BusinessContext ctx, HospitalBillView v, decimal rate, (int? Account, string? Refusal)? payerAr, CancellationToken ct)
		{
			var (lines, missing) = await PreviewInBillCurrencyAsync(ctx, v, payerAr, ct);
			if (missing != null || lines.Count == 0) return (lines, missing);
			int dec = _pricing == null ? 3 : (await _pricing.FacilityCurrencyAsync(ctx, ct)).Decimals;
			var conv = lines.Select(l => l with { Debit = Math.Round(l.Debit * rate, dec, MidpointRounding.AwayFromZero), Credit = Math.Round(l.Credit * rate, dec, MidpointRounding.AwayFromZero) }).ToList();
			var diff = conv.Sum(l => l.Credit) - conv.Sum(l => l.Debit);
			if (diff != 0 && conv.Count > 0 && conv[0].Debit > 0) conv[0] = conv[0] with { Debit = conv[0].Debit + diff };
			return (conv, null);
		}

		/// `payerAr`: the payer receivable already resolved (closing resolves it before its transaction opens);
		/// null = resolve it here. An insured bill with no payer receivable has NO preview and cannot close (H20, D2):
		/// the payer's share never lands on the patients' account.
		private async Task<(IReadOnlyList<HospitalLedgerLine> Lines, string? Missing)> PreviewInBillCurrencyAsync(BusinessContext ctx, HospitalBillView v, (int? Account, string? Refusal)? payerAr, CancellationToken ct)
		{
			var s = await SettingsAsync(ctx, ct);
			if (s.ReceivableAccountId == null || s.RevenueAccountId == null) return (Array.Empty<HospitalLedgerLine>(), "Map the receivable and revenue accounts in billing settings");
			if (v.Totals.Vat > 0 && s.VatAccountId == null) return (Array.Empty<HospitalLedgerLine>(), "Map the output VAT account in billing settings");
			int? payerAccount = null;
			if (v.Totals.Insurer > 0)
			{
				if (v.Cover is not { PayerId: > 0 } cover) return (Array.Empty<HospitalLedgerLine>(), HospitalClaimAccounts.NotSetUp);
				var (acc, refusal) = payerAr ?? await HospitalClaimAccounts.PayerReceivableAsync(_db, ctx, cover.PayerId, ct);
				if (refusal != null || acc == null) return (Array.Empty<HospitalLedgerLine>(), refusal ?? HospitalClaimAccounts.NotSetUp);
				if (acc == s.ReceivableAccountId) return (Array.Empty<HospitalLedgerLine>(), "The payer receivable cannot be the patients' receivable account");
				payerAccount = acc;
			}
			var lines = new List<HospitalLedgerLine>();
			var due = v.Totals.Patient + v.Totals.Vat;
			if (due > 0) lines.Add(new HospitalLedgerLine(s.ReceivableAccountId.Value, due, 0, v.Bill.BillNo));
			// H18: what the payer owes is its own receivable line, referenced by the payer; the contract's discount is
			// revenue never earned, so revenue is credited net of it (patient + payer, line by line)
			if (payerAccount is int pa) lines.Add(new HospitalLedgerLine(pa, v.Totals.Insurer, 0, v.Bill.BillNo + " · " + (v.Cover?.PayerEn ?? "payer")));
			foreach (var g in v.Lines.GroupBy(l => l.RevenueAccountId ?? s.RevenueAccountId.Value))
			{
				var amt = g.Sum(l => l.Insurer + l.Patient);
				if (amt > 0) lines.Add(new HospitalLedgerLine(g.Key, 0, amt, v.Bill.BillNo));
			}
			if (v.Totals.Vat > 0) lines.Add(new HospitalLedgerLine(s.VatAccountId!.Value, 0, v.Totals.Vat, v.Bill.BillNo));
			return (lines, null);
		}

		public async Task<HospitalResult> CloseAsync(BusinessContext ctx, int billId, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Bill, ct)) return HospitalResult.Fail("forbidden");
			var bill = await _db.HospitalBills.FirstOrDefaultAsync(b => b.ID == billId && b.CompanyId == ctx.CompanyId, ct);
			if (bill == null) return HospitalResult.Fail("not_found");
			if (bill.Status != HospitalBillStatus.Open) return HospitalResult.Fail("This bill is closed");
			if (bill.AdmissionId is int adm)
			{
				var a = await _db.HospitalAdmissions.AsNoTracking().FirstAsync(x => x.ID == adm && x.CompanyId == ctx.CompanyId, ct);
				if (a.Status != HospitalAdmissionStatus.Discharged) return HospitalResult.Fail("Discharge the patient before closing the stay's bill");
			}
			if (bill.EncounterId is int enc && !await _db.HospitalEncounters.AnyAsync(e => e.ID == enc && e.CompanyId == ctx.CompanyId && e.Status == HospitalEncounterStatus.Signed, ct))
				return HospitalResult.Fail("Sign the visit before closing its bill");

			// H20 (D2): an insured bill's payer receivable is resolved BEFORE the transaction opens (a database without
			// the mapping tables reads as unmapped, and the close is refused rather than posting to the patients' account)
			var before = (await BillAsync(ctx, bill.ID, nowUtc, ct))!;
			(int? Account, string? Refusal)? payerAr = null;
			if (before.Cover is { PayerId: > 0 } bc)
			{
				payerAr = await HospitalClaimAccounts.PayerReceivableAsync(_db, ctx, bc.PayerId, ct);
				if (before.Totals.Insurer > 0 && payerAr.Value.Refusal != null) return HospitalResult.Fail(payerAr.Value.Refusal);
			}

			await using var tx = await _db.Database.BeginTransactionAsync(ct);
			// Freeze the running accommodation into stored lines: the bill no longer moves with the clock.
			var settings = await SettingsAsync(ctx, ct);
			foreach (var r in await RunningAccommodationAsync(ctx, bill, settings, nowUtc, ct))
				_db.HospitalBillLines.Add(new HospitalBillLine
				{
					CompanyId = ctx.CompanyId, BillId = bill.ID, Code = r.Code, Description = r.Description, DescriptionEn = r.DescriptionEn, Category = r.Category,
					Quantity = r.Quantity, UnitPrice = r.UnitPrice, Source = HospitalBillLineSources.Accommodation, AddedAt = nowUtc, AddedByEmployeeId = employeeId,
				});
			await _db.SaveChangesAsync(ct);

			// H18: freeze the split the journal is about to post, so the claim asks the payer for exactly that
			var storedNow = await _db.HospitalBillLines.AsNoTracking().Where(l => l.CompanyId == ctx.CompanyId && l.BillId == bill.ID).OrderBy(l => l.ID).ToListAsync(ct);
			var split = await HospitalCoverage.SplitAsync(_db, _pricing, ctx, bill.PatientId, bill.PriceListId, bill.CurrencyId,
				storedNow.Select(l => new HospitalSplitLine(l.ID, l.Code, l.Category, l.Quantity, l.UnitPrice, l.OutsideList)).ToList(), nowUtc, null, ct);
			if (split != null && !await _db.Set<HospitalBillCoverage>().AnyAsync(c => c.CompanyId == ctx.CompanyId && c.BillId == bill.ID, ct))
			{
				var head = new HospitalBillCoverage
				{
					CompanyId = ctx.CompanyId, BillId = bill.ID, PayerId = split.Payer.ID, PolicyId = split.Policy.ID, CopayPct = split.Payer.CopayPct, CopayCap = split.Payer.CopayCap,
					DiscountPct = bill.PriceListId == null ? split.Payer.DiscountPct : 0, Amount = split.Split.Gross, Covered = split.Split.Covered, Copay = split.Split.Copay,
					InsurerShare = split.Split.InsurerShare, PatientShare = split.Split.PatientShare, FrozenAt = nowUtc,
				};
				_db.Add(head);
				await _db.SaveChangesAsync(ct);
				for (int i = 0; i < storedNow.Count; i++)
					_db.Add(new HospitalBillCoverageLine { CompanyId = ctx.CompanyId, CoverageId = head.ID, BillLineId = storedNow[i].ID, Amount = split.Lines[i].Amount, Covered = split.Lines[i].Covered, InsurerAmount = split.Split.InsurerPerLine[i] });
				await _db.SaveChangesAsync(ct);
			}

			var v = (await BillAsync(ctx, bill.ID, nowUtc, ct))!;
			if (v.Totals.Gross > 0)
			{
				decimal rate = 1;
				if (v.Foreign)
				{
					var (rok, r) = _pricing == null ? (false, 0m) : await _pricing.RateToFacilityAsync(ctx, bill.CurrencyId, nowUtc, ct);
					if (!rok) return HospitalResult.Fail("There is no exchange rate for the bill's currency. Enter one in Accounting first");
					rate = r; bill.ExchangeRate = r;
				}
				// the payer must be the one resolved before the transaction; otherwise refuse rather than query inside it
				if (v.Totals.Insurer > 0 && (payerAr == null || v.Cover?.PayerId != before.Cover?.PayerId)) return HospitalResult.Fail(HospitalInsuranceService.ConcurrentChange);
				var (lines, missing) = v.Foreign ? await PreviewAtRateAsync(ctx, v, rate, payerAr ?? (null, null), ct) : await PreviewInBillCurrencyAsync(ctx, v, payerAr ?? (null, null), ct);
				if (missing != null) return HospitalResult.Fail(missing);
				var (ok, error, entryId) = await _ledger.PostAsync(ctx, nowUtc, "فاتورة " + bill.BillNo, "Hospital bill " + bill.BillNo, "HospitalBill", bill.ID, lines, ct);
				if (!ok) return HospitalResult.Fail("The ledger refused the posting: {0}", error ?? "");
				bill.JournalEntryId = entryId;
			}
			if (bill.CurrencyId != null && bill.ExchangeRate == null && _pricing != null)
			{
				var (rok, r) = await _pricing.RateToFacilityAsync(ctx, bill.CurrencyId, nowUtc, ct);
				if (rok) bill.ExchangeRate = r;
			}
			bill.Status = HospitalBillStatus.Closed; bill.ClosedAt = nowUtc; bill.ClosedByEmployeeId = employeeId;
			await _db.SaveChangesAsync(ct);
			await tx.CommitAsync(ct);
			return HospitalResult.Success(bill.ID);
		}

		// ====================================================================================
		// PAYMENTS
		// ====================================================================================

		public async Task<HospitalResult> CollectAsync(BusinessContext ctx, int billId, decimal amount, string method, int employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Bill, ct)) return HospitalResult.Fail("forbidden");
			if (!HospitalPaymentMethods.IsKnown(method)) return HospitalResult.Fail("Unknown payment method");
			if (amount <= 0) return HospitalResult.Fail("Enter an amount above zero");
			var shift = await _db.HospitalCashierShifts.AsNoTracking().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId && s.CashierEmployeeId == employeeId && s.Status == HospitalShiftStatus.Open, ct);
			if (shift == null) return HospitalResult.Fail("Open your cashier shift before taking a payment");
			var v = await BillAsync(ctx, billId, nowUtc, ct);
			if (v == null) return HospitalResult.Fail("not_found");
			var s = await SettingsAsync(ctx, ct);
			// sg99: cash is taken in whole coins; cash that settles the bill pays what is due rounded to the coin, and the
			// difference is posted as rounding in the same receipt entry. sg114: a foreign-currency bill is paid in its own
			// currency, so its coins are that currency's (Currencies.CashStep of the bill's currency; none set: taken exact).
			decimal rounding = 0m; int? roundingAccount = null; decimal? step = null;
			if (method == HospitalPaymentMethods.Cash)
			{
				var cr = await CashRoundingAsync(ctx, ct, v.Foreign ? v.Bill.CurrencyId : null);
				if (cr.Refusal != null) return cr.Refusal;   // on, but its account or its coin is missing: refused, never exact in silence
				step = cr.Step; roundingAccount = cr.AccountId;
			}
			if (step is decimal coin)
			{
				int dec = v.Foreign ? await CurrencyDecimalsAsync(v.Bill.CurrencyId, ct)
					: _pricing == null ? 3 : (await _pricing.FacilityCurrencyAsync(ctx, ct)).Decimals;   // sg100: 1.280, not 1.28
				var (r, key, args) = CashRounding.ForCash(v.Totals.Due, amount, coin, dec);
				if (key != null) return HospitalResult.Fail(key, args!);
				rounding = r;
			}
			else if (amount > v.Totals.Due) return HospitalResult.Fail("The amount is more than the patient owes ({0})", v.Totals.Due.ToString("0.###"));
			int? debit = method == HospitalPaymentMethods.Cash ? s.CashAccountId : s.BankAccountId;
			if (debit == null || s.ReceivableAccountId == null) return HospitalResult.Fail("Map the cash, bank and receivable accounts in billing settings");

			// A foreign-currency bill is paid once it is closed: the receivable then stands at the closing rate, the
			// money comes in at today's rate (in the facility's currency), and the difference is an exchange gain or loss.
			decimal amountIn = Math.Round(amount, 4), baseAmount = amountIn, receivable = amountIn + rounding, baseRounding = rounding;
			if (v.Foreign)
			{
				if (v.Bill.Status != HospitalBillStatus.Closed || v.Bill.ExchangeRate is not decimal closing) return HospitalResult.Fail("A foreign-currency bill is collected after it is closed");
				var (rok, today) = _pricing == null ? (false, 0m) : await _pricing.RateToFacilityAsync(ctx, v.Bill.CurrencyId, nowUtc, ct);
				if (!rok) return HospitalResult.Fail("There is no exchange rate for the bill's currency. Enter one in Accounting first");
				int dec = (await _pricing!.FacilityCurrencyAsync(ctx, ct)).Decimals;
				(baseAmount, baseRounding, receivable) = ForeignReceipt(amountIn, rounding, today, closing, dec);
				if (baseAmount + baseRounding != receivable && s.FxDifferenceAccountId == null) return HospitalResult.Fail("Map the exchange-difference account in billing settings");
			}
			// SQL-122: where the country limits cash, the bill's cash in all (in the facility's currency) stays within it
			if (method == HospitalPaymentMethods.Cash && s.CashLimit != null)
			{
				var cashAlready = await _db.HospitalPayments.AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && p.BillId == v.Bill.ID && p.Method == HospitalPaymentMethods.Cash)
					.SumAsync(p => (decimal?)(p.BaseAmount ?? p.Amount), ct) ?? 0m;
				// SQL-143: with «no cash above the limit», a bill above it takes no cash at all (what the patient pays on it in all)
				decimal billTotal = v.Totals.Patient + v.Totals.Vat - v.Totals.Waived - v.Totals.Credited;
				if (v.Foreign && v.Bill.ExchangeRate is decimal xr) billTotal = Math.Round(billTotal * xr, 3, MidpointRounding.AwayFromZero);
				if (HospitalCashLimitRules.WholeBillRefusal(s.CashLimit, s.NoCashAboveLimit, billTotal, baseAmount) is (string wbKey, object[] wbArgs)) return HospitalResult.Fail(wbKey, wbArgs);
				if (HospitalCashLimitRules.Refusal(s.CashLimit, cashAlready, baseAmount, deposit: false) is (string capKey, object[] capArgs)) return HospitalResult.Fail(capKey, capArgs);
			}
			await using var tx = await _db.Database.BeginTransactionAsync(ct);
			var pay = new HospitalPayment
			{
				CompanyId = ctx.CompanyId, BillId = v.Bill.ID, ShiftId = shift.ID, Amount = amountIn, Method = method, ReceivedAt = nowUtc, CashierEmployeeId = employeeId,
				BaseAmount = v.Foreign ? baseAmount : null, Rounding = rounding == 0m ? null : rounding,
				BaseRounding = v.Foreign && rounding != 0m ? baseRounding : null,   // sg114
				ReceiptNo = await NextNumberAsync(_db.HospitalPayments.Where(p => p.CompanyId == ctx.CompanyId).Select(p => p.ReceiptNo), "RCPT-", ct),
			};
			_db.HospitalPayments.Add(pay);
			await HospitalNumberRetry.SaveAsync(_db, HospitalNumberRetry.ReceiptIndex, async () =>
				pay.ReceiptNo = await NextNumberAsync(_db.HospitalPayments.Where(p => p.CompanyId == ctx.CompanyId).Select(p => p.ReceiptNo), "RCPT-", ct), ct);
			// sg99: the rounding posts in the same entry, to the account CashRoundingAsync vouched for
			var postLines = ReceiptLines(debit.Value, s.ReceivableAccountId.Value, s.FxDifferenceAccountId, roundingAccount, baseAmount, receivable, baseRounding, v.Foreign, pay.ReceiptNo);
			var (ok, error, entryId) = await _ledger.PostAsync(ctx, nowUtc, "إيصال " + pay.ReceiptNo + " — " + v.Bill.BillNo, "Receipt " + pay.ReceiptNo + " — " + v.Bill.BillNo,
				"HospitalPayment", pay.ID, postLines, ct);
			if (!ok) return HospitalResult.Fail("The ledger refused the posting: {0}", error ?? "");
			pay.JournalEntryId = entryId;
			await _db.SaveChangesAsync(ct);
			await tx.CommitAsync(ct);
			return HospitalResult.Success(pay.ID);
		}

		// ====================================================================================
		// CASHIER SHIFTS
		// ====================================================================================

		/// The notes and coins a till is counted in, per currency (largest first): the one list, CashRounding.Coins (sg99).
		public static IReadOnlyList<decimal> Denominations(string? currencyCode) => CashRounding.Coins(currencyCode);

		/// sg99: the smallest coin of the facility's currency (Currencies.CashStep), or null when it has none.
		public async Task<decimal?> FacilityCashStepAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			var id = await _db.Companies.AsNoTracking().Where(c => c.CompanyID == ctx.CompanyId).Select(c => c.DefaultCurrencyId).FirstOrDefaultAsync(ct);
			return id is int cid ? await _db.Currencies.AsNoTracking().Where(c => c.ID == cid).Select(c => c.CashStep).FirstOrDefaultAsync(ct) : null;
		}

		/// sg99: where cash rounding is on, the coin cash is taken in and the account its rounding posts to - or a refusal, said
		/// aloud: an unmapped or inactive rounding account, or a currency with no smallest coin, never lets cash through exact in
		/// silence and never sends the rounding to another account (as the clearing accounts). Rounding off: (null, null, null).
		/// sg114: with <paramref name="foreignCurrencyId"/> (a foreign-currency bill's currency) the coin is that currency's
		/// CashStep, and a currency with none takes its cash exact, as before (the setting on the Currencies screen is the
		/// choice); the facility's own currency must name its coin, as sg99 has it. The account rule is the same for both.
		public async Task<(decimal? Step, int? AccountId, HospitalResult? Refusal)> CashRoundingAsync(BusinessContext ctx, CancellationToken ct = default, int? foreignCurrencyId = null)
		{
			var s = await SettingsAsync(ctx, ct);
			if (!s.RoundCash) return (null, null, null);
			decimal? foreignStep = null;
			if (foreignCurrencyId is int fc)
			{
				foreignStep = await _db.Currencies.AsNoTracking().Where(c => c.ID == fc).Select(c => c.CashStep).FirstOrDefaultAsync(ct);
				if (foreignStep == null) return (null, null, null);   // no coin named for this currency: exact
			}
			if (s.CashRoundingAccountId is not int acc
				|| !await _db.Accounts.AsNoTracking().AnyAsync(a => a.ID == acc && a.CompanyID == ctx.CompanyId && a.IsActive && a.IsPostable, ct))
				return (null, null, HospitalResult.Fail("The cash rounding account is not mapped or no longer active; map it in billing settings"));
			if (foreignStep is decimal f) return (f, acc, null);
			if (await FacilityCashStepAsync(ctx, ct) is not decimal step)
				return (null, null, HospitalResult.Fail("The facility's currency has no smallest coin yet; set it on the Currencies screen in Accounting"));
			return (step, acc, null);
		}

		/// sg99: the coin the bill screen offers cash in (null: exact, or rounding cannot run - the collect then says why).
		/// sg114: a foreign-currency bill passes its currency.
		public async Task<decimal?> CashStepAsync(BusinessContext ctx, CancellationToken ct = default, int? foreignCurrencyId = null) => (await CashRoundingAsync(ctx, ct, foreignCurrencyId)).Step;

		/// sg114: a currency's decimals (the bill currency's amounts in a refusal read as that currency writes them).
		async Task<int> CurrencyDecimalsAsync(int? currencyId, CancellationToken ct)
			=> currencyId is int id ? await _db.Currencies.AsNoTracking().Where(c => c.ID == id).Select(c => c.DecimalPlaces).FirstOrDefaultAsync(ct) : 3;

		/// sg114: a foreign-currency cash receipt in the facility's currency. The money and its rounding come in at the day's
		/// rate; the part of the receivable they settle (money + rounding, in the bill's currency) stands at the closing rate;
		/// what is left between the two is the exchange difference. Each amount is rounded on its own to the facility's
		/// decimals (away from zero), so the entry is money + rounding against the receivable, plus or minus that difference.
		public static (decimal Money, decimal Rounding, decimal Receivable) ForeignReceipt(decimal amount, decimal rounding, decimal todayRate, decimal closingRate, int decimals)
			=> (Math.Round(amount * todayRate, decimals, MidpointRounding.AwayFromZero),
				Math.Round(rounding * todayRate, decimals, MidpointRounding.AwayFromZero),
				Math.Round((amount + rounding) * closingRate, decimals, MidpointRounding.AwayFromZero));

		/// One receipt's entry, in the facility's currency: Dr the money in, Cr the receivable it settles; a foreign bill's rate
		/// difference to the exchange account; cash rounding to its own account (rounded down: Dr, the facility absorbs it;
		/// rounded up: Cr, the patient paid it). Balanced by construction: money + rounding = receivable (+/- the rate difference).
		public static IReadOnlyList<HospitalLedgerLine> ReceiptLines(int moneyAccountId, int receivableAccountId, int? fxAccountId, int? roundingAccountId,
			decimal money, decimal receivable, decimal rounding, bool foreign, string memo)
		{
			var lines = new List<HospitalLedgerLine> { new(moneyAccountId, money, 0, memo), new(receivableAccountId, 0, receivable, memo) };
			decimal settled = money + rounding;   // sg114: a foreign bill's rounding comes in at the day's rate too
			if (foreign && settled > receivable) lines.Add(new(fxAccountId!.Value, 0, settled - receivable, memo));
			else if (foreign && settled < receivable) lines.Add(new(fxAccountId!.Value, receivable - settled, 0, memo));
			if (rounding > 0m) lines.Add(new(roundingAccountId!.Value, rounding, 0, memo));
			else if (rounding < 0m) lines.Add(new(roundingAccountId!.Value, 0, -rounding, memo));
			return lines;
		}

		public Task<HospitalCashierShift?> OpenShiftOfAsync(BusinessContext ctx, int employeeId, CancellationToken ct = default)
			=> _db.HospitalCashierShifts.AsNoTracking().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId && s.CashierEmployeeId == employeeId && s.Status == HospitalShiftStatus.Open, ct);

		public async Task<HospitalResult> OpenShiftAsync(BusinessContext ctx, string desk, decimal openingFloat, int employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Bill, ct)) return HospitalResult.Fail("forbidden");
			desk = (desk ?? "").Trim();
			if (desk.Length is 0 or > 100) return HospitalResult.Fail("Name the cashier desk");
			if (openingFloat < 0) return HospitalResult.Fail("A float cannot be negative");
			if (await OpenShiftOfAsync(ctx, employeeId, ct) != null) return HospitalResult.Fail("You already have an open shift");
			var s = new HospitalCashierShift { CompanyId = ctx.CompanyId, Desk = desk, CashierEmployeeId = employeeId, Status = HospitalShiftStatus.Open, OpenedAt = nowUtc, OpeningFloat = Math.Round(openingFloat, 4) };
			_db.HospitalCashierShifts.Add(s);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { _db.Entry(s).State = EntityState.Detached; return HospitalResult.Fail("You already have an open shift"); }
			return HospitalResult.Success(s.ID);
		}

		public async Task<HospitalShiftSummary?> ShiftSummaryAsync(BusinessContext ctx, int shiftId, CancellationToken ct = default)
		{
			var s = await _db.HospitalCashierShifts.AsNoTracking().FirstOrDefaultAsync(x => x.ID == shiftId && x.CompanyId == ctx.CompanyId, ct);
			if (s == null) return null;
			var pays = await _db.HospitalPayments.AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && p.ShiftId == s.ID).ToListAsync(ct);
			// The till is counted in the facility's currency: a foreign-currency receipt counts at what was taken.
			var byMethod = HospitalPaymentMethods.All.ToDictionary(m => m, m => pays.Where(p => p.Method == m).Sum(p => p.BaseAmount ?? p.Amount));
			// H143: deposits taken in this shift are money in the drawer, refunds money out; a deposit used on a bill moved no
			// money (method "Deposit", outside All) and is not counted again.
			var (inn, outt, deposits) = await HospitalDepositService.ShiftMovesAsync(_db, ctx.CompanyId, s.ID, ct);
			foreach (var m in HospitalPaymentMethods.All) byMethod[m] += inn.GetValueOrDefault(m) - outt.GetValueOrDefault(m);
			var cash = byMethod[HospitalPaymentMethods.Cash];
			// sg114: the rounding settled besides the coins, in the facility's currency (a foreign bill's at the day's rate)
			var rounding = pays.Sum(p => p.BaseRounding ?? (p.BaseAmount == null ? p.Rounding ?? 0m : 0m));
			return new HospitalShiftSummary(s, byMethod, cash, s.OpeningFloat + cash, pays.Count(p => p.Method != HospitalPaymentMethods.Deposit) + deposits, rounding);
		}

		public async Task<IReadOnlyList<HospitalShiftSummary>> ShiftsOfDayAsync(BusinessContext ctx, DateTime dayStartUtc, CancellationToken ct = default)
		{
			var ids = await _db.HospitalCashierShifts.AsNoTracking()
				.Where(s => s.CompanyId == ctx.CompanyId && (s.OpenedAt >= dayStartUtc || s.Status == HospitalShiftStatus.Open))
				.OrderByDescending(s => s.OpenedAt).Select(s => s.ID).ToListAsync(ct);
			var list = new List<HospitalShiftSummary>();
			foreach (var id in ids) list.Add((await ShiftSummaryAsync(ctx, id, ct))!);
			return list;
		}

		/// Counts and closes a shift. `counts` maps a denomination to how many were counted.
		public async Task<HospitalResult> CloseShiftAsync(BusinessContext ctx, int shiftId, IReadOnlyDictionary<decimal, int> counts, string? handoverTo, int employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Bill, ct)) return HospitalResult.Fail("forbidden");
			var s = await _db.HospitalCashierShifts.FirstOrDefaultAsync(x => x.ID == shiftId && x.CompanyId == ctx.CompanyId, ct);
			if (s == null) return HospitalResult.Fail("not_found");
			if (s.Status != HospitalShiftStatus.Open) return HospitalResult.Fail("This shift is already closed");
			if (s.CashierEmployeeId != employeeId && !await Can(ctx, HospitalActions.Manage, ct)) return HospitalResult.Fail("Only the shift's cashier or a supervisor closes it");
			if (counts.Any(c => c.Value < 0 || c.Key <= 0)) return HospitalResult.Fail("A count cannot be negative");

			var summary = (await ShiftSummaryAsync(ctx, s.ID, ct))!;
			decimal counted = Math.Round(counts.Sum(c => c.Key * c.Value), 4);
			decimal variance = counted - summary.Expected;
			await using var tx = await _db.Database.BeginTransactionAsync(ct);
			if (variance != 0)
			{
				var set = await SettingsAsync(ctx, ct);
				if (set.CashAccountId == null || set.CashOverShortAccountId == null) return HospitalResult.Fail("Map the cash and cash over/short accounts in billing settings");
				var abs = Math.Abs(variance);
				var lines = variance > 0
					? new[] { new HospitalLedgerLine(set.CashAccountId.Value, abs, 0), new HospitalLedgerLine(set.CashOverShortAccountId.Value, 0, abs) }
					: new[] { new HospitalLedgerLine(set.CashOverShortAccountId.Value, abs, 0), new HospitalLedgerLine(set.CashAccountId.Value, 0, abs) };
				var (ok, error, entryId) = await _ledger.PostAsync(ctx, nowUtc, "فرق خزينة — " + s.Desk, "Cash over/short — " + s.Desk, "HospitalShift", s.ID, lines, ct);
				if (!ok) return HospitalResult.Fail("The ledger refused the posting: {0}", error ?? "");
				s.JournalEntryId = entryId;
			}
			s.Status = HospitalShiftStatus.Closed; s.ClosedAt = nowUtc; s.ExpectedCash = summary.Expected; s.CountedCash = counted; s.Variance = variance;
			s.CountJson = JsonSerializer.Serialize(counts.Where(c => c.Value > 0).ToDictionary(c => c.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), c => c.Value));
			s.HandoverTo = string.IsNullOrWhiteSpace(handoverTo) ? null : handoverTo.Trim()[..Math.Min(200, handoverTo.Trim().Length)];
			await _db.SaveChangesAsync(ct);
			await tx.CommitAsync(ct);
			return HospitalResult.Success(s.ID);
		}
	}

	/// Batch 2b: the stay taking over an ER visit's open bill, pure (CrossBuy.Tests/HospitalErEncounterRulesTests). It sets
	/// the stay and nothing else: the bill's number, encounter, pricing and every line — with its RevenueAccountId — stay
	/// as charged, so the ER revenue posts within the stay bill's one closing entry on the same accounts.
	public static class HospitalBillingRules
	{
		public static void AdoptIntoStay(HospitalBill bill, int admissionId)
		{
			if (bill.Status != HospitalBillStatus.Open) throw new InvalidOperationException("Only an open bill joins a stay");
			if (bill.AdmissionId is int other && other != admissionId) throw new InvalidOperationException("The bill already belongs to another stay");
			bill.AdmissionId = admissionId;
		}
	}
}
