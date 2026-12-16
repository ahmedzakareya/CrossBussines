using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Admin;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	public class EncashableBalance
	{
		public int LeaveTypeId { get; set; }
		public string? NameAr { get; set; }
		public string? NameEn { get; set; }
		public int RemainingDays { get; set; }
		public decimal DailyRate { get; set; }
		public int Decimals { get; set; }   // the company currency's precision (ICurrencyRounding)
		public decimal Amount => new CrossBuy.BL.Hr.HrMoney(Decimals).R(RemainingDays * DailyRate);
	}

	public class ProvisionPreview
	{
		public DateTime AsOf { get; set; }
		public decimal TotalDays { get; set; }
		public decimal TargetAmount { get; set; }   // liability the provision SHOULD hold
		public decimal CurrentBalance { get; set; }  // what 210206 holds now
		public int Decimals { get; set; }   // the company currency's precision (ICurrencyRounding)
		public decimal Adjustment => new CrossBuy.BL.Hr.HrMoney(Decimals).R(TargetAmount - CurrentBalance);
		public int Employees { get; set; }
	}

	public class CarryOverRow
	{
		public int EmployeeId { get; set; }
		public string? EmployeeName { get; set; }
		public int LeaveTypeId { get; set; }
		public string? LeaveTypeName { get; set; }
		public int Remaining { get; set; }    // unused balance at end of the source year
		public int Limit { get; set; }         // CarryOverLimit
		public int CarryDays { get; set; }     // min(max(0,Remaining), Limit)
	}

	public interface ILeaveAccrualService
	{
		Task<decimal> DailyRateAsync(int employeeId);
		Task<List<EncashableBalance>> GetEncashableBalancesAsync(int employeeId);
		Task<(bool ok, string? error)> EncashAsync(int companyId, int employeeId, int leaveTypeId, int days, int payFromGlAccountId, DateTime date, int? userId);
		Task<ProvisionPreview> ProvisionPreviewAsync(int companyId, DateTime asOf);
		Task<(bool ok, string? error)> PostProvisionAsync(int companyId, DateTime asOf, int? userId);
		Task<List<CarryOverRow>> CarryOverPreviewAsync(int companyId, int fromYear);
		Task<(bool ok, string? error, int rows)> RunCarryOverAsync(int companyId, int fromYear);
	}

	// HR-2f: leave encashment (cash payout of unused days) + leave provision (period-end liability for earned-untaken leave).
	public class LeaveAccrualService : ILeaveAccrualService
	{
		private readonly CrossDbContext _context;
		private readonly IJournalEntryService _journals;
		private readonly ILeaveDashboardService _leave;
		private readonly ICurrencyRounding _rounding;
		public LeaveAccrualService(CrossDbContext context, IJournalEntryService journals, ILeaveDashboardService leave, ICurrencyRounding rounding)
		{ _context = context; _journals = journals; _leave = leave; _rounding = rounding; }

		// §8 P0-1: money at the company currency's precision (KWD 3), never a fixed 2
		private Task<CrossBuy.BL.Hr.HrMoney> MoneyAsync(int companyId) => CrossBuy.BL.Hr.HrMoney.ForCompanyAsync(_rounding, companyId);
		private async Task<CrossBuy.BL.Hr.HrMoney> MoneyOfEmployeeAsync(int employeeId) =>
			await MoneyAsync(await _context.Employee.AsNoTracking().Where(e => e.ID == employeeId).Select(e => e.EmpCompanyID).FirstOrDefaultAsync());

		private async Task<int?> AccIdAsync(int companyId, string code) =>
			await _context.Accounts.AsNoTracking().Where(a => a.CompanyID == companyId && a.Code == code).Select(a => (int?)a.ID).FirstOrDefaultAsync();

		public async Task<decimal> DailyRateAsync(int employeeId)
		{
			// HR4: the employee's own salary in force today, else the policy's (the one place pay is read)
			var monthly = (await new CrossBuy.BL.Hr.HrSalaryService(_context).ForAsync(employeeId, DateTime.Today)).Total;
			if (monthly <= 0) return 0m;
			return monthly / 30m;   // standard 30-day month; a RATE, kept unrounded so the amounts it multiplies round once
		}

		public async Task<List<EncashableBalance>> GetEncashableBalancesAsync(int employeeId) =>
			await GetEncashableBalancesAsync(employeeId, await MoneyOfEmployeeAsync(employeeId));

		private async Task<List<EncashableBalance>> GetEncashableBalancesAsync(int employeeId, CrossBuy.BL.Hr.HrMoney money)
		{
			var result = new List<EncashableBalance>();
			var assignment = await _context.PolicyAssignments.AsNoTracking().FirstOrDefaultAsync(p => p.EmployeeID == employeeId);
			if (assignment == null) return result;
			var rate = await DailyRateAsync(employeeId);

			// encashable leave types entitled under the employee's policy
			var typeIds = await _context.LeavePolicies.AsNoTracking()
				.Where(lp => lp.LeavePolicyTypeID == assignment.LeavePolicyTypeID)
				.Select(lp => lp.LeaveTypeID).Distinct().ToListAsync();
			var types = await _context.LeaveTypes.AsNoTracking()
				.Where(t => typeIds.Contains(t.ID) && t.IsEncashable).ToListAsync();

			foreach (var t in types)
			{
				var remaining = await _leave.RemainingForTypeAsync(employeeId, t.ID);
				if (remaining <= 0) continue;
				result.Add(new EncashableBalance { LeaveTypeId = t.ID, NameAr = t.NameAr, NameEn = t.NameEn, RemainingDays = remaining, DailyRate = rate, Decimals = money.Decimals });
			}
			return result;
		}

		public async Task<(bool ok, string? error)> EncashAsync(int companyId, int employeeId, int leaveTypeId, int days, int payFromGlAccountId, DateTime date, int? userId)
		{
			if (days <= 0) return (false, "The number of days must be greater than zero");
			var type = await _context.LeaveTypes.AsNoTracking().FirstOrDefaultAsync(t => t.ID == leaveTypeId);
			if (type == null || !type.IsEncashable) return (false, "This leave type cannot be encashed");
			var remaining = await _leave.RemainingForTypeAsync(employeeId, leaveTypeId);
			if (days > remaining) return (false, $"The days requested ({days}) exceed the available balance ({remaining})");

			var rate = await DailyRateAsync(employeeId);
			if (rate <= 0) return (false, "Could not calculate the daily rate (the employee has no salary policy)");
			var amount = (await MoneyAsync(companyId)).R(days * rate);

			var expAcc = await AccIdAsync(companyId, "520104");
			if (expAcc == null) return (false, "The leave allowance account 520104 does not exist. Run the accounting seed.");
			if (payFromGlAccountId == expAcc.Value) return (false, "Invalid payment account");

			var emp = await _context.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.ID == employeeId);
			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = date.Date, JournalType = "Auto", SourceType = "LeaveEncash",
				Description = $"صرف بدل إجازة ({days} يوم) — {emp?.FullName}", DescriptionEn = $"Leave encashment ({days} days)",
				Lines = new List<JournalLineInput>
				{
					new() { AccountId = expAcc.Value, Debit = amount, Credit = 0, Description = "بدل إجازات" },
					new() { AccountId = payFromGlAccountId, Debit = 0, Credit = amount, Description = "Payment from bank/cash" },
				},
			}, userId);
			if (!ok) return (false, err);

			_context.LeaveEncashments.Add(new LeaveEncashment
			{
				CompanyID = companyId, EmployeeID = employeeId, EmployeeName = emp?.FullName, LeaveTypeID = leaveTypeId,
				Year = date.Year, Days = days, DailyRate = rate, Amount = amount, EncashDate = date.Date,
				JournalEntryId = entry?.ID, CreatedAt = DateTime.UtcNow,
			});
			await _context.SaveChangesAsync();
			return (true, null);
		}

		public async Task<ProvisionPreview> ProvisionPreviewAsync(int companyId, DateTime asOf)
		{
			var money = await MoneyAsync(companyId);
			decimal R(decimal v) => money.R(v);
			var pv = new ProvisionPreview { AsOf = asOf.Date, Decimals = money.Decimals };
			var employees = await _context.Employee.AsNoTracking().Where(e => e.EmpCompanyID == companyId && e.IsActive).Select(e => e.ID).ToListAsync();
			pv.Employees = employees.Count;
			decimal totalDays = 0, totalAmount = 0;
			foreach (var empId in employees)
			{
				var balances = await GetEncashableBalancesAsync(empId, money);
				totalDays += balances.Sum(b => b.RemainingDays);
				totalAmount += balances.Sum(b => b.Amount);
			}
			pv.TotalDays = totalDays;
			pv.TargetAmount = R(totalAmount);

			// current balance of the provision liability (210206): credits − debits over ledger-effective lines (LedgerStatus)
			var liab = await AccIdAsync(companyId, "210206");
			if (liab != null)
			{
				var agg = await _context.JournalEntryLines.AsNoTracking()
					.Join(_context.JournalEntries.AsNoTracking().Where(LedgerStatus.IsEffective).Where(e => e.CompanyID == companyId && e.EntryDate <= asOf.Date),   // Posted + Reversed, as the ledger
						l => l.JournalEntryId, e => e.ID, (l, e) => l)
					.Where(l => l.AccountId == liab.Value)
					.GroupBy(l => 1).Select(g => new { cr = g.Sum(x => x.Credit), dr = g.Sum(x => x.Debit) }).FirstOrDefaultAsync();
				pv.CurrentBalance = agg == null ? 0m : R(agg.cr - agg.dr);
			}
			return pv;
		}

		public async Task<(bool ok, string? error)> PostProvisionAsync(int companyId, DateTime asOf, int? userId)
		{
			var pv = await ProvisionPreviewAsync(companyId, asOf);
			var adj = pv.Adjustment;
			if (adj == 0m) return (false, "There is no provision difference to post (the current balance already matches the required one)");

			var expAcc = await AccIdAsync(companyId, "520106");
			var liabAcc = await AccIdAsync(companyId, "210206");
			if (expAcc == null || liabAcc == null) return (false, "The provision accounts (520106/210206) do not exist. Run the accounting seed.");

			var amount = Math.Abs(adj);
			var lines = new List<JournalLineInput>();
			if (adj > 0)   // increase the provision
			{
				lines.Add(new() { AccountId = expAcc.Value, Debit = amount, Credit = 0, Description = "Leave provision expense" });
				lines.Add(new() { AccountId = liabAcc.Value, Debit = 0, Credit = amount, Description = "Increase in the leave provision" });
			}
			else            // release surplus provision
			{
				lines.Add(new() { AccountId = liabAcc.Value, Debit = amount, Credit = 0, Description = "Decrease in the leave provision" });
				lines.Add(new() { AccountId = expAcc.Value, Debit = 0, Credit = amount, Description = "Leave provision release" });
			}

			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = asOf.Date, JournalType = "Auto", SourceType = "LeaveProvision",
				Description = $"تسوية مخصص الإجازات حتى {asOf:yyyy-MM-dd}", DescriptionEn = $"Leave provision adjustment as of {asOf:yyyy-MM-dd}",
				Lines = lines,
			}, userId);
			if (!ok) return (false, err);

			_context.LeaveProvisionRuns.Add(new LeaveProvisionRun
			{
				CompanyID = companyId, AsOfDate = asOf.Date, TotalDays = pv.TotalDays, TotalAmount = pv.TargetAmount,
				Adjustment = adj, JournalEntryId = entry?.ID, CreatedAt = DateTime.UtcNow,
			});
			await _context.SaveChangesAsync();
			return (true, null);
		}

		// ---- annual leave carry-over (unused balance → next year, capped by CarryOverLimit) ----
		public async Task<List<CarryOverRow>> CarryOverPreviewAsync(int companyId, int fromYear)
		{
			var rows = new List<CarryOverRow>();
			var isAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			// Only people employed by the END of the year being closed: someone who joined later has no balance in it, and
			// would otherwise be carried the policy's whole entitlement for a year they never worked (2026-11-10).
			var yearEnd = new DateTime(fromYear, 12, 31);
			var employees = await _context.Employee.AsNoTracking()
				.Where(e => e.EmpCompanyID == companyId && e.IsActive && e.DateOfJoining <= yearEnd).Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToListAsync();
			var typeNames = (await _context.LeaveTypes.AsNoTracking().ToListAsync())
				.ToDictionary(t => t.ID, t => !isAr && !string.IsNullOrWhiteSpace(t.NameEn) ? t.NameEn : t.NameAr);

			foreach (var e in employees)
			{
				var assignment = await _context.PolicyAssignments.AsNoTracking().FirstOrDefaultAsync(p => p.EmployeeID == e.ID);
				if (assignment == null) continue;
				// leave types with a positive carry-over limit under the employee's policy
				var limits = await _context.LeavePolicies.AsNoTracking()
					.Where(lp => lp.LeavePolicyTypeID == assignment.LeavePolicyTypeID && lp.CarryOverLimit > 0)
					.GroupBy(lp => lp.LeaveTypeID).Select(g => new { TypeId = g.Key, Limit = g.Max(x => x.CarryOverLimit) }).ToListAsync();
				foreach (var l in limits)
				{
					var remaining = await _leave.RemainingForTypeInYearAsync(e.ID, l.TypeId, fromYear);
					var carry = Math.Min(Math.Max(0, remaining), l.Limit);
					if (carry <= 0) continue;
					rows.Add(new CarryOverRow { EmployeeId = e.ID, EmployeeName = !isAr && !string.IsNullOrWhiteSpace(e.FullNameEn) ? e.FullNameEn : e.FullName, LeaveTypeId = l.TypeId,
						LeaveTypeName = typeNames.TryGetValue(l.TypeId, out var n) ? n : null, Remaining = remaining, Limit = l.Limit, CarryDays = carry });
				}
			}
			return rows;
		}

		public async Task<(bool ok, string? error, int rows)> RunCarryOverAsync(int companyId, int fromYear)
		{
			var preview = await CarryOverPreviewAsync(companyId, fromYear);
			var targetYear = fromYear + 1;
			// idempotent: replace any prior carry-over for the target year
			await _context.LeaveCarryOvers.Where(c => c.CompanyID == companyId && c.Year == targetYear).ExecuteDeleteAsync();
			foreach (var r in preview)
				_context.LeaveCarryOvers.Add(new LeaveCarryOver
				{ CompanyID = companyId, EmployeeID = r.EmployeeId, LeaveTypeID = r.LeaveTypeId, Year = targetYear, Days = r.CarryDays, CreatedAt = DateTime.UtcNow });
			await _context.SaveChangesAsync();
			return (true, null, preview.Count);
		}
	}
}
