namespace CrossBuy.BL
{
	/// Item 17: which account a journal line may post to, and which branch a line carries. Pure, so the rule is
	/// proved without a database and JournalEntryService asks it rather than restating it.
	public static class JournalPostingRule
	{
		/// A postable account takes any line. A non-postable account is either a CONTROL account (receivables,
		/// payables: Accounts.IsControl), which a SYSTEM entry posts to through its sub-ledger, or a HEADING, which
		/// takes nothing. Before item 17 any system entry could post to any non-postable account, headings included.
		public static bool AcceptsLine(bool isPostable, bool isControl, bool isSystemEntry)
			=> isPostable || (isControl && isSystemEntry);

		/// A line names its own branch when it differs from the entry's (payroll); otherwise it carries the entry's.
		public static int? LineBranch(int? lineBranchId, int? entryBranchId) => lineBranchId ?? entryBranchId;
	}
}
