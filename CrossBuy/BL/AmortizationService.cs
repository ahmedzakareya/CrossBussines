using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ACCOUNTING PHASE 1 (ACCOUNTING-GAPS-BRIEF item 18): prepaid expenses and deferred revenue.
	// A schedule releases an amount from a balance-sheet account to P&L in equal monthly instalments.
	// Nothing here writes the ledger: each instalment is made by JournalEntryService.CreateAndPostAsync
	// (or CreateDraftAsync above the approval threshold), inside ScopedTx with the line's claim.

	public static class AmortizationMath
	{
		/// Equal instalments cut (toward zero) to the currency's decimals; the remainder goes to the LAST month, so
		/// the instalments always add up to the total exactly and the last one is never smaller than the others.
		/// (Rounding each one UP could leave the last month negative: 0.010 over 12 months at 3 decimals.)
		public static List<decimal> Spread(decimal total, int months, int decimals)
		{
			if (months < 1) throw new ArgumentOutOfRangeException(nameof(months));
			var each = Math.Round(total / months, decimals, MidpointRounding.ToZero);
			var list = Enumerable.Repeat(each, months).ToList();
			list[^1] = total - each * (months - 1);
			return list;
		}

		/// The posting date of instalment n (1-based): the last day of the n-th month from the start month.
		public static DateTime PostingDate(DateTime start, int n)
		{
			var first = new DateTime(start.Year, start.Month, 1).AddMonths(n - 1);
			return first.AddMonths(1).AddDays(-1);
		}

		/// The account type each side must have: (balance-sheet side, P&L side).
		public static (string Balance, string Pl) TypesFor(string kind) =>
			kind == AmortizationKinds.Deferred ? ("LIAB", "REV") : ("ASSET", "EXP");
	}

	public sealed class AmortizationForm
	{
		public string Kind { get; set; } = AmortizationKinds.Prepaid;
		public string? Name { get; set; }
		public string? NameEn { get; set; }
		public decimal? TotalAmount { get; set; }
		public int? Months { get; set; }
		public DateTime? StartDate { get; set; }
		public int? BalanceAccountId { get; set; }
		public int? PlAccountId { get; set; }
		public int? CostCenterId { get; set; }
	}

	public sealed record AmortizationRefusal(string? Field, string Message);
	public sealed record AmortizationRunFailure(string What, DateTime Date, string Error, decimal Amount = 0m);

	public sealed class AmortizationRunResult
	{
		public int Posted { get; set; }
		public int Drafts { get; set; }
		public List<AmortizationRunFailure> Failures { get; } = new();
	}

	public sealed class AmortizationRow
	{
		public int Id { get; set; }
		public string Kind { get; set; } = "";
		public string Name { get; set; } = "";
		public string? NameEn { get; set; }
		public decimal TotalAmount { get; set; }
		public int Months { get; set; }
		public DateTime StartDate { get; set; }
		public string Status { get; set; } = "";
		public string BalanceCode { get; set; } = "";
		public string PlCode { get; set; } = "";
		public decimal Released { get; set; }
		public int PostedCount { get; set; }
		public DateTime? NextDate { get; set; }
		public bool IsDue { get; set; }
		public decimal Remaining => TotalAmount - Released;
	}

	public sealed class AmortizationLineRow
	{
		public int Id { get; set; }
		public int No { get; set; }
		public DateTime PostingDate { get; set; }
		public decimal Amount { get; set; }
		public string Status { get; set; } = "";
		public int? JournalEntryId { get; set; }
		public string? EntryNo { get; set; }
		public string? Error { get; set; }
		public bool IsDue { get; set; }
		/// The entry's own status: "Reversed" when someone reversed this month's entry by hand.
		public string? EntryStatus { get; set; }
		public bool EntryReversed => Status == AmortizationLineStatuses.Posted && EntryStatus == "Reversed";
	}

	public sealed class AmortizationDetail
	{
		public AmortizationRow Schedule { get; set; } = new();
		public string BalanceName { get; set; } = "";
		public string? BalanceNameEn { get; set; }
		public string PlName { get; set; } = "";
		public string? PlNameEn { get; set; }
		public string? CostCenterCode { get; set; }
		public string? CostCenterName { get; set; }
		public string? CostCenterNameEn { get; set; }
		public int Decimals { get; set; } = 2;
		public List<AmortizationLineRow> Lines { get; set; } = new();
	}

	public interface IAmortizationService
	{
		Task<(AmortizationRefusal? Refusal, int? Id)> CreateAsync(int companyId, AmortizationForm form, int? userId);
		Task<AmortizationRefusal?> CancelAsync(int companyId, int id, int? userId);
		Task<AmortizationRunResult> RunDueAsync(int companyId, DateTime asOf, int? userId, int? scheduleId = null);
		Task<int> DueCountAsync(int companyId, DateTime asOf);
		Task<(List<AmortizationRow> Rows, int Total)> ListAsync(int companyId, string? q, int page, int pageSize, DateTime asOf);
		Task<AmortizationDetail?> GetAsync(int companyId, int id, DateTime asOf);
	}

	public class AmortizationService : IAmortizationService
	{
		public const string SourceType = "AmortizationSchedule";
		public const string JournalType = "Amortization";

		private readonly CrossDbContext _db;
		private readonly IJournalEntryService _journals;
		private readonly ICurrencyRounding? _rounding;
		public AmortizationService(CrossDbContext db, IJournalEntryService journals, ICurrencyRounding? rounding = null)
		{ _db = db; _journals = journals; _rounding = rounding; }

		private async Task<int> DecimalsAsync(int companyId) => _rounding == null ? 2 : await _rounding.DecimalsAsync(companyId, null);

		// ------------------------------------------------------------------ create / cancel

		public async Task<(AmortizationRefusal? Refusal, int? Id)> CreateAsync(int companyId, AmortizationForm f, int? userId)
		{
			if (!AmortizationKinds.All.Contains(f.Kind)) return (new("kind", "Choose prepaid expense or deferred revenue"), null);
			if (string.IsNullOrWhiteSpace(f.Name)) return (new("name", "The name is required"), null);
			if (f.TotalAmount is not decimal total || total <= 0) return (new("totalAmount", "Enter an amount greater than zero"), null);
			var dp = await DecimalsAsync(companyId);
			if (Math.Round(total, dp) != total) return (new("totalAmount", "The amount has more decimals than the currency allows"), null);
			if (f.Months is not int months || months < 1 || months > 120) return (new("months", "The number of months must be between 1 and 120"), null);
			if (f.StartDate == null) return (new("startDate", "The first month is required"), null);
			if (AmortizationMath.Spread(total, months, dp)[0] == 0m) return (new("totalAmount", "The amount is too small to spread over this many months"), null);

			var (balType, plType) = AmortizationMath.TypesFor(f.Kind);
			var bal = await AccountAsync(companyId, f.BalanceAccountId);
			if (bal == null) return (new("balanceAccountId", "Pick a postable account"), null);
			if (bal.Value.Type != balType)
				return (new("balanceAccountId", f.Kind == AmortizationKinds.Prepaid ? "A prepaid expense sits on an asset account" : "Deferred revenue sits on a liability account"), null);
			var pl = await AccountAsync(companyId, f.PlAccountId);
			if (pl == null) return (new("plAccountId", "Pick a postable account"), null);
			if (pl.Value.Type != plType)
				return (new("plAccountId", f.Kind == AmortizationKinds.Prepaid ? "A prepaid expense is released to an expense account" : "Deferred revenue is released to a revenue account"), null);
			if (bal.Value.Id == pl.Value.Id) return (new("plAccountId", "The two accounts must be different"), null);

			if (f.CostCenterId != null && !await _db.CostCenters.AsNoTracking().AnyAsync(c => c.ID == f.CostCenterId && c.CompanyID == companyId && c.IsActive))
				return (new("costCenterId", "Pick a cost centre of this company"), null);
			// Refuse now what the posting would refuse every month: a required dimension the schedule cannot carry.
			if (f.CostCenterId == null && (bal.Value.RequireCostCenter || pl.Value.RequireCostCenter))
				return (new("costCenterId", "This account requires a cost centre"), null);
			if (bal.Value.RequireProject || pl.Value.RequireProject)
				return (new(bal.Value.RequireProject ? "balanceAccountId" : "plAccountId", "This account requires a project, which a schedule does not carry — choose another account"), null);

			var start = new DateTime(f.StartDate.Value.Year, f.StartDate.Value.Month, 1);
			var s = new AmortizationSchedule
			{
				CompanyID = companyId, Kind = f.Kind, Name = f.Name!.Trim(), NameEn = string.IsNullOrWhiteSpace(f.NameEn) ? null : f.NameEn.Trim(),
				TotalAmount = total, Months = months, StartDate = start, BalanceAccountId = bal.Value.Id, PlAccountId = pl.Value.Id,
				CostCenterId = f.CostCenterId, Status = AmortizationStatuses.Active, CreatedBy = userId, CreatedAt = DateTime.UtcNow,
			};
			var amounts = AmortizationMath.Spread(total, months, dp);
			for (var n = 1; n <= months; n++)
				s.Lines.Add(new AmortizationLine { No = n, PostingDate = AmortizationMath.PostingDate(start, n), Amount = amounts[n - 1], Status = AmortizationLineStatuses.Pending });
			_db.AmortizationSchedules.Add(s);
			await _db.SaveChangesAsync();
			return (null, s.ID);
		}

		private async Task<(int Id, string Type, bool RequireCostCenter, bool RequireProject)?> AccountAsync(int companyId, int? id)
		{
			if (id == null) return null;
			var a = await (from acc in _db.Accounts.AsNoTracking()
						   join t in _db.AccountTypes.AsNoTracking() on acc.AccountTypeId equals t.ID
						   where acc.ID == id && acc.CompanyID == companyId && acc.IsPostable && acc.IsActive
						   select new { acc.ID, t.Code, acc.RequireCostCenter, acc.RequireProject }).FirstOrDefaultAsync();
			return a == null ? null : (a.ID, a.Code, a.RequireCostCenter, a.RequireProject);
		}

		public async Task<AmortizationRefusal?> CancelAsync(int companyId, int id, int? userId)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var s = await _db.AmortizationSchedules.Include(x => x.Lines).FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == companyId);
			if (s == null) return new(null, "The schedule was not found");
			if (s.Status != AmortizationStatuses.Active) return new(null, "Only an active schedule can be stopped");
			// What is already posted stays posted (reverse an entry by hand if needed); only the months not yet
			// released stop. Their amount stays on the balance-sheet account, where the screen shows it.
			foreach (var l in s.Lines.Where(l => l.Status == AmortizationLineStatuses.Pending || l.Status == AmortizationLineStatuses.Failed))
				l.Status = AmortizationLineStatuses.Cancelled;
			s.Status = AmortizationStatuses.Cancelled; s.UpdatedBy = userId; s.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync();
			await tx.CommitAsync();
			return null;
		}

		// ------------------------------------------------------------------ the run

		public async Task<AmortizationRunResult> RunDueAsync(int companyId, DateTime asOf, int? userId, int? scheduleId = null)
		{
			var result = new AmortizationRunResult();
			var day = asOf.Date;
			var due = await (from l in _db.AmortizationLines.AsNoTracking()
							 join s in _db.AmortizationSchedules.AsNoTracking() on l.ScheduleId equals s.ID
							 where s.CompanyID == companyId && s.Status == AmortizationStatuses.Active
								   && (scheduleId == null || s.ID == scheduleId)
								   && (l.Status == AmortizationLineStatuses.Pending || l.Status == AmortizationLineStatuses.Failed)
								   && l.PostingDate <= day
							 orderby s.ID, l.No
							 select new { LineId = l.ID, l.ScheduleId, l.No, l.PostingDate, l.Amount }).ToListAsync();

			var stopped = new HashSet<int>();   // a failed month stops its schedule's later months in this run (order matters)
			foreach (var d in due)
			{
				if (stopped.Contains(d.ScheduleId)) continue;
				var s = await _db.AmortizationSchedules.AsNoTracking().FirstAsync(x => x.ID == d.ScheduleId);
				var what = s.Name + " (" + d.No + "/" + s.Months + ")";
				var error = await PostLineAsync(companyId, s, d.LineId, d.No, d.PostingDate, d.Amount, userId, result);
				if (error != null)
				{
					stopped.Add(d.ScheduleId);
					result.Failures.Add(new AmortizationRunFailure(what, d.PostingDate, error, d.Amount));
					await RecordFailureAsync(d.LineId, error);
				}
			}
			return result;
		}

		private async Task<string?> PostLineAsync(int companyId, AmortizationSchedule s, int lineId, int no, DateTime date, decimal amount, int? userId, AmortizationRunResult result)
		{
			var decision = await AccountingApproval.DecideJournalAsync(_db, companyId, AccountingApproval.JournalAct.CreateAndPost, amount, userId, userId);
			var post = !decision.ForceDraft;
			var prepaid = s.Kind == AmortizationKinds.Prepaid;
			var month = date.ToString("MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
			var input = new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = date, JournalType = JournalType,
				Description = s.Name + " — " + no + "/" + s.Months + " (" + month + ")",
				DescriptionEn = (s.NameEn ?? s.Name) + " — " + no + "/" + s.Months + " (" + month + ")",
				SourceType = SourceType, SourceId = s.ID,
				Lines = new List<JournalLineInput>
				{
					// Prepaid: Dr expense / Cr prepaid asset. Deferred: Dr deferred revenue / Cr revenue.
					new() { AccountId = prepaid ? s.PlAccountId : s.BalanceAccountId, Debit = amount, CostCenterId = s.CostCenterId },
					new() { AccountId = prepaid ? s.BalanceAccountId : s.PlAccountId, Credit = amount, CostCenterId = s.CostCenterId },
				},
			};

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			try
			{
				// The claim first, in the same transaction as the entry. The UPDATE takes the row's lock until this
				// transaction ends; a concurrent run's UPDATE waits on it and then re-checks its WHERE, finds the month
				// Posted, matches 0 rows and skips it. With UX_AmortizationLines_Entry, one month can never post twice.
				var claimed = await _db.AmortizationLines
					.Where(l => l.ID == lineId && (l.Status == AmortizationLineStatuses.Pending || l.Status == AmortizationLineStatuses.Failed))
					.ExecuteUpdateAsync(u => u.SetProperty(l => l.Status, AmortizationLineStatuses.Pending).SetProperty(l => l.Error, (string?)null));
				if (claimed == 0) { await tx.RollbackAsync(); return null; }

				var (ok, err, entry) = post ? await _journals.CreateAndPostAsync(input, userId) : await _journals.CreateDraftAsync(input, userId);
				if (!ok || entry == null) { await tx.RollbackAsync(); return err ?? "The entry could not be saved"; }

				var line = await _db.AmortizationLines.FirstAsync(l => l.ID == lineId);
				if (line.Status != AmortizationLineStatuses.Pending) { await tx.RollbackAsync(); return null; }
				line.Status = post ? AmortizationLineStatuses.Posted : AmortizationLineStatuses.Draft;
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

		/// A schedule is complete once no month is left to release (every month posted, or drafted for approval).
		private async Task CompleteIfDoneAsync(int scheduleId, int? userId)
		{
			var open = await _db.AmortizationLines.AsNoTracking().AnyAsync(l => l.ScheduleId == scheduleId
				&& (l.Status == AmortizationLineStatuses.Pending || l.Status == AmortizationLineStatuses.Failed));
			if (open) return;
			var s = await _db.AmortizationSchedules.FirstAsync(x => x.ID == scheduleId);
			if (s.Status != AmortizationStatuses.Active) return;
			s.Status = AmortizationStatuses.Completed; s.UpdatedBy = userId; s.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync();
		}

		private async Task RecordFailureAsync(int lineId, string error)
		{
			var msg = error.Length > 400 ? error[..400] : error;
			await _db.AmortizationLines
				.Where(l => l.ID == lineId && (l.Status == AmortizationLineStatuses.Pending || l.Status == AmortizationLineStatuses.Failed))
				.ExecuteUpdateAsync(u => u.SetProperty(l => l.Status, AmortizationLineStatuses.Failed).SetProperty(l => l.Error, msg));
		}

		// ------------------------------------------------------------------ reads

		public Task<int> DueCountAsync(int companyId, DateTime asOf)
		{
			var d = asOf.Date;
			return (from l in _db.AmortizationLines.AsNoTracking()
					join s in _db.AmortizationSchedules.AsNoTracking() on l.ScheduleId equals s.ID
					where s.CompanyID == companyId && s.Status == AmortizationStatuses.Active && l.PostingDate <= d
						  && (l.Status == AmortizationLineStatuses.Pending || l.Status == AmortizationLineStatuses.Failed)
					select l.ID).CountAsync();
		}

		private IQueryable<AmortizationRow> Rows(int companyId, DateTime d) =>
			_db.AmortizationSchedules.AsNoTracking().Where(s => s.CompanyID == companyId).Select(s => new AmortizationRow
			{
				Id = s.ID, Kind = s.Kind, Name = s.Name, NameEn = s.NameEn, TotalAmount = s.TotalAmount, Months = s.Months,
				StartDate = s.StartDate, Status = s.Status,
				BalanceCode = _db.Accounts.Where(a => a.ID == s.BalanceAccountId).Select(a => a.Code).FirstOrDefault() ?? "",
				PlCode = _db.Accounts.Where(a => a.ID == s.PlAccountId).Select(a => a.Code).FirstOrDefault() ?? "",
				// Released = what is still in the ledger: a month whose entry was reversed by hand no longer counts.
				Released = s.Lines.Where(l => l.Status == AmortizationLineStatuses.Posted && _db.JournalEntries.Any(e => e.ID == l.JournalEntryId && e.Status == "Posted"))
					.Sum(l => (decimal?)l.Amount) ?? 0m,
				PostedCount = s.Lines.Count(l => l.Status == AmortizationLineStatuses.Posted && _db.JournalEntries.Any(e => e.ID == l.JournalEntryId && e.Status == "Posted")),
				NextDate = s.Lines.Where(l => l.Status == AmortizationLineStatuses.Pending || l.Status == AmortizationLineStatuses.Failed)
					.OrderBy(l => l.No).Select(l => (DateTime?)l.PostingDate).FirstOrDefault(),
				IsDue = s.Status == AmortizationStatuses.Active && s.Lines.Any(l => (l.Status == AmortizationLineStatuses.Pending || l.Status == AmortizationLineStatuses.Failed) && l.PostingDate <= d),
			});

		public async Task<(List<AmortizationRow> Rows, int Total)> ListAsync(int companyId, string? q, int page, int pageSize, DateTime asOf)
		{
			var query = Rows(companyId, asOf.Date);
			if (!string.IsNullOrWhiteSpace(q))
			{
				var t = q.Trim();
				query = query.Where(x => x.Name.Contains(t) || (x.NameEn != null && x.NameEn.Contains(t)) || x.BalanceCode.Contains(t) || x.PlCode.Contains(t));
			}
			var total = await query.CountAsync();
			pageSize = Math.Clamp(pageSize, 5, 100); page = Math.Max(1, page);
			var rows = await query.OrderBy(x => x.Status == AmortizationStatuses.Active ? 0 : 1).ThenBy(x => x.NextDate).ThenByDescending(x => x.Id)
				.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
			return (rows, total);
		}

		public async Task<AmortizationDetail?> GetAsync(int companyId, int id, DateTime asOf)
		{
			var d = asOf.Date;
			var row = await Rows(companyId, d).FirstOrDefaultAsync(x => x.Id == id);
			if (row == null) return null;
			var s = await _db.AmortizationSchedules.AsNoTracking().FirstAsync(x => x.ID == id);
			var accs = await _db.Accounts.AsNoTracking().Where(a => a.ID == s.BalanceAccountId || a.ID == s.PlAccountId)
				.Select(a => new { a.ID, a.Name, a.NameEn }).ToListAsync();
			var cc = s.CostCenterId == null ? null : await _db.CostCenters.AsNoTracking().Where(c => c.ID == s.CostCenterId)
				.Select(c => new { c.Code, c.Name, c.NameEn }).FirstOrDefaultAsync();
			var lines = await (from l in _db.AmortizationLines.AsNoTracking()
							   where l.ScheduleId == id
							   orderby l.No
							   select new AmortizationLineRow
							   {
								   Id = l.ID, No = l.No, PostingDate = l.PostingDate, Amount = l.Amount, Status = l.Status,
								   JournalEntryId = l.JournalEntryId, Error = l.Error,
								   EntryNo = _db.JournalEntries.Where(e => e.ID == l.JournalEntryId).Select(e => e.EntryNo).FirstOrDefault(),
								   EntryStatus = _db.JournalEntries.Where(e => e.ID == l.JournalEntryId).Select(e => e.Status).FirstOrDefault(),
								   IsDue = (l.Status == AmortizationLineStatuses.Pending || l.Status == AmortizationLineStatuses.Failed) && l.PostingDate <= d,
							   }).ToListAsync();
			var b = accs.First(a => a.ID == s.BalanceAccountId);
			var p = accs.First(a => a.ID == s.PlAccountId);
			return new AmortizationDetail
			{
				Schedule = row, BalanceName = b.Name, BalanceNameEn = b.NameEn, PlName = p.Name, PlNameEn = p.NameEn,
				CostCenterCode = cc?.Code, CostCenterName = cc?.Name, CostCenterNameEn = cc?.NameEn,
				Decimals = await DecimalsAsync(companyId), Lines = lines,
			};
		}
	}
}
