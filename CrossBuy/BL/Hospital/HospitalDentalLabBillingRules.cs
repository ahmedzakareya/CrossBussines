using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// DENTAL PHASE 0a — the lab's charge reaches payables and the ledger (from the system review: "lab cost never reaches
	// payables or the ledger"). The rules, without a database:
	//   · a case is billed when the lab's work is RECEIVED (the debt exists from that moment: an accrual on receipt);
	//   · the bill is a supplier bill through PayableService — Dr the dental lab expense account, Cr the lab's supplier —
	//     so the ledger is written by JournalEntryService alone, as everywhere else; no new posting path;
	//   · billed ONCE per case: a remake does not bill again (the lab's fault costs the clinic nothing; a remake the clinic
	//     caused is billed by the lab on its own invoice, outside the case);
	//   · an unlinked lab or an unmapped account never blocks the patient's work: the case is received, and waits as
	//     "received, not billed" until the link is made and someone bills it.
	// ==========================================================================================
	public static class HospitalDentalLabBillingRules
	{
		public const string AlreadyBilled = "This lab case is already billed";
		public const string NotReceived = "A lab case is billed once the lab's work is received";
		public const string NoCost = "This lab case has no cost to bill";
		public const string NoSupplier = "Link the lab to a supplier first";
		public const string NoAccount = "Map the dental lab expense account in billing settings";

		/// Why this case cannot be billed now, or null when it can.
		public static string? BillRefusal(DateTime? receivedAt, decimal cost, int? billedInvoiceId, int? vendorId, int? expenseAccountId)
		{
			if (billedInvoiceId != null) return AlreadyBilled;
			if (receivedAt == null) return NotReceived;
			if (cost <= 0) return NoCost;
			if (vendorId == null) return NoSupplier;
			if (expenseAccountId == null) return NoAccount;
			return null;
		}

		/// Received work waiting for its bill (the money the clinic owes a lab that the ledger does not show yet).
		public static bool Unbilled(DateTime? receivedAt, decimal cost, int? billedInvoiceId) => receivedAt != null && cost > 0 && billedInvoiceId == null;

		/// The bill's one line, named so the supplier ledger says which case and which work it is.
		public static string LineText(HospitalDentalLabCase c) =>
			"Dental lab " + c.CaseNo + " · " + c.CaseType + (string.IsNullOrWhiteSpace(c.Teeth) ? "" : " · tooth " + c.Teeth) + (string.IsNullOrWhiteSpace(c.Material) ? "" : " · " + c.Material);
	}
}
