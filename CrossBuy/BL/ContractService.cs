using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// Projects & Contracting — P2 (contract: advance + retention).
	// Advance received = a LIABILITY (2104), NOT revenue. Retention = an ASSET balance (1104), NOT an expense.
	// All money posted via the EXISTING JournalEntryService.CreateAndPostAsync (no new writer), tagged with ProjectId.
	// Balances are read straight from the GL (single source of truth — no extra table).
	public class ContractSummary
	{
		public decimal? ContractValue { get; set; }
		public decimal? AdvancePercent { get; set; }
		public decimal? RetentionPercent { get; set; }
		public decimal AdvanceExpected => Math.Round((ContractValue ?? 0m) * (AdvancePercent ?? 0m) / 100m, 2);   // default advance
		public decimal AdvanceBalance { get; set; }     // Cr balance on 2104 for this project (received − recovered)
		public decimal RetentionBalance { get; set; }   // Dr balance on 1104 for this project (withheld − released)
	}

	public interface IContractService
	{
		Task<ContractSummary> GetSummaryAsync(int companyId, int projectId);
		// record an advance received: Dr cash/bank · Cr «Advances from customers» (2104), both tagged ProjectId.
		Task<(bool ok, string? error, int? entryId)> ReceiveAdvanceAsync(int companyId, int projectId, decimal amount, int cashAccountId, DateTime date, int? userId);
		// P6-ب: release retention at handover — collect the withheld balance: Dr cash/bank · Cr «Retention» (1104), both ProjectId.
		Task<(bool ok, string? error, int? entryId)> ReleaseRetentionAsync(int companyId, int projectId, decimal amount, int cashAccountId, DateTime date, int? userId);
		// P6-ج-2: release subcontractor retention — pay the withheld balance: Dr «Subcontractor retention» (2105) · Cr cash/bank, both ProjectId.
		Task<decimal> SubRetentionBalanceAsync(int companyId, int projectId);
		Task<(bool ok, string? error, int? entryId)> ReleaseSubRetentionAsync(int companyId, int projectId, decimal amount, int cashAccountId, DateTime date, int? userId);
	}

	public class ContractService : IContractService
	{
		public static readonly string AdvanceAccountCode = AccountRoles.Info(AccountRole.ProjectCustomerAdvances).DefaultCode;     // liability — advances from customers

		// Gap 12/0.7. Shown on the screen, so in its language.
		private static bool Ar => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		public static string InvalidAmountRefused => Ar
			? "المبلغ المُدخل ليس رقمًا صحيحًا؛ أدخِله بالأرقام مع فاصلة عشرية نقطيّة."
			: "The amount entered is not a valid number; enter it in digits with a dot as the decimal point.";

		// THE BALANCE CHECK AND THE RELEASE ARE ONE UNIT PER PROJECT (gap 12/0.7, 2026-12-17). The balance used
		// to be read with no lock, so two releases at the same moment both saw the same balance and together
		// released more than was held. The project row is locked for the life of the transaction before the
		// balance is read, and JournalEntryService joins that transaction. SQL Server takes a real row lock;
		// SQLite (tests) has one writer per connection, so the race cannot occur there and the hint would be a
		// syntax error - the same IsSqlServer() split IPC posting uses.
		private async Task LockProjectAsync(int companyId, int projectId)
		{
			if (_db.Database.IsSqlServer())
				await _db.Projects
					.FromSqlInterpolated($"SELECT * FROM Projects WITH (UPDLOCK) WHERE ID = {projectId} AND CompanyID = {companyId}")
					.AsNoTracking().ToListAsync();
		}
		public static readonly string RetentionAccountCode = AccountRoles.Info(AccountRole.ProjectRetentionReceivable).DefaultCode;   // asset — retention receivable
		public static readonly string SubRetentionAccountCode = AccountRoles.Info(AccountRole.ProjectSubcontractRetention).DefaultCode; // liability — subcontractor retention payable
		private readonly CrossDbContext _db;
		private readonly IJournalEntryService _je;
		public ContractService(CrossDbContext db, IJournalEntryService je) { _db = db; _je = je; }

		// gap 12 0.8: the role's account (a mapping, else the default code). 0 = none; a broken mapping throws by name.
		private AccountMap? _map;
		private AccountMap Map => _map ??= new AccountMap(_db);
		private async Task<int> AccountIdByRoleAsync(int companyId, AccountRole role) => await Map.IdAsync(companyId, role) ?? 0;
		// a posting: a broken mapping comes back as the refusal, never a throw
		private async Task<(int id, string? refusal)> PostingAccountAsync(int companyId, AccountRole role)
		{
			var (id, bad) = await Map.TryIdAsync(companyId, role);
			return (id ?? 0, bad);
		}

		public async Task<ContractSummary> GetSummaryAsync(int companyId, int projectId)
		{
			var p = await _db.Projects.AsNoTracking().FirstOrDefaultAsync(x => x.ID == projectId && x.CompanyID == companyId);
			var s = new ContractSummary { ContractValue = p?.ContractValue, AdvancePercent = p?.AdvancePercent, RetentionPercent = p?.RetentionPercent };

			// balances from the GL (posted lines tagged with this project on the two accounts)
			var advAcc = await AccountIdByRoleAsync(companyId, AccountRole.ProjectCustomerAdvances);
			var retAcc = await AccountIdByRoleAsync(companyId, AccountRole.ProjectRetentionReceivable);
			var lines = await (from l in _db.JournalEntryLines.AsNoTracking()
							   join en in _db.JournalEntries.AsNoTracking().Where(LedgerStatus.IsEffective) on l.JournalEntryId equals en.ID   // Posted + Reversed, as the ledger
							   where en.CompanyID == companyId && l.ProjectId == projectId
									 && (l.AccountId == advAcc || l.AccountId == retAcc)
							   select new { l.AccountId, l.Debit, l.Credit }).ToListAsync();
			s.AdvanceBalance = Math.Round(lines.Where(x => x.AccountId == advAcc).Sum(x => x.Credit - x.Debit), 2);   // liability = credit-normal
			s.RetentionBalance = Math.Round(lines.Where(x => x.AccountId == retAcc).Sum(x => x.Debit - x.Credit), 2); // asset = debit-normal
			return s;
		}

		public async Task<(bool ok, string? error, int? entryId)> ReceiveAdvanceAsync(int companyId, int projectId, decimal amount, int cashAccountId, DateTime date, int? userId)
		{
			if (amount <= 0) return (false, "The amount must be greater than zero", null);
			var prj = await _db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.ID == projectId && p.CompanyID == companyId);
			if (prj == null) return (false, "Project not found", null);
			var cash = await _db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.ID == cashAccountId && a.CompanyID == companyId && a.IsPostable && a.IsActive);
			if (cash == null) return (false, "Invalid cash/bank account", null);
			var (advAcc, advBad) = await PostingAccountAsync(companyId, AccountRole.ProjectCustomerAdvances);
			if (advBad != null) return (false, advBad, null);
			if (advAcc == 0) return (false, "The customer advances account does not exist", null);
			var curId = await CurrencyService.FunctionalCurrencyIdAsync(_db, companyId);   // the company's functional currency (gap 12/0.5)

			var input = new JournalEntryInput
			{
				CompanyID = companyId,
				EntryDate = date,
				JournalType = "Manual",
				CurrencyId = curId,
				SourceType = "ProjectAdvance",
				SourceId = projectId,
				Description = "دفعة مقدمة — مشروع " + prj.Code,
				DescriptionEn = "Advance received — project " + prj.Code,
				Lines = new List<JournalLineInput>
				{
					new() { AccountId = cashAccountId, Debit = amount, Credit = 0, ProjectId = projectId, Description = "استلام دفعة مقدمة" },
					new() { AccountId = advAcc,        Debit = 0, Credit = amount, ProjectId = projectId, Description = "Customer advance (liability)" },
				}
			};
			var (ok, err, entry) = await _je.CreateAndPostAsync(input, userId);
			return (ok, err, entry?.ID);
		}

		// P6-ب: release (collect) accumulated retention for a project. 1104 held as Dr in P4 → now Cr 1104 to reduce it.
		// Dr cash/bank · Cr 1104, both tagged ProjectId. Does NOT touch 1102 (AR) → ar_sub unaffected → direct JE is safe.
		public async Task<(bool ok, string? error, int? entryId)> ReleaseRetentionAsync(int companyId, int projectId, decimal amount, int cashAccountId, DateTime date, int? userId)
		{
			if (amount <= 0) return (false, "The amount must be greater than zero", null);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var prj = await _db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.ID == projectId && p.CompanyID == companyId);
			if (prj == null) return (false, "Project not found", null);
			var cash = await _db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.ID == cashAccountId && a.CompanyID == companyId && a.IsPostable && a.IsActive);
			if (cash == null) return (false, "Invalid cash/bank account", null);
			var (retAcc, retBad) = await PostingAccountAsync(companyId, AccountRole.ProjectRetentionReceivable);
			if (retBad != null) return (false, retBad, null);
			if (retAcc == 0) return (false, "The customer retention account does not exist", null);
			await LockProjectAsync(companyId, projectId);
			var balance = (await GetSummaryAsync(companyId, projectId)).RetentionBalance;
			if (amount > balance) return (false, $"The amount ({amount:N2}) exceeds the project's retention balance ({balance:N2})", null);
			var curId = await CurrencyService.FunctionalCurrencyIdAsync(_db, companyId);   // gap 12/0.5

			var input = new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = date, JournalType = "Manual", CurrencyId = curId,
				SourceType = "RetentionRelease", SourceId = projectId,
				Description = "رد محتجز — مشروع " + prj.Code, DescriptionEn = "Retention released — project " + prj.Code,
				Lines = new List<JournalLineInput>
				{
					new() { AccountId = cashAccountId, Debit = amount, Credit = 0, ProjectId = projectId, Description = "تحصيل المحتجز" },
					new() { AccountId = retAcc, Debit = 0, Credit = amount, ProjectId = projectId, Description = "Retention release" },
				}
			};
			var (ok, err, entry) = await _je.CreateAndPostAsync(input, userId);
			if (ok) await tx.CommitAsync();   // the lock, the balance check and the entry: one unit
			return (ok, err, entry?.ID);
		}

		// P6-ج-2: subcontractor retention held as Cr on 2105 (liability) in P6-ج → balance = Cr−Dr on 2105 for the project.
		public async Task<decimal> SubRetentionBalanceAsync(int companyId, int projectId)
		{
			var acc = await AccountIdByRoleAsync(companyId, AccountRole.ProjectSubcontractRetention);
			var lines = await (from l in _db.JournalEntryLines.AsNoTracking()
							   join en in _db.JournalEntries.AsNoTracking().Where(LedgerStatus.IsEffective) on l.JournalEntryId equals en.ID   // Posted + Reversed, as the ledger
							   where en.CompanyID == companyId && l.ProjectId == projectId && l.AccountId == acc
							   select new { l.Debit, l.Credit }).ToListAsync();
			return Math.Round(lines.Sum(x => x.Credit - x.Debit), 2);   // liability = credit-normal
		}

		// release (pay) accumulated subcontractor retention: Dr 2105 · Cr cash/bank, both ProjectId.
		// Does NOT touch the vendor control (AP) → ap_sub unaffected → direct JE is safe (mirror P6-ب for the customer side).
		public async Task<(bool ok, string? error, int? entryId)> ReleaseSubRetentionAsync(int companyId, int projectId, decimal amount, int cashAccountId, DateTime date, int? userId)
		{
			if (amount <= 0) return (false, "The amount must be greater than zero", null);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var prj = await _db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.ID == projectId && p.CompanyID == companyId);
			if (prj == null) return (false, "Project not found", null);
			var cash = await _db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.ID == cashAccountId && a.CompanyID == companyId && a.IsPostable && a.IsActive);
			if (cash == null) return (false, "Invalid cash/bank account", null);
			var (retAcc, retBad) = await PostingAccountAsync(companyId, AccountRole.ProjectSubcontractRetention);
			if (retBad != null) return (false, retBad, null);
			if (retAcc == 0) return (false, "The subcontractor retention account does not exist", null);
			await LockProjectAsync(companyId, projectId);
			var balance = await SubRetentionBalanceAsync(companyId, projectId);
			if (amount > balance) return (false, $"The amount ({amount:N2}) exceeds the project's subcontractor retention balance ({balance:N2})", null);
			var curId = await CurrencyService.FunctionalCurrencyIdAsync(_db, companyId);   // gap 12/0.5

			var input = new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = date, JournalType = "Manual", CurrencyId = curId,
				SourceType = "SubRetentionRelease", SourceId = projectId,
				Description = "رد محتجز باطن — مشروع " + prj.Code, DescriptionEn = "Subcontractor retention released — project " + prj.Code,
				Lines = new List<JournalLineInput>
				{
					new() { AccountId = retAcc, Debit = amount, Credit = 0, ProjectId = projectId, Description = "رد محتجز مقاول الباطن" },
					new() { AccountId = cashAccountId, Debit = 0, Credit = amount, ProjectId = projectId, Description = "Subcontractor retention payment" },
				}
			};
			var (ok, err, entry) = await _je.CreateAndPostAsync(input, userId);
			if (ok) await tx.CommitAsync();   // the lock, the balance check and the entry: one unit
			return (ok, err, entry?.ID);
		}
	}
}
