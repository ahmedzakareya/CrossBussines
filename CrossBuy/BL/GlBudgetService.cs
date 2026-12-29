using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ACCOUNTING PHASE 1 (ACCOUNTING-GAPS-BRIEF item 7): GL budgets by account x cost centre x month, versions,
	// a budget-vs-actual report and an over-budget notice on a posted entry.
	//
	// A budget is a plan: nothing here writes the ledger. Actuals are read from posted (and reversed) journal
	// lines, signed per each account's normal balance, exactly as the trial balance signs them.

	/// The arithmetic, pure so every edge is pinned by a test without a database.
	public static class BudgetMath
	{
		/// An annual amount spread over twelve months at the currency's decimals. Each month gets the rounded
		/// twelfth; the LAST month takes the remainder, so the months always add up to the annual amount exactly.
		public static decimal[] Spread(decimal annual, int decimals)
		{
			var m = new decimal[12];
			// Cut toward zero, not rounded up: rounding up can leave month 12 NEGATIVE (10 over 12 in a whole-unit
			// currency gave 1 x 11 and -1), which the line's own rule then refuses.
			var each = Math.Round(annual / 12m, decimals, MidpointRounding.ToZero);
			for (int i = 0; i < 11; i++) m[i] = each;
			m[11] = annual - each * 11;
			return m;
		}

		/// The budget of the first n months (n = 0..12).
		public static decimal ToDate(IReadOnlyList<decimal> months, int n) => months.Take(Math.Clamp(n, 0, 12)).Sum();

		/// Over budget is BAD for an expense and under budget is bad for revenue; other accounts are not judged.
		public static bool Unfavourable(string accountTypeCode, decimal variance) =>
			(accountTypeCode == "EXP" && variance > 0) || (accountTypeCode == "REV" && variance < 0);

		/// Variance as a percentage of the budget's size; null when the budget is zero.
		public static decimal? Percent(decimal variance, decimal budget) =>
			budget == 0 ? null : Math.Round(variance / Math.Abs(budget) * 100m, 1, MidpointRounding.AwayFromZero);

		/// The budget month (1..12) a date falls in, from the year's twelve monthly periods; 0 when outside them.
		public static int MonthOf(IReadOnlyList<(int No, DateTime Start, DateTime End)> months, DateTime date)
		{
			foreach (var p in months)
				if (date.Date >= p.Start.Date && date.Date <= p.End.Date) return p.No;
			return 0;
		}
	}

	public sealed record GlBudgetRefusal(string? Field, string Message);

	public sealed class GlBudgetLineForm
	{
		public int? LineId { get; set; }
		public int AccountId { get; set; }
		public int? CostCenterId { get; set; }
		/// Twelve monthly amounts, in the order of the fiscal year (month 1 = the year's first month).
		public decimal[] Months { get; set; } = new decimal[12];
		/// When set (and no month was typed), the annual amount is spread evenly over the twelve months.
		public decimal? Annual { get; set; }
	}

	public sealed class GlBudgetRow
	{
		public int Id { get; set; }
		public int FiscalYearId { get; set; }
		public string FiscalYearName { get; set; } = "";
		public string Name { get; set; } = "";
		public string? NameEn { get; set; }
		public int Version { get; set; }
		public string Status { get; set; } = "";
		public bool IsActive { get; set; }
		public bool WarnOnPosting { get; set; }
		public int Lines { get; set; }
		public decimal Total { get; set; }
	}

	public sealed class GlBudgetLineRow
	{
		public int Id { get; set; }
		public int AccountId { get; set; }
		public string Code { get; set; } = "";
		public string NameAr { get; set; } = "";
		public string? NameEn { get; set; }
		public string TypeCode { get; set; } = "";
		public int? CostCenterId { get; set; }
		public string? CostCenterCode { get; set; }
		public string? CostCenterName { get; set; }
		public string? CostCenterNameEn { get; set; }
		public decimal[] Months { get; set; } = new decimal[12];
		public decimal Total => Months.Sum();
	}

	public sealed class GlBudgetDetail
	{
		public GlBudgetRow Budget { get; set; } = new();
		/// The twelve monthly periods of the year: (No, Start, End), for the month headers.
		public List<(int No, DateTime Start, DateTime End)> MonthPeriods { get; set; } = new();
		public List<GlBudgetLineRow> Lines { get; set; } = new();
		public int Decimals { get; set; } = 2;
	}

	public sealed class BudgetVarianceRow
	{
		public int AccountId { get; set; }
		public string Code { get; set; } = "";
		public string NameAr { get; set; } = "";
		public string? NameEn { get; set; }
		public string TypeCode { get; set; } = "";
		public int? CostCenterId { get; set; }
		public string? CostCenterName { get; set; }
		public string? CostCenterNameEn { get; set; }
		public bool Budgeted { get; set; } = true;
		public decimal AnnualBudget { get; set; }
		public decimal BudgetToDate { get; set; }
		public decimal ActualToDate { get; set; }
		public decimal Variance => ActualToDate - BudgetToDate;
		public decimal? Percent => BudgetMath.Percent(Variance, BudgetToDate);
		public bool Unfavourable => BudgetMath.Unfavourable(TypeCode, Variance);
		public decimal Remaining => AnnualBudget - ActualToDate;
	}

	public sealed class BudgetVarianceReport
	{
		public GlBudgetRow Budget { get; set; } = new();
		public int ThroughMonth { get; set; }
		public DateTime From { get; set; }
		public DateTime To { get; set; }
		public List<(int No, DateTime Start, DateTime End)> MonthPeriods { get; set; } = new();
		public List<BudgetVarianceRow> Rows { get; set; } = new();
		public int Decimals { get; set; } = 2;
		public decimal RevenueBudget => Rows.Where(r => r.TypeCode == "REV").Sum(r => r.BudgetToDate);
		public decimal RevenueActual => Rows.Where(r => r.TypeCode == "REV").Sum(r => r.ActualToDate);
		public decimal ExpenseBudget => Rows.Where(r => r.TypeCode == "EXP").Sum(r => r.BudgetToDate);
		public decimal ExpenseActual => Rows.Where(r => r.TypeCode == "EXP").Sum(r => r.ActualToDate);
		public decimal ProfitBudget => RevenueBudget - ExpenseBudget;
		public decimal ProfitActual => RevenueActual - ExpenseActual;
	}

	/// An expense account that a posted entry has taken over its budget to date.
	public sealed record OverBudgetRow(string Code, string NameAr, string? NameEn, string? CostCenterName, int Month, DateTime MonthEnd, decimal BudgetToDate, decimal ActualToDate)
	{
		public decimal Over => ActualToDate - BudgetToDate;
	}

	public interface IGlBudgetService
	{
		Task<List<GlBudgetRow>> ListAsync(int companyId);
		Task<(GlBudgetRefusal? Refusal, int? Id)> CreateAsync(int companyId, int fiscalYearId, string? name, string? nameEn, bool warnOnPosting, int? userId);
		Task<(GlBudgetRefusal? Refusal, int? Id)> NewVersionAsync(int companyId, int budgetId, int? userId);
		Task<GlBudgetRefusal?> ApproveAsync(int companyId, int budgetId, int? userId);
		Task<GlBudgetRefusal?> DeleteAsync(int companyId, int budgetId, int? userId);
		Task<GlBudgetRefusal?> SaveLineAsync(int companyId, int budgetId, GlBudgetLineForm form, int? userId);
		Task<GlBudgetRefusal?> DeleteLineAsync(int companyId, int budgetId, int lineId, int? userId);
		Task<GlBudgetDetail?> GetAsync(int companyId, int budgetId);
		Task<BudgetVarianceReport?> VarianceAsync(int companyId, int budgetId, int throughMonth, int? costCenterId);
		Task<int?> ActiveBudgetIdAsync(int companyId, DateTime date);
		Task<List<OverBudgetRow>> OverBudgetForEntryAsync(int companyId, int entryId);
	}

	public class GlBudgetService : IGlBudgetService
	{
		private readonly CrossDbContext _db;
		private readonly ICurrencyRounding? _rounding;
		public GlBudgetService(CrossDbContext db, ICurrencyRounding? rounding = null) { _db = db; _rounding = rounding; }

		private async Task<int> DecimalsAsync(int companyId) => _rounding == null ? 2 : await _rounding.DecimalsAsync(companyId, null);

		private Task<GlBudget?> FindAsync(int companyId, int budgetId) =>
			_db.GlBudgets.FirstOrDefaultAsync(b => b.ID == budgetId && b.CompanyID == companyId && b.DeletedAt == null);

		private async Task<List<(int No, DateTime Start, DateTime End)>> MonthsAsync(int fiscalYearId) =>
			(await _db.FiscalPeriods.AsNoTracking().Where(p => p.FiscalYearId == fiscalYearId && p.PeriodNo >= 1 && p.PeriodNo <= 12)
				.OrderBy(p => p.PeriodNo).Select(p => new { p.PeriodNo, p.StartDate, p.EndDate }).ToListAsync())
			.Select(p => ((int)p.PeriodNo, p.StartDate, p.EndDate)).ToList();

		// ------------------------------------------------------------------ list and versions

		public async Task<List<GlBudgetRow>> ListAsync(int companyId)
		{
			var years = await _db.FiscalYears.AsNoTracking().Where(y => y.CompanyID == companyId).ToDictionaryAsync(y => y.ID, y => y.Name);
			var rows = await _db.GlBudgets.AsNoTracking().Where(b => b.CompanyID == companyId && b.DeletedAt == null)
				.Select(b => new GlBudgetRow
				{
					Id = b.ID, FiscalYearId = b.FiscalYearId, Name = b.Name, NameEn = b.NameEn, Version = b.Version,
					Status = b.Status, IsActive = b.IsActive, WarnOnPosting = b.WarnOnPosting,
					Lines = b.Lines.Count(),
					Total = b.Lines.Sum(l => (decimal?)(l.M01 + l.M02 + l.M03 + l.M04 + l.M05 + l.M06 + l.M07 + l.M08 + l.M09 + l.M10 + l.M11 + l.M12)) ?? 0m,
				}).ToListAsync();
			foreach (var r in rows) r.FiscalYearName = years.TryGetValue(r.FiscalYearId, out var n) ? n : "";
			return rows.OrderByDescending(r => r.FiscalYearName).ThenByDescending(r => r.Version).ToList();
		}

		public async Task<(GlBudgetRefusal? Refusal, int? Id)> CreateAsync(int companyId, int fiscalYearId, string? name, string? nameEn, bool warnOnPosting, int? userId)
		{
			name = name?.Trim();
			if (string.IsNullOrEmpty(name)) return (new("name", "Enter the budget's name"), null);
			if (name.Length > 200) return (new("name", "The name is too long (200 characters at most)"), null);
			if (!await _db.FiscalYears.AnyAsync(y => y.ID == fiscalYearId && y.CompanyID == companyId))
				return (new("fiscalYearId", "Choose a fiscal year of this company"), null);
			if ((await MonthsAsync(fiscalYearId)).Count != 12)
				return (new("fiscalYearId", "This fiscal year does not have its twelve monthly periods"), null);

			var b = new GlBudget
			{
				CompanyID = companyId, FiscalYearId = fiscalYearId, Name = name, NameEn = string.IsNullOrWhiteSpace(nameEn) ? null : nameEn.Trim(),
				Version = await NextVersionAsync(companyId, fiscalYearId), Status = GlBudgetStatuses.Draft, WarnOnPosting = warnOnPosting,
				CreatedBy = userId, CreatedAt = DateTime.UtcNow,
			};
			_db.GlBudgets.Add(b);
			await _db.SaveChangesAsync();
			return (null, b.ID);
		}

		private async Task<int> NextVersionAsync(int companyId, int fiscalYearId) =>
			(await _db.GlBudgets.Where(x => x.CompanyID == companyId && x.FiscalYearId == fiscalYearId && x.DeletedAt == null)
				.MaxAsync(x => (int?)x.Version) ?? 0) + 1;

		/// A new DRAFT version copied from any version of the same year: lines and all. The approved one stays as it was.
		public async Task<(GlBudgetRefusal? Refusal, int? Id)> NewVersionAsync(int companyId, int budgetId, int? userId)
		{
			var src = await _db.GlBudgets.AsNoTracking().Include(b => b.Lines)
				.FirstOrDefaultAsync(b => b.ID == budgetId && b.CompanyID == companyId && b.DeletedAt == null);
			if (src == null) return (new(null, "Budget not found"), null);

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var copy = new GlBudget
			{
				CompanyID = companyId, FiscalYearId = src.FiscalYearId, Name = src.Name, NameEn = src.NameEn,
				Version = await NextVersionAsync(companyId, src.FiscalYearId), Status = GlBudgetStatuses.Draft,
				WarnOnPosting = src.WarnOnPosting, CopiedFromId = src.ID, CreatedBy = userId, CreatedAt = DateTime.UtcNow,
			};
			foreach (var l in src.Lines)
			{
				var n = new GlBudgetLine { AccountId = l.AccountId, CostCenterId = l.CostCenterId };
				n.SetMonths(l.Months());
				copy.Lines.Add(n);
			}
			_db.GlBudgets.Add(copy);
			await _db.SaveChangesAsync();
			await tx.CommitAsync();
			return (null, copy.ID);
		}

		/// Approving makes this version the active budget of its year; the previously active version stays
		/// approved, on record, but no longer active.
		public async Task<GlBudgetRefusal?> ApproveAsync(int companyId, int budgetId, int? userId)
		{
			var b = await FindAsync(companyId, budgetId);
			if (b == null) return new(null, "Budget not found");
			if (b.Status != GlBudgetStatuses.Draft) return new(null, "This version is already approved; make a new version to change it");
			if (!await _db.GlBudgetLines.AnyAsync(l => l.GlBudgetId == b.ID)) return new(null, "Add at least one line before approving the budget");

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var others = await _db.GlBudgets.Where(x => x.CompanyID == companyId && x.FiscalYearId == b.FiscalYearId && x.IsActive && x.ID != b.ID).ToListAsync();
			foreach (var o in others) { o.IsActive = false; o.UpdatedBy = userId; o.UpdatedAt = DateTime.UtcNow; }
			if (others.Count > 0) await _db.SaveChangesAsync();   // the old one steps down first: one active per year (UX_GlBudgets_Active)
			b.Status = GlBudgetStatuses.Approved; b.IsActive = true; b.ApprovedBy = userId; b.ApprovedAt = DateTime.UtcNow;
			b.UpdatedBy = userId; b.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync();
			await tx.CommitAsync();
			return null;
		}

		public async Task<GlBudgetRefusal?> DeleteAsync(int companyId, int budgetId, int? userId)
		{
			var b = await FindAsync(companyId, budgetId);
			if (b == null) return new(null, "Budget not found");
			if (b.Status != GlBudgetStatuses.Draft) return new(null, "An approved budget is kept on record and cannot be deleted");
			b.DeletedAt = DateTime.UtcNow; b.UpdatedBy = userId; b.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync();
			return null;
		}

		// ------------------------------------------------------------------ lines

		public async Task<GlBudgetRefusal?> SaveLineAsync(int companyId, int budgetId, GlBudgetLineForm form, int? userId)
		{
			var b = await FindAsync(companyId, budgetId);
			if (b == null) return new(null, "Budget not found");
			if (b.Status != GlBudgetStatuses.Draft) return new(null, "This version is already approved; make a new version to change it");

			var acc = await _db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.ID == form.AccountId && a.CompanyID == companyId);
			if (acc == null) return new("accountId", "Choose an account");
			if (!acc.IsPostable) return new("accountId", "Choose a posting (leaf) account, not a group account");
			if (form.CostCenterId != null && !await _db.CostCenters.AnyAsync(c => c.ID == form.CostCenterId && c.CompanyID == companyId))
				return new("costCenterId", "Choose a cost centre of this company");

			var months = (form.Months ?? Array.Empty<decimal>()).Concat(Enumerable.Repeat(0m, 12)).Take(12).ToArray();
			var dp = await DecimalsAsync(companyId);
			if (months.All(m => m == 0) && form.Annual is decimal annual && annual != 0)
				months = BudgetMath.Spread(annual, dp);
			if (months.Any(m => m < 0)) return new("months", "A budget amount cannot be negative");
			if (months.Any(m => Math.Round(m, dp) != m)) return new("months", "An amount has more decimals than the currency allows");
			if (months.All(m => m == 0)) return new("months", "Enter the monthly amounts, or an annual amount to spread over the year");

			var others = await _db.GlBudgetLines.Where(l => l.GlBudgetId == b.ID && l.AccountId == acc.ID && l.ID != form.LineId.GetValueOrDefault())
				.Select(l => l.CostCenterId).ToListAsync();
			// an account is budgeted either as a whole or by cost centre - both would count its actuals twice
			if (form.CostCenterId == null && others.Any(c => c != null))
				return new("costCenterId", "This account is budgeted by cost centre; choose a cost centre");
			if (form.CostCenterId != null && others.Any(c => c == null))
				return new("costCenterId", "This account is budgeted as a whole; remove that line first or edit it");
			if (others.Any(c => c == form.CostCenterId))
				return new("accountId", "This account (and cost centre) already has a line in this budget; edit that line");

			GlBudgetLine line;
			if (form.LineId is int id)
			{
				line = await _db.GlBudgetLines.FirstOrDefaultAsync(l => l.ID == id && l.GlBudgetId == b.ID)
					?? throw new InvalidOperationException("budget line not found");
			}
			else { line = new GlBudgetLine { GlBudgetId = b.ID }; _db.GlBudgetLines.Add(line); }
			line.AccountId = acc.ID; line.CostCenterId = form.CostCenterId;
			line.SetMonths(months);
			b.UpdatedBy = userId; b.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync();
			return null;
		}

		public async Task<GlBudgetRefusal?> DeleteLineAsync(int companyId, int budgetId, int lineId, int? userId)
		{
			var b = await FindAsync(companyId, budgetId);
			if (b == null) return new(null, "Budget not found");
			if (b.Status != GlBudgetStatuses.Draft) return new(null, "This version is already approved; make a new version to change it");
			var line = await _db.GlBudgetLines.FirstOrDefaultAsync(l => l.ID == lineId && l.GlBudgetId == b.ID);
			if (line == null) return new(null, "Budget line not found");
			_db.GlBudgetLines.Remove(line);
			b.UpdatedBy = userId; b.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync();
			return null;
		}

		// ------------------------------------------------------------------ reads

		private async Task<GlBudgetRow?> RowAsync(int companyId, int budgetId) =>
			(await ListAsync(companyId)).FirstOrDefault(r => r.Id == budgetId);

		public async Task<GlBudgetDetail?> GetAsync(int companyId, int budgetId)
		{
			var row = await RowAsync(companyId, budgetId);
			if (row == null) return null;
			var lines = await (from l in _db.GlBudgetLines.AsNoTracking()
							   join a in _db.Accounts.AsNoTracking() on l.AccountId equals a.ID
							   join t in _db.AccountTypes.AsNoTracking() on a.AccountTypeId equals t.ID
							   where l.GlBudgetId == budgetId
							   select new { l, a.Code, a.Name, a.NameEn, TypeCode = t.Code }).ToListAsync();
			var ccIds = lines.Where(x => x.l.CostCenterId != null).Select(x => x.l.CostCenterId!.Value).Distinct().ToList();
			var cc = await _db.CostCenters.AsNoTracking().Where(c => ccIds.Contains(c.ID)).ToDictionaryAsync(c => c.ID);
			return new GlBudgetDetail
			{
				Budget = row,
				MonthPeriods = await MonthsAsync(row.FiscalYearId),
				Decimals = await DecimalsAsync(companyId),
				Lines = lines.Select(x => new GlBudgetLineRow
				{
					Id = x.l.ID, AccountId = x.l.AccountId, Code = x.Code, NameAr = x.Name, NameEn = x.NameEn, TypeCode = x.TypeCode,
					CostCenterId = x.l.CostCenterId,
					CostCenterCode = x.l.CostCenterId is int c1 && cc.TryGetValue(c1, out var c) ? c.Code : null,
					CostCenterName = x.l.CostCenterId is int c2 && cc.TryGetValue(c2, out var d) ? d.Name : null,
					CostCenterNameEn = x.l.CostCenterId is int c3 && cc.TryGetValue(c3, out var e) ? e.NameEn : null,
					Months = x.l.Months(),
				}).OrderBy(x => x.Code, StringComparer.Ordinal).ThenBy(x => x.CostCenterCode).ToList(),
			};
		}

		/// Per (account, cost centre) actual movement in [from, to], signed per the account's normal balance.
		private async Task<List<(int AccountId, int? CostCenterId, decimal Signed, string TypeCode)>> ActualsAsync(int companyId, DateTime fromDate, DateTime toDate, int? costCenterId)
		{
			var raw = await (from l in _db.JournalEntryLines.AsNoTracking()
							 join e in _db.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
							 join a in _db.Accounts.AsNoTracking() on l.AccountId equals a.ID
							 join t in _db.AccountTypes.AsNoTracking() on a.AccountTypeId equals t.ID
							 where e.CompanyID == companyId && (e.Status == "Posted" || e.Status == "Reversed")
								   && e.EntryDate >= fromDate && e.EntryDate <= toDate
								   && (costCenterId == null || l.CostCenterId == costCenterId)
							 group l by new { l.AccountId, l.CostCenterId, t.NormalBalance, t.Code } into g
							 select new { g.Key.AccountId, g.Key.CostCenterId, g.Key.NormalBalance, g.Key.Code, D = g.Sum(x => x.Debit), C = g.Sum(x => x.Credit) })
							.ToListAsync();
			return raw.Select(r => (r.AccountId, r.CostCenterId, r.NormalBalance == "C" ? r.C - r.D : r.D - r.C, r.Code)).ToList();
		}

		public async Task<BudgetVarianceReport?> VarianceAsync(int companyId, int budgetId, int throughMonth, int? costCenterId)
		{
			var detail = await GetAsync(companyId, budgetId);
			if (detail == null || detail.MonthPeriods.Count != 12) return null;
			throughMonth = Math.Clamp(throughMonth, 1, 12);
			var startDate = detail.MonthPeriods[0].Start.Date;
			var endDate = detail.MonthPeriods[throughMonth - 1].End.Date;
			var dp = detail.Decimals;
			decimal R(decimal v) => Math.Round(v, dp, MidpointRounding.AwayFromZero);

			var actuals = await ActualsAsync(companyId, startDate, endDate, costCenterId);
			var rep = new BudgetVarianceReport { Budget = detail.Budget, ThroughMonth = throughMonth, From = startDate, To = endDate, MonthPeriods = detail.MonthPeriods, Decimals = dp };

			var lines = costCenterId == null ? detail.Lines : detail.Lines.Where(l => l.CostCenterId == costCenterId).ToList();
			foreach (var l in lines)
			{
				var act = actuals.Where(a => a.AccountId == l.AccountId && (l.CostCenterId == null || a.CostCenterId == l.CostCenterId)).Sum(a => a.Signed);
				rep.Rows.Add(new BudgetVarianceRow
				{
					AccountId = l.AccountId, Code = l.Code, NameAr = l.NameAr, NameEn = l.NameEn, TypeCode = l.TypeCode,
					CostCenterId = l.CostCenterId, CostCenterName = l.CostCenterName, CostCenterNameEn = l.CostCenterNameEn,
					AnnualBudget = l.Total, BudgetToDate = BudgetMath.ToDate(l.Months, throughMonth), ActualToDate = R(act),
				});
			}

			// Revenue and expense accounts that moved but have no budget at all are shown too ("not budgeted"):
			// an unplanned cost is exactly what a budget report is for.
			var budgetedAccounts = detail.Lines.Select(l => l.AccountId).ToHashSet();
			var unbudgeted = actuals.Where(a => (a.TypeCode == "REV" || a.TypeCode == "EXP") && !budgetedAccounts.Contains(a.AccountId))
				.GroupBy(a => a.AccountId).Select(g => new { AccountId = g.Key, Signed = g.Sum(x => x.Signed), g.First().TypeCode })
				.Where(x => R(x.Signed) != 0).ToList();
			if (unbudgeted.Count > 0)
			{
				var ids = unbudgeted.Select(u => u.AccountId).ToList();
				var accs = await _db.Accounts.AsNoTracking().Where(a => ids.Contains(a.ID)).ToDictionaryAsync(a => a.ID);
				foreach (var u in unbudgeted)
				{
					if (!accs.TryGetValue(u.AccountId, out var a)) continue;
					rep.Rows.Add(new BudgetVarianceRow { AccountId = a.ID, Code = a.Code, NameAr = a.Name, NameEn = a.NameEn, TypeCode = u.TypeCode, Budgeted = false, ActualToDate = R(u.Signed) });
				}
			}
			rep.Rows = rep.Rows.OrderBy(r => r.TypeCode == "REV" ? 0 : r.TypeCode == "EXP" ? 1 : 2)
				.ThenBy(r => r.Code, StringComparer.Ordinal).ThenBy(r => r.CostCenterName).ToList();
			return rep;
		}

		public async Task<int?> ActiveBudgetIdAsync(int companyId, DateTime date)
		{
			var d = date.Date;
			var year = await _db.FiscalYears.AsNoTracking().Where(y => y.CompanyID == companyId && y.StartDate <= d && y.EndDate >= d).Select(y => (int?)y.ID).FirstOrDefaultAsync();
			if (year == null) return null;
			return await _db.GlBudgets.AsNoTracking().Where(b => b.CompanyID == companyId && b.FiscalYearId == year && b.IsActive && b.DeletedAt == null)
				.Select(b => (int?)b.ID).FirstOrDefaultAsync();
		}

		/// The expense accounts of a POSTED entry that stand over their budget to date (through the entry's month),
		/// in the active budget of the entry's year, when that budget asks for the notice.
		public async Task<List<OverBudgetRow>> OverBudgetForEntryAsync(int companyId, int entryId)
		{
			var result = new List<OverBudgetRow>();
			var entry = await _db.JournalEntries.AsNoTracking().Where(e => e.ID == entryId && e.CompanyID == companyId)
				.Select(e => new { e.EntryDate, e.Status }).FirstOrDefaultAsync();
			if (entry == null || entry.Status != "Posted") return result;
			var budgetId = await ActiveBudgetIdAsync(companyId, entry.EntryDate);
			if (budgetId == null) return result;
			var budget = await _db.GlBudgets.AsNoTracking().FirstAsync(b => b.ID == budgetId);
			if (!budget.WarnOnPosting) return result;

			var months = await MonthsAsync(budget.FiscalYearId);
			var month = BudgetMath.MonthOf(months, entry.EntryDate);
			if (month == 0) return result;

			var keys = await (from l in _db.JournalEntryLines.AsNoTracking()
							  join a in _db.Accounts.AsNoTracking() on l.AccountId equals a.ID
							  join t in _db.AccountTypes.AsNoTracking() on a.AccountTypeId equals t.ID
							  where l.JournalEntryId == entryId && t.Code == "EXP"
							  select new { l.AccountId, l.CostCenterId }).Distinct().ToListAsync();
			if (keys.Count == 0) return result;
			var accIds = keys.Select(k => k.AccountId).Distinct().ToList();
			var lines = await _db.GlBudgetLines.AsNoTracking().Where(l => l.GlBudgetId == budget.ID && accIds.Contains(l.AccountId)).ToListAsync();
			if (lines.Count == 0) return result;

			var dp = await DecimalsAsync(companyId);
			var actuals = await ActualsAsync(companyId, months[0].Start.Date, months[month - 1].End.Date, null);
			var accs = await _db.Accounts.AsNoTracking().Where(a => accIds.Contains(a.ID)).ToDictionaryAsync(a => a.ID);
			var ccIds = lines.Where(l => l.CostCenterId != null).Select(l => l.CostCenterId!.Value).ToList();
			var ccs = await _db.CostCenters.AsNoTracking().Where(c => ccIds.Contains(c.ID)).ToDictionaryAsync(c => c.ID);
			var seen = new HashSet<int>();
			foreach (var k in keys)
			{
				// the line for this cost centre, or the account's whole-account line
				var line = lines.FirstOrDefault(l => l.AccountId == k.AccountId && l.CostCenterId != null && l.CostCenterId == k.CostCenterId)
						?? lines.FirstOrDefault(l => l.AccountId == k.AccountId && l.CostCenterId == null);
				if (line == null || !seen.Add(line.ID)) continue;
				var budgetToDate = BudgetMath.ToDate(line.Months(), month);
				var act = Math.Round(actuals.Where(a => a.AccountId == line.AccountId && (line.CostCenterId == null || a.CostCenterId == line.CostCenterId)).Sum(a => a.Signed), dp, MidpointRounding.AwayFromZero);
				if (act <= budgetToDate) continue;
				var a = accs[line.AccountId];
				string? ccName = line.CostCenterId is int c && ccs.TryGetValue(c, out var cc) ? cc.Name : null;
				result.Add(new OverBudgetRow(a.Code, a.Name, a.NameEn, ccName, month, months[month - 1].End, budgetToDate, act));
			}
			return result;
		}
	}
}
