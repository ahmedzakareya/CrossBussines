using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	public class YearClosePreview
	{
		public FiscalYear? Year { get; set; }
		public decimal TotalRevenue { get; set; }
		public decimal TotalExpense { get; set; }
		public decimal NetResult => TotalRevenue - TotalExpense;   // both already rounded to the functional currency
		public bool AlreadyClosed { get; set; }
		public int PnlAccountCount { get; set; }
	}

	public interface IClosingService
	{
		Task<List<FiscalYear>> GetYearsAsync(int companyId);
		Task<List<YearEndClosing>> GetClosingsAsync(int companyId);
		Task<YearEndClosing?> GetClosingAsync(int companyId, int id);
		Task<YearClosePreview> PreviewAsync(int companyId, int fiscalYearId);
		/// Closes the year in ONE transaction, through the period-close governance, recording the actor.
		/// The company and the actor come from <paramref name="context"/>, never from the form.
		Task<(bool ok, string? error)> CloseYearAsync(BusinessContext context, int fiscalYearId, bool overrideWarnings = false);
		/// Reopens a closed year: a reason is required, every period is reopened through the period-control
		/// service, and the closing entry is reversed on the CLOSE DATE.
		Task<(bool ok, string? error)> ReopenYearAsync(BusinessContext context, int closingId, string reason);

		/// <summary>
		/// Opens a fiscal year and its twelve monthly periods for ONE company. Closing a year does not
		/// create the next one -- CloseYearAsync posts the closing entry and marks the year closed, and
		/// nothing else in the product ever wrote a FiscalYear -- so without this a company could post
		/// only until its first year ran out.
		/// </summary>
		Task<(bool ok, string? error)> OpenYearAsync(int companyId, int year, int startMonth = 1);
	}

	public class ClosingService : IClosingService
	{
		private readonly CrossDbContext _context;
		private readonly IJournalEntryService _journals;
		private readonly IAccountingPeriodControlService _periodControl;
		private readonly ICurrencyRounding _rounding;
		public ClosingService(CrossDbContext context, IJournalEntryService journals, IAccountingPeriodControlService periodControl, ICurrencyRounding rounding)
		{ _context = context; _journals = journals; _periodControl = periodControl; _rounding = rounding; }

		// Precision is the company's FUNCTIONAL currency, through the single source of rounding. It was a
		// hardcoded 2, which cut a Kuwaiti company's third decimal (fils) off every closing line.
		private Task<int> FunctionalDecimalsAsync(int companyId) => _rounding.DecimalsAsync(companyId, null);
		private static decimal Round(decimal v, int dp) => Math.Round(v, dp, MidpointRounding.AwayFromZero);


		// =====================================================================================
		// Opening a fiscal year.
		//
		// CloseYearAsync deliberately does NOT do this: it posts the closing entry and marks the year
		// closed, and opening the next one is a separate decision an accountant makes. Before this
		// existed, nothing in the product created a FiscalYear at all, so a company could post only
		// within whatever calendar it happened to be given.
		//
		// COMPANY-SCOPED AND IDEMPOTENT. The company is the caller's, passed from the gated endpoint;
		// a year that already exists for that company is refused rather than duplicated, so a double
		// click cannot produce two overlapping calendars.
		// =====================================================================================
		public async Task<(bool ok, string? error)> OpenYearAsync(int companyId, int year, int startMonth = 1)
		{
			if (companyId <= 0) return (false, "No company resolved.");
			if (year < 2000 || year > 2100) return (false, "That is not a sensible fiscal year.");
			if (startMonth < 1 || startMonth > 12) return (false, "The first month of the fiscal year must be between 1 and 12.");

			// Any month may start the year (FiscalCalendar). The refusal is now an OVERLAP test, not "same
			// calendar year": an April-March year and a January-December year can never coexist over the same days.
			var start = FiscalCalendar.Start(year, startMonth);
			var end = FiscalCalendar.End(year, startMonth);
			var clash = await _context.FiscalYears.AsNoTracking()
				.Where(y => y.CompanyID == companyId && y.StartDate <= end && y.EndDate >= start)
				.Select(y => y.Name).FirstOrDefaultAsync();
			if (clash != null) return (false, $"The fiscal year {clash} already covers part of {start:yyyy-MM-dd} – {end:yyyy-MM-dd}.");

			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);
			var fy = FiscalCalendar.NewYear(companyId, year, startMonth);
			_context.FiscalYears.Add(fy);
			await _context.SaveChangesAsync();
			_context.FiscalPeriods.AddRange(FiscalCalendar.Periods(fy));   // 12 months + the adjustment period 13
			await _context.SaveChangesAsync();
			await tx.CommitAsync();
			return (true, null);
		}

		public async Task<List<FiscalYear>> GetYearsAsync(int companyId) =>
			await _context.FiscalYears.AsNoTracking().Where(y => y.CompanyID == companyId).OrderByDescending(y => y.StartDate).ToListAsync();

		public async Task<List<YearEndClosing>> GetClosingsAsync(int companyId) =>
			await _context.YearEndClosings.AsNoTracking().Where(c => c.CompanyID == companyId).OrderByDescending(c => c.ID).ToListAsync();

		public async Task<YearEndClosing?> GetClosingAsync(int companyId, int id) =>
			await _context.YearEndClosings.AsNoTracking().FirstOrDefaultAsync(c => c.ID == id && c.CompanyID == companyId);

		// P&L movement grouped by (account, cost center) up to a date — keeps cost-center integrity on close
		private async Task<List<(int AccountId, int? CostCenterId, string TypeCode, decimal NetDebit)>> PnlMovementAsync(int companyId, DateTime upTo, int dp)
		{
			var rows = await (from l in _context.JournalEntryLines.AsNoTracking()
							  join e in _context.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
							  join a in _context.Accounts.AsNoTracking() on l.AccountId equals a.ID
							  join t in _context.AccountTypes.AsNoTracking() on a.AccountTypeId equals t.ID
							  where e.CompanyID == companyId && (e.Status == "Posted" || e.Status == "Reversed")
									&& e.EntryDate <= upTo && (t.Code == "REV" || t.Code == "EXP")
							  select new { l.AccountId, l.CostCenterId, t.Code, l.Debit, l.Credit }).ToListAsync();
			return rows.GroupBy(r => new { r.AccountId, r.CostCenterId, r.Code })
					   .Select(g => (g.Key.AccountId, g.Key.CostCenterId, g.Key.Code, Round(g.Sum(x => x.Debit) - g.Sum(x => x.Credit), dp)))
					   .Where(x => x.Item4 != 0)
					   .ToList();
		}

		public async Task<YearClosePreview> PreviewAsync(int companyId, int fiscalYearId)
		{
			var year = await _context.FiscalYears.AsNoTracking().FirstOrDefaultAsync(y => y.ID == fiscalYearId && y.CompanyID == companyId);
			var p = new YearClosePreview { Year = year };
			if (year == null) return p;
			int dp = await FunctionalDecimalsAsync(companyId);
			var move = await PnlMovementAsync(companyId, year.EndDate, dp);
			p.TotalRevenue = Round(move.Where(m => m.TypeCode == "REV").Sum(m => -m.NetDebit), dp);
			p.TotalExpense = Round(move.Where(m => m.TypeCode == "EXP").Sum(m => m.NetDebit), dp);
			p.PnlAccountCount = move.Select(m => m.AccountId).Distinct().Count();
			p.AlreadyClosed = await _context.YearEndClosings.AnyAsync(c => c.CompanyID == companyId && c.FiscalYearId == fiscalYearId && c.Status == "Closed");
			return p;
		}

		// =====================================================================================
		// CLOSING A YEAR — one transaction, the period-close governance, and a recorded actor.
		//
		// It used to post the closing entry in its own transaction and then save the closing row and
		// the period locks separately, so a failure in between left a posted closing entry with an
		// open year — and pressing Close again posted a SECOND closing entry. It also set every period
		// to Closed directly, skipping the readiness checks a month close runs and recording nobody.
		//
		// Now: the year row is locked, the entry is posted, every period still open is closed THROUGH
		// AccountingPeriodControlService (same readiness gate, same audit row, same authority as
		// closing a month), and the closing row records who did it. All of it commits together or
		// none of it does.
		// =====================================================================================
		public async Task<(bool ok, string? error)> CloseYearAsync(BusinessContext context, int fiscalYearId, bool overrideWarnings = false)
		{
			if (context == null || context.CompanyId <= 0 || context.EmployeeId is not > 0) return (false, AccountingPeriodControlService.Refused);
			int companyId = context.CompanyId;

			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);
			if (!await LockYearAsync(companyId, fiscalYearId)) return (false, "Fiscal year not found");

			var year = await _context.FiscalYears.FirstOrDefaultAsync(y => y.ID == fiscalYearId && y.CompanyID == companyId);
			if (year == null) return (false, "Fiscal year not found");
			// Read INSIDE the lock: two concurrent closes queue on the year row, and the second one sees
			// the first one's closing row here.
			if (year.Status == "Closed") return (false, "The fiscal year is already closed");
			if (await _context.YearEndClosings.AnyAsync(c => c.CompanyID == companyId && c.FiscalYearId == fiscalYearId && c.Status == "Closed"))
				return (false, "This year has already been closed");

			// item 20: retained earnings is a mapped role (AccountMap); 3201 is its default code
			var retainedRes = await new AccountMap(_context).ResolveAsync(companyId, AccountRole.RetainedEarnings);
			if (retainedRes.Refusal != null) return (false, retainedRes.Refusal);
			var retained = retainedRes.AccountId;
			if (retained == null) return (false, $"The retained-earnings account ({AccountRoles.Info(AccountRole.RetainedEarnings).DefaultCode}) does not exist");

			int dp = await FunctionalDecimalsAsync(companyId);
			var move = await PnlMovementAsync(companyId, year.EndDate, dp);
			if (move.Count == 0) return (false, "There are no revenue or expense accounts to close");

			var lines = new List<JournalLineInput>();
			foreach (var m in move)
			{
				// zero each P&L account: revenue (net credit) → debit it; expense (net debit) → credit it
				var debit = m.NetDebit < 0 ? -m.NetDebit : 0;   // close credit-balance (revenue) with a debit
				var credit = m.NetDebit > 0 ? m.NetDebit : 0;   // close debit-balance (expense) with a credit
				lines.Add(new JournalLineInput { AccountId = m.AccountId, Debit = debit, Credit = credit, CostCenterId = m.CostCenterId, Description = "Closing of the result for the period" });
			}

			var totalDr = Round(lines.Sum(l => l.Debit), dp);
			var totalCr = Round(lines.Sum(l => l.Credit), dp);
			var diff = Round(totalDr - totalCr, dp);   // = net profit (>0) or net loss (<0)
			if (diff > 0) lines.Add(new JournalLineInput { AccountId = retained.Value, Debit = 0, Credit = diff, Description = "Transfer of net profit to retained earnings" });
			else if (diff < 0) lines.Add(new JournalLineInput { AccountId = retained.Value, Debit = -diff, Credit = 0, Description = "Transfer of net loss to retained earnings" });
			if (lines.Count < 2) return (false, "There are no balances to close");

			// Posted while the last period is still open; the periods are closed after it, below.
			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = year.EndDate, JournalType = "Closing", SourceType = "YearClose", SourceId = fiscalYearId,
				Description = $"قيد إقفال السنة المالية {year.Name}", DescriptionEn = $"Year-end closing {year.Name}", Lines = lines,
			}, context.EmployeeId);
			if (!ok) { await tx.RollbackAsync(); return (false, err); }

			// Every period still open goes through the governed close. A blocking finding, or a warning
			// nobody chose to override, refuses the whole year — and the closing entry above with it.
			var periods = await _context.FiscalPeriods.AsNoTracking()
				.Where(p => p.FiscalYearId == fiscalYearId && p.Status != AccountingPeriodStatuses.Closed)
				.OrderBy(p => p.PeriodNo).Select(p => new { p.ID, p.PeriodNo }).ToListAsync();
			foreach (var p in periods)
			{
				var (pok, perr) = await _periodControl.CloseAsync(context, p.ID, overrideWarnings);
				if (!pok)
				{
					await tx.RollbackAsync();
					return (false, $"Period {p.PeriodNo} cannot be closed: {perr}");
				}
			}

			var totalRev = Round(move.Where(m => m.TypeCode == "REV").Sum(m => -m.NetDebit), dp);
			var totalExp = Round(move.Where(m => m.TypeCode == "EXP").Sum(m => m.NetDebit), dp);
			_context.YearEndClosings.Add(new YearEndClosing
			{
				CompanyID = companyId, FiscalYearId = fiscalYearId, CloseDate = year.EndDate, TotalRevenue = totalRev,
				TotalExpense = totalExp, NetResult = Round(totalRev - totalExp, dp), RetainedEarningsAccountId = retained.Value,
				JournalEntryId = entry!.ID, Status = "Closed", CreatedAt = DateTime.UtcNow, ClosedBy = context.EmployeeId,
			});
			year.Status = "Closed";
			await _context.SaveChangesAsync();
			await tx.CommitAsync();
			return (true, null);
		}

		// =====================================================================================
		// REOPENING A YEAR.
		//
		// The closing entry is reversed ON THE CLOSE DATE. ReverseAsync used to date every reversal
		// today, so reopening 2025 in March 2026 put the reversal of 2025's result into 2026: the
		// prior year's profit showed up as this year's loss. The comment here said "post on the close
		// date"; the code never did.
		//
		// Every period is reopened through AccountingPeriodControlService, which demands a reason,
		// checks period-reopen authority and writes one audit row per period. Before, the periods were
		// flipped to Open directly, with no reason and no trace.
		// =====================================================================================
		public async Task<(bool ok, string? error)> ReopenYearAsync(BusinessContext context, int closingId, string reason)
		{
			if (context == null || context.CompanyId <= 0 || context.EmployeeId is not > 0) return (false, AccountingPeriodControlService.Refused);
			if (string.IsNullOrWhiteSpace(reason)) return (false, AccountingPeriodControlService.ReasonRequired);
			if (reason.Trim().Length > AccountingPeriodControlService.ReasonMaxLength) return (false, AccountingPeriodControlService.ReasonTooLong);
			int companyId = context.CompanyId;

			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);
			var closing = await _context.YearEndClosings.FirstOrDefaultAsync(c => c.ID == closingId && c.CompanyID == companyId);
			if (closing == null) return (false, "Closing record not found");
			if (!await LockYearAsync(companyId, closing.FiscalYearId)) return (false, "Fiscal year not found");
			await _context.Entry(closing).ReloadAsync();   // the status as of the lock, not as of the first read
			if (closing.Status == "Reopened") return (false, "The year has already been reopened");
			var year = await _context.FiscalYears.FirstOrDefaultAsync(y => y.ID == closing.FiscalYearId && y.CompanyID == companyId);
			if (year == null) return (false, "Fiscal year not found");

			// Periods first, so the reversal below can post into the close date's period.
			var periods = await _context.FiscalPeriods.AsNoTracking()
				.Where(p => p.FiscalYearId == year.ID && p.Status != AccountingPeriodStatuses.Open)
				.OrderBy(p => p.PeriodNo).Select(p => new { p.ID, p.PeriodNo }).ToListAsync();
			foreach (var p in periods)
			{
				var (pok, perr) = await _periodControl.ReopenAsync(context, p.ID, reason);
				if (!pok)
				{
					await tx.RollbackAsync();
					return (false, $"Period {p.PeriodNo} cannot be reopened: {perr}");
				}
			}

			year = await _context.FiscalYears.FirstAsync(y => y.ID == closing.FiscalYearId && y.CompanyID == companyId);
			year.Status = "Open";
			await _context.SaveChangesAsync();

			if (closing.JournalEntryId.HasValue)
			{
				var (ok, err, _) = await _journals.ReverseAsync(closing.JournalEntryId.Value, context.EmployeeId,
					"Fiscal year reopening: " + reason.Trim(), closing.CloseDate, companyId);
				if (!ok) { await tx.RollbackAsync(); return (false, err); }
			}

			closing = await _context.YearEndClosings.FirstAsync(c => c.ID == closingId && c.CompanyID == companyId);
			closing.Status = "Reopened";
			closing.ReopenedBy = context.EmployeeId;
			closing.ReopenedAt = DateTime.UtcNow;
			closing.ReopenReason = reason.Trim();
			await _context.SaveChangesAsync();
			await tx.CommitAsync();
			return (true, null);
		}

		// The year row is the serialisation point for close and reopen: on SQL Server an UPDLOCK held to
		// the end of the transaction makes a second close wait, then find the first one's closing row.
		// SQLite (tests) has a single writer, where the race cannot arise. Returns false when the year is
		// not this company's.
		private async Task<bool> LockYearAsync(int companyId, int fiscalYearId)
		{
			if (_context.Database.IsSqlServer())
			{
				var locked = await _context.FiscalYears
					.FromSqlInterpolated($"SELECT * FROM FiscalYears WITH (UPDLOCK, HOLDLOCK) WHERE ID = {fiscalYearId} AND CompanyID = {companyId}")
					.AsNoTracking().Select(y => y.ID).ToListAsync();
				return locked.Count == 1;
			}
			return await _context.FiscalYears.AsNoTracking().AnyAsync(y => y.ID == fiscalYearId && y.CompanyID == companyId);
		}
	}
}
