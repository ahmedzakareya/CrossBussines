using System.Globalization;
using System.Text.Json;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ACCOUNTING PHASE 1 (item 2): Zakat, NLST and KFAS on a company's yearly profit.
	//
	// WHAT IS COMPUTED. The profit of the fiscal year is read from the ledger: revenue less expense over the year's
	// posted entries, without the year-end closing entry, and WITHOUT the levy expense accounts and the board's
	// remuneration account, because every published base is measured before them (research §5). The accountant then
	// types the deductions that apply (dividends and associates' profits already subject to the same levy, the foreign
	// shareholders' share for NLST, losses brought forward and the statutory reserve for KFAS, anything else), and the
	// credits for levies paid by consolidated subsidiaries. Base = profit − deductions, never below zero; levy = base ×
	// rate, less the credits, never below zero.
	//
	// NOTHING IN THIS FILE FIXES A RATE. Rates, switches, accounts and due dates are rows (KwLevyRules) edited on the
	// settings screen. Defaults() only fills the form the first time, from the published sources listed beside each
	// default, and the screen says they were not reviewed by an accountant until a reviewer is recorded. Changing a rule
	// after a review clears the review, so the mark comes back by itself.
	//
	// POSTING. One accrual per levy and year: Dr the levy expense, Cr the levy payable, dated the year's last day, through
	// IJournalEntryService and the approval threshold like any manual journal. A correction reverses the computation and
	// its entry (ReverseAsync) and computes again; nothing is deleted.

	public sealed record KwLevyRefusal(string? Field, string Message, params object[] Args);

	/// What the accountant types on the calculation screen. Every figure is zero or more; ReserveOverride replaces the
	/// computed statutory reserve (e.g. 0 once the reserve passed half the capital and the general assembly stopped it).
	public sealed record KwLevyInputs
	{
		public decimal Dividends { get; init; }
		public decimal AssociateProfits { get; init; }
		public decimal ForeignShare { get; init; }
		public decimal OtherDeductions { get; init; }
		public decimal LossesBroughtForward { get; init; }
		public decimal? ReserveOverride { get; init; }
		public decimal SubsidiaryCredits { get; init; }
		public string? Note { get; init; }
	}

	public sealed record KwLevyWorking(decimal Profit, decimal Reserve, decimal Losses, decimal Deductions, decimal Base, decimal RatePct,
		decimal Gross, decimal Credits, decimal Amount, DateTime DueDate);

	public sealed record KwLevyRuleView(KwLevyRule Rule, bool Saved);

	public sealed record KwLevySettingsPage(KwLevySetting Setting, IReadOnlyList<KwLevyRuleView> Rules, bool Reviewed);

	public sealed record KwLevyRuleInput
	{
		public string LevyCode { get; init; } = "";
		public bool IsApplicable { get; init; }
		public decimal? RatePct { get; init; }
		public int? ExpenseAccountId { get; init; }
		public int? PayableAccountId { get; init; }
		public bool DeductStatutoryReserve { get; init; }
		public decimal? StatutoryReservePct { get; init; }
		public bool OffsetLossesBroughtForward { get; init; }
		public int? DueMonths { get; init; }
		public int? DueDay { get; init; }
		public string? Sources { get; init; }
	}

	public sealed record KwLevySettingsInput
	{
		public int? BoardRemunerationAccountId { get; init; }
		public string? ReviewedByName { get; init; }
		public bool ConfirmReview { get; init; }
		public IReadOnlyList<KwLevyRuleInput> Rules { get; init; } = Array.Empty<KwLevyRuleInput>();
	}

	/// The result of saving the settings: the refusals (field = "<levy>.<field>" or a settings field), and whether an
	/// earlier review was cleared because a rule changed.
	public sealed record KwLevySaveResult(IReadOnlyList<KwLevyRefusal> Refusals, bool ReviewCleared);

	public sealed record KwLevyPreview(KwLevyRefusal? Refusal, IReadOnlyList<KwLevyRefusal> InputRefusals, KwLevyWorking? Working, FiscalYear? Year, KwLevyRule? Rule);

	public sealed record KwLevyPostResult(KwLevyRefusal? Refusal, IReadOnlyList<KwLevyRefusal> InputRefusals, int? ComputationId, int? EntryId, bool Posted);

	public sealed record KwLevyListRow(int Id, string LevyCode, int FiscalYearId, string YearName, decimal Profit, decimal Deductions, decimal Base,
		decimal RatePct, decimal Credits, decimal Amount, DateTime DueDate, string Status, int? JournalEntryId, string? EntryNo, string? EntryStatus, DateTime CreatedAt);

	public interface IKwLevyService
	{
		Task<KwLevySettingsPage> GetSettingsAsync(int companyId, CancellationToken ct = default);
		Task<KwLevySaveResult> SaveSettingsAsync(int companyId, KwLevySettingsInput input, int? employeeId, CancellationToken ct = default);
		Task<KwLevyPreview> PreviewAsync(int companyId, string? levyCode, int? fiscalYearId, KwLevyInputs inputs, CancellationToken ct = default);
		Task<KwLevyPostResult> PostAsync(int companyId, string? levyCode, int? fiscalYearId, KwLevyInputs inputs, int? employeeId, CancellationToken ct = default);
		Task<KwLevyRefusal?> ReverseAsync(int companyId, int id, int? employeeId, CancellationToken ct = default);
		Task<(int Total, List<KwLevyListRow> Rows)> ListAsync(int companyId, int? fiscalYearId, string? levyCode, int page, int size, CancellationToken ct = default);
	}

	public sealed class KwLevyService : IKwLevyService
	{
		public const int SourcesMax = 2000;
		public const int ReviewerMax = 200;
		public const int NoteMax = 400;
		public const int RateDecimals = 4;

		// ---- messages (resource keys) ----
		public const string MsgUnknownLevy = "Choose the levy";
		public const string MsgYearMissing = "Choose the fiscal year";
		public const string MsgYearNotFound = "The fiscal year was not found";
		public const string MsgNotApplicable = "This levy is switched off in the levy settings";
		public const string MsgAccountsMissing = "Set the expense and payable accounts of this levy in the levy settings first";
		public const string MsgAccountNotFound = "The account was not found";
		public const string MsgAccountHeading = "This is a heading account and does not accept postings";
		public const string MsgAccountInactive = "This account is inactive";
		public const string MsgExpenseType = "The levy expense account must be an expense account";
		public const string MsgPayableType = "The levy payable account must be a liability account";
		public const string MsgBoardType = "The board remuneration account must be an expense account";
		public const string MsgSameAccounts = "The expense and payable accounts must be different";
		public const string MsgRateRange = "The rate must be between 0 and 100";
		public const string MsgRateDecimals = "The rate has more than {0} decimal places";
		public const string MsgReserveRange = "The statutory reserve rate must be between 0 and 100";
		public const string MsgDueMonthsRange = "The months after year end must be between 0 and 24";
		public const string MsgDueDayRange = "The day of the month must be between 1 and 31";
		public const string MsgSourcesTooLong = "The sources text is longer than {0} characters";
		public const string MsgReviewerMissing = "Enter the name of the accountant who reviewed the rules";
		public const string MsgReviewerTooLong = "The name is longer than {0} characters";
		public const string MsgNegative = "Enter zero or more";
		public const string MsgDecimals = "The amount has more than {0} decimal places";
		public const string MsgNoteTooLong = "The note is longer than {0} characters";
		public const string MsgAlreadyComputed = "This levy was already computed for this year: reverse that computation first";
		public const string MsgJournalFailed = "The journal could not be saved: {0}";
		public const string MsgNotFound = "The computation was not found";
		public const string MsgAlreadyReversed = "This computation is already reversed";
		public const string MsgAwaitsApproval = "Its journal is a draft awaiting approval: approve or cancel it on the journal screen first";
		public const string MsgReverseFailed = "The journal could not be reversed: {0}";
		public const string MsgEntryText = "{0} for the fiscal year {1}";
		public const string MsgReverseReason = "Levy computation reversed";

		public static readonly IReadOnlyList<string> AllMessages = new[]
		{
			MsgUnknownLevy, MsgYearMissing, MsgYearNotFound, MsgNotApplicable, MsgAccountsMissing, MsgAccountNotFound, MsgAccountHeading,
			MsgAccountInactive, MsgExpenseType, MsgPayableType, MsgBoardType, MsgSameAccounts, MsgRateRange, MsgRateDecimals, MsgReserveRange,
			MsgDueMonthsRange, MsgDueDayRange, MsgSourcesTooLong, MsgReviewerMissing, MsgReviewerTooLong, MsgNegative, MsgDecimals,
			MsgNoteTooLong, MsgAlreadyComputed, MsgJournalFailed, MsgNotFound, MsgAlreadyReversed, MsgAwaitsApproval, MsgReverseFailed,
			MsgEntryText, MsgReverseReason,
		};

		/// The English name of each levy (a resource key; the screens translate it).
		public static string LevyName(string code) => code switch
		{
			KwLevyCodes.Zakat => "Zakat",
			KwLevyCodes.Nlst => "National Labour Support Tax",
			KwLevyCodes.Kfas => "KFAS contribution",
			_ => code,
		};

		private readonly CrossDbContext _db;
		private readonly IJournalEntryService _journals;
		private readonly ICurrencyRounding _rounding;

		public KwLevyService(CrossDbContext db, IJournalEntryService journals, ICurrencyRounding rounding)
		{ _db = db; _journals = journals; _rounding = rounding; }

		// ================================================================ defaults (pure)

		/// The form's first values, from the published sources (C:\CrossBuy\ACCOUNTING-KW-LEVIES-RESEARCH.md). Every levy
		/// starts SWITCHED OFF: whether a company is subject depends on its legal form and listing, which only the
		/// company knows. No account is guessed.
		public static KwLevyRule Defaults(int companyId, string code) => code switch
		{
			KwLevyCodes.Zakat => new KwLevyRule
			{
				CompanyID = companyId, LevyCode = code, RatePct = 1m, DueMonths = 4, DueDay = 15, StatutoryReservePct = 10m,
				Sources = "Rate 1% of net profit: Law No. 46 of 2006, Art. 1 (Ministry of Finance). Applies to Kuwaiti public and closed shareholding companies. "
					+ "Base before board remuneration, KFAS, zakat and NLST, less dividends and associates' profits already subject to zakat; no loss carry-forward: RSM Kuwait, Zakat law and practices. "
					+ "Due on the 15th day of the 4th month after year end: RSM Kuwait.",
			},
			KwLevyCodes.Nlst => new KwLevyRule
			{
				CompanyID = companyId, LevyCode = code, RatePct = 2.5m, DueMonths = 4, DueDay = 15, StatutoryReservePct = 10m,
				Sources = "Rate 2.5% of net profit of Kuwaiti companies listed on Boursa Kuwait: Law No. 19 of 2000, Art. 12 (Ministry of Finance). "
					+ "Base before board remuneration, KFAS, zakat and NLST, less dividends and associates' profits already subject to NLST, excluding foreign corporate shareholders' share; no loss carry-forward: RSM Kuwait; KPMG Kuwait Tax Guide 2026. "
					+ "Due on the 15th day of the 4th month after year end: RSM Kuwait.",
			},
			KwLevyCodes.Kfas => new KwLevyRule
			{
				CompanyID = companyId, LevyCode = code, RatePct = 1m, DueMonths = 4, DueDay = 15, StatutoryReservePct = 10m,
				DeductStatutoryReserve = true, OffsetLossesBroughtForward = true,
				Sources = "Rate 1% of profit after the statutory reserve transfer and after losses brought forward: PwC Worldwide Tax Summaries, Kuwait; Deloitte Kuwait Highlights 2026. "
					+ "Statutory reserve at least 10% of net profit, may stop once it exceeds half the capital: Companies Law No. 1 of 2016, Art. 222. "
					+ "No statutory due date was found: set the months and day to the company's practice.",
			},
			_ => throw new ArgumentOutOfRangeException(nameof(code)),
		};

		// ================================================================ the working (pure)

		/// The due date: the day <paramref name="dueDay"/> of the month that is <paramref name="dueMonths"/> months after
		/// the year end, or that month's last day when it is shorter (31 → 30 April).
		public static DateTime DueDate(DateTime yearEnd, int dueMonths, int dueDay)
		{
			var month = new DateTime(yearEnd.Year, yearEnd.Month, 1).AddMonths(dueMonths);
			return month.AddDays(Math.Min(dueDay, DateTime.DaysInMonth(month.Year, month.Month)) - 1);
		}

		public static KwLevyWorking Compute(KwLevyRule rule, decimal profit, KwLevyInputs i, DateTime yearEnd, int dp)
		{
			decimal R(decimal v) => Math.Round(v, dp, MidpointRounding.AwayFromZero);
			var reserve = rule.DeductStatutoryReserve ? (i.ReserveOverride ?? R(Math.Max(profit, 0m) * rule.StatutoryReservePct / 100m)) : 0m;
			var losses = rule.OffsetLossesBroughtForward ? i.LossesBroughtForward : 0m;
			var deductions = R(i.Dividends + i.AssociateProfits + i.ForeignShare + i.OtherDeductions + reserve + losses);
			var bas = Math.Max(0m, R(profit - deductions));
			var gross = R(bas * rule.RatePct / 100m);
			var credits = Math.Min(R(i.SubsidiaryCredits), gross);
			return new KwLevyWorking(R(profit), reserve, losses, deductions, bas, rule.RatePct, gross, credits, gross - credits,
				DueDate(yearEnd, rule.DueMonths, rule.DueDay));
		}

		/// The typed figures that cannot be used: below zero, too many decimals, a note too long.
		public static List<KwLevyRefusal> CheckInputs(KwLevyInputs i, int dp)
		{
			var list = new List<KwLevyRefusal>();
			void Check(string field, decimal? v)
			{
				if (v is not decimal d) return;
				if (d < 0) list.Add(new(field, MsgNegative));
				else if (Math.Round(d, dp) != d) list.Add(new(field, MsgDecimals, dp));
			}
			Check("dividends", i.Dividends); Check("associateProfits", i.AssociateProfits); Check("foreignShare", i.ForeignShare);
			Check("otherDeductions", i.OtherDeductions); Check("lossesBroughtForward", i.LossesBroughtForward);
			Check("reserveOverride", i.ReserveOverride); Check("subsidiaryCredits", i.SubsidiaryCredits);
			if ((i.Note?.Trim().Length ?? 0) > NoteMax) list.Add(new("note", MsgNoteTooLong, NoteMax));
			return list;
		}

		/// The rule values that cannot be saved, with field = "<levy>.<field>".
		public static List<KwLevyRefusal> CheckRule(KwLevyRuleInput r)
		{
			var list = new List<KwLevyRefusal>();
			string F(string f) => r.LevyCode + "." + f;
			if (r.RatePct is not decimal rate || rate < 0 || rate > 100) list.Add(new(F("ratePct"), MsgRateRange));
			else if (Math.Round(rate, RateDecimals) != rate) list.Add(new(F("ratePct"), MsgRateDecimals, RateDecimals));
			if (r.StatutoryReservePct is not decimal res || res < 0 || res > 100) list.Add(new(F("statutoryReservePct"), MsgReserveRange));
			else if (Math.Round(res, RateDecimals) != res) list.Add(new(F("statutoryReservePct"), MsgRateDecimals, RateDecimals));
			if (r.DueMonths is not int m || m < 0 || m > 24) list.Add(new(F("dueMonths"), MsgDueMonthsRange));
			if (r.DueDay is not int d || d < 1 || d > 31) list.Add(new(F("dueDay"), MsgDueDayRange));
			if ((r.Sources?.Trim().Length ?? 0) > SourcesMax) list.Add(new(F("sources"), MsgSourcesTooLong, SourcesMax));
			if (r.ExpenseAccountId != null && r.ExpenseAccountId == r.PayableAccountId) list.Add(new(F("payableAccountId"), MsgSameAccounts));
			if (r.IsApplicable && r.ExpenseAccountId == null) list.Add(new(F("expenseAccountId"), MsgAccountsMissing));
			if (r.IsApplicable && r.PayableAccountId == null) list.Add(new(F("payableAccountId"), MsgAccountsMissing));
			return list;
		}

		/// Whether saving <paramref name="input"/> over <paramref name="rule"/> changes anything a computation uses.
		public static bool Changes(KwLevyRule rule, KwLevyRuleInput input) =>
			rule.IsApplicable != input.IsApplicable || rule.RatePct != input.RatePct || rule.ExpenseAccountId != input.ExpenseAccountId
			|| rule.PayableAccountId != input.PayableAccountId || rule.DeductStatutoryReserve != input.DeductStatutoryReserve
			|| rule.StatutoryReservePct != input.StatutoryReservePct || rule.OffsetLossesBroughtForward != input.OffsetLossesBroughtForward
			|| rule.DueMonths != input.DueMonths || rule.DueDay != input.DueDay;

		// ================================================================ queries

		internal IQueryable<KwLevyRule> RulesQuery(int companyId) => _db.KwLevyRules.Where(r => r.CompanyID == companyId);

		/// The lines that make up the year's profit: revenue and expense lines of posted entries (a reversed entry and its
		/// mirror both count, so they cancel), without the closing entry and without <paramref name="excluded"/> accounts.
		/// Each line gives credit − debit, so the sum is revenue − expense.
		internal IQueryable<decimal> ProfitLinesQuery(int companyId, DateTime start, DateTime end, List<int> excluded)
		{
			var since = start.Date;
			var until = end.Date.AddDays(1);
			return from l in _db.JournalEntryLines.AsNoTracking()
				   join e in _db.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
				   join a in _db.Accounts.AsNoTracking() on l.AccountId equals a.ID
				   join t in _db.AccountTypes.AsNoTracking() on a.AccountTypeId equals t.ID
				   where e.CompanyID == companyId && (e.Status == "Posted" || e.Status == "Reversed") && e.JournalType != "Closing"
						 && e.EntryDate >= since && e.EntryDate < until && (t.Code == "REV" || t.Code == "EXP")
						 && !excluded.Contains(l.AccountId)
				   select l.Credit - l.Debit;
		}

		internal IQueryable<KwLevyListRow> ListQuery(int companyId, int? fiscalYearId, string? levyCode) =>
			from c in _db.KwLevyComputations.AsNoTracking()
			where c.CompanyID == companyId && (fiscalYearId == null || c.FiscalYearId == fiscalYearId) && (levyCode == null || c.LevyCode == levyCode)
			join y in _db.FiscalYears.AsNoTracking() on c.FiscalYearId equals y.ID
			join e in _db.JournalEntries.AsNoTracking() on c.JournalEntryId equals (int?)e.ID into ej
			from e in ej.DefaultIfEmpty()
			orderby c.ID descending
			select new KwLevyListRow(c.ID, c.LevyCode, c.FiscalYearId, y.Name, c.ProfitBeforeLevies, c.Deductions, c.Base, c.RatePct, c.Credits,
				c.Amount, c.DueDate, c.Status, c.JournalEntryId, e != null ? e.EntryNo : null, e != null ? e.Status : null, c.CreatedAt);

		private async Task<(KwLevyRefusal? Refusal, string? Type)> AccountAsync(int companyId, int? id, string field, CancellationToken ct)
		{
			if (id is not int aid) return (null, null);
			var a = await (from x in _db.Accounts.AsNoTracking()
						   where x.ID == aid && x.CompanyID == companyId
						   join t in _db.AccountTypes.AsNoTracking() on x.AccountTypeId equals t.ID
						   select new { x.IsPostable, x.IsActive, t.Code }).FirstOrDefaultAsync(ct);
			if (a == null) return (new(field, MsgAccountNotFound), null);
			if (!a.IsPostable) return (new(field, MsgAccountHeading), null);
			if (!a.IsActive) return (new(field, MsgAccountInactive), null);
			return (null, a.Code);
		}

		// ================================================================ settings

		public async Task<KwLevySettingsPage> GetSettingsAsync(int companyId, CancellationToken ct = default)
		{
			var setting = await _db.KwLevySettings.AsNoTracking().FirstOrDefaultAsync(s => s.CompanyID == companyId, ct)
				?? new KwLevySetting { CompanyID = companyId };
			var saved = await RulesQuery(companyId).AsNoTracking().ToListAsync(ct);
			var rules = KwLevyCodes.All.Select(code => saved.FirstOrDefault(r => r.LevyCode == code) is KwLevyRule r
				? new KwLevyRuleView(r, true) : new KwLevyRuleView(Defaults(companyId, code), false)).ToList();
			return new KwLevySettingsPage(setting, rules, setting.ReviewedAt != null);
		}

		public async Task<KwLevySaveResult> SaveSettingsAsync(int companyId, KwLevySettingsInput input, int? employeeId, CancellationToken ct = default)
		{
			var refusals = new List<KwLevyRefusal>();
			var (boardRefusal, boardType) = await AccountAsync(companyId, input.BoardRemunerationAccountId, "boardRemunerationAccountId", ct);
			if (boardRefusal != null) refusals.Add(boardRefusal);
			else if (boardType != null && boardType != "EXP") refusals.Add(new("boardRemunerationAccountId", MsgBoardType));
			var reviewer = input.ReviewedByName?.Trim();
			if (input.ConfirmReview && string.IsNullOrEmpty(reviewer)) refusals.Add(new("reviewedByName", MsgReviewerMissing));
			if ((reviewer?.Length ?? 0) > ReviewerMax) refusals.Add(new("reviewedByName", MsgReviewerTooLong, ReviewerMax));

			foreach (var code in KwLevyCodes.All)
			{
				var r = input.Rules.FirstOrDefault(x => x.LevyCode == code) ?? new KwLevyRuleInput { LevyCode = code };
				refusals.AddRange(CheckRule(r));
				var (er, et) = await AccountAsync(companyId, r.ExpenseAccountId, code + ".expenseAccountId", ct);
				if (er != null) refusals.Add(er); else if (et != null && et != "EXP") refusals.Add(new(code + ".expenseAccountId", MsgExpenseType));
				var (pr, pt) = await AccountAsync(companyId, r.PayableAccountId, code + ".payableAccountId", ct);
				if (pr != null) refusals.Add(pr); else if (pt != null && pt != "LIAB") refusals.Add(new(code + ".payableAccountId", MsgPayableType));
			}
			if (refusals.Count > 0) return new(refusals, false);

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var now = DateTime.UtcNow;
			var setting = await _db.KwLevySettings.FirstOrDefaultAsync(s => s.CompanyID == companyId, ct);
			if (setting == null) { setting = new KwLevySetting { CompanyID = companyId }; _db.KwLevySettings.Add(setting); }
			bool changed = setting.BoardRemunerationAccountId != input.BoardRemunerationAccountId;
			setting.BoardRemunerationAccountId = input.BoardRemunerationAccountId;

			var saved = await RulesQuery(companyId).ToListAsync(ct);
			foreach (var code in KwLevyCodes.All)
			{
				var r = input.Rules.FirstOrDefault(x => x.LevyCode == code)!;
				var rule = saved.FirstOrDefault(x => x.LevyCode == code);
				if (rule == null) { rule = new KwLevyRule { CompanyID = companyId, LevyCode = code }; _db.KwLevyRules.Add(rule); changed = true; }
				else if (Changes(rule, r)) changed = true;
				rule.IsApplicable = r.IsApplicable; rule.RatePct = r.RatePct!.Value; rule.ExpenseAccountId = r.ExpenseAccountId; rule.PayableAccountId = r.PayableAccountId;
				rule.DeductStatutoryReserve = r.DeductStatutoryReserve; rule.StatutoryReservePct = r.StatutoryReservePct!.Value;
				rule.OffsetLossesBroughtForward = r.OffsetLossesBroughtForward; rule.DueMonths = r.DueMonths!.Value; rule.DueDay = r.DueDay!.Value;
				rule.Sources = string.IsNullOrWhiteSpace(r.Sources) ? null : r.Sources.Trim();
				rule.UpdatedBy = employeeId; rule.UpdatedAt = now;
			}

			// The review vouches for the rules as they stood: a change clears it unless the reviewer confirms again now.
			bool cleared = false;
			if (input.ConfirmReview) { setting.ReviewedByName = reviewer; setting.ReviewedAt = now; }
			else if (setting.ReviewedAt != null && (changed || string.IsNullOrEmpty(reviewer)))
			{ setting.ReviewedByName = null; setting.ReviewedAt = null; cleared = true; }
			setting.UpdatedBy = employeeId; setting.UpdatedAt = now;
			await _db.SaveChangesAsync(ct);
			await tx.CommitAsync();
			return new(Array.Empty<KwLevyRefusal>(), cleared);
		}

		// ================================================================ computing

		private sealed record Ready(KwLevyRule Rule, FiscalYear Year, int Dp, KwLevyWorking Working);

		private async Task<(KwLevyRefusal? Refusal, List<KwLevyRefusal> Inputs, Ready? Ready)> PrepareAsync(int companyId, string? levyCode, int? fiscalYearId, KwLevyInputs inputs, CancellationToken ct)
		{
			var none = new List<KwLevyRefusal>();
			if (levyCode == null || !KwLevyCodes.All.Contains(levyCode)) return (new("levyCode", MsgUnknownLevy), none, null);
			if (fiscalYearId is not int yid) return (new("fiscalYearId", MsgYearMissing), none, null);
			var year = await _db.FiscalYears.AsNoTracking().FirstOrDefaultAsync(y => y.ID == yid && y.CompanyID == companyId, ct);
			if (year == null) return (new("fiscalYearId", MsgYearNotFound), none, null);
			var rule = await RulesQuery(companyId).AsNoTracking().FirstOrDefaultAsync(r => r.LevyCode == levyCode, ct);
			if (rule == null || !rule.IsApplicable) return (new("levyCode", MsgNotApplicable), none, null);
			if (rule.ExpenseAccountId == null || rule.PayableAccountId == null) return (new("levyCode", MsgAccountsMissing), none, null);
			int dp = await _rounding.DecimalsAsync(companyId, null);
			var bad = CheckInputs(inputs, dp);
			if (bad.Count > 0) return (null, bad, null);

			var board = await _db.KwLevySettings.AsNoTracking().Where(s => s.CompanyID == companyId).Select(s => s.BoardRemunerationAccountId).FirstOrDefaultAsync(ct);
			var excluded = await RulesQuery(companyId).AsNoTracking().Where(r => r.ExpenseAccountId != null).Select(r => r.ExpenseAccountId!.Value).ToListAsync(ct);
			if (board is int b) excluded.Add(b);
			var profit = await ProfitLinesQuery(companyId, year.StartDate, year.EndDate, excluded).SumAsync(x => (decimal?)x, ct) ?? 0m;
			return (null, none, new Ready(rule, year, dp, Compute(rule, profit, inputs, year.EndDate, dp)));
		}

		public async Task<KwLevyPreview> PreviewAsync(int companyId, string? levyCode, int? fiscalYearId, KwLevyInputs inputs, CancellationToken ct = default)
		{
			var (refusal, bad, ready) = await PrepareAsync(companyId, levyCode, fiscalYearId, inputs, ct);
			return new(refusal, bad, ready?.Working, ready?.Year, ready?.Rule);
		}

		public async Task<KwLevyPostResult> PostAsync(int companyId, string? levyCode, int? fiscalYearId, KwLevyInputs inputs, int? employeeId, CancellationToken ct = default)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var (refusal, bad, ready) = await PrepareAsync(companyId, levyCode, fiscalYearId, inputs, ct);
			if (ready == null) return new(refusal, bad, null, null, false);
			var (rule, year, _, w) = ready;
			if (await _db.KwLevyComputations.AnyAsync(c => c.CompanyID == companyId && c.LevyCode == rule.LevyCode && c.FiscalYearId == year.ID && c.Status != KwLevyStatuses.Reversed, ct))
				return new(new("levyCode", MsgAlreadyComputed), Array.Empty<KwLevyRefusal>(), null, null, false);
			// the accounts are checked again: they may have been deactivated since the settings were saved
			foreach (var (id, field, type, msg) in new[] { (rule.ExpenseAccountId, "levyCode", "EXP", MsgExpenseType), (rule.PayableAccountId, "levyCode", "LIAB", MsgPayableType) })
			{
				var (ar, at) = await AccountAsync(companyId, id, field, ct);
				if (ar != null) return new(ar, Array.Empty<KwLevyRefusal>(), null, null, false);
				if (at != type) return new(new(field, msg), Array.Empty<KwLevyRefusal>(), null, null, false);
			}

			int? entryId = null;
			bool post = true;
			if (w.Amount > 0)
			{
				var input = new JournalEntryInput
				{
					CompanyID = companyId, EntryDate = year.EndDate.Date, JournalType = "Manual", SourceType = "KwLevy",
					Description = string.Format(CultureInfo.InvariantCulture, MsgEntryText, LevyName(rule.LevyCode), year.Name),
					Lines = new()
					{
						new JournalLineInput { AccountId = rule.ExpenseAccountId!.Value, Debit = w.Amount, Credit = 0m },
						new JournalLineInput { AccountId = rule.PayableAccountId!.Value, Debit = 0m, Credit = w.Amount },
					},
				};
				post = !(await AccountingApproval.DecideJournalAsync(_db, companyId, AccountingApproval.JournalAct.CreateAndPost, w.Amount, employeeId, employeeId, ct)).ForceDraft;
				var (ok, err, entry) = post ? await _journals.CreateAndPostAsync(input, employeeId) : await _journals.CreateDraftAsync(input, employeeId);
				if (!ok || entry == null) { await tx.RollbackAsync(); return new(new(null, MsgJournalFailed, err ?? ""), Array.Empty<KwLevyRefusal>(), null, null, false); }
				entryId = entry.ID;
			}

			var row = new KwLevyComputation
			{
				CompanyID = companyId, LevyCode = rule.LevyCode, FiscalYearId = year.ID, ProfitBeforeLevies = w.Profit, Deductions = w.Deductions,
				Base = w.Base, RatePct = w.RatePct, Credits = w.Credits, Amount = w.Amount, DueDate = w.DueDate,
				Inputs = JsonSerializer.Serialize(new
				{
					inputs.Dividends, inputs.AssociateProfits, inputs.ForeignShare, inputs.OtherDeductions, inputs.LossesBroughtForward,
					inputs.ReserveOverride, inputs.SubsidiaryCredits, Note = inputs.Note?.Trim(), w.Reserve, w.Losses, w.Gross,
					rule.DeductStatutoryReserve, rule.StatutoryReservePct, rule.OffsetLossesBroughtForward,
				}),
				Status = post ? KwLevyStatuses.Posted : KwLevyStatuses.Draft, JournalEntryId = entryId, CreatedBy = employeeId, CreatedAt = DateTime.UtcNow,
			};
			_db.KwLevyComputations.Add(row);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException s && (s.Number == 2601 || s.Number == 2627))
			{ await tx.RollbackAsync(); return new(new("levyCode", MsgAlreadyComputed), Array.Empty<KwLevyRefusal>(), null, null, false); }
			await tx.CommitAsync();
			return new(null, Array.Empty<KwLevyRefusal>(), row.ID, entryId, post);
		}

		public async Task<KwLevyRefusal?> ReverseAsync(int companyId, int id, int? employeeId, CancellationToken ct = default)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var row = await _db.KwLevyComputations.FirstOrDefaultAsync(c => c.ID == id && c.CompanyID == companyId, ct);
			if (row == null) return new(null, MsgNotFound);
			if (row.Status == KwLevyStatuses.Reversed) return new(null, MsgAlreadyReversed);
			if (row.JournalEntryId is int eid)
			{
				var entryStatus = await _db.JournalEntries.AsNoTracking().Where(e => e.ID == eid && e.CompanyID == companyId).Select(e => e.Status).FirstOrDefaultAsync(ct);
				if (entryStatus is "Draft" or "Submitted") return new(null, MsgAwaitsApproval);
				if (entryStatus == "Posted")
				{
					// the journal screen's rule for a reversal: above the threshold only a chief accountant who did not create it
					var decision = await AccountingApproval.DecideForEntryAsync(_db, companyId, eid, AccountingApproval.JournalAct.Reverse, employeeId, ct);
					if (decision is { Allowed: false }) { await tx.RollbackAsync(); return new(null, decision.Refusal ?? MsgReverseFailed, decision.Total); }
					var (ok, err, _) = await _journals.ReverseAsync(eid, employeeId, MsgReverseReason, null, companyId);
					if (!ok) { await tx.RollbackAsync(); return new(null, MsgReverseFailed, err ?? ""); }
				}
				// a draft that was cancelled, or an entry already reversed on the journal screen, leaves nothing to undo
			}
			row.Status = KwLevyStatuses.Reversed; row.ReversedAt = DateTime.UtcNow; row.ReversedBy = employeeId;
			await _db.SaveChangesAsync(ct);
			await tx.CommitAsync();
			return null;
		}

		public async Task<(int Total, List<KwLevyListRow> Rows)> ListAsync(int companyId, int? fiscalYearId, string? levyCode, int page, int size, CancellationToken ct = default)
		{
			var q = ListQuery(companyId, fiscalYearId, levyCode);
			int total = await q.CountAsync(ct);
			var rows = await q.Skip((Math.Max(1, page) - 1) * size).Take(size).ToListAsync(ct);
			return (total, rows);
		}
	}
}
