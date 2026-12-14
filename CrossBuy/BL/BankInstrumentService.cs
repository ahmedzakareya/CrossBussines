using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ACCOUNTING PHASE 1 (ACCOUNTING-GAPS-BRIEF item 12): letters of guarantee and letters of credit.
	//
	// The register: each letter's bank, beneficiary, face amount, expiry and cash margin. The face amount is a
	// commitment, not a balance: it is reported as EXPOSURE (face − margin) per bank and never posted. What moves
	// money is posted through JournalEntryService (drafts above the approval threshold), in one transaction with the
	// event row and after the letter's row lock, so two releases or a release and a claim cannot both happen:
	//   margin  : Dr margin deposit / Cr bank           (at issue, when the bank takes cover)
	//   fee     : Dr bank charges   / Cr bank
	//   release : Dr bank           / Cr margin deposit (the letter is returned or lapses; the margin comes back)
	//   claim   : Dr what it settles (the claim) / Cr margin deposit (all of it) / Cr bank (claim − margin), or
	//             Dr bank (margin − claim) when the margin was larger than the call
	// Expiry becomes WORK, not a banner: BankInstrumentExpiryFollowUp raises one task per letter and expiry date.

	public sealed class BankInstrumentForm
	{
		public string Kind { get; set; } = BankInstrumentKinds.Guarantee;
		public string? Reference { get; set; }
		public int? BankAccountId { get; set; }
		public string? Beneficiary { get; set; }
		public string? Purpose { get; set; }
		public decimal? Amount { get; set; }
		public DateTime? IssueDate { get; set; }
		public DateTime? ExpiryDate { get; set; }
		public decimal? MarginAmount { get; set; }
		public int? MarginAccountId { get; set; }
	}

	/// One action on a letter: a fee, an extension (NewExpiry, with an optional fee), a release, or a claim.
	public sealed class BankInstrumentActionForm
	{
		public int Id { get; set; }
		public DateTime? Date { get; set; }
		public decimal? Amount { get; set; }
		public int? AccountId { get; set; }
		public DateTime? NewExpiry { get; set; }
		public string? Note { get; set; }
	}

	public sealed record BankInstrumentRefusal(string? Field, string Message, params object[] Args);

	public sealed class BankInstrumentRow
	{
		public int Id { get; set; }
		public string Kind { get; set; } = "";
		public string Reference { get; set; } = "";
		public int BankAccountId { get; set; }
		public string BankName { get; set; } = "";
		public string? BankNameEn { get; set; }
		public string Beneficiary { get; set; } = "";
		public decimal Amount { get; set; }
		public decimal MarginAmount { get; set; }
		public DateTime IssueDate { get; set; }
		public DateTime ExpiryDate { get; set; }
		public string Status { get; set; } = "";
		public decimal Fees { get; set; }
		public bool IsActive => Status == BankInstrumentStatuses.Active;
		/// What the bank is still committed for beyond the cash it holds: zero once the letter is closed.
		public decimal Exposure => IsActive ? Amount - MarginAmount : 0m;
		public int DaysLeft(DateTime today) => (ExpiryDate.Date - today.Date).Days;
	}

	public sealed class BankInstrumentTotals
	{
		public int Active { get; set; }
		public decimal Face { get; set; }
		public decimal Margin { get; set; }
		public decimal Exposure => Face - Margin;
		public int ExpiringSoon { get; set; }
		public int Expired { get; set; }
	}

	public sealed class BankInstrumentEventRow
	{
		public int Id { get; set; }
		public string Kind { get; set; } = "";
		public DateTime Date { get; set; }
		public decimal Amount { get; set; }
		public DateTime? NewExpiry { get; set; }
		public DateTime? PreviousExpiry { get; set; }
		public string? AccountCode { get; set; }
		public string? AccountName { get; set; }
		public string? AccountNameEn { get; set; }
		public int? JournalEntryId { get; set; }
		public string? EntryNo { get; set; }
		public string? EntryStatus { get; set; }
		public string? Note { get; set; }
	}

	public sealed class BankInstrumentDetail
	{
		public BankInstrumentRow Row { get; set; } = new();
		public string? Purpose { get; set; }
		public string? BankAccountNumber { get; set; }
		public string? BankGlCode { get; set; }
		public string? MarginAccountCode { get; set; }
		public string? MarginAccountName { get; set; }
		public string? MarginAccountNameEn { get; set; }
		public List<BankInstrumentEventRow> Events { get; set; } = new();
	}

	public interface IBankInstrumentService
	{
		Task<(BankInstrumentRefusal? Refusal, int? Id)> CreateAsync(int companyId, BankInstrumentForm form, int? userId);
		Task<BankInstrumentRefusal?> AddFeeAsync(int companyId, BankInstrumentActionForm form, int? userId);
		Task<BankInstrumentRefusal?> ExtendAsync(int companyId, BankInstrumentActionForm form, int? userId);
		Task<BankInstrumentRefusal?> ReleaseAsync(int companyId, BankInstrumentActionForm form, int? userId);
		Task<BankInstrumentRefusal?> ClaimAsync(int companyId, BankInstrumentActionForm form, int? userId);
		Task<(List<BankInstrumentRow> Rows, int Total, BankInstrumentTotals Totals)> ListAsync(int companyId, string? q, string? kind, bool activeOnly, int page, int pageSize, DateTime today);
		Task<BankInstrumentDetail?> GetAsync(int companyId, int id);
		Task<List<(int Id, string Name)>> BanksAsync(int companyId);
	}

	public class BankInstrumentService : IBankInstrumentService
	{
		public const string SourceType = "BankInstrument";
		public const string JournalType = "BankInstrument";
		/// A letter whose expiry is this close is flagged on the screen, and the follow-up raises its task.
		public const int SoonDays = 30;

		private readonly CrossDbContext _db;
		private readonly IJournalEntryService _journals;
		private readonly ICurrencyRounding? _rounding;
		public BankInstrumentService(CrossDbContext db, IJournalEntryService journals, ICurrencyRounding? rounding = null)
		{ _db = db; _journals = journals; _rounding = rounding; }

		private async Task<int> DecimalsAsync(int companyId) => _rounding == null ? 2 : await _rounding.DecimalsAsync(companyId, null);
		private static bool Fits(decimal v, int dp) => Math.Round(v, dp) == v;

		/// The claim's split: (from the margin, bank credit, bank debit). Pure, so the arithmetic is testable.
		/// The whole margin is used; the bank pays what the margin does not cover, or hands back what it exceeds.
		public static (decimal FromMargin, decimal BankCredit, decimal BankDebit) ClaimSplit(decimal claim, decimal margin)
			=> (margin, Math.Max(0m, claim - margin), Math.Max(0m, margin - claim));

		public async Task<List<(int Id, string Name)>> BanksAsync(int companyId)
		{
			var isAr = EmployeeNames.Arabic;
			var rows = await _db.BankAccounts.AsNoTracking().Where(b => b.CompanyID == companyId && b.IsActive)
				.OrderBy(b => b.BankName).Select(b => new { b.ID, b.BankName, b.BankNameEn, b.AccountNumber }).ToListAsync();
			return rows.Select(b => (b.ID, (isAr ? b.BankName : DisplayName.Or(b.BankNameEn, b.BankName)) + (string.IsNullOrWhiteSpace(b.AccountNumber) ? "" : " — " + b.AccountNumber))).ToList();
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

		private async Task<bool> IsCashAccountAsync(int companyId, int accountId) =>
			await _db.BankAccounts.AsNoTracking().AnyAsync(b => b.CompanyID == companyId && b.GlAccountId == accountId)
			|| await _db.CashBoxes.AsNoTracking().AnyAsync(c => c.CompanyID == companyId && c.GlAccountId == accountId);

		// ------------------------------------------------------------------ issue

		public async Task<(BankInstrumentRefusal? Refusal, int? Id)> CreateAsync(int companyId, BankInstrumentForm f, int? userId)
		{
			if (!BankInstrumentKinds.All.Contains(f.Kind)) return (new("kind", "Choose a letter of guarantee or a letter of credit"), null);
			if (string.IsNullOrWhiteSpace(f.Reference)) return (new("reference", "The bank's reference is required"), null);
			var bank = f.BankAccountId == null ? null : await _db.BankAccounts.AsNoTracking()
				.Where(b => b.ID == f.BankAccountId && b.CompanyID == companyId && b.IsActive).Select(b => new { b.ID, b.GlAccountId }).FirstOrDefaultAsync();
			if (bank == null) return (new("bankAccountId", "Pick the issuing bank"), null);
			if (string.IsNullOrWhiteSpace(f.Beneficiary)) return (new("beneficiary", "The beneficiary is required"), null);
			var dp = await DecimalsAsync(companyId);
			if (f.Amount is not decimal amount || amount <= 0) return (new("amount", "Enter an amount greater than zero"), null);
			if (!Fits(amount, dp)) return (new("amount", "The amount has more decimals than the currency allows"), null);
			if (f.IssueDate == null) return (new("issueDate", "The issue date is required"), null);
			if (f.ExpiryDate == null) return (new("expiryDate", "The expiry date is required"), null);
			if (f.ExpiryDate.Value.Date < f.IssueDate.Value.Date) return (new("expiryDate", "The expiry date is before the issue date"), null);
			var margin = f.MarginAmount ?? 0m;
			if (margin < 0) return (new("marginAmount", "The margin cannot be negative"), null);
			if (!Fits(margin, dp)) return (new("marginAmount", "The amount has more decimals than the currency allows"), null);
			if (margin > amount) return (new("marginAmount", "The margin cannot be larger than the letter"), null);
			int? marginAcc = null;
			if (margin > 0)
			{
				var acc = await AccountAsync(companyId, f.MarginAccountId);
				if (acc == null) return (new("marginAccountId", "Pick the account the margin sits on"), null);
				if (acc.Value.Type != "ASSET") return (new("marginAccountId", "A margin deposit sits on an asset account"), null);
				if (acc.Value.RequireCostCenter || acc.Value.RequireProject)
					return (new("marginAccountId", "This account requires a cost centre or a project — choose another account"), null);
				if (await IsCashAccountAsync(companyId, acc.Value.Id))
					return (new("marginAccountId", "The margin is cash the bank holds, not cash in a bank account or a cash box — pick a margin deposit account"), null);
				marginAcc = acc.Value.Id;
			}
			var reference = f.Reference!.Trim();
			if (await _db.BankInstruments.AsNoTracking().AnyAsync(x => x.CompanyID == companyId && x.Kind == f.Kind && x.BankAccountId == bank.ID && x.Reference == reference))
				return (new("reference", "This bank reference is already registered"), null);

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var ins = new BankInstrument
			{
				CompanyID = companyId, Kind = f.Kind, Reference = reference, BankAccountId = bank.ID, Beneficiary = f.Beneficiary!.Trim(),
				Purpose = string.IsNullOrWhiteSpace(f.Purpose) ? null : f.Purpose.Trim(), Amount = amount,
				IssueDate = f.IssueDate.Value.Date, ExpiryDate = f.ExpiryDate.Value.Date, MarginAmount = margin, MarginAccountId = marginAcc,
				Status = BankInstrumentStatuses.Active, CreatedBy = userId, CreatedAt = DateTime.UtcNow,
			};
			_db.BankInstruments.Add(ins);
			try { await _db.SaveChangesAsync(); }
			catch (DbUpdateException) { await tx.RollbackAsync(); return (new("reference", "This bank reference is already registered"), null); }

			if (margin > 0)
			{
				var err = await PostEventAsync(companyId, ins, BankInstrumentEventKinds.Margin, ins.IssueDate, margin, null, null, null, userId,
					new() { new() { AccountId = marginAcc!.Value, Debit = margin }, new() { AccountId = bank.GlAccountId, Credit = margin } });
				if (err != null) { await tx.RollbackAsync(); return (new("issueDate", err), null); }
			}
			await tx.CommitAsync();
			return (null, ins.ID);
		}

		// ------------------------------------------------------------------ the letter's lock and its posting

		/// Takes the letter's row lock for the rest of the transaction; null when it is not found (or, with
		/// activeOnly, no longer active: SQL Server re-checks the WHERE after the lock).
		private async Task<BankInstrument?> LockAsync(int companyId, int id, int? userId, bool activeOnly = true)
		{
			var n = await _db.BankInstruments.Where(x => x.ID == id && x.CompanyID == companyId && (!activeOnly || x.Status == BankInstrumentStatuses.Active))
				.ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedBy, userId).SetProperty(x => x.UpdatedAt, DateTime.UtcNow));
			if (n == 0) return null;
			return await _db.BankInstruments.AsNoTracking().FirstAsync(x => x.ID == id);
		}

		private async Task<int> BankGlAsync(int bankAccountId) =>
			await _db.BankAccounts.AsNoTracking().Where(b => b.ID == bankAccountId).Select(b => b.GlAccountId).FirstAsync();

		private static string KindAr(string kind) => kind == BankInstrumentKinds.Credit ? "اعتماد مستندي" : "خطاب ضمان";
		private static string KindEn(string kind) => kind == BankInstrumentKinds.Credit ? "Letter of credit" : "Letter of guarantee";
		private static string WhatAr(string ev) => ev switch
		{
			BankInstrumentEventKinds.Margin => "تأمين نقدي",
			BankInstrumentEventKinds.Fee => "عمولة بنكية",
			BankInstrumentEventKinds.Release => "استرداد التأمين",
			_ => "تسييل",
		};
		private static string WhatEn(string ev) => ev switch
		{
			BankInstrumentEventKinds.Margin => "Cash margin",
			BankInstrumentEventKinds.Fee => "Bank charges",
			BankInstrumentEventKinds.Release => "Margin returned",
			_ => "Claim paid",
		};

		/// Posts the entry (draft above the approval threshold) and records the event pointing at it. Inside the
		/// caller's transaction; returns the writer's error, or null. With no lines (an extension, or a release with no
		/// margin) only the event is recorded.
		private async Task<string?> PostEventAsync(int companyId, BankInstrument ins, string kind, DateTime date, decimal amount,
			int? accountId, DateTime? newExpiry, string? note, int? userId, List<JournalLineInput>? lines, DateTime? previousExpiry = null)
		{
			int? entryId = null;
			if (lines is { Count: > 0 })
			{
				var tail = " — " + ins.Reference + " — " + ins.Beneficiary + (string.IsNullOrWhiteSpace(note) ? "" : " — " + note!.Trim());
				var input = new JournalEntryInput
				{
					CompanyID = companyId, EntryDate = date.Date, JournalType = JournalType, SourceType = SourceType, SourceId = ins.ID,
					Description = WhatAr(kind) + " — " + KindAr(ins.Kind) + tail,
					DescriptionEn = WhatEn(kind) + " — " + KindEn(ins.Kind) + tail,
					Lines = lines,
				};
				var gross = lines.Sum(l => l.Debit);
				var decision = await AccountingApproval.DecideJournalAsync(_db, companyId, AccountingApproval.JournalAct.CreateAndPost, gross, userId, userId);
				var (ok, err, entry) = decision.ForceDraft ? await _journals.CreateDraftAsync(input, userId) : await _journals.CreateAndPostAsync(input, userId);
				if (!ok || entry == null) return err ?? "The entry could not be saved";
				entryId = entry.ID;
			}
			_db.BankInstrumentEvents.Add(new BankInstrumentEvent
			{
				InstrumentId = ins.ID, Kind = kind, EventDate = date.Date, Amount = amount, NewExpiry = newExpiry, PreviousExpiry = previousExpiry,
				AccountId = accountId, JournalEntryId = entryId, Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
				CreatedBy = userId, CreatedAt = DateTime.UtcNow,
			});
			await _db.SaveChangesAsync();
			return null;
		}

		private async Task<BankInstrumentRefusal?> FeeLinesAsync(int companyId, decimal? amount, int? accountId, int dp, string amountField)
		{
			if (amount is not decimal a || a <= 0) return new(amountField, "Enter an amount greater than zero");
			if (!Fits(a, dp)) return new(amountField, "The amount has more decimals than the currency allows");
			var acc = await AccountAsync(companyId, accountId);
			if (acc == null) return new("accountId", "Pick the bank-charges expense account");
			if (acc.Value.Type != "EXP") return new("accountId", "Bank charges are an expense");
			if (acc.Value.RequireCostCenter || acc.Value.RequireProject) return new("accountId", "This account requires a cost centre or a project — choose another account");
			return null;
		}

		// ------------------------------------------------------------------ fee, extension, release, claim

		public async Task<BankInstrumentRefusal?> AddFeeAsync(int companyId, BankInstrumentActionForm f, int? userId)
		{
			if (f.Date == null) return new("date", "The date is required");
			var dp = await DecimalsAsync(companyId);
			var bad = await FeeLinesAsync(companyId, f.Amount, f.AccountId, dp, "amount");
			if (bad != null) return bad;
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			// A fee can arrive after the letter is closed (the bank's last charges): any status, but the letter must exist.
			var ins = await LockAsync(companyId, f.Id, userId, activeOnly: false);
			if (ins == null) { await tx.RollbackAsync(); return new(null, "The letter was not found"); }
			var bankGl = await BankGlAsync(ins.BankAccountId);
			var err = await PostEventAsync(companyId, ins, BankInstrumentEventKinds.Fee, f.Date.Value, f.Amount!.Value, f.AccountId, null, f.Note, userId,
				new() { new() { AccountId = f.AccountId!.Value, Debit = f.Amount!.Value }, new() { AccountId = bankGl, Credit = f.Amount!.Value } });
			if (err != null) { await tx.RollbackAsync(); return new("date", err); }
			await tx.CommitAsync();
			return null;
		}

		public async Task<BankInstrumentRefusal?> ExtendAsync(int companyId, BankInstrumentActionForm f, int? userId)
		{
			if (f.NewExpiry == null) return new("newExpiry", "The new expiry date is required");
			if (f.Date == null) return new("date", "The date is required");
			var dp = await DecimalsAsync(companyId);
			var withFee = f.Amount is decimal fee && fee != 0m;
			if (withFee) { var bad = await FeeLinesAsync(companyId, f.Amount, f.AccountId, dp, "amount"); if (bad != null) return bad; }

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var ins = await LockAsync(companyId, f.Id, userId);
			if (ins == null) { await tx.RollbackAsync(); return new(null, "Only an active letter can be changed"); }
			if (f.NewExpiry.Value.Date <= ins.ExpiryDate.Date) { await tx.RollbackAsync(); return new("newExpiry", "The new expiry date must be after the current one ({0})", ins.ExpiryDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)); }

			var err = await PostEventAsync(companyId, ins, BankInstrumentEventKinds.Extension, f.Date.Value, 0m, null, f.NewExpiry.Value.Date, f.Note, userId, null, ins.ExpiryDate.Date);
			if (err == null && withFee)
			{
				var bankGl = await BankGlAsync(ins.BankAccountId);
				err = await PostEventAsync(companyId, ins, BankInstrumentEventKinds.Fee, f.Date.Value, f.Amount!.Value, f.AccountId, null, f.Note, userId,
					new() { new() { AccountId = f.AccountId!.Value, Debit = f.Amount!.Value }, new() { AccountId = bankGl, Credit = f.Amount!.Value } });
			}
			if (err != null) { await tx.RollbackAsync(); return new("date", err); }
			await _db.BankInstruments.Where(x => x.ID == ins.ID).ExecuteUpdateAsync(u => u.SetProperty(x => x.ExpiryDate, f.NewExpiry.Value.Date));
			await tx.CommitAsync();
			return null;
		}

		public async Task<BankInstrumentRefusal?> ReleaseAsync(int companyId, BankInstrumentActionForm f, int? userId)
		{
			if (f.Date == null) return new("date", "The date is required");
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var ins = await LockAsync(companyId, f.Id, userId);
			if (ins == null) { await tx.RollbackAsync(); return new(null, "Only an active letter can be changed"); }
			if (f.Date.Value.Date < ins.IssueDate.Date) { await tx.RollbackAsync(); return new("date", "The date is before the letter was issued"); }
			List<JournalLineInput>? lines = null;
			if (ins.MarginAmount > 0)
			{
				var bankGl = await BankGlAsync(ins.BankAccountId);
				lines = new() { new() { AccountId = bankGl, Debit = ins.MarginAmount }, new() { AccountId = ins.MarginAccountId!.Value, Credit = ins.MarginAmount } };
			}
			var err = await PostEventAsync(companyId, ins, BankInstrumentEventKinds.Release, f.Date.Value, ins.MarginAmount, null, null, f.Note, userId, lines);
			if (err != null) { await tx.RollbackAsync(); return new("date", err); }
			await CloseAsync(ins.ID, BankInstrumentStatuses.Released);
			await tx.CommitAsync();
			return null;
		}

		public async Task<BankInstrumentRefusal?> ClaimAsync(int companyId, BankInstrumentActionForm f, int? userId)
		{
			if (f.Date == null) return new("date", "The date is required");
			var dp = await DecimalsAsync(companyId);
			if (f.Amount is not decimal claim || claim <= 0) return new("amount", "Enter an amount greater than zero");
			if (!Fits(claim, dp)) return new("amount", "The amount has more decimals than the currency allows");
			var acc = await AccountAsync(companyId, f.AccountId);
			if (acc == null) return new("accountId", "Pick what the payment is charged to");
			if (acc.Value.RequireCostCenter || acc.Value.RequireProject) return new("accountId", "This account requires a cost centre or a project — choose another account");

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var ins = await LockAsync(companyId, f.Id, userId);
			if (ins == null) { await tx.RollbackAsync(); return new(null, "Only an active letter can be changed"); }
			if (claim > ins.Amount) { await tx.RollbackAsync(); return new("amount", "A claim cannot be larger than the letter ({0})", ins.Amount); }
			var bankGl = await BankGlAsync(ins.BankAccountId);
			if (acc.Value.Id == bankGl || acc.Value.Id == ins.MarginAccountId) { await tx.RollbackAsync(); return new("accountId", "Charge the payment to what it settles, not to the bank or the margin account"); }
			if (f.Date.Value.Date < ins.IssueDate.Date) { await tx.RollbackAsync(); return new("date", "The date is before the letter was issued"); }

			var (fromMargin, bankCr, bankDr) = ClaimSplit(claim, ins.MarginAmount);
			var lines = new List<JournalLineInput> { new() { AccountId = acc.Value.Id, Debit = claim } };
			if (fromMargin > 0) lines.Add(new() { AccountId = ins.MarginAccountId!.Value, Credit = fromMargin });
			if (bankCr > 0) lines.Add(new() { AccountId = bankGl, Credit = bankCr });
			if (bankDr > 0) lines.Add(new() { AccountId = bankGl, Debit = bankDr });
			var err = await PostEventAsync(companyId, ins, BankInstrumentEventKinds.Claim, f.Date.Value, claim, acc.Value.Id, null, f.Note, userId, lines);
			if (err != null) { await tx.RollbackAsync(); return new("date", err); }
			await CloseAsync(ins.ID, BankInstrumentStatuses.Claimed);
			await tx.CommitAsync();
			return null;
		}

		private Task<int> CloseAsync(int id, string status) =>
			_db.BankInstruments.Where(x => x.ID == id && x.Status == BankInstrumentStatuses.Active)
				.ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, status).SetProperty(x => x.ClosedAt, DateTime.UtcNow));

		// ------------------------------------------------------------------ reads

		/// One letter, only within the company: the gate every detail read goes through.
		internal IQueryable<BankInstrument> Letter(int companyId, int id) =>
			_db.BankInstruments.AsNoTracking().Where(x => x.ID == id && x.CompanyID == companyId);

		/// A letter's history, company-safe ON ITS OWN: BankInstrumentEvents carries no CompanyID, so the company is
		/// checked through the parent inside this query, not by whatever ran before it.
		internal IQueryable<BankInstrumentEvent> EventsOf(int companyId, int id) =>
			_db.BankInstrumentEvents.AsNoTracking().Where(e => e.InstrumentId == id && _db.BankInstruments.Any(x => x.ID == e.InstrumentId && x.CompanyID == companyId));

		private IQueryable<BankInstrumentRow> Rows(int companyId) =>
			from x in _db.BankInstruments.AsNoTracking()
			where x.CompanyID == companyId
			select new BankInstrumentRow
			{
				Id = x.ID, Kind = x.Kind, Reference = x.Reference, BankAccountId = x.BankAccountId,
				BankName = _db.BankAccounts.Where(b => b.ID == x.BankAccountId).Select(b => b.BankName).FirstOrDefault() ?? "",
				BankNameEn = _db.BankAccounts.Where(b => b.ID == x.BankAccountId).Select(b => b.BankNameEn).FirstOrDefault(),
				Beneficiary = x.Beneficiary, Amount = x.Amount, MarginAmount = x.MarginAmount, IssueDate = x.IssueDate, ExpiryDate = x.ExpiryDate,
				Status = x.Status,
				Fees = _db.BankInstrumentEvents.Where(e => e.InstrumentId == x.ID && e.Kind == BankInstrumentEventKinds.Fee).Sum(e => (decimal?)e.Amount) ?? 0m,
			};

		public async Task<(List<BankInstrumentRow> Rows, int Total, BankInstrumentTotals Totals)> ListAsync(int companyId, string? q, string? kind, bool activeOnly, int page, int pageSize, DateTime today)
		{
			var day = today.Date; var soon = day.AddDays(SoonDays);
			var active = _db.BankInstruments.AsNoTracking().Where(x => x.CompanyID == companyId && x.Status == BankInstrumentStatuses.Active);
			var totals = new BankInstrumentTotals
			{
				Active = await active.CountAsync(),
				Face = await active.SumAsync(x => (decimal?)x.Amount) ?? 0m,
				Margin = await active.SumAsync(x => (decimal?)x.MarginAmount) ?? 0m,
				ExpiringSoon = await active.CountAsync(x => x.ExpiryDate >= day && x.ExpiryDate <= soon),
				Expired = await active.CountAsync(x => x.ExpiryDate < day),
			};
			var query = Rows(companyId);
			if (BankInstrumentKinds.All.Contains(kind)) query = query.Where(x => x.Kind == kind);
			if (activeOnly) query = query.Where(x => x.Status == BankInstrumentStatuses.Active);
			if (!string.IsNullOrWhiteSpace(q))
			{
				var t = q.Trim();
				query = query.Where(x => x.Reference.Contains(t) || x.Beneficiary.Contains(t) || x.BankName.Contains(t) || (x.BankNameEn != null && x.BankNameEn.Contains(t)));
			}
			var total = await query.CountAsync();
			pageSize = Math.Clamp(pageSize, 5, 100); page = Math.Max(1, page);
			var rows = await query.OrderBy(x => x.Status == BankInstrumentStatuses.Active ? 0 : 1).ThenBy(x => x.ExpiryDate).ThenByDescending(x => x.Id)
				.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
			return (rows, total, totals);
		}

		public async Task<BankInstrumentDetail?> GetAsync(int companyId, int id)
		{
			var row = await Rows(companyId).FirstOrDefaultAsync(x => x.Id == id);
			if (row == null) return null;
			var ins = await Letter(companyId, id).FirstAsync();
			var bank = await _db.BankAccounts.AsNoTracking().Where(b => b.ID == ins.BankAccountId)
				.Select(b => new { b.AccountNumber, Gl = _db.Accounts.Where(a => a.ID == b.GlAccountId).Select(a => a.Code).FirstOrDefault() }).FirstAsync();
			var margin = ins.MarginAccountId == null ? null : await _db.Accounts.AsNoTracking().Where(a => a.ID == ins.MarginAccountId)
				.Select(a => new { a.Code, a.Name, a.NameEn }).FirstOrDefaultAsync();
			var events = await (from e in EventsOf(companyId, id)
								orderby e.EventDate descending, e.ID descending
								select new BankInstrumentEventRow
								{
									Id = e.ID, Kind = e.Kind, Date = e.EventDate, Amount = e.Amount, NewExpiry = e.NewExpiry, PreviousExpiry = e.PreviousExpiry,
									Note = e.Note, JournalEntryId = e.JournalEntryId,
									AccountCode = _db.Accounts.Where(a => a.ID == e.AccountId).Select(a => a.Code).FirstOrDefault(),
									AccountName = _db.Accounts.Where(a => a.ID == e.AccountId).Select(a => a.Name).FirstOrDefault(),
									AccountNameEn = _db.Accounts.Where(a => a.ID == e.AccountId).Select(a => a.NameEn).FirstOrDefault(),
									EntryNo = _db.JournalEntries.Where(j => j.ID == e.JournalEntryId).Select(j => j.EntryNo).FirstOrDefault(),
									EntryStatus = _db.JournalEntries.Where(j => j.ID == e.JournalEntryId).Select(j => j.Status).FirstOrDefault(),
								}).ToListAsync();
			return new BankInstrumentDetail
			{
				Row = row, Purpose = ins.Purpose, BankAccountNumber = bank.AccountNumber, BankGlCode = bank.Gl,
				MarginAccountCode = margin?.Code, MarginAccountName = margin?.Name, MarginAccountNameEn = margin?.NameEn, Events = events,
			};
		}
	}
}
