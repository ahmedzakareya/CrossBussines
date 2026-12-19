using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	/// <summary>
	/// GAPS §19 PHASE 1: the sales rep's daily cash handover.
	///
	/// A rep collects into a cash box in their custody (CashBox.CustodianEmployeeId; its own ledger account). At the end
	/// of the day the treasury counts the cash and receives it: that is an internal cash transfer from the box's account
	/// to a cash or bank account, posted by the one existing writer (IBankService.TransferAsync, which posts through
	/// JournalEntryService and records JournalEntry.CashTransferred). Nothing is copied and no table is added:
	///   - what the rep holds is the LEDGER balance of the box's account (posted and reversed entries; drafts do not count);
	///   - the history is the box account's own entries.
	/// A shortage is not written off here: receiving less than the balance leaves the difference on the rep's box, where
	/// it stays visible until it is handed in or settled. Receiving more than the balance is refused.
	///
	/// Constructed with `new`, like SalesRepRouteService, so no DI registration is needed.
	/// </summary>
	public sealed class RepCashHandoverService
	{
		private readonly CrossDbContext _db;
		public RepCashHandoverService(CrossDbContext db) { _db = db; }

		public sealed record Row(int BoxId, string Box, string? BoxEn, int CustodianId, string Custodian, string? CustodianEn, string? Photo,
			int AccountId, string AccountCode, decimal Balance, decimal InToday, decimal OutToday, DateTime? LastOutAt, decimal LastOutAmount);

		public sealed record Refusal(string Field, string Message, object[] Args);

		public const string AmountRequired = "Enter the amount you counted";
		public const string AmountOverBalance = "The counted amount cannot be more than the rep holds ({0})";
		public const string AccountRequired = "Choose the cash or bank account that receives the cash";
		public const string BoxNotFound = "This cash box is not in anyone's custody";
		public const string NotesTooLong = "Notes are 200 characters at most";

		/// The rule, pure: tested without a database.
		public static Refusal? Check(decimal balance, decimal? counted, int? toAccountId, IReadOnlySet<int> receiving, string? notes)
		{
			if (counted is not > 0) return new("amount", AmountRequired, Array.Empty<object>());
			if (counted > balance) return new("amount", AmountOverBalance, new object[] { balance });
			if (toAccountId is not int to || !receiving.Contains(to)) return new("toAccountId", AccountRequired, Array.Empty<object>());
			if ((notes?.Trim().Length ?? 0) > 200) return new("notes", NotesTooLong, Array.Empty<object>());
			return null;
		}

		/// The ledger balance of one account: posted entries, and reversed ones with their mirror (the two cancel).
		public async Task<decimal> BalanceAsync(int companyId, int accountId, CancellationToken ct = default) =>
			await (from l in _db.JournalEntryLines.AsNoTracking()
				   join e in _db.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
				   where l.AccountId == accountId && e.CompanyID == companyId && (e.Status == "Posted" || e.Status == "Reversed")
				   select (decimal?)(l.Debit - l.Credit)).SumAsync(ct) ?? 0m;

		/// Accounts that may receive a rep's cash: the company's cash and bank accounts, except any box in someone's custody.
		public async Task<HashSet<int>> ReceivingAccountIdsAsync(int companyId, CancellationToken ct = default)
		{
			var ids = await CashAccounts.IdsAsync(_db, companyId, ct);
			var custody = await _db.CashBoxes.AsNoTracking().Where(b => b.CompanyID == companyId && b.CustodianEmployeeId != null).Select(b => b.GlAccountId).ToListAsync(ct);
			ids.ExceptWith(custody);
			return ids;
		}

		/// Every active cash box in someone's custody, with what it holds now and what moved today; most cash first.
		public async Task<(List<Row> rows, int total)> ListAsync(int companyId, string? q, int page, int pageSize, DateTime today, CancellationToken ct = default)
		{
			var boxes = await (from b in _db.CashBoxes.AsNoTracking()
							   join e in _db.Employee.AsNoTracking() on b.CustodianEmployeeId equals e.ID
							   join a in _db.Accounts.AsNoTracking() on b.GlAccountId equals a.ID
							   where b.CompanyID == companyId && b.IsActive && a.CompanyID == companyId
							   select new { BoxId = b.ID, b.Name, b.NameEn, Emp = e.ID, e.FullName, e.FullNameEn, e.ProfileImage, AccountId = a.ID, a.Code })
				.ToListAsync(ct);
			if (!string.IsNullOrWhiteSpace(q))
			{
				var s = q.Trim();
				boxes = boxes.Where(b => (b.Name + " " + b.NameEn + " " + b.FullName + " " + b.FullNameEn + " " + b.Code).Contains(s, StringComparison.OrdinalIgnoreCase)).ToList();
			}
			var accIds = boxes.Select(b => b.AccountId).Distinct().ToList();
			var day = today.Date; var next = day.AddDays(1);
			var lines = await (from l in _db.JournalEntryLines.AsNoTracking()
							   join e in _db.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
							   where accIds.Contains(l.AccountId) && e.CompanyID == companyId && (e.Status == "Posted" || e.Status == "Reversed")
							   select new { l.AccountId, l.Debit, l.Credit, e.EntryDate, e.SourceType, EntryId = e.ID }).ToListAsync(ct);
			var rows = boxes.Select(b =>
			{
				var mine = lines.Where(l => l.AccountId == b.AccountId).ToList();
				var outs = mine.Where(l => l.SourceType == "Transfer" && l.Credit > 0).OrderByDescending(l => l.EntryDate).ThenByDescending(l => l.EntryId).ToList();
				return new Row(b.BoxId, b.Name, b.NameEn, b.Emp, b.FullName, b.FullNameEn, b.ProfileImage, b.AccountId, b.Code,
					mine.Sum(l => l.Debit - l.Credit),
					mine.Where(l => l.EntryDate >= day && l.EntryDate < next).Sum(l => l.Debit),
					outs.Where(l => l.EntryDate >= day && l.EntryDate < next).Sum(l => l.Credit),
					outs.FirstOrDefault()?.EntryDate, outs.FirstOrDefault()?.Credit ?? 0m);
			}).OrderByDescending(r => r.Balance).ThenBy(r => r.Custodian).ToList();
			var total = rows.Count;
			return (rows.Skip((Math.Max(1, page) - 1) * pageSize).Take(pageSize).ToList(), total);
		}

		/// Receive the counted cash from a rep's box into a receiving account, dated today by the server.
		public async Task<Refusal?> ReceiveAsync(IBankService banks, int companyId, int boxId, decimal? counted, int? toAccountId, string? notes, int? userId, DateTime today, CancellationToken ct = default)
		{
			var box = await (from b in _db.CashBoxes.AsNoTracking()
							 join e in _db.Employee.AsNoTracking() on b.CustodianEmployeeId equals e.ID
							 where b.ID == boxId && b.CompanyID == companyId && b.IsActive
							 select new { b.GlAccountId, e.FullName }).FirstOrDefaultAsync(ct);
			if (box == null) return new("", BoxNotFound, Array.Empty<object>());
			var balance = await BalanceAsync(companyId, box.GlAccountId, ct);
			var refusal = Check(balance, counted, toAccountId, await ReceivingAccountIdsAsync(companyId, ct), notes);
			if (refusal != null) return refusal;
			var text = "تسليم نقدية المندوب " + box.FullName + (string.IsNullOrWhiteSpace(notes) ? "" : " — " + notes.Trim());
			var (ok, err) = await banks.TransferAsync(companyId, box.GlAccountId, toAccountId!.Value, counted!.Value, today.Date, text, userId);
			return ok ? null : new("", err ?? AccountRequired, Array.Empty<object>());
		}

		// ------------------------------------------------------------------ who holds a box
		public const string CustodianNotEmployee = "Choose an active employee of this company";
		public const string CustodianBoxNotEmpty = "Hand in the cash first: the box still holds {0}";
		public const string CashBoxNotFound = "Cash box not found";

		/// Whether an employee may be named custodian (null clears it). Active and of this company.
		public async Task<bool> IsEligibleCustodianAsync(int companyId, int? employeeId, CancellationToken ct = default) =>
			employeeId == null || await _db.Employee.AsNoTracking().AnyAsync(e => e.ID == employeeId && e.EmpCompanyID == companyId && e.IsActive, ct);

		/// Give a box to an employee, or take it back. Only an EMPTY box changes hands: otherwise the new custodian would
		/// answer for cash the previous one collected.
		public async Task<Refusal?> SetCustodianAsync(int companyId, int boxId, int? employeeId, CancellationToken ct = default)
		{
			var box = await _db.CashBoxes.FirstOrDefaultAsync(b => b.ID == boxId && b.CompanyID == companyId, ct);
			if (box == null) return new("", CashBoxNotFound, Array.Empty<object>());
			if (box.CustodianEmployeeId == employeeId) return null;
			if (!await IsEligibleCustodianAsync(companyId, employeeId, ct)) return new("custodianEmployeeId", CustodianNotEmployee, Array.Empty<object>());
			var balance = await BalanceAsync(companyId, box.GlAccountId, ct);
			if (balance != 0m) return new("custodianEmployeeId", CustodianBoxNotEmpty, new object[] { balance });
			box.CustodianEmployeeId = employeeId;
			await _db.SaveChangesAsync(ct);
			return null;
		}
	}
}
