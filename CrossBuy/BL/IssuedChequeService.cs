using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// =================================================================================================================
	// ACCOUNTING PHASE 1 (item 10): CHEQUES WE WRITE, AND THE DUE DATE OF EVERY CHEQUE.
	//
	// The model is the mirror of ChequeService (customers' cheques), which is left as it is:
	//   ISSUE  — to a supplier: a payment voucher through PayableService.CreatePaymentAsync (unchanged; it settles the
	//            oldest open invoices), whose credit account is the company's cheques-payable account, not the bank.
	//            To anyone else: Dr the account the cheque pays / Cr cheques payable.
	//   CLEAR  — the bank paid it: Dr cheques payable / Cr the bank's GL account. A cheque is payable when presented, so an early date is accepted with its reason.
	//   VOID   — cancelled before the bank paid it: the issue entry is reversed through JournalEntryService.ReverseAsync,
	//            after the journal rule (AccountingApproval.DecideForEntryAsync: a material entry needs another chief
	//            accountant). A supplier payment is marked Reversed and its allocations get equal and opposite rows.
	// The GL is written only through JournalEntryService (the supplier payment posts through it inside PayableService).
	//
	// DUE DATES. A cheque dated later than the day it was written is post-dated. Its stage is DERIVED, never stored:
	// on its due date it moves to "due" by itself (Stage), so no job can forget to move it and no row can disagree with
	// the calendar. ChequeDueFollowUp turns each due date into a task a few days ahead, for both sides.
	//
	// The cheques-payable account is a setting the accountant picks (ChequeSetting); no account code is named here.
	// A cheque at or above the approval threshold is written only by a chief accountant, like any payment voucher.
	// =================================================================================================================

	public sealed record IssuedChequeRefusal(string? Field, string Message, params object[] Args);

	public static class IssuedChequePayees
	{
		public const string Vendor = "Vendor";
		public const string Other = "Other";
	}

	public static class ChequeStages
	{
		public const string Waiting = "Waiting";   // outstanding, its date not reached yet (post-dated)
		public const string Due = "Due";           // outstanding (or in hand), its date reached
		public const string Done = "Done";         // cleared, voided or bounced
	}

	public sealed class IssuedChequeForm
	{
		public string? ChequeNo { get; set; }
		public int? BankAccountId { get; set; }
		public string? PayeeKind { get; set; }
		public int? VendorId { get; set; }
		public string? PayeeName { get; set; }
		public int? DebitAccountId { get; set; }
		public decimal? Amount { get; set; }
		public DateTime? IssueDate { get; set; }
		public DateTime? DueDate { get; set; }
		public string? Memo { get; set; }
	}

	public sealed class IssuedChequeActionForm
	{
		public int Id { get; set; }
		public DateTime? Date { get; set; }
		public string? Reason { get; set; }
	}

	public sealed record IssuedChequeRow(int Id, string ChequeNo, string BankName, string? BankNameEn, string PayeeName, bool IsVendor,
		decimal Amount, DateTime IssueDate, DateTime DueDate, string Status, string? IssueEntryNo, int? IssueEntryId, string? ClearingEntryNo,
		int? ClearingEntryId, DateTime? ClearedDate, string? VoidReason, string? Memo)
	{
		public bool IsPostDated => DueDate > IssueDate;
		public string Stage(DateTime today) => IssuedChequeService.Stage(Status, DueDate, today);
	}

	public sealed record IssuedChequeTotals(int Outstanding, decimal OutstandingAmount, int Waiting, decimal WaitingAmount, int Due, decimal DueAmount);

	public sealed record ChequeDueRow(string Side, int Id, string ChequeNo, string Party, string? Bank, decimal Amount, DateTime DueDate)
	{
		public int DaysLeft(DateTime today) => (DueDate.Date - today.Date).Days;
	}

	public sealed record ChequeSettingsView(int? IssuedPayableAccountId, int ReminderDays);

	public interface IIssuedChequeService
	{
		Task<(IssuedChequeRefusal? Refusal, int? Id)> IssueAsync(int companyId, IssuedChequeForm f, int? actorId, CancellationToken ct = default);
		Task<IssuedChequeRefusal?> ClearAsync(int companyId, IssuedChequeActionForm f, int? actorId, CancellationToken ct = default);
		Task<IssuedChequeRefusal?> VoidAsync(int companyId, IssuedChequeActionForm f, int? actorId, CancellationToken ct = default);
		Task<(List<IssuedChequeRow> Rows, int Total, IssuedChequeTotals Totals)> ListAsync(int companyId, string? q, string? stage, int page, int size, DateTime today, CancellationToken ct = default);
		Task<List<ChequeDueRow>> DueAsync(int companyId, DateTime today, int horizonDays, string? side, bool arabic, CancellationToken ct = default);
		Task<ChequeSettingsView> SettingsAsync(int companyId, CancellationToken ct = default);
		Task<IssuedChequeRefusal?> SaveSettingsAsync(int companyId, int? payableAccountId, int? reminderDays, int? actorId, CancellationToken ct = default);
		Task<List<(int Id, string Name)>> BanksAsync(int companyId);
	}

	public sealed class IssuedChequeService : IIssuedChequeService
	{
		public const string SourceIssue = "IssuedCheque";
		public const string SourceClear = "IssuedChequeClearing";
		public const string PaymentMethod = "Cheque";
		public const int MaxReminderDays = 60;

		// English keys, localized by the controller (L[...]); {0} placeholders are filled from Args.
		public const string MsgNoRequired = "Enter the cheque number";
		public const string MsgNoTooLong = "The cheque number is at most 40 characters";
		public const string MsgNoDuplicate = "Cheque {0} is already written on this bank account";
		public const string MsgBankRequired = "Pick the bank account the cheque is drawn on";
		public const string MsgBankNotFound = "The bank account was not found or is inactive";
		public const string MsgBankForeign = "Only a bank account in the company currency can be used for cheques for now";
		public const string MsgPayeeKind = "Choose who the cheque is for";
		public const string MsgVendorRequired = "Pick the supplier";
		public const string MsgVendorNotFound = "The supplier was not found";
		public const string MsgPayeeRequired = "Enter the payee's name";
		public const string MsgDebitRequired = "Pick the account the cheque pays";
		public const string MsgDebitNotUsable = "The account must be an active posting account";
		public const string MsgDebitIsBankOrPayable = "The cheque cannot pay the bank account or the cheques-payable account itself";
		public const string MsgAmount = "The amount must be greater than zero";
		public const string MsgIssueDate = "The issue date is required";
		public const string MsgDueDate = "The date on the cheque is required";
		public const string MsgDueBeforeIssue = "The date on the cheque cannot be before the issue date";
		public const string MsgNoSetting = "Choose the cheques-payable account in the cheque settings first";
		public const string MsgChief = "The amount ({0}) is at or above the approval threshold: only the chief accountant can write this cheque";
		public const string MsgNotFound = "Cheque not found";
		public const string MsgNotOutstanding = "Only an outstanding cheque can be cleared or voided";
		public const string MsgClearDate = "The clearing date is required";
		// A cheque is payable when it is presented (the Geneva rule Kuwait follows): a post-dated cheque can be paid before
		// its date. That is recorded as it happened, with the reason, never refused (the register must match the bank).
		public const string MsgEarlyReason = "The bank paid it before the date written on it ({0}). Write why, for example: the payee presented it early";
		public const string MsgVoidReason = "Say why the cheque is voided";
		public const string MsgAlreadyChanged = "Someone else changed this cheque a moment ago; reload and try again";
		public const string MsgPaymentReadBack = "The payment voucher could not be read back";
		public const string MsgSettingAccount = "The cheques-payable account must be an active liability posting account";
		public const string MsgReminderDays = "The reminder must be between 0 and {0} days";
		public const string MsgVoidReasonEntry = "Cheque {0} voided: {1}";

		private readonly CrossDbContext _db;
		private readonly IPayableService _ap;
		private readonly IJournalEntryService _journals;
		private readonly ICurrencyService _currency;
		private readonly ICurrencyRounding _rounding;

		public IssuedChequeService(CrossDbContext db, IPayableService ap, IJournalEntryService journals, ICurrencyService currency, ICurrencyRounding rounding)
		{ _db = db; _ap = ap; _journals = journals; _currency = currency; _rounding = rounding; }

		// ---------------------------------------------------------------------------------------------------- pure rules

		/// Where a cheque stands on <paramref name="today"/>. Received cheques use the same rule (InHand = outstanding).
		public static string Stage(string status, DateTime dueDate, DateTime today)
		{
			var open = status == IssuedChequeStatuses.Outstanding || status == ReceiptCheque.InHand;
			if (!open) return ChequeStages.Done;
			return dueDate.Date <= today.Date ? ChequeStages.Due : ChequeStages.Waiting;
		}

		/// The checks that need nothing but the form (and the bank/vendor/account facts already read).
		public static IssuedChequeRefusal? CheckForm(IssuedChequeForm f)
		{
			var no = f.ChequeNo?.Trim();
			if (string.IsNullOrEmpty(no)) return new("chequeNo", MsgNoRequired);
			if (no.Length > 40) return new("chequeNo", MsgNoTooLong);
			if (f.BankAccountId is not > 0) return new("bankAccountId", MsgBankRequired);
			if (f.PayeeKind != IssuedChequePayees.Vendor && f.PayeeKind != IssuedChequePayees.Other) return new("payeeKind", MsgPayeeKind);
			if (f.PayeeKind == IssuedChequePayees.Vendor && f.VendorId is not > 0) return new("vendorId", MsgVendorRequired);
			if (f.PayeeKind == IssuedChequePayees.Other)
			{
				if (string.IsNullOrWhiteSpace(f.PayeeName)) return new("payeeName", MsgPayeeRequired);
				if (f.DebitAccountId is not > 0) return new("debitAccountId", MsgDebitRequired);
			}
			if (f.Amount is not > 0) return new("amount", MsgAmount);
			if (f.IssueDate == null) return new("issueDate", MsgIssueDate);
			if (f.DueDate == null) return new("dueDate", MsgDueDate);
			if (f.DueDate.Value.Date < f.IssueDate.Value.Date) return new("dueDate", MsgDueBeforeIssue);
			return null;
		}

		public static IssuedChequeRefusal? CheckClear(DateTime? date, DateTime dueDate, string? reason = null)
		{
			if (date == null) return new("date", MsgClearDate);
			if (date.Value.Date < dueDate.Date && string.IsNullOrWhiteSpace(reason))
				return new("reason", MsgEarlyReason, dueDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
			return null;
		}

		public static IssuedChequeRefusal? CheckSettings(int? reminderDays)
		{
			if (reminderDays is not int d || d < 0 || d > MaxReminderDays) return new("reminderDays", MsgReminderDays, MaxReminderDays);
			return null;
		}

		// ----------------------------------------------------------------------------------------------------- reads

		public async Task<List<(int Id, string Name)>> BanksAsync(int companyId)
		{
			var isAr = EmployeeNames.Arabic;
			var rows = await _db.BankAccounts.AsNoTracking().Where(b => b.CompanyID == companyId && b.IsActive)
				.OrderBy(b => b.BankName).Select(b => new { b.ID, b.BankName, b.BankNameEn, b.AccountNumber }).ToListAsync();
			return rows.Select(b => (b.ID, (isAr ? b.BankName : DisplayName.Or(b.BankNameEn, b.BankName)) + (string.IsNullOrWhiteSpace(b.AccountNumber) ? "" : " — " + b.AccountNumber))).ToList();
		}

		public async Task<ChequeSettingsView> SettingsAsync(int companyId, CancellationToken ct = default)
		{
			var s = await _db.ChequeSettings.AsNoTracking().FirstOrDefaultAsync(x => x.CompanyID == companyId, ct);
			return new(s?.IssuedPayableAccountId, s?.ReminderDays ?? 3);
		}

		/// The register, filtered and ordered BEFORE it is projected: EF cannot compose a filter or an order over a record
		/// built with a constructor, so nothing is added to the query after the final select except paging.
		internal IQueryable<IssuedChequeRow> RowsQuery(int companyId, string? q = null, string? stage = null, DateTime? today = null)
		{
			var day = (today ?? DateTime.Today).Date;
			var src = from c in _db.IssuedCheques.AsNoTracking()
					  where c.CompanyID == companyId
					  join b in _db.BankAccounts.AsNoTracking() on c.BankAccountId equals b.ID
					  select new { c, b };
			foreach (var t in SearchTerms.Parse(q))
			{
				var term = t;
				src = src.Where(x => x.c.ChequeNo.Contains(term) || x.c.PayeeName.Contains(term) || x.b.BankName.Contains(term) || (x.c.Memo != null && x.c.Memo.Contains(term)));
			}
			src = stage switch
			{
				ChequeStages.Waiting => src.Where(x => x.c.Status == IssuedChequeStatuses.Outstanding && x.c.DueDate > day),
				ChequeStages.Due => src.Where(x => x.c.Status == IssuedChequeStatuses.Outstanding && x.c.DueDate <= day),
				IssuedChequeStatuses.Cleared => src.Where(x => x.c.Status == IssuedChequeStatuses.Cleared),
				IssuedChequeStatuses.Voided => src.Where(x => x.c.Status == IssuedChequeStatuses.Voided),
				_ => src,
			};
			return from x in src
				   join ie in _db.JournalEntries.AsNoTracking() on x.c.IssueEntryId equals (int?)ie.ID into iej
				   from ie in iej.DefaultIfEmpty()
				   join ce in _db.JournalEntries.AsNoTracking() on x.c.ClearingEntryId equals (int?)ce.ID into cej
				   from ce in cej.DefaultIfEmpty()
				   orderby (x.c.Status == IssuedChequeStatuses.Outstanding ? 0 : 1), x.c.DueDate, x.c.ID descending
				   select new IssuedChequeRow(x.c.ID, x.c.ChequeNo, x.b.BankName, x.b.BankNameEn, x.c.PayeeName, x.c.VendorId != null, x.c.Amount, x.c.IssueDate,
					   x.c.DueDate, x.c.Status, ie != null ? ie.EntryNo : null, x.c.IssueEntryId, ce != null ? ce.EntryNo : null, x.c.ClearingEntryId,
					   x.c.ClearedDate, x.c.VoidReason, x.c.Memo);
		}

		public async Task<(List<IssuedChequeRow> Rows, int Total, IssuedChequeTotals Totals)> ListAsync(int companyId, string? q, string? stage, int page, int size,
			DateTime today, CancellationToken ct = default)
		{
			var day = today.Date;
			var rows = RowsQuery(companyId, q, stage, day);
			var total = await rows.CountAsync(ct);
			if (page < 1) page = 1; if (size < 1) size = 20;
			var list = await rows.Skip((page - 1) * size).Take(size).ToListAsync(ct);

			var open = await _db.IssuedCheques.AsNoTracking().Where(c => c.CompanyID == companyId && c.Status == IssuedChequeStatuses.Outstanding)
				.Select(c => new { c.Amount, Due = c.DueDate <= day }).ToListAsync(ct);
			var totals = new IssuedChequeTotals(open.Count, open.Sum(x => x.Amount), open.Count(x => !x.Due), open.Where(x => !x.Due).Sum(x => x.Amount),
				open.Count(x => x.Due), open.Where(x => x.Due).Sum(x => x.Amount));
			return (list, total, totals);
		}

		/// Every open cheque, ours and our customers', whose date is on or before today + horizon, earliest first.
		public async Task<List<ChequeDueRow>> DueAsync(int companyId, DateTime today, int horizonDays, string? side, bool arabic, CancellationToken ct = default)
		{
			var until = today.Date.AddDays(Math.Max(0, horizonDays));
			var result = new List<ChequeDueRow>();
			if (side is null or "" or "Issued")
			{
				var issued = await (from c in _db.IssuedCheques.AsNoTracking()
									where c.CompanyID == companyId && c.Status == IssuedChequeStatuses.Outstanding && c.DueDate <= until
									join b in _db.BankAccounts.AsNoTracking() on c.BankAccountId equals b.ID
									select new { c.ID, c.ChequeNo, c.PayeeName, b.BankName, b.BankNameEn, c.Amount, c.DueDate }).ToListAsync(ct);
				result.AddRange(issued.Select(c => new ChequeDueRow("Issued", c.ID, c.ChequeNo, c.PayeeName, arabic ? c.BankName : DisplayName.Or(c.BankNameEn, c.BankName), c.Amount, c.DueDate)));
			}
			if (side is null or "" or "Received")
			{
				var received = await (from c in _db.ReceiptCheques.AsNoTracking()
									  where c.CompanyID == companyId && c.Status == ReceiptCheque.InHand && c.DueDate <= until
									  join r in _db.Receipts.AsNoTracking() on c.ReceiptID equals r.ID
									  join cu in _db.Customers.AsNoTracking() on r.CustomerId equals cu.ID
									  select new { c.ID, c.ChequeNo, cu.Name, cu.NameEn, c.Bank, Amount = r.AmountBase ?? r.Amount, c.DueDate }).ToListAsync(ct);
				result.AddRange(received.Select(c => new ChequeDueRow("Received", c.ID, c.ChequeNo, arabic ? c.Name : DisplayName.Or(c.NameEn, c.Name), c.Bank, c.Amount, c.DueDate)));
			}
			return result.OrderBy(r => r.DueDate).ThenBy(r => r.Side).ThenBy(r => r.Id).ToList();
		}

		// ---------------------------------------------------------------------------------------------------- writes

		private async Task<(bool Ok, string? Type)> AccountAsync(int companyId, int id, CancellationToken ct)
		{
			var a = await (from x in _db.Accounts.AsNoTracking()
						   where x.ID == id && x.CompanyID == companyId
						   join t in _db.AccountTypes.AsNoTracking() on x.AccountTypeId equals t.ID
						   select new { x.IsPostable, x.IsActive, t.Code }).FirstOrDefaultAsync(ct);
			return a == null || !a.IsPostable || !a.IsActive ? (false, null) : (true, a.Code);
		}

		public async Task<IssuedChequeRefusal?> SaveSettingsAsync(int companyId, int? payableAccountId, int? reminderDays, int? actorId, CancellationToken ct = default)
		{
			if (payableAccountId is int pid)
			{
				var (ok, type) = await AccountAsync(companyId, pid, ct);
				if (!ok || type != "LIAB") return new("issuedPayableAccountId", MsgSettingAccount);
			}
			var r = CheckSettings(reminderDays);
			if (r != null) return r;
			var s = await _db.ChequeSettings.FirstOrDefaultAsync(x => x.CompanyID == companyId, ct);
			if (s == null) { s = new ChequeSetting { CompanyID = companyId }; _db.ChequeSettings.Add(s); }
			s.IssuedPayableAccountId = payableAccountId; s.ReminderDays = reminderDays!.Value; s.UpdatedBy = actorId; s.UpdatedAt = DateTime.UtcNow;
			await _db.SaveChangesAsync(ct);
			return null;
		}

		public async Task<(IssuedChequeRefusal? Refusal, int? Id)> IssueAsync(int companyId, IssuedChequeForm f, int? actorId, CancellationToken ct = default)
		{
			var formRefusal = CheckForm(f);
			if (formRefusal != null) return (formRefusal, null);
			var no = f.ChequeNo!.Trim();

			var payable = (await SettingsAsync(companyId, ct)).IssuedPayableAccountId;
			if (payable is not int payableId || (await AccountAsync(companyId, payableId, ct)) is not (true, "LIAB")) return (new(null, MsgNoSetting), null);

			var bank = await _db.BankAccounts.AsNoTracking().Where(b => b.ID == f.BankAccountId && b.CompanyID == companyId && b.IsActive)
				.Select(b => new { b.ID, b.GlAccountId, b.CurrencyId }).FirstOrDefaultAsync(ct);
			if (bank == null || !(await AccountAsync(companyId, bank.GlAccountId, ct)).Ok) return (new("bankAccountId", MsgBankNotFound), null);
			var functional = await _currency.GetFunctionalCurrencyIdAsync(companyId, null);
			if (bank.CurrencyId != null && bank.CurrencyId != functional) return (new("bankAccountId", MsgBankForeign), null);

			if (await _db.IssuedCheques.AsNoTracking().AnyAsync(c => c.CompanyID == companyId && c.BankAccountId == bank.ID && c.ChequeNo == no && c.Status != IssuedChequeStatuses.Voided, ct))
				return (new("chequeNo", MsgNoDuplicate, no), null);

			string payee;
			if (f.PayeeKind == IssuedChequePayees.Vendor)
			{
				var ven = await _db.Vendors.AsNoTracking().Where(v => v.ID == f.VendorId && v.CompanyID == companyId).Select(v => new { v.Name }).FirstOrDefaultAsync(ct);
				if (ven == null) return (new("vendorId", MsgVendorNotFound), null);
				payee = ven.Name;
			}
			else
			{
				var debit = f.DebitAccountId!.Value;
				if (!(await AccountAsync(companyId, debit, ct)).Ok) return (new("debitAccountId", MsgDebitNotUsable), null);
				if (debit == bank.GlAccountId || debit == payableId) return (new("debitAccountId", MsgDebitIsBankOrPayable), null);
				payee = f.PayeeName!.Trim();
				if (payee.Length > 200) payee = payee[..200];
			}

			var dp = await _rounding.DecimalsAsync(companyId, null);
			var amount = Math.Round(f.Amount!.Value, dp, MidpointRounding.AwayFromZero);
			if (amount <= 0) return (new("amount", MsgAmount), null);
			if (AccountingApproval.NeedsChief(await AccountingApproval.ThresholdAsync(_db, companyId, ct), amount)
				&& !await AccountingApproval.IsChiefAsync(_db, companyId, actorId, ct))
				return (new(null, MsgChief, amount), null);

			var memo = string.IsNullOrWhiteSpace(f.Memo) ? null : f.Memo.Trim();
			if (memo is { Length: > 400 }) memo = memo[..400];
			var issueDate = f.IssueDate!.Value.Date;

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			try
			{
				var cheque = new IssuedCheque
				{
					CompanyID = companyId, ChequeNo = no, BankAccountId = bank.ID, PayeeName = payee, Amount = amount, IssueDate = issueDate,
					DueDate = f.DueDate!.Value.Date, Memo = memo, Status = IssuedChequeStatuses.Outstanding, PayableAccountId = payableId,
					CreatedBy = actorId, CreatedAt = DateTime.UtcNow,
				};

				if (f.PayeeKind == IssuedChequePayees.Vendor)
				{
					var (ok, err) = await _ap.CreatePaymentAsync(companyId, f.VendorId!.Value, issueDate, amount, PaymentMethod, payableId,
						memo ?? $"Cheque {no}", actorId);
					if (!ok) { await tx.RollbackAsync(); return (new(null, err ?? MsgPaymentReadBack), null); }
					// the payment the call above just added, tracked by this same scoped context: no lookup by guesswork
					var pay = _db.ChangeTracker.Entries<Payment>().Select(e => e.Entity)
						.Where(p => p.CompanyID == companyId && p.VendorId == f.VendorId && p.Method == PaymentMethod && p.CashAccountId == payableId && p.ID > 0)
						.OrderByDescending(p => p.ID).FirstOrDefault();
					if (pay == null || pay.JournalEntryId == null) { await tx.RollbackAsync(); return (new(null, MsgPaymentReadBack), null); }
					cheque.VendorId = f.VendorId; cheque.PaymentId = pay.ID; cheque.IssueEntryId = pay.JournalEntryId;
					_db.IssuedCheques.Add(cheque);
					await _db.SaveChangesAsync(ct);
				}
				else
				{
					cheque.DebitAccountId = f.DebitAccountId;
					_db.IssuedCheques.Add(cheque);
					await _db.SaveChangesAsync(ct);
					var (ok, err, je) = await _journals.CreateAndPostAsync(new JournalEntryInput
					{
						CompanyID = companyId, EntryDate = issueDate, JournalType = "Auto", SourceType = SourceIssue, SourceId = cheque.ID,
						CurrencyId = functional,
						Description = $"شيك صادر {no} — {payee}", DescriptionEn = $"Cheque {no} issued — {payee}",
						Lines = new()
						{
							new JournalLineInput { AccountId = f.DebitAccountId!.Value, Debit = amount, Description = $"شيك {no} — {payee}", DescriptionEn = $"Cheque {no} — {payee}" },
							new JournalLineInput { AccountId = payableId, Credit = amount, Description = $"شيك {no} — {payee}", DescriptionEn = $"Cheque {no} — {payee}" },
						},
					}, actorId);
					if (!ok || je == null) { await tx.RollbackAsync(); return (new(null, err ?? MsgPaymentReadBack), null); }
					cheque.IssueEntryId = je.ID;
					await _db.SaveChangesAsync(ct);
				}
				await tx.CommitAsync();
				return (null, cheque.ID);
			}
			catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
			{
				// UX_IssuedCheques_No: the same number on the same bank was written a moment ago by someone else
				await tx.RollbackAsync();
				return (new("chequeNo", MsgNoDuplicate, no), null);
			}
		}

		// A clear and a void each post their entry FIRST and then flip the cheque in ONE statement that re-checks it is still
		// Outstanding. Zero rows = someone else got there first: the transaction rolls back, taking the entry with it. The
		// status and its proof (clearing entry and date; void time and reason) land together, as the table's CHECKs require.

		public async Task<IssuedChequeRefusal?> ClearAsync(int companyId, IssuedChequeActionForm f, int? actorId, CancellationToken ct = default)
		{
			var c = await _db.IssuedCheques.AsNoTracking().FirstOrDefaultAsync(x => x.ID == f.Id && x.CompanyID == companyId, ct);
			if (c == null) return new(null, MsgNotFound);
			if (c.Status != IssuedChequeStatuses.Outstanding) return new(null, MsgNotOutstanding);
			var r = CheckClear(f.Date, c.DueDate, f.Reason);
			if (r != null) return r;
			// paid before its date: the reason is written into the clearing entry, so the ledger says what happened and why
			string early = "", earlyEn = "";
			if (f.Date!.Value.Date < c.DueDate.Date)
			{
				var why = f.Reason!.Trim(); if (why.Length > 200) why = why[..200];
				var due = c.DueDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
				early = $" — قبل تاريخه {due}: {why}"; earlyEn = $" — before its date {due}: {why}";
			}
			var bankGl = await _db.BankAccounts.AsNoTracking().Where(b => b.ID == c.BankAccountId && b.CompanyID == companyId).Select(b => (int?)b.GlAccountId).FirstOrDefaultAsync(ct);
			if (bankGl == null) return new(null, MsgBankNotFound);

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var (ok, err, je) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = f.Date!.Value.Date, JournalType = "Auto", SourceType = SourceClear, SourceId = c.ID,
				CurrencyId = await _currency.GetFunctionalCurrencyIdAsync(companyId, null),
				Description = $"صرف البنك للشيك {c.ChequeNo} — {c.PayeeName}{early}", DescriptionEn = $"Cheque {c.ChequeNo} paid by the bank — {c.PayeeName}{earlyEn}",
				Lines = new()
				{
					new JournalLineInput { AccountId = c.PayableAccountId, Debit = c.Amount, Description = $"شيك {c.ChequeNo}", DescriptionEn = $"Cheque {c.ChequeNo}" },
					new JournalLineInput { AccountId = bankGl.Value, Credit = c.Amount, Description = $"شيك {c.ChequeNo}", DescriptionEn = $"Cheque {c.ChequeNo}" },
				},
			}, actorId);
			if (!ok || je == null) { await tx.RollbackAsync(); return new(null, err ?? MsgAlreadyChanged); }
			var day = f.Date.Value.Date;
			var moved = await _db.IssuedCheques.Where(x => x.ID == c.ID && x.CompanyID == companyId && x.Status == IssuedChequeStatuses.Outstanding)
				.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, IssuedChequeStatuses.Cleared).SetProperty(x => x.ClearingEntryId, (int?)je.ID)
					.SetProperty(x => x.ClearedDate, (DateTime?)day).SetProperty(x => x.UpdatedBy, actorId).SetProperty(x => x.UpdatedAt, (DateTime?)DateTime.UtcNow), ct);
			if (moved != 1) { await tx.RollbackAsync(); return new(null, MsgAlreadyChanged); }
			await tx.CommitAsync();
			return null;
		}

		public async Task<IssuedChequeRefusal?> VoidAsync(int companyId, IssuedChequeActionForm f, int? actorId, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(f.Reason)) return new("reason", MsgVoidReason);
			var reason = f.Reason.Trim(); if (reason.Length > 400) reason = reason[..400];
			var c = await _db.IssuedCheques.AsNoTracking().FirstOrDefaultAsync(x => x.ID == f.Id && x.CompanyID == companyId, ct);
			if (c == null) return new(null, MsgNotFound);
			if (c.Status != IssuedChequeStatuses.Outstanding || c.IssueEntryId == null) return new(null, MsgNotOutstanding);
			var decision = await AccountingApproval.DecideForEntryAsync(_db, companyId, c.IssueEntryId.Value, AccountingApproval.JournalAct.Reverse, actorId, ct);
			if (decision == null) return new(null, MsgNotFound);
			if (!decision.Allowed) return new(null, decision.Refusal ?? AccountingApproval.ChiefRequired, decision.Total);

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var (ok, err, _) = await _journals.ReverseAsync(c.IssueEntryId.Value, actorId, string.Format(MsgVoidReasonEntry, c.ChequeNo, reason), null, companyId);
			if (!ok) { await tx.RollbackAsync(); return new(null, err ?? MsgAlreadyChanged); }
			if (c.PaymentId is int pid)
			{
				var pay = await _db.Payments.FirstOrDefaultAsync(p => p.ID == pid && p.CompanyID == companyId, ct);
				if (pay != null) pay.Status = "Reversed";
				// the invoices this payment had settled are open again: equal and opposite allocation rows, nothing deleted
				var allocs = await _db.PaymentAllocations.AsNoTracking().Where(a => a.CompanyID == companyId && a.PaymentId == pid).ToListAsync(ct);
				foreach (var g in allocs.GroupBy(a => a.PurchaseInvoiceId))
				{
					var net = g.Sum(x => x.ForeignAmount);
					if (net == 0) continue;
					var first = g.First();
					_db.PaymentAllocations.Add(new PaymentAllocation
					{
						CompanyID = companyId, PaymentId = pid, PurchaseInvoiceId = g.Key, ForeignAmount = -net, InvoiceRate = first.InvoiceRate,
						PaymentRate = first.PaymentRate, ApBase = -g.Sum(x => x.ApBase), FxDiff = -g.Sum(x => x.FxDiff), CreatedAt = DateTime.UtcNow,
					});
				}
			}
			await _db.SaveChangesAsync(ct);
			var moved = await _db.IssuedCheques.Where(x => x.ID == c.ID && x.CompanyID == companyId && x.Status == IssuedChequeStatuses.Outstanding)
				.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, IssuedChequeStatuses.Voided).SetProperty(x => x.VoidedAt, (DateTime?)DateTime.UtcNow)
					.SetProperty(x => x.VoidReason, reason).SetProperty(x => x.UpdatedBy, actorId).SetProperty(x => x.UpdatedAt, (DateTime?)DateTime.UtcNow), ct);
			if (moved != 1) { await tx.RollbackAsync(); return new(null, MsgAlreadyChanged); }
			await tx.CommitAsync();
			return null;
		}
	}
}
