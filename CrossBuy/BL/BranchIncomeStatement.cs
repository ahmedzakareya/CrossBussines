using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	/// Item 17: the income statement split by branch. One column per branch that has P&L activity in the period, one for
	/// lines that carry no branch («بدون فرع»), and the total. The total of every row IS the income statement's figure for
	/// that account: same lines, same statuses (posted and reversed), same window, same classification. The no-branch
	/// column is what makes that true while history and the modules not yet branch-aware carry no branch.
	public sealed class BranchIncomeStatement
	{
		public DateTime From { get; set; }
		public DateTime To { get; set; }
		public int Decimals { get; set; } = 2;
		/// Branch columns in order; a null BranchId is the «بدون فرع» column, always last when present.
		public List<BranchPnlColumn> Columns { get; set; } = new();
		public List<BranchPnlRow> Revenue { get; set; } = new();
		public List<BranchPnlRow> Expenses { get; set; } = new();

		public decimal RevenueOf(int? branchId) => Revenue.Sum(r => r.Of(branchId));
		public decimal ExpensesOf(int? branchId) => Expenses.Sum(r => r.Of(branchId));
		public decimal NetOf(int? branchId) => RevenueOf(branchId) - ExpensesOf(branchId);
		public decimal RevenueTotal => Revenue.Sum(r => r.Total);
		public decimal ExpensesTotal => Expenses.Sum(r => r.Total);
		public decimal NetTotal => RevenueTotal - ExpensesTotal;
	}

	public sealed record BranchPnlColumn(int? BranchId, string NameAr, string NameEn);

	public sealed class BranchPnlRow
	{
		public int AccountId { get; set; }
		public string Code { get; set; } = "";
		public string NameAr { get; set; } = "";
		public string NameEn { get; set; } = "";
		/// Amount per branch, signed as the statement shows it (revenue credit-normal, expense debit-normal). Key 0 = no branch.
		public Dictionary<int, decimal> ByBranch { get; set; } = new();
		public decimal Of(int? branchId) => ByBranch.TryGetValue(branchId ?? 0, out var v) ? v : 0m;
		public decimal Total => ByBranch.Values.Sum();
	}

	public sealed record BranchPnlLine(int AccountId, int? BranchId, decimal Debit, decimal Credit);
	public sealed record BranchPnlAccount(int Id, string Code, string NameAr, string NameEn, string TypeCode);
	public sealed record BranchPnlBranch(int Id, string NameAr, string NameEn);

	public static class BranchPnl
	{
		/// Pure: the lines (already filtered to the company, the window and the effective statuses) → the statement.
		/// Rounding is per account and branch to the functional decimals; ledger lines are already at those decimals, so
		/// the per-branch amounts add up exactly to the account's total.
		public static BranchIncomeStatement Build(IEnumerable<BranchPnlLine> lines, IReadOnlyDictionary<int, BranchPnlAccount> accounts,
			IReadOnlyDictionary<int, BranchPnlBranch> branches, DateTime from, DateTime to, int decimals)
		{
			decimal R(decimal v) => Math.Round(v, decimals, MidpointRounding.AwayFromZero);
			var st = new BranchIncomeStatement { From = from.Date, To = to.Date, Decimals = decimals };
			var rows = new Dictionary<int, BranchPnlRow>();
			foreach (var g in lines.GroupBy(l => (l.AccountId, Branch: l.BranchId ?? 0)))
			{
				if (!accounts.TryGetValue(g.Key.AccountId, out var a)) continue;
				int sign = a.TypeCode == "REV" ? -1 : a.TypeCode == "EXP" ? 1 : 0;
				if (sign == 0) continue;
				var net = R(g.Sum(x => x.Debit) - g.Sum(x => x.Credit)) * sign;
				if (!rows.TryGetValue(a.Id, out var row))
					rows[a.Id] = row = new BranchPnlRow { AccountId = a.Id, Code = a.Code, NameAr = a.NameAr, NameEn = a.NameEn };
				row.ByBranch[g.Key.Branch] = net;
			}
			var kept = rows.Values.Where(r => r.Total != 0 || r.ByBranch.Values.Any(v => v != 0)).ToList();
			st.Revenue = kept.Where(r => accounts[r.AccountId].TypeCode == "REV").OrderBy(r => r.Code, StringComparer.Ordinal).ToList();
			st.Expenses = kept.Where(r => accounts[r.AccountId].TypeCode == "EXP").OrderBy(r => r.Code, StringComparer.Ordinal).ToList();

			var used = kept.SelectMany(r => r.ByBranch.Where(kv => kv.Value != 0).Select(kv => kv.Key)).Distinct().ToList();
			foreach (var id in used.Where(i => i != 0).OrderBy(i => branches.TryGetValue(i, out var b) ? b.NameAr : "", StringComparer.Ordinal).ThenBy(i => i))
			{
				var b = branches.TryGetValue(id, out var x) ? x : new BranchPnlBranch(id, "#" + id, "#" + id);
				st.Columns.Add(new BranchPnlColumn(id, b.NameAr, b.NameEn));
			}
			if (used.Contains(0)) st.Columns.Add(new BranchPnlColumn(null, "بدون فرع", "No branch"));
			return st;
		}

		/// Read-only: the same lines the income statement reads (FinancialStatementService.MovementAsync: the company,
		/// posted or reversed, the inclusive window), with each line's branch.
		public static async Task<BranchIncomeStatement> LoadAsync(CrossDbContext db, int companyId, DateTime from, DateTime to, int decimals, CancellationToken ct = default)
		{
			var f = from.Date; var t = to.Date;
			var lines = await (from l in db.JournalEntryLines.AsNoTracking()
							   join e in db.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
							   where e.CompanyID == companyId && (e.Status == "Posted" || e.Status == "Reversed")
									 && e.EntryDate >= f && e.EntryDate <= t
							   select new BranchPnlLine(l.AccountId, l.BranchId, l.Debit, l.Credit)).ToListAsync(ct);
			var accounts = await (from a in db.Accounts.AsNoTracking()
								  join ty in db.AccountTypes.AsNoTracking() on a.AccountTypeId equals ty.ID
								  where a.CompanyID == companyId
								  select new BranchPnlAccount(a.ID, a.Code, a.Name, a.NameEn, ty.Code)).ToDictionaryAsync(a => a.Id, ct);
			var branches = await db.Branches.AsNoTracking().Where(b => b.CompanyID == companyId)
				.Select(b => new BranchPnlBranch(b.ID, b.NameAr, b.Name)).ToDictionaryAsync(b => b.Id, ct);
			return Build(lines, accounts, branches, f, t, decimals);
		}
	}
}
