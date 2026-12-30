using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// HOSPITAL BILLING — the service catalogue, billing settings, bills, consultation orders,
	// payments and cashier shifts (unit H6).
	//
	// A BILL belongs to one outpatient visit (EncounterId) or one inpatient stay (AdmissionId).
	// Its lines are snapshots — code, names, price, tax — so a later price change never rewrites a
	// bill. Closing a bill posts it to the general ledger through the accounting module's journal
	// engine; every payment posts too, and is taken on the cashier's open SHIFT, which is counted
	// and closed at the end of the day.
	// deploy/sql/hospital_h6_billing.sql builds the tables.
	// ==========================================================================================

	public static class HospitalServiceCategories
	{
		public const string Consultation = "Consultation";
		public const string Lab = "Lab";
		public const string Radiology = "Radiology";
		public const string Procedure = "Procedure";
		public const string Accommodation = "Accommodation";
		public const string Pharmacy = "Pharmacy";
		public const string Other = "Other";
		public static readonly IReadOnlyList<string> All = new[] { Consultation, Lab, Radiology, Procedure, Accommodation, Pharmacy, Other };
		/// What a doctor can order from the consultation screen.
		public static readonly IReadOnlyList<string> Orderable = new[] { Lab, Radiology, Procedure };
		public static bool IsKnown(string? s) => s != null && All.Contains(s, StringComparer.Ordinal);
	}

	public static class HospitalBillStatus
	{
		public const string Open = "Open";
		public const string Closed = "Closed";
	}

	public static class HospitalBillLineSources
	{
		public const string Consultation = "consultation";
		public const string Order = "order";
		public const string Accommodation = "accommodation";
		public const string Manual = "manual";
		public const string Pharmacy = "pharmacy";
	}

	public static class HospitalPaymentMethods
	{
		public const string Cash = "Cash";
		public const string Card = "Card";
		public const string Transfer = "Transfer";
		public const string Wallet = "Wallet";
		/// H143: a deposit used on a bill. Not a way to take money (no till, not in All): the money came in with the deposit.
		public const string Deposit = "Deposit";
		public static readonly IReadOnlyList<string> All = new[] { Cash, Card, Transfer, Wallet };
		public static bool IsKnown(string? s) => s != null && All.Contains(s, StringComparer.Ordinal);
	}

	public static class HospitalShiftStatus
	{
		public const string Open = "Open";
		/// SQL-205: counted, waiting for the supervisor who closes it.
		public const string Counted = "Counted";
		/// SQL-205: the supervisor asked for the count again.
		public const string Recount = "Recount";
		public const string Closed = "Closed";
	}

	public static class HospitalShiftCountKind
	{
		public const string Cashier = "Cashier";
		public const string Recount = "Recount";
		public const string Supervisor = "Supervisor";
	}

	public class HospitalBillingSettings
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public decimal VatRatePercent { get; set; }
		public int? CashAccountId { get; set; }
		public int? BankAccountId { get; set; }
		public int? ReceivableAccountId { get; set; }
		public int? RevenueAccountId { get; set; }
		public int? VatAccountId { get; set; }
		public int? CashOverShortAccountId { get; set; }
		/// H7: gains and losses when a foreign-currency bill is paid at a rate other than its closing rate.
		public int? FxDifferenceAccountId { get; set; }
		/// H143: the hospital's debt to patients for deposits taken and not yet used or refunded (a liability).
		public int? PatientDepositAccountId { get; set; }
		/// Dental phase 0a: the expense account a dental lab's bill is charged to.
		public int? DentalLabExpenseAccountId { get; set; }
		/// Dental phase 3c: a plan discount up to this percent applies at once; above it (or none set) it waits for approval.
		public decimal? DentalDiscountLimitPct { get; set; }
		/// SQL-122: the most a bill takes in cash (and a patient's deposits in one day), in the facility's currency, where
		/// the country limits cash (Kuwait: 10 KWD). Empty: no limit (HospitalCashLimitRules).
		public decimal? CashLimit { get; set; }
		/// SQL-143: a bill above CashLimit takes no cash at all (off: cash up to the limit, the rest by card).
		public bool NoCashAboveLimit { get; set; }
		/// SQL-152: a discharge summary is signed only with a principal diagnosis code (off: the written final diagnosis
		/// is enough, as before).
		public bool DischargeNeedsCode { get; set; }
		/// Dental phase 3j: what the facility is - "Hospital" (null) or "DentalClinic", which runs dental on its own with a
		/// dental clinic's menu over the same tables (HospitalPracticeMode).
		public string? PracticeMode { get; set; }
		/// Dental phase 1a: how the facility writes teeth - FDI (null), "Universal" or "Palmer". Teeth are stored in FDI
		/// whatever this says (HospitalToothNotation).
		public string? ToothNotation { get; set; }
		/// SQL-178 (sg94b): a new order on an emergency visit whose triage level is this or more urgent (ESI 1 is the most
		/// urgent) starts as Stat; null = off, every order starts as Routine. The doctor can always change it.
		public byte? ErStatFromEsi { get; set; }
		/// SQL-179 (sg94c): who may cancel a test or a scan already with the lab or radiology (HospitalOrderCancelBy): null = only
		/// the doctor who ordered it; Doctors = any doctor; Clinical = doctors and nurses. One rule for visits and stays.
		public string? OrderCancelBy { get; set; }
		/// sg99: cash that settles a bill is rounded to the smallest coin of the facility's currency (Currencies.CashStep), and
		/// the difference posts to CashRoundingAccountId (off: cash is taken exact, as before). Card and transfer stay exact.
		public bool RoundCash { get; set; }
		public int? CashRoundingAccountId { get; set; }
		/// SQL-185 (sg103): the service each kind of cardiology study is charged as when it is reported; CardioStudiesFree =
		/// the hospital does not charge them (otherwise a kind with no service refuses the report).
		public int? CardioEcgServiceId { get; set; }
		public int? CardioEchoServiceId { get; set; }
		public int? CardioHolterServiceId { get; set; }
		public bool CardioStudiesFree { get; set; }
		/// SQL-196 (sg112): «مراجعة مجانية خلال N يومًا» - a visit signed within this many calendar days of a paid
		/// consultation of the same patient, department and doctor (any doctor with FreeRevisitAnyDoctor) is charged its
		/// consultation at 0, once per paid visit. 0 = off, the default: every visit is charged, as before.
		public int FreeRevisitDays { get; set; }
		public bool FreeRevisitAnyDoctor { get; set; }
		public DateTime? UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	public class HospitalService
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string Code { get; set; } = "";
		public string Name { get; set; } = "";
		public string NameEn { get; set; } = "";
		public string Category { get; set; } = HospitalServiceCategories.Other;
		public int? DepartmentId { get; set; }
		public decimal Price { get; set; }
		public bool Taxable { get; set; }
		public int? RevenueAccountId { get; set; }
		/// SQL-196 (sg112): this consultation's own free-revisit window in days; null = the billing settings' value,
		/// 0 = never free for this service.
		public int? FreeRevisitDays { get; set; }
		public int SortOrder { get; set; }
		public bool IsActive { get; set; } = true;
		public DateTime CreatedAt { get; set; }
		public int? CreatedByEmployeeId { get; set; }
		public DateTime? UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	public class HospitalEncounterOrder
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int EncounterId { get; set; }
		public int ServiceId { get; set; }
		public string Code { get; set; } = "";
		public string Name { get; set; } = "";
		public string NameEn { get; set; } = "";
		public string Category { get; set; } = "";
		public decimal Price { get; set; }
		/// SQL-178 (sg94b): Routine, Urgent or Stat - Urgent and Stat only on an emergency visit's note (HospitalErOrderRules).
		public string Priority { get; set; } = HospitalLabPriority.Routine;
		/// SQL-178: when an emergency visit's Urgent or Stat order left for the lab or radiology before the note was signed;
		/// null = it leaves at signing, as every other order. A released line stays on the note and reaches the bill at signing.
		public DateTime? ReleasedAt { get; set; }
		/// SQL-179 (sg94c): a test or scan cancelled after it reached the lab or radiology - when, by whom and why (all three or
		/// none). The line stays on the note, never reaches the bill, and the department's own order is gone (HospitalOrderCancelService).
		public DateTime? CancelledAt { get; set; }
		public int? CancelledByEmployeeId { get; set; }
		public string? CancelReason { get; set; }
		/// SQL-179: the bill line this order was charged on, set at signing (no key: the line goes when an open bill's charge is
		/// taken back, and this is cleared with it). Null on a line signed before sg94c - matched by service on the visit's bill.
		public int? BillLineId { get; set; }
	}

	public class HospitalBill
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string BillNo { get; set; } = "";
		public int PatientId { get; set; }
		public int? EncounterId { get; set; }
		public int? AdmissionId { get; set; }
		public string Status { get; set; } = HospitalBillStatus.Open;
		public DateTime OpenedAt { get; set; }
		public DateTime? ClosedAt { get; set; }
		public int? ClosedByEmployeeId { get; set; }
		public int? JournalEntryId { get; set; }
		public int? CreatedByEmployeeId { get; set; }
		/// H7: the list that priced it (null = the main list) and its currency (null = the facility's).
		public int? PriceListId { get; set; }
		public int? CurrencyId { get; set; }
		/// Bill currency → facility currency, fixed when a foreign-currency bill closes.
		public decimal? ExchangeRate { get; set; }
	}

	public class HospitalBillLine
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int BillId { get; set; }
		public int? ServiceId { get; set; }
		public string Code { get; set; } = "";
		public string Description { get; set; } = "";
		public string DescriptionEn { get; set; } = "";
		public string Category { get; set; } = HospitalServiceCategories.Other;
		public int? DepartmentId { get; set; }
		public decimal Quantity { get; set; } = 1;
		public decimal UnitPrice { get; set; }
		public bool Taxable { get; set; }
		public decimal VatRatePercent { get; set; }
		public int? RevenueAccountId { get; set; }
		public string Source { get; set; } = HospitalBillLineSources.Manual;
		/// H7: the list does not cover it, so it was priced from the main list.
		public bool OutsideList { get; set; }
		/// SQL-196 (sg112): a consultation charged at 0 as the free revisit of this paid bill. It is kept if that bill is
		/// later refunded (no backward fixes); the paid bill's number stays on the line for a reviewer to see.
		public int? FreeRevisitOfBillId { get; set; }
		public DateTime AddedAt { get; set; }
		public int? AddedByEmployeeId { get; set; }
	}

	public class HospitalCashierShift
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public string Desk { get; set; } = "";
		public int CashierEmployeeId { get; set; }
		public string Status { get; set; } = HospitalShiftStatus.Open;
		public DateTime OpenedAt { get; set; }
		public decimal OpeningFloat { get; set; }
		public DateTime? ClosedAt { get; set; }
		public decimal? ExpectedCash { get; set; }
		public decimal? CountedCash { get; set; }
		public decimal? Variance { get; set; }
		public string? CountJson { get; set; }
		/// The free words written before SQL-205; HandoverToEmployeeId names the person since.
		public string? HandoverTo { get; set; }
		public int? JournalEntryId { get; set; }
		// SQL-205: the cashier counts blind, the supervisor closes. ExpectedCash, Variance and FloatVariance are the
		// supervisor's to see: no screen or answer of the cashier's carries them.
		public DateTime? CountedAt { get; set; }
		public int? CountedByEmployeeId { get; set; }
		public string? RecountNote { get; set; }
		public int? ClosedByEmployeeId { get; set; }
		public string? VarianceReason { get; set; }
		/// What stays in the drawer for HandoverToEmployeeId; the rest of the count goes to the treasury.
		public decimal? LeftInDrawer { get; set; }
		public int? HandoverToEmployeeId { get; set; }
		/// The shift whose drawer this one took over, and the gap: what its cashier counted less what was left.
		public int? TakenFromShiftId { get; set; }
		public decimal? FloatVariance { get; set; }
	}

	/// SQL-205: one count of a drawer, as it was entered. Never changed: a second count is a second row.
	public class HospitalShiftCount
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int ShiftId { get; set; }
		public string Kind { get; set; } = HospitalShiftCountKind.Cashier;
		public decimal Counted { get; set; }
		public string CountJson { get; set; } = "";
		/// Why it was counted: the supervisor's words that asked for a recount, or their note on a count for an absent cashier.
		public string? Note { get; set; }
		public DateTime At { get; set; }
		public int ByEmployeeId { get; set; }
	}

	public class HospitalPayment
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int BillId { get; set; }
		public int ShiftId { get; set; }
		public string ReceiptNo { get; set; } = "";
		public decimal Amount { get; set; }
		public string Method { get; set; } = HospitalPaymentMethods.Cash;
		public DateTime ReceivedAt { get; set; }
		public int CashierEmployeeId { get; set; }
		public int? JournalEntryId { get; set; }
		/// H7: what was taken in the facility's currency (null = Amount: the bill is in the facility's currency).
		public decimal? BaseAmount { get; set; }
		/// sg99: what rounding cash to the coin settled besides the cash taken (positive: rounded down, the patient paid less;
		/// negative: rounded up). Null = none. Not money in the drawer: the shift counts Amount only.
		public decimal? Rounding { get; set; }
		/// sg114: on a foreign-currency bill, the Rounding above in the facility's currency at the day's rate (what the receipt
		/// entry posted to the rounding account). Null on a bill in the facility's currency (Rounding is already in it) and
		/// when there is no rounding. Not money in the drawer either.
		public decimal? BaseRounding { get; set; }
		/// What this payment settles on the bill: the money taken and its rounding (not mapped: no setter).
		public decimal Settled => Amount + (Rounding ?? 0m);
	}

	public static class HospitalBillingModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalBillingSettings>(e => { e.Property(x => x.VatRatePercent).HasPrecision(5, 2); e.Property(x => x.DentalDiscountLimitPct).HasPrecision(5, 2); e.Property(x => x.CashLimit).HasPrecision(18, 3); e.Property(x => x.PracticeMode).HasMaxLength(20).IsUnicode(false); e.Property(x => x.ToothNotation).HasMaxLength(10).IsUnicode(false); e.Property(x => x.OrderCancelBy).HasMaxLength(10); e.HasIndex(x => x.CompanyId).IsUnique(); });
			b.Entity<HospitalService>(e => { e.Property(x => x.Price).HasPrecision(18, 4); e.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique(); });
			b.Entity<HospitalEncounterOrder>(e =>
			{
				e.Property(x => x.Price).HasPrecision(18, 4);
				e.Property(x => x.Priority).HasMaxLength(10);
				e.Property(x => x.CancelReason).HasMaxLength(300);
				e.HasOne<HospitalEncounter>().WithMany().HasForeignKey(x => x.EncounterId).OnDelete(DeleteBehavior.NoAction);
				e.HasIndex(x => new { x.CompanyId, x.EncounterId });
			});
			b.Entity<HospitalBill>(e =>
			{
				e.HasIndex(x => new { x.CompanyId, x.BillNo }).IsUnique();
				e.HasIndex(x => new { x.CompanyId, x.EncounterId }).IsUnique().HasFilter("[EncounterId] IS NOT NULL");
				e.HasIndex(x => new { x.CompanyId, x.AdmissionId }).IsUnique().HasFilter("[AdmissionId] IS NOT NULL");
				e.HasIndex(x => new { x.CompanyId, x.PatientId });
				e.Property(x => x.ExchangeRate).HasPrecision(18, 8);
			});
			b.Entity<HospitalBillLine>(e =>
			{
				e.Property(x => x.Quantity).HasPrecision(9, 2);
				e.Property(x => x.UnitPrice).HasPrecision(18, 4);
				e.Property(x => x.VatRatePercent).HasPrecision(5, 2);
				e.HasOne<HospitalBill>().WithMany().HasForeignKey(x => x.BillId).OnDelete(DeleteBehavior.NoAction);
				e.HasIndex(x => new { x.CompanyId, x.BillId });
			});
			b.Entity<HospitalCashierShift>(e =>
			{
				e.Property(x => x.OpeningFloat).HasPrecision(18, 4);
				e.Property(x => x.ExpectedCash).HasPrecision(18, 4);
				e.Property(x => x.CountedCash).HasPrecision(18, 4);
				e.Property(x => x.Variance).HasPrecision(18, 4);
				e.Property(x => x.LeftInDrawer).HasPrecision(18, 4);
				e.Property(x => x.FloatVariance).HasPrecision(18, 4);
				e.HasIndex(x => new { x.CompanyId, x.CashierEmployeeId }).IsUnique().HasFilter("[Status] = 'Open'");
				e.HasIndex(x => new { x.CompanyId, x.OpenedAt });
				e.HasIndex(x => x.TakenFromShiftId).IsUnique().HasFilter("[TakenFromShiftId] IS NOT NULL");   // a drawer is taken once
				e.HasOne<HospitalCashierShift>().WithMany().HasForeignKey(x => x.TakenFromShiftId).OnDelete(DeleteBehavior.NoAction);
			});
			b.Entity<HospitalShiftCount>(e =>
			{
				e.ToTable("HospitalShiftCounts");
				e.Property(x => x.Counted).HasPrecision(18, 4);
				e.HasOne<HospitalCashierShift>().WithMany().HasForeignKey(x => x.ShiftId).OnDelete(DeleteBehavior.NoAction);
				e.HasIndex(x => new { x.CompanyId, x.ShiftId });
			});
			b.Entity<HospitalPayment>(e =>
			{
				e.Property(x => x.Amount).HasPrecision(18, 4);
				e.Property(x => x.BaseAmount).HasPrecision(18, 4);
				e.Property(x => x.Rounding).HasPrecision(18, 4);   // sg99
				e.Property(x => x.BaseRounding).HasPrecision(18, 4);   // sg114
				e.HasOne<HospitalBill>().WithMany().HasForeignKey(x => x.BillId).OnDelete(DeleteBehavior.NoAction);
				e.HasOne<HospitalCashierShift>().WithMany().HasForeignKey(x => x.ShiftId).OnDelete(DeleteBehavior.NoAction);
				e.HasIndex(x => new { x.CompanyId, x.ReceiptNo }).IsUnique();
				e.HasIndex(x => new { x.CompanyId, x.BillId });
				e.HasIndex(x => new { x.CompanyId, x.ShiftId });
			});
		}
	}
}
