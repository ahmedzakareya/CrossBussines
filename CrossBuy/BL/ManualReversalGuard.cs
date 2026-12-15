namespace CrossBuy.BL
{
	// A manual reversal is for an entry a person wrote by hand. An entry made by a source document (a receipt, an
	// invoice, a stock movement, a payroll run, a reversal…) is cancelled from that document's own screen: the cancel
	// reverses the entry AND closes the document together. Reversing such an entry from the journal screen reverses the
	// money but leaves the document open — its next cancel would then reverse the same entry a second time (receipt 11553,
	// entry 16598 reversed by 16599 while the receipt stayed active).
	//
	// This is a CONTROLLER guard by decision: JournalEntryService.ReverseAsync is untouched, because the document services
	// (cheques, closing, levy, issued cheques) reverse their own entries through it and must keep doing so.
	public static class ManualReversalGuard
	{
		public const string RefusalKey = "This entry was made by a source document. Cancel it from that document's own screen: that reverses this entry and closes the document together. Reversing it here would leave the document open.";

		// Entries a person writes by hand: no source at all, the "Manual" code, or a run of the person's own recurring
		// template (its SourceId points to the template, not to a document with a cancel path).
		// Every other SourceType is refused ON PURPOSE (about eighty exist; an allow-list of documents would be the list
		// somebody forgets to extend). The cost: a NEW kind of hand-written entry that carries a SourceType cannot be
		// reversed from the journal screen until its code is added to the allow arm below.
		public static bool IsDocumentOwned(string? sourceType, int? sourceId)
		{
			if (string.IsNullOrWhiteSpace(sourceType)) return sourceId != null;
			var s = sourceType.Trim();
			if (s == RecurringJournalService.SourceType) return false;
			if (s == "Manual") return sourceId != null;
			return true;
		}
	}
}
