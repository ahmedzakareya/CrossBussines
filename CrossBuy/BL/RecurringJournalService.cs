using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ACCOUNTING PHASE 1 (ACCOUNTING-GAPS-BRIEF items 3 and 4): recurring journals and auto-reversing accruals.
	//
	// Nothing here writes the ledger. Every entry is made by JournalEntryService (CreateAndPostAsync /
	// CreateDraftAsync / ReverseAsync), with the same period, rounding, approval and audit rules as an entry
	// typed by hand. This service only decides WHEN, and records that it did, once.
	//
	// It runs when an accountant presses "Run due now" (the actor is that person, so the approval threshold
	// and segregation of duties apply to them). It is not a background worker on purpose: a reversal raises
	// a platform business event that requires a signed-in business context (CLAUDE.md, HM-D58), which a
	// worker does not have.

	/// The schedule arithmetic, kept pure so it is tested without a database.
	public static class RecurringSchedule
	{
		/// The date in a month for a template day: 1..28, or 0 for the month's last day.
		public static DateTime DateOn(int year, int month, int day)
			=> day <= 0 ? new DateTime(year, month, DateTime.DaysInMonth(year, month))
			            : new DateTime(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)));

		/// The first due date on or after the start.
		public static DateTime First(DateTime start, int day)
		{
			var d = DateOn(start.Year, start.Month, day);
			if (d < start.Date) { var n = start.AddMonths(1); d = DateOn(n.Year, n.Month, day); }
			return d;
		}

		/// The due date after <paramref name="date"/>.
		public static DateTime Next(DateTime date, string frequency, int day)
		{
			var n = date.AddMonths(RecurringFrequencies.Months(frequency));
			return DateOn(n.Year, n.Month, day);
		}

		/// Every date due from <paramref name="next"/> up to <paramref name="asOf"/>, not past the end date.
		public static List<DateTime> Due(DateTime next, DateTime asOf, DateTime? end, string frequency, int day, int max = 60)
		{
			var list = new List<DateTime>();
			for (var d = next.Date; d <= asOf.Date && (end == null || d <= end.Value.Date) && list.Count < max; d = Next(d, frequency, day))
				list.Add(d);
			return list;
		}

		/// An accrual is reversed on the first day after the month it was dated in.
		public static DateTime ReverseOnFor(DateTime entryDate) => new DateTime(entryDate.Year, entryDate.Month, 1).AddMonths(1);
	}

	public sealed class RecurringJournalForm
	{
		public string? Name { get; set; }
		public string? NameEn { get; set; }
		public string Frequency { get; set; } = RecurringFrequencies.Monthly;
		public int DayOfMonth { get; set; } = 1;
		public DateTime? StartDate { get; set; }
		public DateTime? EndDate { get; set; }
		public bool AutoPost { get; set; } = true;
		public bool ReverseNextPeriod { get; set; }
		public bool IsActive { get; set; } = true;
	}

	/// A refusal that belongs under one field of the form (Field null = the form as a whole).
	public sealed record RecurringRefusal(string? Field, string Message);

	public sealed record RecurringRunFailure(string What, DateTime Date, string Error, decimal Amount = 0m);

	public sealed class RecurringRunResult
	{
		public int Posted { get; set; }
		public int Drafts { get; set; }
		public int Reversed { get; set; }
		public List<RecurringRunFailure> Failures { get; } = new();
	}

	public sealed class RecurringJournalRow
	{
		public int Id { get; set; }
		public string Name { get; set; } = "";
		public string? NameEn { get; set; }
		public string Frequency { get; set; } = "";
		public int DayOfMonth { get; set; }
		public DateTime StartDate { get; set; }
		public DateTime? EndDate { get; set; }
		public DateTime NextRunDate { get; set; }
		public DateTime? LastRunDate { get; set; }
		public bool AutoPost { get; set; }
		public bool ReverseNextPeriod { get; set; }
		public bool IsActive { get; set; }
		public decimal Amount { get; set; }
		public int Runs { get; set; }
		public bool IsDue { get; set; }
	}

	public sealed class AutoReversalRow
	{
		public int Id { get; set; }
		public int JournalEntryId { get; set; }
		public string? EntryNo { get; set; }
		public DateTime EntryDate { get; set; }
		public string? Description { get; set; }
		public string? DescriptionEn { get; set; }
		public decimal Amount { get; set; }
		public DateTime ReverseOn { get; set; }
		public string Status { get; set; } = "";
		public int? ReversalEntryId { get; set; }
		public string? ReversalNo { get; set; }
		public string? LastError { get; set; }
		public bool IsDue { get; set; }
	}

	public interface IRecurringJournalService
	{
		Task<(RecurringRefusal? refusal, int? id)> CreateFromEntryAsync(int companyId, int entryId, RecurringJournalForm form, int? userId);
		Task<RecurringRefusal?> UpdateAsync(int companyId, int id, RecurringJournalForm form, int? userId);
		Task<RecurringRefusal?> DeleteAsync(int companyId, int id, int? userId);
		Task<RecurringRefusal?> ScheduleReversalAsync(int companyId, int entryId, DateTime reverseOn, int? userId);
		Task<RecurringRefusal?> CancelReversalAsync(int companyId, int id, int? userId);
		Task<RecurringRunResult> RunDueAsync(int companyId, DateTime asOf, int? userId);
		Task<(int templates, int reversals)> DueCountAsync(int companyId, DateTime asOf);
		Task<(List<RecurringJournalRow> rows, int total)> ListAsync(int companyId, string? q, int page, int pageSize, DateTime asOf);
		Task<List<AutoReversalRow>> ReversalsAsync(int companyId, DateTime asOf, int take = 50);
		Task<AutoReversalRow?> ReversalForEntryAsync(int companyId, int entryId, DateTime asOf);
	}

	public class RecurringJournalService : IRecurringJournalService
	{
		public const string SourceType = "RecurringJournal";
		private const string AutoReversalReasonAr = "عكس تلقائي لقيد استحقاق";

		private readonly CrossDbContext _db;
		private readonly IJournalEntryService _journals;
		public RecurringJournalService(CrossDbContext db, IJournalEntryService journals) { _db = db; _journals = journals; }

		// ------------------------------------------------------------------ templates

		private static RecurringRefusal? Validate(RecurringJournalForm f, bool creating)
		{
			if (string.IsNullOrWhiteSpace(f.Name)) return new("name", "The name is required");
			if (creating)
			{
				if (!RecurringFrequencies.All.Contains(f.Frequency)) return new("frequency", "Choose how often the entry repeats");
				if (f.DayOfMonth < 0 || f.DayOfMonth > 28) return new("dayOfMonth", "The day must be between 1 and 28, or the last day of the month");
				if (f.StartDate == null) return new("startDate", "The start date is required");
			}
			if (f.EndDate != null && f.StartDate != null && f.EndDate.Value.Date < f.StartDate.Value.Date)
				return new("endDate", "The end date cannot be before the start date");
			return null;
		}

		public async Task<(RecurringRefusal? refusal, int? id)> CreateFromEntryAsync(int companyId, int entryId, RecurringJournalForm form, int? userId)
		{
			var bad = Validate(form, creating: true);
			if (bad != null) return (bad, null);
			var entry = await _db.JournalEntries.AsNoTracking().Include(e => e.Lines)
				.FirstOrDefaultAsync(e => e.ID == entryId && e.CompanyID == companyId);
			if (entry == null) return (new(null, "Journal entry not found"), null);
			// Only a manual, posted entry is a template: a document's entry belongs to its document, and a
			// draft has not passed the posting rules yet.
			if (entry.Status != "Posted") return (new(null, "Only a posted entry can be made recurring"), null);
			if (entry.JournalType != "Manual" || !string.IsNullOrWhiteSpace(entry.SourceType))
				return (new(null, "Only a manual entry can be made recurring — this entry was generated by the system"), null);
			if (entry.Lines.Count == 0) return (new(null, "The entry must contain at least one line"), null);

			var start = form.StartDate!.Value.Date;
			var t = new RecurringJournal
			{
				CompanyID = companyId, Name = form.Name!.Trim(), NameEn = string.IsNullOrWhiteSpace(form.NameEn) ? null : form.NameEn.Trim(),
				Frequency = form.Frequency, DayOfMonth = (byte)form.DayOfMonth, StartDate = start, EndDate = form.EndDate?.Date,
				NextRunDate = RecurringSchedule.First(start, form.DayOfMonth),
				AutoPost = form.AutoPost, ReverseNextPeriod = form.ReverseNextPeriod, IsActive = true,
				SourceEntryId = entry.ID, CreatedBy = userId, CreatedAt = DateTime.UtcNow,
			};
			var n = 1;
			foreach (var l in entry.Lines.OrderBy(l => l.LineNo))
				t.Lines.Add(new RecurringJournalLine
				{
					LineNo = n++, AccountId = l.AccountId, Debit = l.Debit, Credit = l.Credit, CostCenterId = l.CostCenterId,
					ProjectId = l.ProjectId, Description = l.Description, DescriptionEn = l.DescriptionEn,
				});
			_db.RecurringJournals.Add(t);
			await _db.SaveChangesAsync();
			return (null, t.ID);
		}

		public async Task<RecurringRefusal?> UpdateAsync(int companyId, int id, RecurringJournalForm form, int? userId)
		{
			var t = await _db.RecurringJournals.FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == companyId && x.DeletedAt == null);
			if (t == null) return new(null, "The recurring entry was not found");
			form.StartDate = t.StartDate;   // the schedule itself (frequency, day, start) is fixed once created
			var bad = Validate(form, creating: false);
			if (bad != null) return bad;
			t.Name = form.Name!.Trim(); t.NameEn = string.IsNullOrWhiteSpace(form.NameEn) ? null : form.NameEn.Trim();
			t.EndDate = form.EndDate?.Date; t.AutoPost = form.AutoPost; t.ReverseNextPeriod = form.ReverseNextPeriod; t.IsActive = form.IsActive;
			t.UpdatedBy = userId; t.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync();
			return null;
		}

		public async Task<RecurringRefusal?> DeleteAsync(int companyId, int id, int? userId)
		{
			var t = await _db.RecurringJournals.FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == companyId && x.DeletedAt == null);
			if (t == null) return new(null, "The recurring entry was not found");
			// Soft delete: the entries it already posted stay, and the run history still names it.
			t.DeletedAt = DateTime.UtcNow; t.IsActive = false; t.UpdatedBy = userId; t.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync();
			return null;
		}

		// ------------------------------------------------------------------ auto-reversal

		public async Task<RecurringRefusal?> ScheduleReversalAsync(int companyId, int entryId, DateTime reverseOn, int? userId)
		{
			var e = await _db.JournalEntries.AsNoTracking().FirstOrDefaultAsync(x => x.ID == entryId && x.CompanyID == companyId);
			if (e == null) return new(null, "Journal entry not found");
			if (e.Status != "Posted") return new(null, "An entry that is not posted cannot be reversed");
			if (e.ReversedByEntryId != null) return new(null, "This entry already has a reversal attached");
			// a document's entry is cancelled from the document, never reversed on a schedule (ManualReversalGuard)
			if (ManualReversalGuard.IsDocumentOwned(e.SourceType, e.SourceId)) return new(null, ManualReversalGuard.RefusalKey);
			if (reverseOn.Date <= e.EntryDate.Date) return new("reverseOn", "The automatic reversal must fall after the entry's date");
			var row = await _db.JournalAutoReversals.FirstOrDefaultAsync(x => x.JournalEntryId == entryId && x.CompanyID == companyId);
			if (row != null && row.Status == JournalAutoReversalStatuses.Done) return new(null, "This entry already has a reversal attached");
			if (row == null) { row = new JournalAutoReversal { CompanyID = companyId, JournalEntryId = entryId, CreatedBy = userId, CreatedAt = DateTime.UtcNow }; _db.JournalAutoReversals.Add(row); }
			row.ReverseOn = reverseOn.Date; row.Status = JournalAutoReversalStatuses.Pending; row.LastError = null;
			await _db.SaveChangesAsync();
			return null;
		}

		public async Task<RecurringRefusal?> CancelReversalAsync(int companyId, int id, int? userId)
		{
			var row = await _db.JournalAutoReversals.FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == companyId);
			if (row == null || row.Status != JournalAutoReversalStatuses.Pending) return new(null, "There is no pending automatic reversal to cancel");
			row.Status = JournalAutoReversalStatuses.Cancelled; row.DoneBy = userId; row.DoneAt = DateTime.UtcNow;
			await _db.SaveChangesAsync();
			return null;
		}

		// ------------------------------------------------------------------ the run

		public async Task<RecurringRunResult> RunDueAsync(int companyId, DateTime asOf, int? userId)
		{
			var result = new RecurringRunResult();
			var day = asOf.Date;
			var ids = await _db.RecurringJournals.AsNoTracking()
				.Where(t => t.CompanyID == companyId && t.IsActive && t.DeletedAt == null && t.NextRunDate <= day)
				.OrderBy(t => t.NextRunDate).Select(t => t.ID).ToListAsync();
			foreach (var id in ids)
				await RunTemplateAsync(companyId, id, day, userId, result);
			await RunReversalsAsync(companyId, day, userId, result);
			return result;
		}

		private async Task RunTemplateAsync(int companyId, int id, DateTime day, int? userId, RecurringRunResult result)
		{
			for (var guard = 0; guard < 60; guard++)
			{
				// Re-read every round: a rolled-back round clears the change tracker (ScopedTx).
				var t = await _db.RecurringJournals.AsNoTracking().Include(x => x.Lines)
					.FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == companyId && x.IsActive && x.DeletedAt == null);
				if (t == null || t.NextRunDate > day || (t.EndDate != null && t.NextRunDate > t.EndDate.Value)) return;
				var date = t.NextRunDate.Date;
				var name = t.Name;

				var earlier = await _db.RecurringJournalRuns.AsNoTracking().FirstOrDefaultAsync(r => r.RecurringJournalId == id && r.RunDate == date);
				if (earlier != null && earlier.Status != "Failed")
				{
					// Already written (another run got there first): only move the schedule on.
					await AdvanceAsync(id, date, t.Frequency, t.DayOfMonth, userId);
					continue;
				}

				var total = t.Lines.Sum(l => l.Debit);
				var decision = await AccountingApproval.DecideJournalAsync(_db, companyId, AccountingApproval.JournalAct.CreateAndPost, total, userId, userId);
				var post = t.AutoPost && !decision.ForceDraft;
				var input = new JournalEntryInput
				{
					CompanyID = companyId, EntryDate = date, JournalType = "Recurring",
					Description = name, DescriptionEn = t.NameEn ?? name,
					SourceType = SourceType, SourceId = t.ID,
					Lines = t.Lines.OrderBy(l => l.LineNo).Select(l => new JournalLineInput
					{
						AccountId = l.AccountId, Debit = l.Debit, Credit = l.Credit, CostCenterId = l.CostCenterId,
						ProjectId = l.ProjectId, Description = l.Description, DescriptionEn = l.DescriptionEn,
					}).ToList(),
				};

				string? error = null;
				await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))
				{
					try
					{
						// The run row first: its unique (template, date) index stops a second run of the same date
						// before any entry is written.
						var run = earlier != null
							? await _db.RecurringJournalRuns.FirstAsync(r => r.ID == earlier.ID)
							: _db.RecurringJournalRuns.Add(new RecurringJournalRun { CompanyID = companyId, RecurringJournalId = id, RunDate = date }).Entity;
						run.Status = post ? "Posted" : "Draft"; run.Error = null; run.CreatedBy = userId; run.CreatedAt = DateTime.UtcNow;
						await _db.SaveChangesAsync();

						var (ok, err, entry) = post ? await _journals.CreateAndPostAsync(input, userId) : await _journals.CreateDraftAsync(input, userId);
						if (!ok || entry == null) error = err ?? "The entry could not be saved";
						else
						{
							run.JournalEntryId = entry.ID;
							if (t.ReverseNextPeriod)
								_db.JournalAutoReversals.Add(new JournalAutoReversal
								{
									CompanyID = companyId, JournalEntryId = entry.ID, ReverseOn = RecurringSchedule.ReverseOnFor(date),
									Status = JournalAutoReversalStatuses.Pending, CreatedBy = userId, CreatedAt = DateTime.UtcNow,
								});
							var tr = await _db.RecurringJournals.FirstAsync(x => x.ID == id);
							tr.LastRunDate = date; tr.NextRunDate = RecurringSchedule.Next(date, t.Frequency, t.DayOfMonth);
							await _db.SaveChangesAsync();
							await tx.CommitAsync();
							if (post) result.Posted++; else result.Drafts++;
						}
					}
					catch (DbUpdateException)
					{
						error = "Another run is writing this date — run again in a moment";
					}
					if (error != null) await tx.RollbackAsync();
				}

				if (error != null)
				{
					result.Failures.Add(new RecurringRunFailure(name, date, error, total));
					await RecordFailureAsync(companyId, id, date, error, userId);
					return;   // the schedule stays on this date, so the next run retries it
				}
			}
		}

		private async Task AdvanceAsync(int id, DateTime date, string frequency, int dayOfMonth, int? userId)
		{
			var t = await _db.RecurringJournals.FirstAsync(x => x.ID == id);
			if (t.NextRunDate.Date != date) return;
			t.LastRunDate = date; t.NextRunDate = RecurringSchedule.Next(date, frequency, dayOfMonth); t.UpdatedBy = userId; t.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync();
		}

		private async Task RecordFailureAsync(int companyId, int id, DateTime date, string error, int? userId)
		{
			try
			{
				var run = await _db.RecurringJournalRuns.FirstOrDefaultAsync(r => r.RecurringJournalId == id && r.RunDate == date);
				if (run == null) { run = new RecurringJournalRun { CompanyID = companyId, RecurringJournalId = id, RunDate = date }; _db.RecurringJournalRuns.Add(run); }
				if (run.Status != "Posted" && run.Status != "Draft")
				{
					run.Status = "Failed"; run.Error = error.Length > 400 ? error[..400] : error; run.CreatedBy = userId; run.CreatedAt = DateTime.UtcNow; run.JournalEntryId = null;
					await _db.SaveChangesAsync();
				}
			}
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); }   // a concurrent run owns the row; its outcome stands
		}

		private async Task RunReversalsAsync(int companyId, DateTime day, int? userId, RecurringRunResult result)
		{
			var due = await _db.JournalAutoReversals.AsNoTracking()
				.Where(r => r.CompanyID == companyId && r.Status == JournalAutoReversalStatuses.Pending && r.ReverseOn <= day)
				.OrderBy(r => r.ReverseOn).ToListAsync();
			foreach (var r in due)
			{
				var e = await _db.JournalEntries.AsNoTracking().Where(x => x.ID == r.JournalEntryId && x.CompanyID == companyId)
					.Select(x => new { x.EntryNo, x.Status, x.ReversedByEntryId, x.SourceType, x.SourceId }).FirstOrDefaultAsync();
				var what = e?.EntryNo ?? ("#" + r.JournalEntryId);
				string? error = null; int? reversalId = null; decimal amount = 0m;
				if (e == null) error = "Journal entry not found";
				else if (e.ReversedByEntryId != null) reversalId = e.ReversedByEntryId;   // reversed by hand meanwhile: done
				else if (e.Status != "Posted") error = "An entry that is not posted cannot be reversed";
				// a schedule made before the guard, on a document's entry: refused, stays visible as pending with the reason
				else if (ManualReversalGuard.IsDocumentOwned(e.SourceType, e.SourceId)) error = ManualReversalGuard.RefusalKey;
				else
				{
					var decision = await AccountingApproval.DecideForEntryAsync(_db, companyId, r.JournalEntryId, AccountingApproval.JournalAct.Reverse, userId);
					if (decision != null) amount = decision.Total;
					if (decision == null) error = "Journal entry not found";
					else if (!decision.Allowed) error = decision.Refusal ?? AccountingApproval.ChiefRequired;
					else
					{
						await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
						var (ok, err, rid) = await _journals.ReverseAsync(r.JournalEntryId, userId, AutoReversalReasonAr, r.ReverseOn, companyId);
						if (ok && rid != null)
						{
							var row = await _db.JournalAutoReversals.FirstAsync(x => x.ID == r.ID);
							row.Status = JournalAutoReversalStatuses.Done; row.ReversalEntryId = rid; row.LastError = null; row.DoneBy = userId; row.DoneAt = DateTime.UtcNow;
							await _db.SaveChangesAsync();
							await tx.CommitAsync();
							result.Reversed++;
							continue;
						}
						error = err ?? "The reversal could not be saved";
						await tx.RollbackAsync();
					}
				}

				var keep = await _db.JournalAutoReversals.FirstAsync(x => x.ID == r.ID);
				if (reversalId != null)
				{
					keep.Status = JournalAutoReversalStatuses.Done; keep.ReversalEntryId = reversalId; keep.LastError = null; keep.DoneBy = userId; keep.DoneAt = DateTime.UtcNow;
				}
				else
				{
					keep.LastError = error!.Length > 400 ? error[..400] : error;   // stays Pending: the next run tries again
					result.Failures.Add(new RecurringRunFailure(what, r.ReverseOn, error, amount));
				}
				await _db.SaveChangesAsync();
			}
		}

		// ------------------------------------------------------------------ reads

		public async Task<(int templates, int reversals)> DueCountAsync(int companyId, DateTime asOf)
		{
			var d = asOf.Date;
			var t = await _db.RecurringJournals.AsNoTracking().CountAsync(x => x.CompanyID == companyId && x.IsActive && x.DeletedAt == null && x.NextRunDate <= d && (x.EndDate == null || x.NextRunDate <= x.EndDate));
			var r = await _db.JournalAutoReversals.AsNoTracking().CountAsync(x => x.CompanyID == companyId && x.Status == JournalAutoReversalStatuses.Pending && x.ReverseOn <= d);
			return (t, r);
		}

		public async Task<(List<RecurringJournalRow> rows, int total)> ListAsync(int companyId, string? q, int page, int pageSize, DateTime asOf)
		{
			var d = asOf.Date;
			var query = _db.RecurringJournals.AsNoTracking().Where(x => x.CompanyID == companyId && x.DeletedAt == null);
			if (!string.IsNullOrWhiteSpace(q))
			{
				var s = q.Trim();
				query = query.Where(x => x.Name.Contains(s) || (x.NameEn != null && x.NameEn.Contains(s)));
			}
			var total = await query.CountAsync();
			pageSize = Math.Clamp(pageSize, 5, 100); page = Math.Max(1, page);
			var rows = await query.OrderByDescending(x => x.IsActive).ThenBy(x => x.NextRunDate).ThenBy(x => x.ID)
				.Skip((page - 1) * pageSize).Take(pageSize)
				.Select(x => new RecurringJournalRow
				{
					Id = x.ID, Name = x.Name, NameEn = x.NameEn, Frequency = x.Frequency, DayOfMonth = x.DayOfMonth,
					StartDate = x.StartDate, EndDate = x.EndDate, NextRunDate = x.NextRunDate, LastRunDate = x.LastRunDate,
					AutoPost = x.AutoPost, ReverseNextPeriod = x.ReverseNextPeriod, IsActive = x.IsActive,
					Amount = x.Lines.Sum(l => l.Debit),
					Runs = _db.RecurringJournalRuns.Count(r => r.RecurringJournalId == x.ID && r.Status != "Failed"),
					IsDue = x.IsActive && x.NextRunDate <= d && (x.EndDate == null || x.NextRunDate <= x.EndDate),
				}).ToListAsync();
			return (rows, total);
		}

		private IQueryable<AutoReversalRow> ReversalRows(int companyId, DateTime d) =>
			from r in _db.JournalAutoReversals.AsNoTracking()
			join e in _db.JournalEntries.AsNoTracking() on r.JournalEntryId equals e.ID
			where r.CompanyID == companyId && e.CompanyID == companyId
			select new AutoReversalRow
			{
				Id = r.ID, JournalEntryId = r.JournalEntryId, EntryNo = e.EntryNo, EntryDate = e.EntryDate,
				Description = e.Description, DescriptionEn = e.DescriptionEn,
				Amount = _db.JournalEntryLines.Where(l => l.JournalEntryId == e.ID).Sum(l => (decimal?)l.Debit) ?? 0m,
				ReverseOn = r.ReverseOn, Status = r.Status, ReversalEntryId = r.ReversalEntryId,
				ReversalNo = _db.JournalEntries.Where(x => x.ID == r.ReversalEntryId).Select(x => x.EntryNo).FirstOrDefault(),
				LastError = r.LastError,
				IsDue = r.Status == JournalAutoReversalStatuses.Pending && r.ReverseOn <= d,
			};

		public Task<List<AutoReversalRow>> ReversalsAsync(int companyId, DateTime asOf, int take = 50)
			=> ReversalRows(companyId, asOf.Date)
				.OrderBy(r => r.Status == JournalAutoReversalStatuses.Pending ? 0 : 1).ThenBy(r => r.ReverseOn)
				.Take(take).ToListAsync();

		public Task<AutoReversalRow?> ReversalForEntryAsync(int companyId, int entryId, DateTime asOf)
			=> ReversalRows(companyId, asOf.Date).Where(r => r.JournalEntryId == entryId).FirstOrDefaultAsync();
	}
}
