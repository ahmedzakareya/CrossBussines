using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ACCOUNTING-GAPS-BRIEF item 20 — the account map. Services used to look accounts up by hardcoded codes (1102, 2101,
	// 210205, 110402, 3201…). A company can now map each ROLE to an account of its own chart; with no mapping the role
	// resolves to its default code exactly as before, so a company that maps nothing sees no change.
	//
	// Storage: PostingRules rows with SourceType = "AccountMap", ComponentCode = the role, DebitAccountId = the account.
	// The table already exists, already sits in the field audit log (every remap is recorded), and one row per role is an
	// integrity key (SQL-94, filtered unique index). Every other reader of PostingRules filters SourceType = "Payroll".
	//
	// NOT here yet (item 20b, owner first): VAT output/input (JournalEntryService locks a filed VAT period by those codes),
	// FX gain/loss (JournalEntryService.ForbiddenDiffAccounts), opening-balance equity (StockService posts to it by code)
	// and the stock accounts. A role the writers match by code cannot be remapped without changing the writer.
	public enum AccountRole
	{
		ArControl, ApControl, VatSettlementPayable, VatCarryForward, RetainedEarnings,
		// the five defaults of a new lease (item 22): no default code, so an unmapped role leaves the field empty
		RightOfUseAsset, LeaseAccumDepreciation, LeaseLiability, LeaseInterestExpense, LeaseDepreciationExpense,
		// construction gap 12 0.8: the project accounts, each defaulting to the code the project services used before
		ProjectRevenue, ProjectRetentionReceivable, ProjectCustomerAdvances, ProjectSubcontractRetention, ProjectExecutionCost, ProjectLaborSalaryCredit,
	}

	// TypeCode: the AccountTypes.Code the account must carry. Control: its account must hold no balance before a remap,
	// or the subledger it feeds stops reconciling to the ledger.
	// DefaultCode "" = no default: an unmapped role resolves to nothing, never to a guessed account. NoCash: a cash or bank
	// account (CashAccounts) cannot serve it.
	public sealed record AccountRoleInfo(AccountRole Role, string DefaultCode, string TypeCode, bool IsControl, string LabelKey, string HintKey, bool NoCash = false)
	{
		public bool HasDefault => DefaultCode.Length > 0;
	}

	public static class AccountRoles
	{
		public const string SourceType = "AccountMap";

		public static readonly IReadOnlyList<AccountRoleInfo> All = new[]
		{
			new AccountRoleInfo(AccountRole.ArControl, "1102", "ASSET", true, "Receivables control account", "New customers are opened on this account."),
			new AccountRoleInfo(AccountRole.ApControl, "2101", "LIAB", true, "Payables control account", "New suppliers are opened on this account."),
			new AccountRoleInfo(AccountRole.VatSettlementPayable, "210205", "LIAB", true, "VAT payable to the authority", "A VAT return that ends with tax to pay credits this account."),
			new AccountRoleInfo(AccountRole.VatCarryForward, "110402", "ASSET", true, "VAT credit carried forward", "A VAT return that ends in credit debits this account; the next return uses it."),
			new AccountRoleInfo(AccountRole.RetainedEarnings, "3201", "EQUITY", false, "Retained earnings", "Year-end closing moves the year's profit or loss here."),
			new AccountRoleInfo(AccountRole.RightOfUseAsset, "", "ASSET", false, "Right-of-use asset account", "A new lease starts with this account. Never a cash or bank account.", NoCash: true),
			new AccountRoleInfo(AccountRole.LeaseAccumDepreciation, "", "ASSET", false, "Accumulated depreciation account", "A new lease's depreciation accumulates here. Never a cash or bank account.", NoCash: true),
			new AccountRoleInfo(AccountRole.LeaseLiability, "", "LIAB", false, "Lease liability account", "A new lease's liability is recorded here."),
			new AccountRoleInfo(AccountRole.LeaseInterestExpense, "", "EXP", false, "Lease interest account", "A new lease's monthly interest is charged here."),
			new AccountRoleInfo(AccountRole.LeaseDepreciationExpense, "", "EXP", false, "Depreciation account", "A new lease's monthly depreciation is charged here."),
			// Projects (gap 12 0.8). The three balance-sheet roles and the execution cost are CONTROL roles: the project screens
			// read their balances per project from the account the role resolves to, so moving one while it carries a balance
			// would hide the project's retention, advances or actual cost already booked on the old account.
			new AccountRoleInfo(AccountRole.ProjectRevenue, "4102", "REV", false, "Construction contract revenue", "A posted progress certificate credits its work to this account."),
			new AccountRoleInfo(AccountRole.ProjectRetentionReceivable, "1104", "ASSET", true, "Customer retention receivable", "A progress certificate holds the customer's retention here until it is released."),
			new AccountRoleInfo(AccountRole.ProjectCustomerAdvances, "2104", "LIAB", true, "Customer advances on projects", "An advance received on a project is credited here; certificates recover it."),
			new AccountRoleInfo(AccountRole.ProjectSubcontractRetention, "2105", "LIAB", true, "Subcontractor retention payable", "A subcontractor certificate holds retention here until it is paid out."),
			new AccountRoleInfo(AccountRole.ProjectExecutionCost, "510104", "EXP", true, "Project execution cost", "Materials, labour, equipment and subcontract work charged to a project are debited here."),
			new AccountRoleInfo(AccountRole.ProjectLaborSalaryCredit, "520101", "EXP", false, "Salaries moved to projects", "Labour posted to a project is credited from this salaries account."),
		};

		public static AccountRoleInfo Info(AccountRole role) => All.First(r => r.Role == role);
		public static string Key(AccountRole role) => role.ToString();
		// the role's exact name only: Enum.TryParse would also take "4" or "ArControl, ApControl"
		public static AccountRole? Parse(string? key) => All.Where(r => r.Role.ToString() == key).Select(r => (AccountRole?)r.Role).FirstOrDefault();
	}

	// Cash and bank accounts, by the two rules the system already uses: the cash-flow statement's (CashFlowCategory "Cash")
	// and the bank and cash-box screens' (the ledger account of a bank account or a cash box).
	public static class CashAccounts
	{
		public const string Category = "Cash";

		public static async Task<HashSet<int>> IdsAsync(CrossDbContext db, int companyId, CancellationToken ct = default)
		{
			var ids = await db.Accounts.AsNoTracking().Where(a => a.CompanyID == companyId && a.CashFlowCategory == Category).Select(a => a.ID).ToListAsync(ct);
			ids.AddRange(await db.BankAccounts.AsNoTracking().Where(b => b.CompanyID == companyId).Select(b => b.GlAccountId).ToListAsync(ct));
			ids.AddRange(await db.CashBoxes.AsNoTracking().Where(c => c.CompanyID == companyId).Select(c => c.GlAccountId).ToListAsync(ct));
			return ids.ToHashSet();
		}

		public const string Refusal = "A cash or bank account cannot hold the right-of-use asset or its depreciation";
	}

	public sealed record AccountCandidate(int Id, int CompanyId, string Code, string Name, string NameEn, string TypeCode, bool IsActive, bool IsPostable);

	public sealed record AccountResolution(int? AccountId, string? Refusal, bool Mapped);

	// The rule, pure. A mapped account must be this company's, active and of the role's class: otherwise the role REFUSES,
	// naming itself. It never falls back to the default code behind a broken mapping (that would be a guessed account).
	public static class AccountMapRule
	{
		public static AccountResolution Resolve(AccountRoleInfo role, int companyId, bool hasMapping, AccountCandidate? mapped, int? defaultAccountId)
		{
			if (!hasMapping) return new AccountResolution(defaultAccountId, null, false);
			var problem = Problem(role, companyId, mapped);
			return problem == null ? new AccountResolution(mapped!.Id, null, true) : new AccountResolution(null, problem, true);
		}

		// Why this account cannot serve this role, or null when it can.
		public static string? Problem(AccountRoleInfo role, int companyId, AccountCandidate? a)
		{
			if (a == null) return $"The account mapped to «{role.LabelKey}» no longer exists. Map the role again in Settings › Account mapping.";
			if (a.CompanyId != companyId) return $"The account mapped to «{role.LabelKey}» belongs to another company.";
			if (!a.IsActive) return $"Account {a.Code}, mapped to «{role.LabelKey}», is not active.";
			if (!string.Equals(a.TypeCode, role.TypeCode, StringComparison.Ordinal))
				return $"Account {a.Code} is not a {TypeWord(role.TypeCode)} account, so it cannot serve as «{role.LabelKey}».";
			if (!AcceptsEntries(role, a))
				return $"Account {a.Code} is a heading account that takes no entries, so it cannot serve as «{role.LabelKey}».";
			return null;
		}

		// A heading (non-postable) account never serves a role, except the role's own default code: 1102 and 2101 are
		// non-postable yet the system has always posted to them, and that is what an unmapped role uses today. Found when
		// the screen let retained earnings be mapped onto «3», the equity heading (2026-12-15).
		public static bool AcceptsEntries(AccountRoleInfo role, AccountCandidate a)
			=> a.IsPostable || string.Equals(a.Code, role.DefaultCode, StringComparison.Ordinal);

		public static string TypeWord(string typeCode) => typeCode switch
		{
			"ASSET" => "asset", "LIAB" => "liability", "EQUITY" => "equity", "REV" => "revenue", "EXP" => "expense", _ => typeCode,
		};

		// A control role is not moved while the account it resolves to today carries a balance.
		public static bool BlocksRemap(AccountRoleInfo role, int? currentAccountId, int? newAccountId, decimal currentBalance)
			=> role.IsControl && currentAccountId != null && currentAccountId != newAccountId && currentBalance != 0m;
	}

	// One per service instance on the request's DbContext: the cache lives exactly as long as the request (never a singleton).
	public sealed class AccountMap
	{
		private readonly CrossDbContext _db;
		private readonly Dictionary<(int, AccountRole), AccountResolution> _cache = new();
		public AccountMap(CrossDbContext db) => _db = db;

		public async Task<AccountResolution> ResolveAsync(int companyId, AccountRole role, CancellationToken ct = default)
		{
			if (_cache.TryGetValue((companyId, role), out var hit)) return hit;
			var info = AccountRoles.Info(role);
			var key = AccountRoles.Key(role);
			var rule = await _db.PostingRules.AsNoTracking()
				.Where(r => r.CompanyID == companyId && r.SourceType == AccountRoles.SourceType && r.ComponentCode == key)
				.OrderBy(r => r.ID).Select(r => new { r.DebitAccountId }).FirstOrDefaultAsync(ct);
			AccountCandidate? mapped = null;
			if (rule?.DebitAccountId is int mid) mapped = await CandidateAsync(mid, ct);
			// a row whose account is null is "no mapping": the row is kept so every remap is an audited change (see SaveAsync)
			bool hasMapping = rule?.DebitAccountId != null;
			int? byDefault = !hasMapping
				? await _db.Accounts.AsNoTracking().Where(a => a.CompanyID == companyId && a.Code == info.DefaultCode).Select(a => (int?)a.ID).FirstOrDefaultAsync(ct)
				: null;
			var res = AccountMapRule.Resolve(info, companyId, hasMapping, mapped, byDefault);
			_cache[(companyId, role)] = res;
			return res;
		}

		// For a service with an (ok, error) channel: the account id, or the mapping's refusal as the error. Null id and null
		// refusal = no mapping and no default account (the caller refuses as before, naming the default code).
		public async Task<(int? id, string? refusal)> TryIdAsync(int companyId, AccountRole role, CancellationToken ct = default)
		{
			var r = await ResolveAsync(companyId, role, ct);
			return (r.Refusal == null ? r.AccountId : null, r.Refusal);
		}

		// The account id, or null when neither a mapping nor the default code exists (the caller refuses as before).
		// A mapping that points at an unusable account THROWS with the reason: loud, never a silent default.
		public async Task<int?> IdAsync(int companyId, AccountRole role, CancellationToken ct = default)
		{
			var r = await ResolveAsync(companyId, role, ct);
			if (r.Refusal != null) throw new InvalidOperationException(r.Refusal);
			return r.AccountId;
		}

		public async Task<AccountCandidate?> CandidateAsync(int accountId, CancellationToken ct = default)
			=> await (from a in _db.Accounts.AsNoTracking()
					  join t in _db.AccountTypes.AsNoTracking() on a.AccountTypeId equals t.ID
					  where a.ID == accountId
					  select new AccountCandidate(a.ID, a.CompanyID, a.Code, a.Name, a.NameEn, t.Code, a.IsActive, a.IsPostable)).FirstOrDefaultAsync(ct);

		public async Task<decimal> BalanceAsync(int companyId, int accountId, CancellationToken ct = default)
			=> await (from l in _db.JournalEntryLines.AsNoTracking()
					  join e in _db.JournalEntries.AsNoTracking().Where(LedgerStatus.IsEffective) on l.JournalEntryId equals e.ID   // Posted + Reversed, as the ledger
					  where e.CompanyID == companyId && l.AccountId == accountId
					  select l.Debit - l.Credit).SumAsync(ct);

		public sealed record RoleRow(AccountRoleInfo Info, AccountCandidate? Mapped, AccountCandidate? Default, AccountResolution Resolved, decimal Balance);

		public async Task<List<RoleRow>> RowsAsync(int companyId, CancellationToken ct = default)
		{
			var rows = new List<RoleRow>();
			foreach (var info in AccountRoles.All)
			{
				var key = AccountRoles.Key(info.Role);
				var mappedId = await _db.PostingRules.AsNoTracking()
					.Where(r => r.CompanyID == companyId && r.SourceType == AccountRoles.SourceType && r.ComponentCode == key)
					.OrderBy(r => r.ID).Select(r => r.DebitAccountId).FirstOrDefaultAsync(ct);
				var mapped = mappedId is int m ? await CandidateAsync(m, ct) : null;
				var defId = await _db.Accounts.AsNoTracking().Where(a => a.CompanyID == companyId && a.Code == info.DefaultCode).Select(a => (int?)a.ID).FirstOrDefaultAsync(ct);
				var def = defId is int d ? await CandidateAsync(d, ct) : null;
				var res = await ResolveAsync(companyId, info.Role, ct);
				var bal = res.AccountId is int rid ? await BalanceAsync(companyId, rid, ct) : 0m;
				rows.Add(new RoleRow(info, mapped, def, res, bal));
			}
			return rows;
		}

		// Map a role (accountId) or return it to its default code (null). Refusals carry the field they belong under.
		// Text is the screen's resource key; Args fill it.
		public sealed record SaveRefusal(string Text, object[] Args);

		public async Task<SaveRefusal?> SaveAsync(int companyId, AccountRole role, int? accountId, int? actorId, CancellationToken ct = default)
		{
			var info = AccountRoles.Info(role);
			if (accountId is int aid)
			{
				var a = await CandidateAsync(aid, ct);
				if (a == null || a.CompanyId != companyId) return new SaveRefusal("Choose an account from this company's chart", Array.Empty<object>());
				if (!a.IsActive) return new SaveRefusal("Account {0} is not active", new object[] { a.Code });
				if (a.TypeCode != info.TypeCode) return new SaveRefusal("Account {0} is not of the class this role needs", new object[] { a.Code });
				if (!AccountMapRule.AcceptsEntries(info, a)) return new SaveRefusal("Account {0} is a heading account and takes no entries; choose an account under it", new object[] { a.Code });
				if (info.NoCash && (await CashAccounts.IdsAsync(_db, companyId, ct)).Contains(a.Id)) return new SaveRefusal(CashAccounts.Refusal, Array.Empty<object>());
			}
			var current = await ResolveAsync(companyId, role, ct);
			var newId = accountId ?? await _db.Accounts.AsNoTracking().Where(x => x.CompanyID == companyId && x.Code == info.DefaultCode).Select(x => (int?)x.ID).FirstOrDefaultAsync(ct);
			if (current.AccountId is int cur && cur != newId)
			{
				var bal = await BalanceAsync(companyId, cur, ct);
				if (AccountMapRule.BlocksRemap(info, cur, newId, bal))
				{
					var code = await _db.Accounts.AsNoTracking().Where(x => x.ID == cur).Select(x => x.Code).FirstAsync(ct);
					return new SaveRefusal("This control role cannot move while account {0} carries a balance of {1}. Clear the balance first, or the subledger stops matching the ledger.", new object[] { code, bal });
				}
			}

			var key = AccountRoles.Key(role);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var row = await _db.PostingRules.OrderBy(r => r.ID).FirstOrDefaultAsync(r => r.CompanyID == companyId && r.SourceType == AccountRoles.SourceType && r.ComponentCode == key, ct);
			// The change log audits changes and deletes, not inserts (AccountingAuditInterceptor). So a mapping row is never
			// deleted and a first mapping is never a bare insert: the row is created empty, then given its account, and that
			// second save is an audited change from nothing to the account. Back to the default = the account set to null.
			try
			{
				if (row == null && accountId != null)
				{
					row = new PostingRule { CompanyID = companyId, SourceType = AccountRoles.SourceType, ComponentCode = key, DebitAccountId = null, CreatedAt = DateTime.UtcNow };
					_db.PostingRules.Add(row);
					await _db.SaveChangesAsync(ct);
				}
				if (row != null) row.DebitAccountId = accountId;
				await _db.SaveChangesAsync(ct);
				await tx.CommitAsync();
			}
			catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
			{
				// two people saved the same role at the same moment: the unique index (SQL-94) kept the first; say so plainly
				await tx.RollbackAsync();
				_db.ChangeTracker.Clear();
				_cache.Remove((companyId, role));
				return new SaveRefusal("Someone else changed this mapping at the same moment. Reload the page and check it again.", Array.Empty<object>());
			}
			_cache.Remove((companyId, role));
			return null;
		}
	}
}
