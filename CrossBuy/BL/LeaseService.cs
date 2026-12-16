using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ACCOUNTING item 22 (ACCOUNTING-GAPS-BRIEF): IFRS 16 leases, lessee side.
	// A lease is created as a Draft with its whole schedule (LeaseMath), activated by one recognition entry, and posted
	// month by month by RunDueAsync. Nothing here writes the ledger itself: every entry is made by JournalEntryService
	// (CreateAndPostAsync, or CreateDraftAsync above the approval threshold), inside ScopedTx with the month's claim, the
	// same pattern as AmortizationService. Every entry carries the lease's branch (item 17).

	public sealed class LeaseForm
	{
		public string? LeaseNo { get; set; }
		public string? Name { get; set; }
		public string? NameEn { get; set; }
		public int? VendorId { get; set; }
		public int? BranchId { get; set; }
		public int? CostCenterId { get; set; }
		public DateTime? StartDate { get; set; }
		public int? TermMonths { get; set; }
		public decimal? PaymentAmount { get; set; }
		public string PaymentTiming { get; set; } = LeaseTimings.Arrears;
		/// Entered as a percentage a year (6 = 6%).
		public decimal? AnnualRatePercent { get; set; }
		public decimal? InitialDirectCosts { get; set; }
		public int? RouAssetAccountId { get; set; }
		public int? RouAccumDepAccountId { get; set; }
		public int? LiabilityAccountId { get; set; }
		public int? InterestAccountId { get; set; }
		public int? DepreciationAccountId { get; set; }
		public int? PaymentAccountId { get; set; }
	}

	public sealed record LeaseRefusal(string? Field, string Message);
	public sealed record LeaseRunFailure(string What, DateTime Date, string Error, decimal Amount = 0m);

	public sealed class LeaseRunResult
	{
		public int Posted { get; set; }
		public int Drafts { get; set; }
		public List<LeaseRunFailure> Failures { get; } = new();
	}

	public sealed class LeaseRow
	{
		public int Id { get; set; }
		public string LeaseNo { get; set; } = "";
		public string Name { get; set; } = "";
		public string? NameEn { get; set; }
		public string? BranchName { get; set; }
		public string? BranchNameEn { get; set; }
		public DateTime StartDate { get; set; }
		public int TermMonths { get; set; }
		public decimal PaymentAmount { get; set; }
		public string Status { get; set; } = "";
		public decimal? InitialLiability { get; set; }
		/// The liability after the last month still in the ledger; the opening liability before any month posts.
		public decimal? LiabilityNow { get; set; }
		public int PostedCount { get; set; }
		public DateTime? NextDate { get; set; }
		public bool IsDue { get; set; }
	}

	public sealed class LeaseLineRow
	{
		public int Id { get; set; }
		public int No { get; set; }
		public DateTime PeriodDate { get; set; }
		public decimal Opening { get; set; }
		public decimal Interest { get; set; }
		public decimal Payment { get; set; }
		public decimal Principal { get; set; }
		public decimal Closing { get; set; }
		public decimal Depreciation { get; set; }
		public string Status { get; set; } = "";
		public int? JournalEntryId { get; set; }
		public string? EntryNo { get; set; }
		public string? EntryStatus { get; set; }
		public string? Error { get; set; }
		public bool IsDue { get; set; }
		public bool EntryReversed => Status == LeaseLineStatuses.Posted && EntryStatus == "Reversed";
	}

	public sealed class LeaseAccountRef
	{
		public int Id { get; set; }
		public string Code { get; set; } = "";
		public string Name { get; set; } = "";
		public string? NameEn { get; set; }
	}

	public sealed class LeaseDetail
	{
		public Lease Lease { get; set; } = new();
		public string? BranchName { get; set; }
		public string? BranchNameEn { get; set; }
		public string? VendorName { get; set; }
		public string? CostCenterName { get; set; }
		public string? RecognitionEntryNo { get; set; }
		public string? RecognitionEntryStatus { get; set; }
		public Dictionary<string, LeaseAccountRef> Accounts { get; set; } = new();
		public int Decimals { get; set; } = 2;
		public List<LeaseLineRow> Lines { get; set; } = new();
		/// The schedule's liability after the last month still in the ledger (the opening liability before any month).
		public decimal ScheduleLiability { get; set; }
		/// The same liability read from the ledger: this lease's posted entries on its liability account, credit - debit.
		public decimal LedgerLiability { get; set; }
		public int PostedCount { get; set; }
		public int DueCount { get; set; }
	}

	public interface ILeaseService
	{
		Task<(LeaseRefusal? Refusal, int? Id)> CreateAsync(int companyId, LeaseForm form, int? userId);
		Task<LeaseRefusal?> ActivateAsync(int companyId, int id, int? userId);
		Task<LeaseRefusal?> CancelAsync(int companyId, int id, int? userId);
		Task<LeaseRunResult> RunDueAsync(int companyId, DateTime asOf, int? userId, int? leaseId = null);
		Task<int> DueCountAsync(int companyId, DateTime asOf);
		Task<(List<LeaseRow> Rows, int Total)> ListAsync(int companyId, string? q, int page, int pageSize, DateTime asOf);
		Task<LeaseDetail?> GetAsync(int companyId, int id, DateTime asOf);
	}

	public class LeaseService : ILeaseService
	{
		public const string SourceType = "Lease";
		public const string JournalType = "Lease";

		private readonly CrossDbContext _db;
		private readonly IJournalEntryService _journals;
		private readonly ICurrencyRounding? _rounding;
		public LeaseService(CrossDbContext db, IJournalEntryService journals, ICurrencyRounding? rounding = null)
		{ _db = db; _journals = journals; _rounding = rounding; }

		private async Task<int> DecimalsAsync(int companyId) => _rounding == null ? 2 : await _rounding.DecimalsAsync(companyId, null);

		/// <summary>The refusal for a cash or bank account on the right-of-use asset or its accumulated depreciation; null otherwise.</summary>
		public static string? CashRefusal(string field, bool isCash)
			=> isCash && field is "rouAssetAccountId" or "rouAccumDepAccountId" ? CashAccounts.Refusal : null;

		/// <summary>The first field (in form order) whose account an earlier field already uses; null when all six differ.</summary>
		public static string? RepeatedAccountField(IReadOnlyDictionary<string, int> picked)
		{
			var seen = new HashSet<int>();
			foreach (var field in SideTypes.Keys)
				if (picked.TryGetValue(field, out var id) && !seen.Add(id)) return field;
			return null;
		}

		/// The account type code each side must have. The payment side may be cash/bank (an asset) or a payable (a liability).
		public static readonly IReadOnlyDictionary<string, string[]> SideTypes = new Dictionary<string, string[]>
		{
			["rouAssetAccountId"] = new[] { "ASSET" },
			["rouAccumDepAccountId"] = new[] { "ASSET" },
			["liabilityAccountId"] = new[] { "LIAB" },
			["interestAccountId"] = new[] { "EXP" },
			["depreciationAccountId"] = new[] { "EXP" },
			["paymentAccountId"] = new[] { "ASSET", "LIAB" },
		};

		private static string SideMessage(string field) => field switch
		{
			"rouAssetAccountId" => "The right-of-use asset sits on an asset account",
			"rouAccumDepAccountId" => "Accumulated depreciation of the right-of-use asset sits on an asset account",
			"liabilityAccountId" => "The lease liability sits on a liability account",
			"interestAccountId" => "Lease interest is an expense account",
			"depreciationAccountId" => "Depreciation of the right-of-use asset is an expense account",
			_ => "The payment account is a cash or bank account, or a payable",
		};

		// ------------------------------------------------------------------ create / activate / cancel

		public async Task<(LeaseRefusal? Refusal, int? Id)> CreateAsync(int companyId, LeaseForm f, int? userId)
		{
			if (string.IsNullOrWhiteSpace(f.Name)) return (new("name", "The name is required"), null);
			if (f.StartDate == null) return (new("startDate", "The start date is required"), null);
			if (f.TermMonths is not int term || term < LeaseMath.MinTermMonths || term > 600)
				return (new("termMonths", "A lease runs 13 to 600 months: 12 months or less is a short-term lease, kept off the balance sheet (use a prepaid schedule)"), null);
			var dp = await DecimalsAsync(companyId);
			if (f.PaymentAmount is not decimal pay || pay <= 0) return (new("paymentAmount", "Enter a payment greater than zero"), null);
			if (Math.Round(pay, dp) != pay) return (new("paymentAmount", "The amount has more decimals than the currency allows"), null);
			if (!LeaseTimings.IsKnown(f.PaymentTiming)) return (new("paymentTiming", "Choose when the payment falls: end or start of the month"), null);
			if (f.AnnualRatePercent is not decimal pct || pct < 0 || pct >= 100) return (new("annualRatePercent", "Enter the annual rate as a percentage from 0 to below 100"), null);
			var rate = Math.Round(pct / 100m, 6);
			if (rate * 100m != pct) return (new("annualRatePercent", "The rate takes at most four decimals"), null);
			var idc = f.InitialDirectCosts ?? 0m;
			if (idc < 0) return (new("initialDirectCosts", "Initial direct costs cannot be negative"), null);
			if (Math.Round(idc, dp) != idc) return (new("initialDirectCosts", "The amount has more decimals than the currency allows"), null);

			var picked = new Dictionary<string, (int Id, string Type, bool RequireCostCenter, bool RequireProject)>();
			foreach (var (field, id) in new (string, int?)[]
			{
				("rouAssetAccountId", f.RouAssetAccountId), ("rouAccumDepAccountId", f.RouAccumDepAccountId), ("liabilityAccountId", f.LiabilityAccountId),
				("interestAccountId", f.InterestAccountId), ("depreciationAccountId", f.DepreciationAccountId), ("paymentAccountId", f.PaymentAccountId),
			})
			{
				var a = await AccountAsync(companyId, id);
				if (a == null) return (new(field, "Pick a postable account"), null);
				if (!SideTypes[field].Contains(a.Value.Type)) return (new(field, SideMessage(field)), null);
				if (a.Value.RequireProject) return (new(field, "This account requires a project, which a lease does not carry — choose another account"), null);
				picked[field] = a.Value;
			}
			// the right-of-use asset and its accumulated depreciation are never cash or bank (CashAccounts): a recognition
			// posted to cash would show cash that does not exist
			var cash = await CashAccounts.IdsAsync(_db, companyId);
			foreach (var field in new[] { "rouAssetAccountId", "rouAccumDepAccountId" })
				if (CashRefusal(field, cash.Contains(picked[field].Id)) is string cm) return (new(field, cm), null);
			// six different accounts (CK_Leases_Accounts): any two equal would net a posting to nothing
			var repeated = RepeatedAccountField(picked.ToDictionary(p => p.Key, p => p.Value.Id));
			if (repeated != null) return (new(repeated, "Each of the six lease accounts must be a different account"), null);

			if (f.CostCenterId != null && !await _db.CostCenters.AsNoTracking().AnyAsync(c => c.ID == f.CostCenterId && c.CompanyID == companyId && c.IsActive))
				return (new("costCenterId", "Pick a cost centre of this company"), null);
			if (f.CostCenterId == null && picked.Values.Any(a => a.RequireCostCenter))
				return (new("costCenterId", "This account requires a cost centre"), null);
			if (f.BranchId != null && !await _db.Branches.AsNoTracking().AnyAsync(b => b.ID == f.BranchId && b.CompanyID == companyId))
				return (new("branchId", "Pick a branch of this company"), null);
			if (f.VendorId != null && !await _db.Vendors.AsNoTracking().AnyAsync(v => v.ID == f.VendorId && v.CompanyID == companyId))
				return (new("vendorId", "Pick a vendor of this company"), null);

			var start = f.StartDate.Value.Date;
			var plan = LeaseMath.Plan(start, term, pay, rate, f.PaymentTiming, idc, dp);
			if (plan.Months.Any(m => m.Depreciation == 0m)) return (new("paymentAmount", "The payment is too small to spread over this many months"), null);

			var no = string.IsNullOrWhiteSpace(f.LeaseNo) ? null : f.LeaseNo.Trim();
			if (no != null && no.Length > 40) return (new("leaseNo", "The lease number takes at most 40 characters"), null);
			if (no != null && await _db.Leases.AsNoTracking().AnyAsync(l => l.CompanyID == companyId && l.LeaseNo == no))
				return (new("leaseNo", "This lease number is already used"), null);
			no ??= await NextNumberAsync(companyId);

			var lease = new Lease
			{
				CompanyID = companyId, LeaseNo = no, Name = f.Name!.Trim(), NameEn = string.IsNullOrWhiteSpace(f.NameEn) ? null : f.NameEn.Trim(),
				VendorId = f.VendorId, BranchId = f.BranchId, CostCenterId = f.CostCenterId, StartDate = start, TermMonths = term,
				PaymentAmount = pay, PaymentTiming = f.PaymentTiming, AnnualRate = rate, InitialDirectCosts = idc,
				RouAssetAccountId = picked["rouAssetAccountId"].Id, RouAccumDepAccountId = picked["rouAccumDepAccountId"].Id, LiabilityAccountId = picked["liabilityAccountId"].Id,
				InterestAccountId = picked["interestAccountId"].Id, DepreciationAccountId = picked["depreciationAccountId"].Id,
				PaymentAccountId = picked["paymentAccountId"].Id,
				Status = LeaseStatuses.Draft, CreatedBy = userId, CreatedAt = DateTime.UtcNow,
			};
			foreach (var m in plan.Months)
				lease.Lines.Add(new LeaseScheduleLine
				{
					No = m.No, PeriodDate = m.PeriodDate, OpeningLiability = m.Opening, Interest = m.Interest, Payment = m.Payment,
					Principal = m.Principal, ClosingLiability = m.Closing, Depreciation = m.Depreciation, Status = LeaseLineStatuses.Pending,
				});
			_db.Leases.Add(lease);
			try { await _db.SaveChangesAsync(); }
			catch (DbUpdateException)
			{
				_db.ChangeTracker.Clear();
				return (new("leaseNo", "This lease number is already used"), null);
			}
			return (null, lease.ID);
		}

		private async Task<string> NextNumberAsync(int companyId)
		{
			var n = await _db.Leases.AsNoTracking().CountAsync(l => l.CompanyID == companyId) + 1;
			while (await _db.Leases.AsNoTracking().AnyAsync(l => l.CompanyID == companyId && l.LeaseNo == "LS-" + n.ToString("0000"))) n++;
			return "LS-" + n.ToString("0000");
		}

		private async Task<(int Id, string Type, bool RequireCostCenter, bool RequireProject)?> AccountAsync(int companyId, int? id)
		{
			if (id == null) return null;
			var a = await (from x in _db.Accounts.AsNoTracking()
						   join t in _db.AccountTypes.AsNoTracking() on x.AccountTypeId equals t.ID
						   where x.ID == id && x.CompanyID == companyId && x.IsPostable && x.IsActive
						   select new { x.ID, t.Code, x.RequireCostCenter, x.RequireProject }).FirstOrDefaultAsync();
			return a == null ? null : (a.ID, a.Code, a.RequireCostCenter, a.RequireProject);
		}

		/// The recognition entry: Dr right-of-use asset / Cr lease liability / Cr payment account (initial direct costs).
		/// The figures are recomputed from the stored terms and must equal the stored schedule's first opening balance.
		public async Task<LeaseRefusal?> ActivateAsync(int companyId, int id, int? userId)
		{
			var lease = await _db.Leases.AsNoTracking().FirstOrDefaultAsync(l => l.ID == id && l.CompanyID == companyId);
			if (lease == null) return new(null, "The lease was not found");
			if (lease.Status != LeaseStatuses.Draft) return new(null, "Only a draft lease can be activated");
			var dp = await DecimalsAsync(companyId);
			var plan = LeaseMath.Plan(lease.StartDate, lease.TermMonths, lease.PaymentAmount, lease.AnnualRate, lease.PaymentTiming, lease.InitialDirectCosts, dp);
			// the WHOLE stored schedule must be the plan, month by month: a row CHECK cannot see a broken chain
			var stored = await _db.LeaseScheduleLines.AsNoTracking().Where(l => l.LeaseId == id).OrderBy(l => l.No).ToListAsync();
			if (ScheduleBreak(plan, stored) != null) return new(null, "The schedule no longer matches the lease terms; create the lease again");

			var lines = new List<JournalLineInput>
			{
				new() { AccountId = lease.RouAssetAccountId, Debit = plan.RightOfUse, CostCenterId = lease.CostCenterId },
				new() { AccountId = lease.LiabilityAccountId, Credit = plan.Liability },
			};
			if (lease.InitialDirectCosts > 0) lines.Add(new() { AccountId = lease.PaymentAccountId, Credit = lease.InitialDirectCosts });
			var input = new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = lease.StartDate, JournalType = JournalType, BranchId = lease.BranchId,
				Description = lease.Name + " — " + lease.LeaseNo + " (الاعتراف)",
				DescriptionEn = (lease.NameEn ?? lease.Name) + " — " + lease.LeaseNo + " (recognition)",
				SourceType = SourceType, SourceId = lease.ID, Lines = lines,
			};
			var decision = await AccountingApproval.DecideJournalAsync(_db, companyId, AccountingApproval.JournalAct.CreateAndPost, plan.RightOfUse, userId, userId);
			var post = !decision.ForceDraft;

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			// The claim: Draft -> Active only once; a second click waits on the row lock, then matches 0 rows.
			var claimed = await _db.Leases.Where(l => l.ID == id && l.CompanyID == companyId && l.Status == LeaseStatuses.Draft)
				.ExecuteUpdateAsync(u => u.SetProperty(l => l.UpdatedBy, userId).SetProperty(l => l.UpdatedAt, DateTime.UtcNow));
			if (claimed == 0) { await tx.RollbackAsync(); return new(null, "Only a draft lease can be activated"); }
			var (ok, err, entry) = post ? await _journals.CreateAndPostAsync(input, userId) : await _journals.CreateDraftAsync(input, userId);
			if (!ok || entry == null) { await tx.RollbackAsync(); return new(null, err ?? "The entry could not be saved"); }
			var tracked = await _db.Leases.FirstAsync(l => l.ID == id);
			tracked.InitialLiability = plan.Liability; tracked.RouAmount = plan.RightOfUse; tracked.RecognitionJournalEntryId = entry.ID;
			tracked.Status = LeaseStatuses.Active; tracked.UpdatedBy = userId; tracked.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync();
			await tx.CommitAsync();
			return null;
		}

		/// A draft is simply cancelled. An active lease can be cancelled only while no month has posted (or been drafted):
		/// its recognition entry is REVERSED (a draft recognition entry, never in the ledger, is removed). Never a delete
		/// of a posted entry.
		public async Task<LeaseRefusal?> CancelAsync(int companyId, int id, int? userId)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var lease = await _db.Leases.Include(x => x.Lines).FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == companyId);
			if (lease == null) return new(null, "The lease was not found");
			if (lease.Status != LeaseStatuses.Draft && lease.Status != LeaseStatuses.Active) return new(null, "Only a draft or active lease can be cancelled");
			if (lease.Lines.Any(l => l.Status == LeaseLineStatuses.Posted || l.Status == LeaseLineStatuses.Draft))
				return new(null, "A month of this lease is already posted; cancelling it needs a termination, not a cancellation");

			if (lease.RecognitionJournalEntryId is int rec)
			{
				var status = await _db.JournalEntries.AsNoTracking().Where(e => e.ID == rec).Select(e => e.Status).FirstOrDefaultAsync();
				if (status == "Posted")
				{
					var (ok, err, _) = await _journals.ReverseAsync(rec, userId, "Lease " + lease.LeaseNo + " cancelled", null, companyId);
					if (!ok) { await tx.RollbackAsync(); return new(null, err ?? "The recognition entry could not be reversed"); }
				}
				else if (status == "Draft")
				{
					lease.RecognitionJournalEntryId = null;
					await _db.SaveChangesAsync();
					var (ok, err) = await _journals.DeleteDraftAsync(rec, companyId, userId);
					if (!ok) { await tx.RollbackAsync(); return new(null, err ?? "The draft recognition entry could not be removed"); }
				}
				// ReverseAsync may have cleared the tracker (ScopedTx rollback semantics): reload before the last write.
				lease = await _db.Leases.Include(x => x.Lines).FirstAsync(x => x.ID == id);
			}
			foreach (var l in lease.Lines.Where(l => l.Status == LeaseLineStatuses.Pending || l.Status == LeaseLineStatuses.Failed))
				l.Status = LeaseLineStatuses.Cancelled;
			lease.Status = LeaseStatuses.Cancelled; lease.UpdatedBy = userId; lease.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync();
			await tx.CommitAsync();
			return null;
		}

		// ------------------------------------------------------------------ the run

		public async Task<LeaseRunResult> RunDueAsync(int companyId, DateTime asOf, int? userId, int? leaseId = null)
		{
			var result = new LeaseRunResult();
			var day = asOf.Date;
			var due = await (from l in _db.LeaseScheduleLines.AsNoTracking()
							 join s in _db.Leases.AsNoTracking() on l.LeaseId equals s.ID
							 where s.CompanyID == companyId && s.Status == LeaseStatuses.Active
								   && (leaseId == null || s.ID == leaseId)
								   && (l.Status == LeaseLineStatuses.Pending || l.Status == LeaseLineStatuses.Failed)
								   && l.PeriodDate <= day
							 orderby s.ID, l.No
							 select new { LineId = l.ID, l.LeaseId, l.No, l.PeriodDate, l.Payment }).ToListAsync();

			var stopped = new HashSet<int>();   // a failed month stops its lease's later months in this run (order matters)
			foreach (var d in due)
			{
				if (stopped.Contains(d.LeaseId)) continue;
				var lease = await _db.Leases.AsNoTracking().FirstAsync(x => x.ID == d.LeaseId);
				var line = await _db.LeaseScheduleLines.AsNoTracking().FirstAsync(x => x.ID == d.LineId);
				var what = lease.LeaseNo + " " + lease.Name + " (" + d.No + "/" + lease.TermMonths + ")";
				var error = await PostLineAsync(companyId, lease, line, userId, result);
				if (error != null)
				{
					stopped.Add(d.LeaseId);
					result.Failures.Add(new LeaseRunFailure(what, d.PeriodDate, error, d.Payment));
					await RecordFailureAsync(d.LineId, error);
				}
			}
			return result;
		}

		/// The month's entry. Interest and depreciation lines are left out when zero (an advance lease's last month has no
		/// interest); the payment and the principal are always there.
		/// <summary>The first month at which the stored schedule leaves the plan (0 = wrong number of months); null when they
		/// agree. Checks the chain explicitly too: month 1 opens at the plan's liability and each month opens at the last
		/// month's closing.</summary>
		public static int? ScheduleBreak(LeasePlan plan, IReadOnlyList<LeaseScheduleLine> stored)
		{
			if (stored.Count != plan.Months.Count) return 0;
			for (var i = 0; i < stored.Count; i++)
			{
				var s = stored[i]; var m = plan.Months[i];
				var opensRight = i == 0 ? s.OpeningLiability == plan.Liability : s.OpeningLiability == stored[i - 1].ClosingLiability;
				if (!opensRight || s.No != m.No || s.PeriodDate.Date != m.PeriodDate.Date || s.OpeningLiability != m.Opening || s.Interest != m.Interest
					|| s.Payment != m.Payment || s.Principal != m.Principal || s.ClosingLiability != m.Closing || s.Depreciation != m.Depreciation)
					return m.No;
			}
			return null;
		}

		public static List<JournalLineInput> MonthLines(Lease s, LeaseScheduleLine m)
		{
			var lines = new List<JournalLineInput>();
			if (m.Interest > 0) lines.Add(new() { AccountId = s.InterestAccountId, Debit = m.Interest, CostCenterId = s.CostCenterId });
			if (m.Principal > 0) lines.Add(new() { AccountId = s.LiabilityAccountId, Debit = m.Principal });
			lines.Add(new() { AccountId = s.PaymentAccountId, Credit = m.Payment });
			if (m.Depreciation > 0)
			{
				lines.Add(new() { AccountId = s.DepreciationAccountId, Debit = m.Depreciation, CostCenterId = s.CostCenterId });
				lines.Add(new() { AccountId = s.RouAccumDepAccountId, Credit = m.Depreciation });
			}
			return lines;
		}

		private async Task<string?> PostLineAsync(int companyId, Lease s, LeaseScheduleLine m, int? userId, LeaseRunResult result)
		{
			var decision = await AccountingApproval.DecideJournalAsync(_db, companyId, AccountingApproval.JournalAct.CreateAndPost, m.Payment + m.Depreciation, userId, userId);
			var post = !decision.ForceDraft;
			var month = m.PeriodDate.ToString("MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
			var input = new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = m.PeriodDate, JournalType = JournalType, BranchId = s.BranchId,
				Description = s.Name + " — " + s.LeaseNo + " " + m.No + "/" + s.TermMonths + " (" + month + ")",
				DescriptionEn = (s.NameEn ?? s.Name) + " — " + s.LeaseNo + " " + m.No + "/" + s.TermMonths + " (" + month + ")",
				SourceType = SourceType, SourceId = s.ID, Lines = MonthLines(s, m),
			};

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			try
			{
				// The claim first, in the same transaction as the entry (see AmortizationService.PostLineAsync): a
				// concurrent run waits on the row lock, re-checks, matches 0 rows and skips. With UX_LeaseScheduleLines_Entry
				// one month can never post twice.
				var lineId = m.ID;
				var claimed = await _db.LeaseScheduleLines
					.Where(l => l.ID == lineId && (l.Status == LeaseLineStatuses.Pending || l.Status == LeaseLineStatuses.Failed))
					.ExecuteUpdateAsync(u => u.SetProperty(l => l.Status, LeaseLineStatuses.Pending).SetProperty(l => l.Error, (string?)null));
				if (claimed == 0) { await tx.RollbackAsync(); return null; }

				var (ok, err, entry) = post ? await _journals.CreateAndPostAsync(input, userId) : await _journals.CreateDraftAsync(input, userId);
				if (!ok || entry == null) { await tx.RollbackAsync(); return err ?? "The entry could not be saved"; }

				var line = await _db.LeaseScheduleLines.FirstAsync(l => l.ID == lineId);
				if (line.Status != LeaseLineStatuses.Pending) { await tx.RollbackAsync(); return null; }
				line.Status = post ? LeaseLineStatuses.Posted : LeaseLineStatuses.Draft;
				line.JournalEntryId = entry.ID; line.Error = null; line.PostedBy = userId; line.PostedAt = DateTime.UtcNow;
				await _db.SaveChangesAsync();
				await CompleteIfDoneAsync(s.ID, userId);
				await tx.CommitAsync();
				if (post) result.Posted++; else result.Drafts++;
				return null;
			}
			catch (DbUpdateException)
			{
				await tx.RollbackAsync();
				return "Another run is posting this month — run again in a moment";
			}
		}

		private async Task CompleteIfDoneAsync(int leaseId, int? userId)
		{
			var open = await _db.LeaseScheduleLines.AsNoTracking().AnyAsync(l => l.LeaseId == leaseId
				&& (l.Status == LeaseLineStatuses.Pending || l.Status == LeaseLineStatuses.Failed));
			if (open) return;
			var s = await _db.Leases.FirstAsync(x => x.ID == leaseId);
			if (s.Status != LeaseStatuses.Active) return;
			s.Status = LeaseStatuses.Completed; s.UpdatedBy = userId; s.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync();
		}

		private async Task RecordFailureAsync(int lineId, string error)
		{
			var msg = error.Length > 400 ? error[..400] : error;
			await _db.LeaseScheduleLines
				.Where(l => l.ID == lineId && (l.Status == LeaseLineStatuses.Pending || l.Status == LeaseLineStatuses.Failed))
				.ExecuteUpdateAsync(u => u.SetProperty(l => l.Status, LeaseLineStatuses.Failed).SetProperty(l => l.Error, msg));
		}

		// ------------------------------------------------------------------ reads

		public Task<int> DueCountAsync(int companyId, DateTime asOf)
		{
			var d = asOf.Date;
			return (from l in _db.LeaseScheduleLines.AsNoTracking()
					join s in _db.Leases.AsNoTracking() on l.LeaseId equals s.ID
					where s.CompanyID == companyId && s.Status == LeaseStatuses.Active && l.PeriodDate <= d
						  && (l.Status == LeaseLineStatuses.Pending || l.Status == LeaseLineStatuses.Failed)
					select l.ID).CountAsync();
		}

		private IQueryable<LeaseRow> Rows(int companyId, DateTime d) =>
			_db.Leases.AsNoTracking().Where(s => s.CompanyID == companyId).Select(s => new LeaseRow
			{
				Id = s.ID, LeaseNo = s.LeaseNo, Name = s.Name, NameEn = s.NameEn, StartDate = s.StartDate, TermMonths = s.TermMonths,
				PaymentAmount = s.PaymentAmount, Status = s.Status, InitialLiability = s.InitialLiability,
				// Branch naming is inverted: NameAr is Arabic, Name is English.
				BranchName = _db.Branches.Where(b => b.ID == s.BranchId).Select(b => b.NameAr).FirstOrDefault(),
				BranchNameEn = _db.Branches.Where(b => b.ID == s.BranchId).Select(b => b.Name).FirstOrDefault(),
				// a month counts only while its entry is still in the ledger (a hand reversal takes it out)
				PostedCount = s.Lines.Count(l => l.Status == LeaseLineStatuses.Posted && _db.JournalEntries.Any(e => e.ID == l.JournalEntryId && e.Status == "Posted")),
				LiabilityNow = s.Status == LeaseStatuses.Draft || s.Status == LeaseStatuses.Cancelled ? null
					: s.Lines.Where(l => l.Status == LeaseLineStatuses.Posted && _db.JournalEntries.Any(e => e.ID == l.JournalEntryId && e.Status == "Posted"))
						.OrderByDescending(l => l.No).Select(l => (decimal?)l.ClosingLiability).FirstOrDefault() ?? s.InitialLiability,
				NextDate = s.Lines.Where(l => l.Status == LeaseLineStatuses.Pending || l.Status == LeaseLineStatuses.Failed)
					.OrderBy(l => l.No).Select(l => (DateTime?)l.PeriodDate).FirstOrDefault(),
				IsDue = s.Status == LeaseStatuses.Active && s.Lines.Any(l => (l.Status == LeaseLineStatuses.Pending || l.Status == LeaseLineStatuses.Failed) && l.PeriodDate <= d),
			});

		public async Task<(List<LeaseRow> Rows, int Total)> ListAsync(int companyId, string? q, int page, int pageSize, DateTime asOf)
		{
			var query = Rows(companyId, asOf.Date);
			if (!string.IsNullOrWhiteSpace(q))
			{
				var t = q.Trim();
				query = query.Where(x => x.LeaseNo.Contains(t) || x.Name.Contains(t) || (x.NameEn != null && x.NameEn.Contains(t))
					|| (x.BranchName != null && x.BranchName.Contains(t)) || (x.BranchNameEn != null && x.BranchNameEn.Contains(t)));
			}
			var total = await query.CountAsync();
			pageSize = Math.Clamp(pageSize, 5, 100); page = Math.Max(1, page);
			var rows = await query.OrderBy(x => x.Status == LeaseStatuses.Active ? 0 : x.Status == LeaseStatuses.Draft ? 1 : x.Status == LeaseStatuses.Completed ? 2 : 3)
				.ThenBy(x => x.NextDate).ThenByDescending(x => x.Id)
				.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
			return (rows, total);
		}

		public async Task<LeaseDetail?> GetAsync(int companyId, int id, DateTime asOf)
		{
			var lease = await _db.Leases.AsNoTracking().FirstOrDefaultAsync(l => l.ID == id && l.CompanyID == companyId);
			if (lease == null) return null;
			var d = asOf.Date;
			var detail = new LeaseDetail { Lease = lease, Decimals = await DecimalsAsync(companyId) };
			if (lease.BranchId != null)
			{
				var b = await _db.Branches.AsNoTracking().Where(x => x.ID == lease.BranchId).Select(x => new { x.Name, x.NameAr }).FirstOrDefaultAsync();
				detail.BranchName = b?.NameAr; detail.BranchNameEn = b?.Name;   // inverted on Branch: NameAr is Arabic
			}
			if (lease.VendorId != null)
				detail.VendorName = await _db.Vendors.AsNoTracking().Where(v => v.ID == lease.VendorId).Select(v => v.Name).FirstOrDefaultAsync();
			if (lease.CostCenterId != null)
				detail.CostCenterName = await _db.CostCenters.AsNoTracking().Where(c => c.ID == lease.CostCenterId).Select(c => c.Code + " " + c.Name).FirstOrDefaultAsync();
			if (lease.RecognitionJournalEntryId != null)
			{
				var e = await _db.JournalEntries.AsNoTracking().Where(x => x.ID == lease.RecognitionJournalEntryId).Select(x => new { x.EntryNo, x.Status }).FirstOrDefaultAsync();
				detail.RecognitionEntryNo = e?.EntryNo; detail.RecognitionEntryStatus = e?.Status;
			}
			var ids = new Dictionary<string, int>
			{
				["rouAsset"] = lease.RouAssetAccountId, ["rouAccumDep"] = lease.RouAccumDepAccountId, ["liability"] = lease.LiabilityAccountId,
				["interest"] = lease.InterestAccountId, ["depreciation"] = lease.DepreciationAccountId, ["payment"] = lease.PaymentAccountId,
			};
			var accs = await _db.Accounts.AsNoTracking().Where(a => ids.Values.Contains(a.ID))
				.Select(a => new LeaseAccountRef { Id = a.ID, Code = a.Code, Name = a.Name, NameEn = a.NameEn }).ToListAsync();
			foreach (var (k, v) in ids) detail.Accounts[k] = accs.FirstOrDefault(a => a.Id == v) ?? new LeaseAccountRef { Id = v };

			detail.Lines = await (from l in _db.LeaseScheduleLines.AsNoTracking()
								  where l.LeaseId == id
								  orderby l.No
								  select new LeaseLineRow
								  {
									  Id = l.ID, No = l.No, PeriodDate = l.PeriodDate, Opening = l.OpeningLiability, Interest = l.Interest,
									  Payment = l.Payment, Principal = l.Principal, Closing = l.ClosingLiability, Depreciation = l.Depreciation,
									  Status = l.Status, JournalEntryId = l.JournalEntryId, Error = l.Error,
									  EntryNo = _db.JournalEntries.Where(e => e.ID == l.JournalEntryId).Select(e => e.EntryNo).FirstOrDefault(),
									  EntryStatus = _db.JournalEntries.Where(e => e.ID == l.JournalEntryId).Select(e => e.Status).FirstOrDefault(),
									  IsDue = lease.Status == LeaseStatuses.Active && (l.Status == LeaseLineStatuses.Pending || l.Status == LeaseLineStatuses.Failed) && l.PeriodDate <= d,
								  }).ToListAsync();
			var inLedger = detail.Lines.Where(l => l.Status == LeaseLineStatuses.Posted && l.EntryStatus == "Posted").ToList();
			detail.PostedCount = inLedger.Count;
			detail.DueCount = detail.Lines.Count(l => l.IsDue);
			detail.ScheduleLiability = inLedger.Count > 0 ? inLedger.OrderBy(l => l.No).Last().Closing
				: detail.RecognitionEntryStatus == "Posted" ? lease.InitialLiability ?? 0m : 0m;
			// The ledger's view: this lease's posted entries (recognition + months) on its liability account.
			detail.LedgerLiability = await (from jl in _db.JournalEntryLines.AsNoTracking()
											join e in _db.JournalEntries.AsNoTracking() on jl.JournalEntryId equals e.ID
											where e.CompanyID == companyId && e.SourceType == SourceType && e.SourceId == id
												  && e.Status == "Posted" && jl.AccountId == lease.LiabilityAccountId
											select (decimal?)(jl.Credit - jl.Debit)).SumAsync() ?? 0m;
			return detail;
		}
	}
}
