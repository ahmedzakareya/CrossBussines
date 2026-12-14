using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CrossBuy.Models.Context.Accounting
{
	// ACCOUNTING PHASE 1 (ACCOUNTING-GAPS-BRIEF item 12): letters of guarantee and letters of credit.
	// Schema: deploy/sql/accounting_phase1_bank_instruments.sql (no EF migrations).
	// The face amount is a COMMITMENT the bank has given on the company's behalf: it is off the balance sheet and is
	// shown as exposure, never posted. What IS posted, always through JournalEntryService (one of the two writers):
	//   margin  : Dr the margin deposit (asset)  / Cr the issuing bank's GL account   (cash the bank holds as cover)
	//   fee     : Dr a bank-charges expense      / Cr the bank
	//   release : Dr the bank                    / Cr the margin deposit           (the margin comes back)
	//   claim   : Dr what the payment settles    / Cr the margin deposit (what it covers) / Cr the bank (the rest)

	/// خطاب ضمان أو اعتماد مستندي — one letter of guarantee or letter of credit issued by one bank.
	public class BankInstrument
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		[MaxLength(20)] public string Kind { get; set; } = BankInstrumentKinds.Guarantee;
		/// The bank's own number for the letter.
		[MaxLength(60)] public string Reference { get; set; } = "";
		public int BankAccountId { get; set; }
		[MaxLength(200)] public string Beneficiary { get; set; } = "";
		[MaxLength(400)] public string? Purpose { get; set; }
		public decimal Amount { get; set; }
		[Column(TypeName = "date")] public DateTime IssueDate { get; set; }
		[Column(TypeName = "date")] public DateTime ExpiryDate { get; set; }
		/// Cash the bank holds as cover, posted at issue; 0 when the letter is unsecured.
		public decimal MarginAmount { get; set; }
		public int? MarginAccountId { get; set; }
		[MaxLength(20)] public string Status { get; set; } = BankInstrumentStatuses.Active;
		public int? CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? UpdatedBy { get; set; }
		public DateTime? UpdatedAt { get; set; }
		public DateTime? ClosedAt { get; set; }
	}

	/// One thing that happened to a letter: its margin, a fee, an extension, its release, or a claim on it.
	public class BankInstrumentEvent
	{
		public int ID { get; set; }
		public int InstrumentId { get; set; }
		[MaxLength(20)] public string Kind { get; set; } = BankInstrumentEventKinds.Fee;
		[Column(TypeName = "date")] public DateTime EventDate { get; set; }
		public decimal Amount { get; set; }
		/// An extension's new expiry date (and the old one in PreviousExpiry), so the history keeps both.
		[Column(TypeName = "date")] public DateTime? NewExpiry { get; set; }
		[Column(TypeName = "date")] public DateTime? PreviousExpiry { get; set; }
		/// The fee's expense account, or what a claim's payment is charged to.
		public int? AccountId { get; set; }
		public int? JournalEntryId { get; set; }
		[MaxLength(400)] public string? Note { get; set; }
		public int? CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }

		// Named, not left to convention (EF would look for "BankInstrumentID").
		[ForeignKey(nameof(InstrumentId))]
		public BankInstrument? Instrument { get; set; }
	}

	public static class BankInstrumentKinds
	{
		public const string Guarantee = "Guarantee";
		public const string Credit = "Credit";
		public static readonly string[] All = { Guarantee, Credit };
	}

	public static class BankInstrumentStatuses
	{
		public const string Active = "Active";
		/// Returned or expired without a call: the margin came back.
		public const string Released = "Released";
		/// Called by the beneficiary (a guarantee) or paid out (a credit).
		public const string Claimed = "Claimed";
	}

	public static class BankInstrumentEventKinds
	{
		public const string Margin = "Margin";
		public const string Fee = "Fee";
		public const string Extension = "Extension";
		public const string Release = "Release";
		public const string Claim = "Claim";
	}
}
