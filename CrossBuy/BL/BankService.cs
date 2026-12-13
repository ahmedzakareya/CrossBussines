using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	public class ReconLine
	{
		public int LineId { get; set; }
		public string? EntryNo { get; set; }
		public DateTime Date { get; set; }
		public string? Description { get; set; }
		public decimal Debit { get; set; }
		public decimal Credit { get; set; }
		public bool Cleared { get; set; }
	}

	public interface IBankService
	{
		Task<List<BankAccount>> GetBankAccountsAsync(int companyId);
		Task<BankAccount> CreateBankAccountAsync(int companyId, string bankName, string? bankNameEn, string? accountNumber, string? iban, int glAccountId, decimal openingBalance, int? currencyId = null, decimal? foreignBalance = null);
		Task<List<CashBox>> GetCashBoxesAsync(int companyId);
		Task<CashBox> CreateCashBoxAsync(int companyId, string name, string? nameEn, int glAccountId, int? custodianEmployeeId);

		/// Internal transfer between two cash/bank GL accounts → Dr destination / Cr source.
		Task<(bool ok, string? error)> TransferAsync(int companyId, int fromGlAccountId, int toGlAccountId, decimal amount, DateTime date, string? notes, int? userId);

		/// Posted GL lines for a bank's linked account up to a date, with cleared flag (for reconciliation).
		Task<(BankAccount? bank, decimal bookBalance, List<ReconLine> lines)> GetReconciliationViewAsync(int companyId, int bankAccountId, DateTime asOf);

		Task<(bool ok, string? error, int? reconId)> ReconcileAsync(int companyId, int bankAccountId, DateTime statementDate, decimal statementBalance, List<int> clearedLineIds);
		Task<List<BankReconciliation>> GetReconciliationsAsync(int companyId);
	}

	public class BankService : IBankService
	{
		private readonly CrossDbContext _context;
		private readonly IJournalEntryService _journals;
		private readonly CrossBuy.BL.Platform.IBusinessEventService? _events;   // Platform Kernel (optional: hand-built test instances pass none)
		public BankService(CrossDbContext context, IJournalEntryService journals, CrossBuy.BL.Platform.IBusinessEventService? events = null, ICurrencyRounding? rounding = null) { _context = context; _journals = journals; _events = events; _rounding = rounding; }

		// The company's FUNCTIONAL currency decimals (KWD 3), set by UseCompanyAsync at the top of every public
		// method below. It was a fixed 2, which cut the fils off every amount this service posts or reports.
		private readonly ICurrencyRounding? _rounding;
		private int _dp = 2;
		private async Task UseCompanyAsync(int companyId) { if (_rounding != null) _dp = await _rounding.DecimalsAsync(companyId, null); }
		private decimal R(decimal v) => Math.Round(v, _dp, MidpointRounding.AwayFromZero);

		public async Task<List<BankAccount>> GetBankAccountsAsync(int companyId) =>
			await _context.BankAccounts.AsNoTracking().Where(b => b.CompanyID == companyId).OrderBy(b => b.BankName).ToListAsync();

		public async Task<BankAccount> CreateBankAccountAsync(int companyId, string bankName, string? bankNameEn, string? accountNumber, string? iban, int glAccountId, decimal openingBalance, int? currencyId = null, decimal? foreignBalance = null)
		{
			await UseCompanyAsync(companyId);
			var b = new BankAccount { CompanyID = companyId, BankName = bankName, BankNameEn = bankNameEn, AccountNumber = accountNumber, IBAN = iban, GlAccountId = glAccountId, OpeningBalance = openingBalance, CurrencyId = currencyId, ForeignBalance = foreignBalance, IsActive = true, CreatedAt = DateTime.UtcNow };
			_context.BankAccounts.Add(b);
			await _context.SaveChangesAsync();
			return b;
		}

		public async Task<List<CashBox>> GetCashBoxesAsync(int companyId) =>
			await _context.CashBoxes.AsNoTracking().Where(c => c.CompanyID == companyId).OrderBy(c => c.Name).ToListAsync();

		public async Task<CashBox> CreateCashBoxAsync(int companyId, string name, string? nameEn, int glAccountId, int? custodianEmployeeId)
		{
			await UseCompanyAsync(companyId);
			var c = new CashBox { CompanyID = companyId, Name = name, NameEn = nameEn, GlAccountId = glAccountId, CustodianEmployeeId = custodianEmployeeId, IsActive = true, CreatedAt = DateTime.UtcNow };
			_context.CashBoxes.Add(c);
			await _context.SaveChangesAsync();
			return c;
		}

		public async Task<(bool ok, string? error)> TransferAsync(int companyId, int fromGlAccountId, int toGlAccountId, decimal amount, DateTime date, string? notes, int? userId)
		{
			await UseCompanyAsync(companyId);
			if (fromGlAccountId == toGlAccountId) return (false, "You cannot transfer to the same account");
			if (amount <= 0) return (false, "The amount must be greater than zero");
			// The entry and its durable fact share one fate (own transaction, or the caller's).
			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);
			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = date, JournalType = "Auto", SourceType = "Transfer",
				Description = "تحويل نقدي بين الحسابات" + (string.IsNullOrWhiteSpace(notes) ? "" : $" — {notes}"),
				DescriptionEn = "Internal cash transfer",
				Lines = new List<JournalLineInput>
				{
					new() { AccountId = toGlAccountId, Debit = R(amount), Credit = 0, Description = "تحويل وارد", DescriptionEn = "Incoming transfer" },
					new() { AccountId = fromGlAccountId, Debit = 0, Credit = R(amount), Description = "تحويل صادر", DescriptionEn = "Outgoing transfer" },
				},
			}, userId);
			if (!ok || entry == null) return (ok, err);
			if (_events != null)
			{
				var accts = await _context.Accounts.AsNoTracking().Where(a => a.CompanyID == companyId && (a.ID == fromGlAccountId || a.ID == toGlAccountId))
					.Select(a => new { a.ID, a.Code, a.Name, a.NameEn }).ToListAsync();
				string? Ar(int id) { var a = accts.FirstOrDefault(x => x.ID == id); return a == null ? null : a.Code + " " + a.Name; }
				string? En(int id) { var a = accts.FirstOrDefault(x => x.ID == id); return a == null ? null : a.Code + " " + (string.IsNullOrWhiteSpace(a.NameEn) ? a.Name : a.NameEn); }
				await _events.RecordAsync(new CrossBuy.Models.Platform.BusinessEventRecord
				{
					EntityCode = CrossBuy.BL.Platform.EntityRegistry.JournalEntry,
					EntityId = entry.ID,
					EventType = CrossBuy.BL.Platform.JournalEntryEvents.CashTransferred,
					PayloadVersion = CrossBuy.Models.Platform.CashTransferPayload.Version,
					Visibility = CrossBuy.Models.Platform.BusinessEventVisibility.Confidential,   // a money figure, like the other entry events
					DedupKey = $"JournalEntry.CashTransferred:{entry.ID}",
					Payload = new CrossBuy.Models.Platform.CashTransferPayload
					{
						JournalNumber = entry.EntryNo, Amount = R(amount),
						FromAccount = Ar(fromGlAccountId), ToAccount = Ar(toGlAccountId),
						FromAccountEn = En(fromGlAccountId), ToAccountEn = En(toGlAccountId),
					},
				});
			}
			await tx.CommitAsync();
			return (true, null);
		}

		public async Task<(BankAccount? bank, decimal bookBalance, List<ReconLine> lines)> GetReconciliationViewAsync(int companyId, int bankAccountId, DateTime asOf)
		{
			await UseCompanyAsync(companyId);
			var bank = await _context.BankAccounts.AsNoTracking().FirstOrDefaultAsync(b => b.ID == bankAccountId && b.CompanyID == companyId);
			if (bank == null) return (null, 0, new());

			// culture-aware line description: English (DescriptionEn) when UI is not Arabic
			var isEn = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ar";
			var rows = await (from l in _context.JournalEntryLines.AsNoTracking()
							  join e in _context.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
							  where e.CompanyID == companyId && (e.Status == "Posted" || e.Status == "Reversed")
									&& l.AccountId == bank.GlAccountId && e.EntryDate <= asOf.Date
							  orderby e.EntryDate, e.EntryNo
							  select new { l.ID, e.EntryNo, e.EntryDate, l.Description, l.DescriptionEn, l.Debit, l.Credit }).ToListAsync();

			// already-cleared lines from prior reconciliations of this bank
			var reconIds = await _context.BankReconciliations.AsNoTracking().Where(r => r.BankAccountId == bankAccountId).Select(r => r.ID).ToListAsync();
			var clearedSet = reconIds.Count == 0 ? new HashSet<int>()
				: (await _context.BankReconciliationLines.AsNoTracking().Where(x => reconIds.Contains(x.BankReconciliationId) && x.Cleared).Select(x => x.JournalEntryLineId).ToListAsync()).ToHashSet();

			var lines = rows.Select(r => new ReconLine { LineId = r.ID, EntryNo = r.EntryNo, Date = r.EntryDate, Description = (isEn && !string.IsNullOrWhiteSpace(r.DescriptionEn)) ? r.DescriptionEn! : r.Description, Debit = r.Debit, Credit = r.Credit, Cleared = clearedSet.Contains(r.ID) }).ToList();
			// THE BOOK IS THE LEDGER. BankAccount.OpeningBalance is a memo typed on the bank card and is never
			// posted; adding it here double-counted every opening that WAS posted (Opening Balances, which
			// writes it to this GL account). An opening that exists only on the card is missing from the
			// ledger, and the reconciliation now shows that difference instead of hiding it.
			var bookBalance = R(rows.Sum(r => r.Debit - r.Credit));
			return (bank, bookBalance, lines);
		}

		public async Task<(bool ok, string? error, int? reconId)> ReconcileAsync(int companyId, int bankAccountId, DateTime statementDate, decimal statementBalance, List<int> clearedLineIds)
		{
			await UseCompanyAsync(companyId);
			var (bank, bookBalance, lines) = await GetReconciliationViewAsync(companyId, bankAccountId, statementDate);
			if (bank == null) return (false, "Bank account not found", null);

			var cleared = (clearedLineIds ?? new()).ToHashSet();
			var clearedBalance = R(lines.Where(l => cleared.Contains(l.LineId)).Sum(l => l.Debit - l.Credit));   // ledger lines only, as above
			var diff = R(statementBalance - clearedBalance);

			var recon = new BankReconciliation
			{
				CompanyID = companyId, BankAccountId = bankAccountId, StatementDate = statementDate.Date,
				StatementBalance = R(statementBalance), BookBalance = bookBalance, ClearedBalance = clearedBalance,
				Difference = diff, Status = diff == 0 ? "Reconciled" : "Pending", CreatedAt = DateTime.UtcNow,
			};
			// One transaction for the reconciliation, its lines and its fact (Tasks hub: the reconciliation is
			// work done, and a difference opens a follow-up for the bank account).
			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);
			_context.BankReconciliations.Add(recon);
			await _context.SaveChangesAsync();

			foreach (var id in cleared)
				_context.BankReconciliationLines.Add(new BankReconciliationLine { BankReconciliationId = recon.ID, JournalEntryLineId = id, Cleared = true });
			await _context.SaveChangesAsync();
			if (_events != null)
				await _events.RecordAsync(new CrossBuy.Models.Platform.BusinessEventRecord
				{
					EntityCode = CrossBuy.BL.Platform.EntityRegistry.BankReconciliation, EntityId = recon.ID,
					EventType = CrossBuy.BL.Platform.Orchestration.BankReconciliationEvents.Completed,
					PayloadVersion = CrossBuy.BL.Platform.Orchestration.BankReconciliationPayload.Version,
					Visibility = CrossBuy.Models.Platform.BusinessEventVisibility.Confidential,
					DedupKey = $"BankReconciliation.Completed:{recon.ID}",
					Payload = new CrossBuy.BL.Platform.Orchestration.BankReconciliationPayload
					{
						BankAccountId = bankAccountId, BankName = bank.BankName, BankNameEn = bank.BankNameEn, StatementDate = recon.StatementDate,
						StatementBalance = recon.StatementBalance, Difference = recon.Difference, Status = recon.Status,
					},
				});
			await tx.CommitAsync();
			return (true, null, recon.ID);
		}

		public async Task<List<BankReconciliation>> GetReconciliationsAsync(int companyId) =>
			await _context.BankReconciliations.AsNoTracking().Where(r => r.CompanyID == companyId).OrderByDescending(r => r.ID).ToListAsync();
	}
}
