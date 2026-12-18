using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Admin;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	public class PayrollEmployeeLine
	{
		public int EmployeeId { get; set; }
		public string Name { get; set; } = "";
		public string NameEn { get; set; } = "";
		public int? CostCenterId { get; set; }
		public int? BranchId { get; set; }   // item 17: the employee's branch → the expense lines' branch
		public string? CostCenterName { get; set; }
		public decimal BaseSalary { get; set; }
		public decimal Allowances { get; set; }
		public decimal Gross { get; set; }            // base + allowances (statutory base for SI/tax)
		// §8 item 5a: a joiner's or leaver's share of the month, PaidDays of PeriodDays (the pack's ProrationBasis).
		// BaseSalary, Allowances and Gross above are already the paid share; Prorated = not the full month.
		public decimal PaidDays { get; set; }
		public decimal PeriodDays { get; set; }
		public bool Prorated { get; set; }
		// attendance-driven adjustments (HR-3)
		public int LateMinutes { get; set; }
		public int OvertimeMinutes { get; set; }
		public int AbsentDays { get; set; }
		public decimal OvertimePay { get; set; }
		public decimal LatePenalty { get; set; }
		public decimal AbsencePenalty { get; set; }
		public decimal SickLeaveDeduction { get; set; }   // the unpaid part of tiered leave days (Kuwait Art. 69 sick leave), HrLeavePay
		public decimal SiEmployee { get; set; }
		public decimal SiCompany { get; set; }
		public decimal Tax { get; set; }
		// §8 item 5b: how Tax was reached (HrPayrollTax). TaxableIncome = this month's taxable income (overtime in,
		// penalties and the unpaid sick cut out). The Ytd* figures are filled only under the pack's "cumulative" method.
		public decimal TaxableIncome { get; set; }
		public bool TaxCumulative { get; set; }
		public decimal TaxYtdTaxable { get; set; }
		public decimal TaxPriorWithheld { get; set; }
		public decimal TaxOverWithheld { get; set; }
		public decimal Net { get; set; }
		// HR4: loan/advance instalments taken this month (already subtracted from Net), and which loans they repay
		public decimal LoanDeduction { get; set; }
		public List<(int LoanId, decimal Amount)> LoanParts { get; set; } = new();
		// expense charged to GL = earnings minus penalties (keeps the entry balanced without new accounts)
		// every part is already at the currency's precision (HrMoney), so the sum is too: no second rounding
		public decimal EarningExpense => Gross + OvertimePay - LatePenalty - AbsencePenalty - SickLeaveDeduction;
	}

	/// §8 item 5a: an active employee whose employment starts after the month ends: listed, never paid, so the register
	/// says why the head count dropped instead of leaving the person silently out.
	public sealed record PayrollNotStarted(int EmployeeId, string Name, string NameEn, DateTime StartsOn);

	public class PayrollRunPreview
	{
		public int Year { get; set; }
		public int Month { get; set; }
		public bool AlreadyPosted { get; set; }
		public string? PostedEntryNo { get; set; }
		/// The company currency's decimal places every figure below is rounded to (ICurrencyRounding).
		public int Decimals { get; set; }
		/// Why this period cannot be computed or posted (e.g. no functional currency); the screen shows it and posting refuses.
		public string? Refusal { get; set; }
		public List<PayrollEmployeeLine> Employees { get; set; } = new();
		public decimal TotalGross { get; set; }
		public decimal TotalOvertime { get; set; }
		public decimal TotalLatePenalty { get; set; }
		public decimal TotalAbsencePenalty { get; set; }
		public decimal TotalSiEmployee { get; set; }
		public decimal TotalSiCompany { get; set; }
		public decimal TotalTax { get; set; }
		public decimal TotalNet { get; set; }
		public decimal TotalLoanDeduction { get; set; }   // HR4: loan instalments deducted this month
		public decimal TotalSickLeaveDeduction { get; set; }   // tiered leave: the unpaid part of approved days
		public List<PayrollNotStarted> NotStarted { get; set; } = new();   // §8 item 5a: shown, not paid
		/// §8 item 5b: under the "cumulative" method, the earlier months of the year with no posted payroll for the company.
		/// Their income is missing from the year to date, so the screen says so instead of under-withholding in silence.
		public List<int> TaxGapMonths { get; set; } = new();
	}

	// HR-4: accrued vs paid view of a payroll period (net to staff + statutory tax/SI to authorities)
	public class PayrollDisbursementView
	{
		public int Year { get; set; }
		public int Month { get; set; }
		public bool HasPayroll { get; set; }
		public decimal Net { get; set; }
		public decimal Tax { get; set; }
		public decimal Si { get; set; }
		public bool Disbursed { get; set; }
		public bool TaxRemitted { get; set; }
		public bool SiRemitted { get; set; }
	}

	public interface IAccountingPostingService
	{
		Task<PayrollRunPreview> PreviewPayrollAsync(int companyId, int year, int month);
		Task<(bool ok, string? error, int? entryId)> PostPayrollRunAsync(int companyId, int year, int month, int? userId);
		// GAPS section 8 P0-3: reverse a posted payroll month (its entry through ReverseAsync; payslips and loan deductions marked, kept)
		Task<(bool ok, string? error, int? reversalId)> ReversePayrollRunAsync(int companyId, int year, int month, string? reason, int? userId);
		Task<PayrollDisbursementView> GetDisbursementViewAsync(int companyId, int year, int month);
		Task<(bool ok, string? error)> DisbursePayrollAsync(int companyId, int year, int month, int payFromGlAccountId, DateTime date, int? userId);
		Task<(bool ok, string? error)> RemitStatutoryAsync(int companyId, int year, int month, string component, int payFromGlAccountId, DateTime date, int? userId);
	}

	/// The bridge between HR/Payroll and the GL. Computes the monthly payroll from each employee's
	/// salary policy, then builds & posts the payroll journal via the posting engine using PostingRules.
	public class AccountingPostingService : IAccountingPostingService
	{
		private readonly CrossDbContext _context;
		private readonly IJournalEntryService _journals;
		private readonly IAttendanceService _attendance;
		private readonly CrossBuy.BL.Platform.IBusinessEventService? _events;
		private readonly ICurrencyRounding _rounding;
		private readonly Microsoft.Extensions.Localization.IStringLocalizer<CrossBuy.SharedResources> L;
		public AccountingPostingService(CrossDbContext context, IJournalEntryService journals, IAttendanceService attendance, ICurrencyRounding rounding,
			Microsoft.Extensions.Localization.IStringLocalizer<CrossBuy.SharedResources> localizer, CrossBuy.BL.Platform.IBusinessEventService? events = null)
		{
			_context = context; _journals = journals; _attendance = attendance; _rounding = rounding; L = localizer; _events = events;
		}

		private static int SourceIdFor(int year, int month) => year * 100 + month;

		// Clamp the monthly wage to the insurable band before applying SI percentages (0 limit = no bound).
		public static decimal InsurableWage(decimal grossMonthly, Models.Context.Accounting.PayrollSettings? s)
		{
			if (s == null) return grossMonthly;
			var w = grossMonthly;
			if (s.SiMinMonthly > 0 && w < s.SiMinMonthly) w = s.SiMinMonthly;
			if (s.SiMaxMonthly > 0 && w > s.SiMaxMonthly) w = s.SiMaxMonthly;
			return w;
		}

		// Progressive income tax over annual taxable income. Brackets ordered by Ordinal; ToAmount null = open top.
		public static decimal ProgressiveAnnualTax(decimal annualTaxable, IEnumerable<Models.Context.Accounting.PayrollTaxBracket> brackets)
		{
			if (annualTaxable <= 0) return 0m;
			decimal tax = 0m;
			foreach (var b in brackets.OrderBy(x => x.Ordinal))
			{
				if (annualTaxable <= b.FromAmount) break;
				var upper = b.ToAmount ?? annualTaxable;
				var slice = Math.Min(annualTaxable, upper) - b.FromAmount;
				if (slice > 0) tax += slice * b.Rate / 100m;
			}
			return tax;
		}

		public async Task<PayrollRunPreview> PreviewPayrollAsync(int companyId, int year, int month)
		{
			var p = new PayrollRunPreview { Year = year, Month = month };

			// already posted?
			var src = SourceIdFor(year, month);
			var existing = await PostedPayrollEntryAsync(companyId, year, month);   // §8 P0-3: a reversed run is not "posted"
			if (existing != null) { p.AlreadyPosted = true; p.PostedEntryNo = existing.EntryNo; }
			// a reversed month runs again only where the company's payroll policy allows it
			else if (await PayrollReversedAsync(companyId, year, month)
				&& (await PayrollPolicyAsync(companyId)).rerun == Models.Context.Accounting.AccountingSettings.PayrollRerunBlocked)
			{ p.Refusal = L["This month's payroll was reversed, and the company's payroll policy does not allow running it again."].Value; return p; }

			// §8 P0-1: every figure at the company currency's precision (KWD 3), not a fixed 2
			CrossBuy.BL.Hr.HrMoney money;
			try { money = await CrossBuy.BL.Hr.HrMoney.ForCompanyAsync(_rounding, companyId); }
			catch (InvalidOperationException ex) { p.Refusal = ex.Message; return p; }
			p.Decimals = money.Decimals;
			decimal R(decimal v) => money.R(v);

			// §8 P0-2: no rule pack for the company's country means no payroll: refused, never computed on Kuwait's law
			var packs = new CrossBuy.BL.Hr.HrRulePackService(_context);
			var effective = await packs.EffectiveAsync(companyId);
			if (effective is null)
			{
				var country = await packs.CompanyCountryNameAsync(companyId);
				p.Refusal = Microsoft.Extensions.Localization.StringLocalizerExtensions.GetString(L, "No HR rule pack covers this company's country ({0}). Open Human Resources > Leave & attendance > Country rule pack and apply a country template before running payroll.", country ?? "—").Value;
				return p;
			}

			// §8 item 5a: WHO is in this month. Active employees who have started by its last day, PLUS leavers whose final
			// settlement ended their service inside it (posting a settlement sets IsActive = 0, so a mid-month leaver used to
			// drop out of the month entirely). A future joiner is listed as not started, never paid a full month.
			// The settlement pays leave, gratuity and typed entitlements only, never days of salary: the final month's salary
			// up to the termination date is paid here, once (HrProrationTests pins both sides).
			var monthFirst = new DateTime(year, month, 1); var monthLast = monthFirst.AddMonths(1).AddDays(-1);
			var leftOn = (await _context.FinalSettlements.AsNoTracking()
				.Where(f => f.CompanyID == companyId && f.TerminationDate >= monthFirst && f.TerminationDate <= monthLast)
				.Select(f => new { f.EmployeeID, f.TerminationDate }).ToListAsync())
				.GroupBy(f => f.EmployeeID).ToDictionary(g => g.Key, g => g.Max(x => x.TerminationDate));
			var leaverIds = leftOn.Keys.ToList();
			var candidates = await _context.Employee.AsNoTracking()
				.Where(e => e.EmpCompanyID == companyId && (e.IsActive || leaverIds.Contains(e.ID)))
				.ToListAsync();
			foreach (var ns in candidates.Where(e => e.IsActive && e.DateOfJoining.Date > monthLast).OrderBy(e => e.DateOfJoining))
				p.NotStarted.Add(new PayrollNotStarted(ns.ID, ns.FullName, ns.FullNameEn ?? ns.FullName, ns.DateOfJoining.Date));
			var employees = candidates.Where(e => e.DateOfJoining.Date <= monthLast).ToList();
			if (employees.Count == 0) return p;

			var empIds = employees.Select(e => e.ID).ToList();
			var assignments = await _context.PolicyAssignments.AsNoTracking()
				.Where(a => empIds.Contains(a.EmployeeID))
				.ToListAsync();
			var policyByEmp = assignments.GroupBy(a => a.EmployeeID).ToDictionary(g => g.Key, g => g.First().LeavePolicyTypeID);

			var salaryByPolicy = await _context.SalaryPolicies.AsNoTracking().ToListAsync();
			// HR4 (2026-11-08): the AMOUNTS come from each employee's own salary in force at the month's end (falling back
			// to the policy's salary). The policy still supplies the RATES it owns: overtime, penalties, SI shares, tax.
			var payOf = await new CrossBuy.BL.Hr.HrSalaryService(_context).ForManyAsync(empIds, new DateTime(year, month, 1).AddMonths(1).AddDays(-1));
			// HR4: loan instalments due this month, and the legal cap they are clipped to (the rule pack's LoanCapPct)
			var loans = new CrossBuy.BL.Hr.HrLoanService(_context);
			var loansDue = await loans.DueAsync(companyId, year, month);
			var loanCap = await loans.CapAsync(companyId);

			// payroll calc settings + progressive tax brackets (per company). Both optional → graceful legacy fallback.
			var paySettings = await _context.PayrollSettings.AsNoTracking().FirstOrDefaultAsync(s => s.CompanyID == companyId);
			var taxBrackets = await _context.PayrollTaxBrackets.AsNoTracking()
				.Where(b => b.CompanyID == companyId).OrderBy(b => b.Ordinal).ToListAsync();

			// attendance summary for the month (late/overtime/absence) — only applied to employees actually tracked
			var attSummary = (await _attendance.MonthlySummaryAsync(companyId, year, month)).ToDictionary(r => r.EmployeeID);
			// THE COUNTRY RULE PACK (2026-11-08): when the company runs on one, overtime is paid as the statutory
			// percentage of the hourly wage by day type (working day / rest day / official holiday). Without a pack the
			// legacy flat SalaryPolicies.OvertimeRate per hour stays exactly as it was.
			CrossBuy.BL.Hr.HrRules? rulePack = effective.Value.Rules;
			// HR5: when the pack requires it, only APPROVED overtime is paid (per employee, per month, by day type)
			// Tiered leave pay (Kuwait Art. 69 sick leave): the unpaid part of each approved day, at the employee's daily wage.
			var leaveCuts = new Dictionary<int, CrossBuy.BL.Hr.LeavePayCut>();
			if (rulePack is { WageDaysPerMonth: > 0 } lp)
			{
				var daily = payOf.ToDictionary(kv => kv.Key, kv => (CrossBuy.BL.Hr.HrRules.IsBasic(lp) ? kv.Value.Basic : kv.Value.Total) / lp.WageDaysPerMonth);
				leaveCuts = await CrossBuy.BL.Hr.HrLeavePay.CutsAsync(_context, lp, companyId, year, month, daily, money);
			}
			var otApproved = rulePack?.Overtime.RequiresApproval == true
				? await new CrossBuy.BL.Hr.HrOvertimeService(_context, _attendance).ApprovedAsync(companyId, year, month) : null;
			// Nationals of the pack's country (for the "nationals" insurance lines): matched by CountriesLookup.CountryName.
			var nationalCountryIds = rulePack?.NationalCountryName is { Length: > 0 } ncn
				? (await _context.Set<CrossBuy.Models.Context.Admin.CountriesLookup>().AsNoTracking().Where(c => c.CountryName == ncn).Select(c => c.ID).ToListAsync()).ToHashSet()
				: new HashSet<int>();
			var mStart = new DateTime(year, month, 1); var mEnd = mStart.AddMonths(1).AddDays(-1);
			var trackedEmp = (await _context.AttendanceRecords.AsNoTracking()
				.Where(r => r.CompanyID == companyId && r.WorkDate >= mStart && r.WorkDate <= mEnd)
				.Select(r => r.EmployeeID).Distinct().ToListAsync()).ToHashSet();
			var costCenters = await _context.CostCenters.AsNoTracking().Where(c => c.CompanyID == companyId).OrderBy(c => c.Code).ToListAsync();
			var ccBySource = costCenters.Where(c => c.SourceHierarchicalId != null).ToDictionary(c => c.SourceHierarchicalId!.Value, c => c);
			var defaultCc = costCenters.FirstOrDefault();
			var hier = await _context.Hierarchicals.AsNoTracking().ToListAsync();
			var hierById = hier.ToDictionary(h => h.H_ID);

			int? ResolveCostCenter(int? departmentId)
			{
				// walk up from the employee's department node to the nearest node mapped to a cost center
				var cur = departmentId.HasValue && hierById.ContainsKey(departmentId.Value) ? hierById[departmentId.Value] : null;
				var guard = 0;
				while (cur != null && guard++ < 50)
				{
					if (ccBySource.TryGetValue(cur.H_ID, out var cc)) return cc.ID;
					cur = cur.H_Parent.HasValue && hierById.ContainsKey(cur.H_Parent.Value) ? hierById[cur.H_Parent.Value] : null;
				}
				return defaultCc?.ID;   // fallback to the company's first cost center
			}

			// §8 item 5b: the tax inputs that do not vary by employee. The withholding METHOD is the pack's (country law);
			// the exemption and the SI exclusion are the company's payroll settings, as before.
			var excludesSi = paySettings?.TaxBaseExcludesEmployeeSI ?? false;
			var exemption = paySettings?.PersonalExemptionAnnual ?? 0m;
			var cumulativeTax = taxBrackets.Count > 0 && CrossBuy.BL.Hr.HrTaxWithholding.IsCumulative(rulePack);
			// Year to date, from the payslips this company already POSTED for the earlier months of the year: their taxable
			// income (the same rule, read from the stored columns) and the tax they withheld. Read only when cumulative.
			var priorTax = new Dictionary<int, (decimal Taxable, decimal Withheld)>();
			if (cumulativeTax && month > 1)
			{
				var earlier = await _context.Payslips.AsNoTracking()
					.Where(s => s.CompanyID == companyId && s.Year == year && s.Month < month && s.ReversedAt == null)
					.ToListAsync();
				// Only payslips whose payroll entry is STILL Posted: a reversed payroll's payslips stay behind, and their tax
				// was never withheld. A reversed month then counts as a gap below, like a month never posted.
				var entryIds = earlier.Where(s => s.JournalEntryId != null).Select(s => s.JournalEntryId!.Value).Distinct().ToList();
				var postedEntries = (await _context.JournalEntries.AsNoTracking()
					.Where(j => j.CompanyID == companyId && entryIds.Contains(j.ID) && j.Status == "Posted")
					.Select(j => j.ID).ToListAsync()).ToHashSet();
				earlier = earlier.Where(s => CrossBuy.BL.Hr.HrPayrollTax.StillPosted(s, postedEntries)).ToList();
				var inRun = empIds.ToHashSet();
				foreach (var g in earlier.Where(s => inRun.Contains(s.EmployeeID)).GroupBy(s => s.EmployeeID))
					priorTax[g.Key] = (g.Sum(s => CrossBuy.BL.Hr.HrPayrollTax.TaxableOfPayslip(s, excludesSi)), g.Sum(s => s.Tax));
				var postedMonths = earlier.Select(s => s.Month).ToHashSet();
				p.TaxGapMonths = Enumerable.Range(1, month - 1).Where(m => !postedMonths.Contains(m)).ToList();
			}

			foreach (var e in employees)
			{
				if (!payOf.TryGetValue(e.ID, out var pay) || pay.Total <= 0) continue;
				// an employee paid by their own salary may have no policy: its rates are then simply zero
				var sp = (policyByEmp.TryGetValue(e.ID, out var polId) ? salaryByPolicy.FirstOrDefault(s => s.LeavePolicyTypeID == polId) : null)
					?? new CrossBuy.Models.Context.Admin.SalaryPolicies { PaymentMethod = "" };

				// §8 item 5a: the share of the month this employee was employed (the pack's ProrationBasis). A full month is
				// exactly 1, so every full-month figure is computed exactly as before.
				DateTime? leftDay = !e.IsActive && leftOn.TryGetValue(e.ID, out var ld) ? ld : null;
				var share = CrossBuy.BL.Hr.HrProration.For(rulePack, e.DateOfJoining, leftDay, year, month);
				if (share.Fraction <= 0) continue;
				var allowances = R(pay.Allowances * share.Fraction);
				var gross = R(pay.Basic * share.Fraction + allowances);
				var fullGross = R(pay.Basic + R(pay.Allowances));   // the monthly wage: overtime's hourly rate is never prorated
				// social insurance on the insurable wage (clamped to the statutory min/max band)
				decimal siEmp, siCo;
				if (rulePack is { Insurance.Count: > 0 } siPack)
				{
					// THE COUNTRY RULE PACK (2026-11-08): each insurance line on the wage up to its own cap, for everyone or
					// for nationals only. Without a pack the salary policy's shares on the settings band apply, as before.
					bool national = e.CountryID is int cid && nationalCountryIds.Contains(cid);
					var siLines = CrossBuy.BL.Hr.HrInsurance.Lines(siPack, gross, national);   // HR6: the one computation the statement shows
					siEmp = R(siLines.Sum(x => x.Employee)); siCo = R(siLines.Sum(x => x.Employer));
				}
				else
				{
					var insurable = InsurableWage(gross, paySettings);
					siEmp = R(insurable * sp.SocialInsuranceEmployeeShare / 100m);
					siCo = R(insurable * sp.SocialInsuranceCompanyShare / 100m);
				}
				// §8 item 5b: income tax is computed further down, AFTER overtime, penalties and the sick cut are known -
				// it used to sit here, so overtime was never taxed and a penalty never reduced taxable income.
				var ccId = ResolveCostCenter(e.DepartmentID);

				// attendance adjustments (only if this employee is actually being tracked this month)
				int lateMin = 0, otMin = 0, absDays = 0;
				decimal otPay = 0, latePen = 0, absPen = 0;
				if (trackedEmp.Contains(e.ID) && attSummary.TryGetValue(e.ID, out var att))
				{
					lateMin = att.LateMinutes; absDays = att.AbsentDays;
					// the overtime minutes that are payable: as recorded, or — when approval is required — what was approved
					int otW = att.OvertimeMinutes, otR = att.RestDayOvertimeMinutes, otH = att.HolidayOvertimeMinutes;
					if (otApproved != null)
					{
						var ap = otApproved.TryGetValue(e.ID, out var a) ? a : (0, 0, 0);
						otW = Math.Min(otW, ap.Item1); otR = Math.Min(otR, ap.Item2); otH = Math.Min(otH, ap.Item3);
					}
					otMin = otW;
					if (rulePack is { } rp && rp.WageDaysPerMonth > 0 && rp.HoursPerDay > 0)
					{
						// hourly wage on the wage the pack names (WageBasis: total or basic)
						var wageBase = CrossBuy.BL.Hr.HrRules.IsBasic(rp) ? R(pay.Basic) : fullGross;   // the pack's wage basis, the full month's
						otPay = R(CrossBuy.BL.Hr.HrOvertimePay.Amount(rp, wageBase, otW, otR, otH));   // §8 item 5a: never on the prorated gross
						otMin = otW + otR + otH;
					}
					else otPay = R(otMin / 60m * sp.OvertimeRate);          // legacy: OvertimeRate = amount per overtime hour
					latePen = R(lateMin * sp.LatePenaltyPerMinute);
					absPen = R(absDays * sp.AbsencePenaltyPerDay);
				}
				var sickDed = leaveCuts.TryGetValue(e.ID, out var cut) ? R(cut.Amount) : 0m;
				// §8 item 5b: income tax on what the month actually pays (HrPayrollTax.TaxableMonth), by the pack's withholding
				// method: progressive brackets if the company has them (each month annualised, or year to date), else the
				// policy's flat rate. Both methods tax overtime and let penalties and the sick cut reduce taxable income.
				var taxable = CrossBuy.BL.Hr.HrPayrollTax.TaxableMonth(gross, otPay, latePen, absPen, sickDed, siEmp, excludesSi);
				var taxR = !sp.IsTaxApplicable ? CrossBuy.BL.Hr.HrTaxResult.None(taxable)
					: taxBrackets.Count == 0 ? CrossBuy.BL.Hr.HrPayrollTax.Flat(sp.TaxRate, taxable, money)
					: cumulativeTax ? CrossBuy.BL.Hr.HrPayrollTax.CumulativeMonth(taxBrackets, exemption, month, taxable,
						priorTax.TryGetValue(e.ID, out var pt) ? pt.Taxable : 0m, priorTax.TryGetValue(e.ID, out var pw) ? pw.Withheld : 0m, money)
					: CrossBuy.BL.Hr.HrPayrollTax.Annualised(taxBrackets, exemption, taxable, money);
				var tax = taxR.Tax;
				var net = R(gross + otPay - siEmp - tax - latePen - absPen - sickDed);
				// HR4: loan instalments, oldest loan first, within the cap of the wage and never past the net pay
				var loanParts = new List<(int LoanId, decimal Amount)>();
				if (loansDue.TryGetValue(e.ID, out var dueLoans))
				{
					var capBase = loanCap.OnBasic ? pay.Basic : gross;
					var capAmount = loanCap.Pct > 0 ? capBase * loanCap.Pct / 100m : decimal.MaxValue;
					loanParts = CrossBuy.BL.Hr.HrLoanService.Allocate(dueLoans, capAmount, net, money);
				}
				var loanDed = R(loanParts.Sum(x => x.Amount));
				net = R(net - loanDed);

				p.Employees.Add(new PayrollEmployeeLine
				{
					EmployeeId = e.ID, Name = e.FullName, NameEn = e.FullNameEn ?? e.FullName,
					CostCenterId = ccId, BranchId = e.BranchID, CostCenterName = ccId.HasValue ? costCenters.FirstOrDefault(c => c.ID == ccId)?.Name : null,
					BaseSalary = R(pay.Basic * share.Fraction), Allowances = allowances, Gross = gross,
					PaidDays = share.PaidDays, PeriodDays = share.PeriodDays, Prorated = !share.Full,
					LateMinutes = lateMin, OvertimeMinutes = otMin, AbsentDays = absDays,
					OvertimePay = otPay, LatePenalty = latePen, AbsencePenalty = absPen, SickLeaveDeduction = sickDed,
					SiEmployee = siEmp, SiCompany = siCo, Tax = tax, Net = net,
					TaxableIncome = taxR.TaxableMonth, TaxCumulative = taxR.Cumulative, TaxYtdTaxable = taxR.YtdTaxable,
					TaxPriorWithheld = taxR.PriorWithheld, TaxOverWithheld = taxR.OverWithheld,
					LoanDeduction = loanDed, LoanParts = loanParts,
				});
			}

			p.TotalGross = R(p.Employees.Sum(x => x.Gross));
			p.TotalOvertime = R(p.Employees.Sum(x => x.OvertimePay));
			p.TotalLatePenalty = R(p.Employees.Sum(x => x.LatePenalty));
			p.TotalAbsencePenalty = R(p.Employees.Sum(x => x.AbsencePenalty));
			p.TotalSiEmployee = R(p.Employees.Sum(x => x.SiEmployee));
			p.TotalSiCompany = R(p.Employees.Sum(x => x.SiCompany));
			p.TotalTax = R(p.Employees.Sum(x => x.Tax));
			p.TotalNet = R(p.Employees.Sum(x => x.Net));
			p.TotalLoanDeduction = R(p.Employees.Sum(x => x.LoanDeduction));
			p.TotalSickLeaveDeduction = R(p.Employees.Sum(x => x.SickLeaveDeduction));
			// §8 item 15: report the gap months only if someone in this run was taxed cumulatively.
			p.TaxGapMonths = CrossBuy.BL.Hr.HrPayrollTax.GapMonthsToReport(p.TaxGapMonths, p.Employees.Select(x => x.TaxCumulative));
			return p;
		}

		public async Task<(bool ok, string? error, int? entryId)> PostPayrollRunAsync(int companyId, int year, int month, int? userId)
		{
			var pre = await PreviewPayrollAsync(companyId, year, month);
			if (pre.Refusal != null) return (false, pre.Refusal, null);
			var money = new CrossBuy.BL.Hr.HrMoney(pre.Decimals);
			decimal R(decimal v) => money.R(v);
			if (pre.AlreadyPosted) return (false, $"Payroll for this period has already been posted (entry {pre.PostedEntryNo})", null);
			if (pre.Employees.Count == 0 || pre.TotalGross <= 0) return (false, "There is no postable payroll in this period", null);

			// posting rules → account ids
			var rules = await _context.PostingRules.AsNoTracking()
				.Where(r => r.CompanyID == companyId && r.SourceType == "Payroll").ToListAsync();
			int? Dr(string code) => rules.FirstOrDefault(r => r.ComponentCode == code)?.DebitAccountId;
			int? Cr(string code) => rules.FirstOrDefault(r => r.ComponentCode == code)?.CreditAccountId;

			var salaryAcc = Dr("BasicSalary");
			var siExpAcc = Dr("SocialInsCompany");
			var netAcc = Cr("NetPay");
			var taxAcc = Cr("IncomeTax");
			var siPayAcc = Cr("SocialInsPayable");
			if (salaryAcc == null || netAcc == null)
				return (false, "The posting rules are incomplete (payroll/accrual). Run the accounting seed.", null);
			// HR4: loan deductions credit the employee-loans receivable they repay
			var loanAcc = Cr(CrossBuy.BL.Hr.HrLoanService.RuleComponent) ?? Dr(CrossBuy.BL.Hr.HrLoanService.RuleComponent);
			if (pre.TotalLoanDeduction > 0 && loanAcc == null)
				return (false, "The posting rule Payroll / EmployeeLoans is not defined, so the loan deductions cannot be posted.", null);

			var lines = new List<JournalLineInput>();
			// the company's payroll policy: grouped lines (default) or one line per employee
			var perEmployee = (await PayrollPolicyAsync(companyId)).detail == Models.Context.Accounting.AccountingSettings.PayrollPerEmployee;

			// Dr salaries expense (earnings + overtime − late/absence penalties), grouped by cost center and branch (item 17)
			foreach (var g in pre.Employees.GroupBy(x => new { x.CostCenterId, x.BranchId, Emp = perEmployee ? x.EmployeeId : 0 }))
			{
				var amt = R(g.Sum(x => x.EarningExpense));
				if (amt > 0) lines.Add(new JournalLineInput { AccountId = salaryAcc.Value, Debit = amt, Credit = 0, CostCenterId = g.Key.CostCenterId, BranchId = g.Key.BranchId, Description = perEmployee ? "Salaries and wages - " + g.First().Name : "Salaries and wages (including overtime and attendance deductions)" });
			}
			// Dr employer social insurance, grouped by cost center
			if (pre.TotalSiCompany > 0 && siExpAcc != null)
				foreach (var g in pre.Employees.GroupBy(x => new { x.CostCenterId, x.BranchId, Emp = perEmployee ? x.EmployeeId : 0 }))
				{
					var amt = R(g.Sum(x => x.SiCompany));
					if (amt > 0) lines.Add(new JournalLineInput { AccountId = siExpAcc.Value, Debit = amt, Credit = 0, CostCenterId = g.Key.CostCenterId, BranchId = g.Key.BranchId, Description = perEmployee ? "Social insurance - employer share - " + g.First().Name : "Social insurance - employer share" });
				}

			// Credits
			lines.Add(new JournalLineInput { AccountId = netAcc.Value, Debit = 0, Credit = pre.TotalNet, Description = "Net salaries payable" });
			if (pre.TotalTax > 0 && taxAcc != null)
				lines.Add(new JournalLineInput { AccountId = taxAcc.Value, Debit = 0, Credit = pre.TotalTax, Description = "Payroll tax payable" });
			var siTotal = R(pre.TotalSiEmployee + pre.TotalSiCompany);
			if (siTotal > 0 && siPayAcc != null)
				lines.Add(new JournalLineInput { AccountId = siPayAcc.Value, Debit = 0, Credit = siTotal, Description = "Social insurance payable" });
			if (pre.TotalLoanDeduction > 0)
				lines.Add(new JournalLineInput { AccountId = loanAcc!.Value, Debit = 0, Credit = pre.TotalLoanDeduction, Description = "Employee loan instalments deducted" });

			var input = new JournalEntryInput
			{
				CompanyID = companyId,
				EntryDate = new DateTime(year, month, DateTime.DaysInMonth(year, month)),
				JournalType = "Auto",
				SourceType = "Payroll",
				SourceId = SourceIdFor(year, month),
				Description = $"قيد رواتب شهر {month}/{year}",
				DescriptionEn = $"Payroll {month}/{year}",
				Lines = lines,
			};

			// §8 P0-3: ONE transaction around the journal, the payslips, the loan rows and the event (the journal service
			// joins it), so a failure anywhere leaves nothing posted. One writer per company and month (an app lock held to
			// the end of the transaction), and "already posted" is read again UNDER that lock: two clicks, two tabs or the
			// API cannot both pass the unlocked check in the preview and post the month twice.
			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);
			if (!await PayrollLockAsync(companyId, year, month)) return (false, L["Another payroll action on this month is running. Try again in a moment."].Value, null);
			var postedNow = await PostedPayrollEntryAsync(companyId, year, month);
			if (postedNow != null) return (false, Microsoft.Extensions.Localization.StringLocalizerExtensions.GetString(L, "Payroll for this period has already been posted (entry {0})", postedNow.EntryNo ?? "").Value, null);
			if (await _context.Payslips.AsNoTracking().AnyAsync(s => s.CompanyID == companyId && s.Year == year && s.Month == month && s.ReversedAt == null))
				return (false, L["Payslips for this month already exist without a posted payroll entry. Nothing was posted; ask accounting to look at them."].Value, null);

			var (ok, err, entry) = await _journals.CreateAndPostAsync(input, userId);
			if (!ok) return (false, err, null);

			// persist payslips (one per employee) — snapshot incl. attendance adjustments. INSERT only: a payslip is never
			// deleted (§8 P0-3, reverse-never-delete); the period key on Payslips refuses a second live one.
			foreach (var x in pre.Employees)
				_context.Payslips.Add(new Payslip
				{
					CompanyID = companyId, Year = year, Month = month, EmployeeID = x.EmployeeId, EmployeeName = x.Name, CostCenterId = x.CostCenterId,
					BaseSalary = x.BaseSalary, Allowances = x.Allowances, OvertimePay = x.OvertimePay, GrossEarnings = R(x.Gross + x.OvertimePay),
					LateMinutes = x.LateMinutes, LatePenalty = x.LatePenalty, AbsentDays = x.AbsentDays, AbsencePenalty = x.AbsencePenalty,
					SiEmployee = x.SiEmployee, SiCompany = x.SiCompany, Tax = x.Tax, Net = x.Net, LoanDeduction = x.LoanDeduction, SickLeaveDeduction = x.SickLeaveDeduction,
					JournalEntryId = entry!.ID, CreatedAt = DateTime.UtcNow,
				});
			await _context.SaveChangesAsync();
			// HR4: the deductions this posted payroll took, one row per loan; a loan they finish becomes Settled
			await new CrossBuy.BL.Hr.HrLoanService(_context).RecordAsync(companyId, year, month, pre.Employees.SelectMany(x => x.LoanParts), entry!.ID);

			// Tasks hub: the payroll run is the payroll officer's unit of work. Totals only in the payload.
			if (_events != null)
			{
				await using var etx = await ScopedTx.BeginOrJoinAsync(_context);
				await _events.RecordAsync(new CrossBuy.Models.Platform.BusinessEventRecord
				{
					EntityCode = CrossBuy.BL.Platform.EntityRegistry.JournalEntry,
					EntityId = entry!.ID,
					EventType = CrossBuy.BL.Platform.JournalEntryEvents.PayrollPosted,
					PayloadVersion = CrossBuy.Models.Platform.PayrollRunPostedPayload.Version,
					Visibility = CrossBuy.Models.Platform.BusinessEventVisibility.Confidential,
					DedupKey = $"JournalEntry.PayrollPosted:{entry!.ID}",
					CompanyIdOverride = companyId,
					Payload = new CrossBuy.Models.Platform.PayrollRunPostedPayload
					{
						Period = $"{year:D4}-{month:D2}", Employees = pre.Employees.Count, TotalGross = pre.TotalGross,
						JournalNumber = entry!.EntryNo, ByEmployeeId = userId,
					},
				});
				await etx.CommitAsync();
			}
			await tx.CommitAsync();
			return (true, null, entry!.ID);
		}

		/// The period's POSTED payroll entry, or null. A reversed entry (Status Reversed) is history: the month can run again.
		private Task<CrossBuy.Models.Context.Accounting.JournalEntry?> PostedPayrollEntryAsync(int companyId, int year, int month)
		{
			var src = SourceIdFor(year, month);
			return _context.JournalEntries.AsNoTracking()
				.FirstOrDefaultAsync(e => e.CompanyID == companyId && e.SourceType == "Payroll" && e.SourceId == src && e.Status == "Posted");
		}

		/// The company's two payroll policies (AccountingSettings), defaulting to today's behaviour when no row exists.
		private async Task<(string detail, string rerun)> PayrollPolicyAsync(int companyId)
		{
			var s = await _context.AccountingSettings.AsNoTracking().Where(x => x.CompanyID == companyId)
				.Select(x => new { x.PayrollPostingDetail, x.PayrollRerunAfterReversal }).FirstOrDefaultAsync();
			return (s?.PayrollPostingDetail ?? Models.Context.Accounting.AccountingSettings.PayrollGrouped, s?.PayrollRerunAfterReversal ?? Models.Context.Accounting.AccountingSettings.PayrollRerunAllowed);
		}

		/// The month's payroll entry was reversed (and none is posted now: the caller checks that first).
		private Task<bool> PayrollReversedAsync(int companyId, int year, int month)
		{
			var src = SourceIdFor(year, month);
			return _context.JournalEntries.AsNoTracking().AnyAsync(e => e.CompanyID == companyId && e.SourceType == "Payroll" && e.SourceId == src && e.Status == "Reversed");
		}

		// GAPS section 8 P0-3: reverse a posted payroll month. Reverse, never delete: the entry is reversed through
		// JournalEntryService.ReverseAsync, and the run's payslips and loan deductions are MARKED reversed and kept. One
		// transaction, under the same per-month lock as the post. Refused once the month's net pay was disbursed or its tax or
		// insurance remitted: those entries would be left paying a liability that no longer exists, so they go first.
		public async Task<(bool ok, string? error, int? reversalId)> ReversePayrollRunAsync(int companyId, int year, int month, string? reason, int? userId)
		{
			if (string.IsNullOrWhiteSpace(reason)) return (false, L["Write the reason for the reversal"].Value, null);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);
			if (!await PayrollLockAsync(companyId, year, month)) return (false, L["Another payroll action on this month is running. Try again in a moment."].Value, null);
			var entry = await PostedPayrollEntryAsync(companyId, year, month);
			if (entry == null) return (false, L["This month has no posted payroll to reverse"].Value, null);
			var src = SourceIdFor(year, month);
			if (await _context.JournalEntries.AsNoTracking().AnyAsync(e => e.CompanyID == companyId && e.SourceId == src && e.Status == "Posted"
					&& (e.SourceType == "PayrollPay" || e.SourceType == "PayrollRemitTax" || e.SourceType == "PayrollRemitSI")))
				return (false, L["This month's salaries were already paid, or its tax or insurance remitted. Reverse those entries first."].Value, null);

			var (ok, err, reversalId) = await _journals.ReverseAsync(entry.ID, userId, reason.Trim(), null, companyId);
			if (!ok) return (false, err, null);

			var now = DateTime.UtcNow;
			var slips = await _context.Payslips.Where(s => s.CompanyID == companyId && s.Year == year && s.Month == month && s.ReversedAt == null).ToListAsync();
			foreach (var s in slips) { s.ReversedAt = now; s.ReversedByEmployeeId = userId; s.ReversalEntryId = reversalId; }
			var deductions = await _context.EmployeeLoanDeductions.Where(d => d.CompanyID == companyId && d.JournalEntryId == entry.ID && d.ReversedAt == null).ToListAsync();
			foreach (var d in deductions) { d.ReversedAt = now; d.ReversalEntryId = reversalId; }
			await _context.SaveChangesAsync();
			// a loan the reversed run had finished owes again: it is open again
			var loanIds = deductions.Select(d => d.LoanID).Distinct().ToList();
			if (loanIds.Count > 0)
			{
				foreach (var l in await _context.EmployeeLoans.Where(l => loanIds.Contains(l.ID) && l.CompanyID == companyId && l.Status == "Settled").ToListAsync())
					l.Status = "Active";
				await _context.SaveChangesAsync();
			}
			await tx.CommitAsync();
			return (true, null, reversalId);
		}

		/// One payroll writer per company and month: an exclusive app lock owned by the CALLER's transaction, so it is held
		/// until that transaction commits or rolls back. sp_getapplock does not throw on a timeout, it returns a negative
		/// code, so the code is read and a timeout refuses instead of posting unlocked.
		private async Task<bool> PayrollLockAsync(int companyId, int year, int month)
		{
			var resource = "payroll:" + companyId + ":" + SourceIdFor(year, month);
			var code = await _context.Database.SqlQuery<int>(
				$"DECLARE @r int; EXEC @r = sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000; SELECT @r AS [Value]")
				.ToListAsync();
			return code.Count == 1 && code[0] >= 0;
		}

		// ---------------- HR-4: payroll disbursement & statutory remittance ----------------
		// resolve the payable control accounts from the Payroll posting rules
		private async Task<(int? net, int? tax, int? si)> PayrollLiabilityAccountsAsync(int companyId)
		{
			var rules = await _context.PostingRules.AsNoTracking()
				.Where(r => r.CompanyID == companyId && r.SourceType == "Payroll").ToListAsync();
			int? Cr(string c) => rules.FirstOrDefault(r => r.ComponentCode == c)?.CreditAccountId;
			return (Cr("NetPay"), Cr("IncomeTax"), Cr("SocialInsPayable"));
		}

		// sum the credits posted to a given account by the period's payroll entry (the amount actually accrued)
		private async Task<decimal> AccruedAsync(int companyId, int periodSrc, int? accId)
		{
			if (accId == null) return 0m;
			var je = await _context.JournalEntries.AsNoTracking()
				.FirstOrDefaultAsync(e => e.CompanyID == companyId && e.SourceType == "Payroll" && e.SourceId == periodSrc && e.Status == "Posted");
			if (je == null) return 0m;
			// posted lines are already at the currency's precision, so their sum needs no rounding
			return await _context.JournalEntryLines.AsNoTracking()
				.Where(l => l.JournalEntryId == je.ID && l.AccountId == accId.Value).SumAsync(l => l.Credit);
		}

		private async Task<bool> SettlementExistsAsync(int companyId, string sourceType, int periodSrc) =>
			await _context.JournalEntries.AsNoTracking()
				.AnyAsync(e => e.CompanyID == companyId && e.SourceType == sourceType && e.SourceId == periodSrc && e.Status == "Posted");

		public async Task<PayrollDisbursementView> GetDisbursementViewAsync(int companyId, int year, int month)
		{
			var src = SourceIdFor(year, month);
			var v = new PayrollDisbursementView { Year = year, Month = month };
			var je = await _context.JournalEntries.AsNoTracking()
				.FirstOrDefaultAsync(e => e.CompanyID == companyId && e.SourceType == "Payroll" && e.SourceId == src && e.Status == "Posted");
			if (je == null) return v;
			v.HasPayroll = true;
			var (net, tax, si) = await PayrollLiabilityAccountsAsync(companyId);
			v.Net = await AccruedAsync(companyId, src, net);
			v.Tax = await AccruedAsync(companyId, src, tax);
			v.Si = await AccruedAsync(companyId, src, si);
			v.Disbursed = await SettlementExistsAsync(companyId, "PayrollPay", src);
			v.TaxRemitted = await SettlementExistsAsync(companyId, "PayrollRemitTax", src);
			v.SiRemitted = await SettlementExistsAsync(companyId, "PayrollRemitSI", src);
			return v;
		}

		public async Task<(bool ok, string? error)> DisbursePayrollAsync(int companyId, int year, int month, int payFromGlAccountId, DateTime date, int? userId)
		{
			var src = SourceIdFor(year, month);
			if (await SettlementExistsAsync(companyId, "PayrollPay", src)) return (false, "Payroll for this period has already been paid");
			var (netAcc, _, _) = await PayrollLiabilityAccountsAsync(companyId);
			var net = await AccruedAsync(companyId, src, netAcc);
			if (netAcc == null) return (false, "The salaries-payable account is not defined in the posting rules");
			if (net <= 0) return (false, "There is no net payroll payable for this period (has the payroll entry been posted?)");
			if (payFromGlAccountId == netAcc.Value) return (false, "Invalid payment account");
			var (ok, err, _) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = date.Date, JournalType = "Auto", SourceType = "PayrollPay", SourceId = src,
				Description = $"صرف صافي رواتب شهر {month}/{year}", DescriptionEn = $"Payroll disbursement {month}/{year}",
				Lines = new List<JournalLineInput>
				{
					new() { AccountId = netAcc.Value, Debit = net, Credit = 0, Description = "تصفية الرواتب المستحقة" },
					new() { AccountId = payFromGlAccountId, Debit = 0, Credit = net, Description = "Payment from bank/cash" },
				},
			}, userId);
			return (ok, err);
		}

		public async Task<(bool ok, string? error)> RemitStatutoryAsync(int companyId, int year, int month, string component, int payFromGlAccountId, DateTime date, int? userId)
		{
			var src = SourceIdFor(year, month);
			var (_, taxAcc, siAcc) = await PayrollLiabilityAccountsAsync(companyId);
			bool isTax = string.Equals(component, "Tax", StringComparison.OrdinalIgnoreCase);
			var sourceType = isTax ? "PayrollRemitTax" : "PayrollRemitSI";
			var liabAcc = isTax ? taxAcc : siAcc;
			var label = isTax ? "ضريبة كسب العمل" : "التأمينات الاجتماعية";
			if (await SettlementExistsAsync(companyId, sourceType, src)) return (false, $"{label} for this period has already been remitted");
			if (liabAcc == null) return (false, "The liability account is not defined in the posting rules");
			var amount = await AccruedAsync(companyId, src, liabAcc);
			if (amount <= 0) return (false, $"There is no {label} payable for this period");
			if (payFromGlAccountId == liabAcc.Value) return (false, "Invalid payment account");
			var (ok, err, _) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = date.Date, JournalType = "Auto", SourceType = sourceType, SourceId = src,
				Description = $"توريد {label} عن شهر {month}/{year}", DescriptionEn = $"Statutory remittance ({component}) {month}/{year}",
				Lines = new List<JournalLineInput>
				{
					new() { AccountId = liabAcc.Value, Debit = amount, Credit = 0, Description = $"تصفية {label} المستحقة" },
					new() { AccountId = payFromGlAccountId, Debit = 0, Credit = amount, Description = "Settlement from bank/cash" },
				},
			}, userId);
			return (ok, err);
		}
	}
}
