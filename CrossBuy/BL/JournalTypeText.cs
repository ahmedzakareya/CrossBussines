namespace CrossBuy.BL
{
	// The words a screen shows for JournalEntry.JournalType. The column holds a code ("Auto", "PettyCash"…); the
	// dashboard printed the code itself, so an Arabic page read «Auto». One map for every screen that shows the
	// type (the journal list, the dashboard, the movement summary), each value a SharedResources key that exists
	// in ar, en and fr. An unknown code returns null: the caller shows the code rather than invent a word.
	public static class JournalTypeText
	{
		public static readonly IReadOnlyDictionary<string, string> Keys = new Dictionary<string, string>
		{
			["Manual"] = "Manual",
			["Auto"] = "Auto",
			["Recurring"] = "Recurring",
			["Reversing"] = "Reversing",
			["Opening"] = "Opening",
			["Closing"] = "Closing",
			[PettyCashService.JournalType] = "Petty cash and custody",
			[BankInstrumentService.JournalType] = "Guarantees and letters of credit",
			[AmortizationService.JournalType] = "Prepaid and deferred",
			[LeaseService.JournalType] = "Leases (IFRS 16)",
		};

		public static string? Key(string? journalType) =>
			journalType != null && Keys.TryGetValue(journalType, out var k) ? k : null;
	}
}
