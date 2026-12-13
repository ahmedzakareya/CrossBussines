using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	public class StatementLine
	{
		public int AccountId { get; set; }
		public string Code { get; set; } = "";
		public string NameAr { get; set; } = "";
		public string NameEn { get; set; } = "";
		public decimal Amount { get; set; }
	}

	public class StatementGroup
	{
		public string Key { get; set; } = "";
		public string TitleAr { get; set; } = "";
		public string TitleEn { get; set; } = "";
		public List<StatementLine> Lines { get; set; } = new();
		public decimal Total => Lines.Sum(l => l.Amount);   // exact: every line is already at the functional decimals
	}

	public class IncomeStatement
	{
		public DateTime From { get; set; }
		public DateTime To { get; set; }
		public StatementGroup Revenue { get; set; } = new() { Key = "REV", TitleAr = "الإيرادات", TitleEn = "Revenue" };
		public StatementGroup Expenses { get; set; } = new() { Key = "EXP", TitleAr = "المصروفات", TitleEn = "Expenses" };
		public decimal NetProfit => Revenue.Total - Expenses.Total;
		public int Decimals { get; set; } = 2;   // the functional currency's decimals
	}

	public class BalanceSheet
	{
		public DateTime AsOf { get; set; }
		public StatementGroup Assets { get; set; } = new() { Key = "ASSET", TitleAr = "الأصول", TitleEn = "Assets" };
		public StatementGroup Liabilities { get; set; } = new() { Key = "LIAB", TitleAr = "الالتزامات", TitleEn = "Liabilities" };
		public StatementGroup Equity { get; set; } = new() { Key = "EQUITY", TitleAr = "حقوق الملكية", TitleEn = "Equity" };
		public decimal NetProfit { get; set; }   // current-period result, folded into equity
		public decimal TotalAssets => Assets.Total;
		public decimal TotalLiabAndEquity => Liabilities.Total + Equity.Total + NetProfit;
		public bool IsBalanced => TotalAssets == TotalLiabAndEquity;
		public int Decimals { get; set; } = 2;   // the functional currency's decimals
	}

	/// One adjustment on the indirect cash-flow statement: the change in a non-cash balance-sheet account,
	/// signed as its effect on cash (an increase in receivables is negative).
	public class CashFlowLine
	{
		public string Section { get; set; } = "Operating";   // Operating / Investing / Financing
		public string Code { get; set; } = "";
		public string NameAr { get; set; } = "";
		public string NameEn { get; set; } = "";
		public decimal Amount { get; set; }
	}

	public class CashFlowStatement
	{
		public DateTime From { get; set; }
		public DateTime To { get; set; }
		public decimal NetIncome { get; set; }                 // the indirect method starts here
		public List<CashFlowLine> Lines { get; set; } = new();
		public decimal Operating { get; set; }                 // NetIncome + the Operating lines
		public decimal Investing { get; set; }
		public decimal Financing { get; set; }
		public decimal BeginningCash { get; set; }
		public decimal NetChange => Operating + Investing + Financing;
		public decimal EndingCash => BeginningCash + NetChange;
		/// The cash accounts' own movement minus NetChange. Zero whenever every entry balances; anything else
		/// is shown, never absorbed.
		public decimal Unexplained { get; set; }
		/// No account is marked as cash (Chart of accounts: cash-flow category "Cash and cash equivalents").
		public bool NoCashAccounts { get; set; }
		public int Decimals { get; set; } = 2;   // the functional currency's decimals
	}

	public interface IFinancialStatementService
	{
		Task<IncomeStatement> IncomeStatementAsync(int companyId, DateTime from, DateTime to);
		Task<BalanceSheet> BalanceSheetAsync(int companyId, DateTime asOf);
		Task<CashFlowStatement> CashFlowAsync(int companyId, DateTime from, DateTime to);
	}

	public class FinancialStatementService : IFinancialStatementService
	{
		private readonly CrossDbContext _context;
		private readonly ICurrencyRounding? _rounding;
		public FinancialStatementService(CrossDbContext context, ICurrencyRounding? rounding = null) { _context = context; _rounding = rounding; }

		// Precision through the single source (ICurrencyRounding), resolved for the company of the call.
		// It was a hardcoded 2, which cut a Kuwaiti company's fils off every statement line.
		private int _dp = 2;
		private async Task UseCompanyAsync(int companyId) { if (_rounding != null) _dp = await _rounding.DecimalsAsync(companyId, null); }
		private decimal R(decimal v) => Math.Round(v, _dp, MidpointRounding.AwayFromZero);

		// per-account net movement (Debit - Credit) over an optional date window, posted/reversed only
		private async Task<List<(int AccountId, decimal Net)>> MovementAsync(int companyId, DateTime? fromDate, DateTime? toDate)
		{
			var rows = await (from l in _context.JournalEntryLines.AsNoTracking()
							  join e in _context.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
							  where e.CompanyID == companyId && (e.Status == "Posted" || e.Status == "Reversed")
									&& (fromDate == null || e.EntryDate >= fromDate) && (toDate == null || e.EntryDate <= toDate)
							  select new { l.AccountId, l.Debit, l.Credit }).ToListAsync();
			return rows.GroupBy(r => r.AccountId)
					   .Select(g => (g.Key, R(g.Sum(x => x.Debit) - g.Sum(x => x.Credit))))
					   .ToList();
		}

		public async Task<IncomeStatement> IncomeStatementAsync(int companyId, DateTime from, DateTime to)
		{
			await UseCompanyAsync(companyId);
			var stmt = new IncomeStatement { From = from.Date, To = to.Date, Decimals = _dp };
			var move = await MovementAsync(companyId, from.Date, to.Date);
			var accounts = await _context.Accounts.AsNoTracking().Where(a => a.CompanyID == companyId).ToListAsync();
			var types = await _context.AccountTypes.AsNoTracking().ToDictionaryAsync(t => t.ID, t => t.Code);

			foreach (var m in move)
			{
				var a = accounts.FirstOrDefault(x => x.ID == m.AccountId);
				if (a == null || !types.TryGetValue(a.AccountTypeId, out var tc)) continue;
				if (tc == "REV")
					stmt.Revenue.Lines.Add(new StatementLine { AccountId = a.ID, Code = a.Code, NameAr = a.Name, NameEn = a.NameEn, Amount = -m.Net });   // revenue is credit-normal
				else if (tc == "EXP")
					stmt.Expenses.Lines.Add(new StatementLine { AccountId = a.ID, Code = a.Code, NameAr = a.Name, NameEn = a.NameEn, Amount = m.Net });    // expense is debit-normal
			}
			stmt.Revenue.Lines = stmt.Revenue.Lines.Where(l => l.Amount != 0).OrderBy(l => l.Code).ToList();
			stmt.Expenses.Lines = stmt.Expenses.Lines.Where(l => l.Amount != 0).OrderBy(l => l.Code).ToList();
			return stmt;
		}

		public async Task<BalanceSheet> BalanceSheetAsync(int companyId, DateTime asOf)
		{
			await UseCompanyAsync(companyId);
			var bs = new BalanceSheet { AsOf = asOf.Date, Decimals = _dp };
			var move = await MovementAsync(companyId, null, asOf.Date);
			var accounts = await _context.Accounts.AsNoTracking().Where(a => a.CompanyID == companyId).ToListAsync();
			var types = await _context.AccountTypes.AsNoTracking().ToDictionaryAsync(t => t.ID, t => t.Code);

			decimal rev = 0, exp = 0;
			foreach (var m in move)
			{
				var a = accounts.FirstOrDefault(x => x.ID == m.AccountId);
				if (a == null || !types.TryGetValue(a.AccountTypeId, out var tc)) continue;
				var line = new StatementLine { AccountId = a.ID, Code = a.Code, NameAr = a.Name, NameEn = a.NameEn };
				switch (tc)
				{
					case "ASSET": line.Amount = m.Net; bs.Assets.Lines.Add(line); break;          // debit-normal
					case "LIAB": line.Amount = -m.Net; bs.Liabilities.Lines.Add(line); break;      // credit-normal
					case "EQUITY": line.Amount = -m.Net; bs.Equity.Lines.Add(line); break;         // credit-normal
					case "REV": rev += -m.Net; break;
					case "EXP": exp += m.Net; break;
				}
			}
			bs.NetProfit = R(rev - exp);   // result for the period up to AsOf → retained in equity
			bs.Assets.Lines = bs.Assets.Lines.Where(l => l.Amount != 0).OrderBy(l => l.Code).ToList();
			bs.Liabilities.Lines = bs.Liabilities.Lines.Where(l => l.Amount != 0).OrderBy(l => l.Code).ToList();
			bs.Equity.Lines = bs.Equity.Lines.Where(l => l.Amount != 0).OrderBy(l => l.Code).ToList();
			return bs;
		}

		// =====================================================================================
		// CASH FLOW, INDIRECT METHOD.
		//
		// "Cash" is every account whose cash-flow category is "Cash" (Chart of accounts), not every code
		// starting with 1101: a bank account coded 1103 was invisible and a 1101 sub-account that was not
		// cash was counted. There is no fallback: with no account marked, the statement says so.
		//
		// Start from the net profit of the period, then add the change in every NON-CASH balance-sheet
		// account, signed as its effect on cash, grouped by that account's category (an asset or liability
		// with none is Operating; equity with none is Financing). Because every entry balances, the three
		// sections add up EXACTLY to the cash accounts' own movement; any difference is shown as unexplained.
		// Year-end closing entries move the result from the P&L into retained earnings and touch no cash,
		// so they are left out of both sides.
		// =====================================================================================
		public async Task<CashFlowStatement> CashFlowAsync(int companyId, DateTime fromDate, DateTime toDate)
		{
			await UseCompanyAsync(companyId);
			var start = fromDate.Date; var end = toDate.Date;
			var cf = new CashFlowStatement { From = start, To = end, Decimals = _dp };

			var accounts = await (from a in _context.Accounts.AsNoTracking()
								  join t in _context.AccountTypes.AsNoTracking() on a.AccountTypeId equals t.ID
								  where a.CompanyID == companyId
								  select new { a.ID, a.Code, a.Name, a.NameEn, a.CashFlowCategory, Type = t.Code, t.StatementType }).ToListAsync();
			var cashSet = accounts.Where(a => a.CashFlowCategory == CashCategory).Select(a => a.ID).ToHashSet();
			if (cashSet.Count == 0) { cf.NoCashAccounts = true; return cf; }
			var cashIds = cashSet.ToList();

			cf.BeginningCash = R(await (from l in _context.JournalEntryLines.AsNoTracking()
										join e in _context.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
										where e.CompanyID == companyId && (e.Status == "Posted" || e.Status == "Reversed")
											  && e.EntryDate < start && cashIds.Contains(l.AccountId)
										select (decimal?)(l.Debit - l.Credit)).SumAsync() ?? 0m);

			var movement = await (from l in _context.JournalEntryLines.AsNoTracking()
								  join e in _context.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
								  where e.CompanyID == companyId && (e.Status == "Posted" || e.Status == "Reversed")
										&& e.EntryDate >= start && e.EntryDate <= end && e.SourceType != "YearClose"
								  group l by l.AccountId into g
								  select new { AccountId = g.Key, Net = g.Sum(x => x.Debit - x.Credit) }).ToListAsync();

			var byId = accounts.ToDictionary(a => a.ID);
			decimal netIncome = 0, cashMove = 0;
			foreach (var m in movement)
			{
				if (!byId.TryGetValue(m.AccountId, out var a) || m.Net == 0) continue;
				if (cashSet.Contains(a.ID)) { cashMove += m.Net; continue; }
				if (a.Type == "REV" || a.Type == "EXP") { netIncome -= m.Net; continue; }
				var section = a.CashFlowCategory is "Investing" or "Financing" or "Operating" ? a.CashFlowCategory
					: a.Type == "EQUITY" ? "Financing" : "Operating";
				cf.Lines.Add(new CashFlowLine { Section = section, Code = a.Code, NameAr = a.Name, NameEn = a.NameEn, Amount = R(-m.Net) });
			}
			cf.Lines = cf.Lines.Where(l => l.Amount != 0).OrderBy(l => l.Section == "Operating" ? 0 : l.Section == "Investing" ? 1 : 2).ThenBy(l => l.Code).ToList();
			cf.NetIncome = R(netIncome);
			cf.Operating = cf.NetIncome + cf.Lines.Where(l => l.Section == "Operating").Sum(l => l.Amount);
			cf.Investing = cf.Lines.Where(l => l.Section == "Investing").Sum(l => l.Amount);
			cf.Financing = cf.Lines.Where(l => l.Section == "Financing").Sum(l => l.Amount);
			cf.Unexplained = R(cashMove) - cf.NetChange;
			return cf;
		}

		/// The cash-flow category that marks an account as cash or a cash equivalent.
		public const string CashCategory = "Cash";
	}
}
