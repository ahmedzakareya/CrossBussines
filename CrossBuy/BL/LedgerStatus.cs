using System.Linq.Expressions;
using CrossBuy.Models.Context.Accounting;

namespace CrossBuy.BL
{
	// Which journal entries count toward an account's balance: Posted AND Reversed. A reversed entry stays in the ledger
	// beside the entry that reverses it, so the two net to zero. Taking "Posted" alone keeps the reversing entry and drops
	// the original it cancels, so the balance reads the negative of everything ever reversed. That made 1102 read
	// -874,784.729 on the account-map screen instead of the ledger's -18,742.179 (2026-12-15).
	//
	// This is the same set GeneralLedgerService, the trial balance and IntegrityCheckService use; a test pins that they agree.
	// A query that asks a DIFFERENT question (e.g. a duplicate-posting detector) may take another set, and the inventory
	// test names it with its reason.
	public static class LedgerStatus
	{
		public const string Posted = "Posted", Reversed = "Reversed";

		public static readonly IReadOnlyList<string> Effective = new[] { Posted, Reversed };

		// Use on the JournalEntries side of a balance query: _db.JournalEntries.Where(LedgerStatus.IsEffective)
		public static readonly Expression<Func<JournalEntry, bool>> IsEffective = e => e.Status == Posted || e.Status == Reversed;
	}
}
