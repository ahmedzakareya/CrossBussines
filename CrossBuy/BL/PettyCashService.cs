using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ACCOUNTING PHASE 1 (ACCOUNTING-GAPS-BRIEF item 11): petty cash and custody.
	//
	// A fund is cash one employee holds for the company, on its own asset account. Its balance is the LEDGER balance of
	// that account (posted entries, and reversed ones with their mirror), never a stored figure that could drift.
	//   Top-up : Dr fund / Cr a bank account or cash box      (at once; the balance may not pass the float limit)
	//   Claim  : the custodian's receipts, saved for review; approving posts Dr each expense / Cr fund
	//   Return : Dr a bank account or cash box / Cr fund      (cash handed back; the fund closes only at zero)
	// Nothing here writes the ledger: each entry is JournalEntryService.CreateAndPostAsync (or CreateDraftAsync above
	// the approval threshold), in ONE transaction with the movement row. Every money decision first takes the fund's row
	// lock (an UPDATE inside the transaction), so two top-ups or two approvals cannot both pass the same balance check.
	//
	// EMPLOYEE ADVANCES are HR's (EmployeeLoans, kind Advance, repaid by payroll). They are not copied here: the
	// accounting side reads them and reconciles their outstanding total with the ledger balance of the loans account.

	public static class PettyCashMath
	{
		/// Room left under the float limit for a new top-up (never negative).
		public static decimal TopUpRoom(decimal floatLimit, decimal balance, decimal pendingTopUps)
			=> Math.Max(0m, floatLimit - balance - pendingTopUps);

		/// Cash the custodian still holds that no claim waiting for review has spoken for (never negative).
		public static decimal Available(decimal balance, decimal submittedClaims)
			=> Math.Max(0m, balance - submittedClaims);

		/// The ledger effect of a movement on the FUND account: + for a top-up, − for a claim or a return.
		public static decimal Effect(string kind, decimal amount) => kind == PettyCashKinds.TopUp ? amount : -amount;
	}

	public sealed class PettyCashFundForm
	{
		public string? Name { get; set; }
		public string? NameEn { get; set; }
		public int? CustodianEmployeeId { get; set; }
		public int? AccountId { get; set; }
		public decimal? FloatLimit { get; set; }
	}

	public sealed class PettyCashCashForm
	{
		public int FundId { get; set; }
		public decimal? Amount { get; set; }
		public int? CashAccountId { get; set; }
		public DateTime? Date { get; set; }
		public string? Description { get; set; }
	}

	public sealed class PettyCashClaimLineForm
	{
		public int? AccountId { get; set; }
		public decimal? Amount { get; set; }
		public int? CostCenterId { get; set; }
		public string? Description { get; set; }
		public string? ReceiptNo { get; set; }
	}

	public sealed class PettyCashClaimForm
	{
		public int FundId { get; set; }
		public DateTime? Date { get; set; }
		public string? Description { get; set; }
		public List<PettyCashClaimLineForm> Lines { get; set; } = new();
	}

	/// A refusal: the field it belongs to (null = the form as a whole), an English message key, and its arguments.
	public sealed record PettyCashRefusal(string? Field, string Message, params object[] Args);

	public sealed class PettyCashFundRow
	{
		public int Id { get; set; }
		public string Name { get; set; } = "";
		public string? NameEn { get; set; }
		public int CustodianId { get; set; }
		public string CustodianName { get; set; } = "";
		public string? CustodianNameEn { get; set; }
		public int AccountId { get; set; }
		public string AccountCode { get; set; } = "";
		public decimal FloatLimit { get; set; }
		public decimal Balance { get; set; }
		public decimal PendingOutflow { get; set; }
		public int SubmittedCount { get; set; }
		public decimal PendingTopUps { get; set; }
		public string Status { get; set; } = "";
		public decimal Available => PettyCashMath.Available(Balance, PendingOutflow);
		public decimal TopUpRoom => PettyCashMath.TopUpRoom(FloatLimit, Balance, PendingTopUps);
	}

	public sealed class PettyCashClaimLineRow
	{
		public string AccountCode { get; set; } = "";
		public string AccountName { get; set; } = "";
		public string? AccountNameEn { get; set; }
		public decimal Amount { get; set; }
		public string? CostCenterCode { get; set; }
		public string? Description { get; set; }
		public string? ReceiptNo { get; set; }
	}

	public sealed class PettyCashMovementRow
	{
		public int Id { get; set; }
		public string Kind { get; set; } = "";
		public DateTime Date { get; set; }
		public decimal Amount { get; set; }
		public string? CashAccountCode { get; set; }
		public string? Description { get; set; }
		public string Status { get; set; } = "";
		public int? JournalEntryId { get; set; }
		public string? EntryNo { get; set; }
		public string? EntryStatus { get; set; }
		public string? RejectReason { get; set; }
		public List<PettyCashClaimLineRow> Lines { get; set; } = new();
		/// Posted, and its entry was reversed by hand: it no longer moves the balance.
		public bool EntryReversed => Status == PettyCashMovementStatuses.Posted && EntryStatus == "Reversed";
	}

	public sealed class PettyCashFundDetail
	{
		public PettyCashFundRow Fund { get; set; } = new();
		public string AccountName { get; set; } = "";
		public string? AccountNameEn { get; set; }
		public int Decimals { get; set; } = 2;
		public List<PettyCashMovementRow> Movements { get; set; } = new();
	}

	public sealed class EmployeeAdvanceRow
	{
		public int LoanId { get; set; }
		public int EmployeeId { get; set; }
		public string EmployeeName { get; set; } = "";
		public string? EmployeeNameEn { get; set; }
		public string Kind { get; set; } = "";
		public DateTime DisbursedOn { get; set; }
		public decimal Principal { get; set; }
		public decimal Repaid { get; set; }
		public decimal Outstanding { get; set; }
		public decimal Installment { get; set; }
		public string Status { get; set; } = "";
		public int? DisbursementEntryId { get; set; }
		/// Cash this employee also holds in open custody funds: what the company would collect from them on leaving.
		public decimal CustodyHeld { get; set; }
	}

	public sealed class EmployeeAdvancesView
	{
		public List<EmployeeAdvanceRow> Rows { get; set; } = new();
		public int Total { get; set; }
		/// The HR side: principal − posted deductions, over every loan and advance that is not cancelled.
		public decimal OutstandingTotal { get; set; }
		/// The ledger side: the balance of the account the posting rule Payroll / EmployeeLoans names.
		public int? LoanAccountId { get; set; }
		public string? LoanAccountCode { get; set; }
		public decimal LedgerBalance { get; set; }
		public decimal Difference => LedgerBalance - OutstandingTotal;
	}

	public interface IPettyCashService
	{
		Task<(PettyCashRefusal? Refusal, int? Id)> CreateFundAsync(int companyId, PettyCashFundForm form, int? userId);
		Task<PettyCashRefusal?> TopUpAsync(int companyId, PettyCashCashForm form, int? userId);
		Task<PettyCashRefusal?> ReturnAsync(int companyId, PettyCashCashForm form, int? userId);
		Task<(PettyCashRefusal? Refusal, int? Id)> SubmitClaimAsync(int companyId, PettyCashClaimForm form, int? userId);
		Task<PettyCashRefusal?> ApproveClaimAsync(int companyId, int movementId, int? userId);
		Task<PettyCashRefusal?> RejectClaimAsync(int companyId, int movementId, string? reason, int? userId);
		Task<PettyCashRefusal?> CloseFundAsync(int companyId, int fundId, int? userId);
		Task<(List<PettyCashFundRow> Rows, int Total)> ListAsync(int companyId, string? q, int page, int pageSize);
		Task<PettyCashFundDetail?> GetAsync(int companyId, int id);
		Task<List<(int Id, string Code, string Name, string? NameEn)>> CashSourcesAsync(int companyId);
		Task<EmployeeAdvancesView> AdvancesAsync(int companyId, string? q, bool openOnly, int page, int pageSize);
	}

	public class PettyCashService : IPettyCashService
	{
		public const string SourceType = "PettyCash";
		public const string JournalType = "PettyCash";

		private readonly CrossDbContext _db;
		private readonly IJournalEntryService _journals;
		private readonly ICurrencyRounding? _rounding;
		public PettyCashService(CrossDbContext db, IJournalEntryService journals, ICurrencyRounding? rounding = null)
		{ _db = db; _journals = journals; _rounding = rounding; }

		private async Task<int> DecimalsAsync(int companyId) => _rounding == null ? 2 : await _rounding.DecimalsAsync(companyId, null);

		// ------------------------------------------------------------------ balances (ledger truth)

		/// The ledger balance of an account: every line of a posted entry, and of a reversed one (its mirror is posted,
		/// so the two cancel). Drafts do not count.
		private async Task<decimal> LedgerBalanceAsync(int companyId, int accountId) =>
			await (from l in _db.JournalEntryLines.AsNoTracking()
				   join e in _db.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
				   where l.AccountId == accountId && e.CompanyID == companyId && (e.Status == "Posted" || e.Status == "Reversed")
				   select (decimal?)(l.Debit - l.Credit)).SumAsync() ?? 0m;

		/// What is waiting and not yet in the ledger. Outflow: claims waiting for review, and claims or returns whose entry
		/// is still a draft for approval — the cash they will take is spoken for. TopUps: top-ups whose entry is still a
		/// draft — once approved they raise the balance, so they count against the float. A movement whose draft entry
		/// was approved meanwhile is in the ledger already and counts in neither.
		private async Task<(decimal Outflow, decimal TopUps)> PendingAsync(int fundId, int? exceptId = null)
		{
			var rows = await PendingRows(fundId, exceptId).ToListAsync();
			return (rows.Where(r => r.Kind != PettyCashKinds.TopUp).Sum(r => r.Amount), rows.Where(r => r.Kind == PettyCashKinds.TopUp).Sum(r => r.Amount));
		}

		/// The waiting movements of a fund, other than <paramref name="exceptId"/>. A query of its own so a test can
		/// compile it to SQL without any database.
		internal IQueryable<PendingRow> PendingRows(int fundId, int? exceptId)
		{
			var except = exceptId ?? 0;   // a plain int: EF cannot translate `int != (int? ?? 0)` (it threw at run time)
			return from m in _db.PettyCashMovements.AsNoTracking()
				   where m.FundId == fundId && m.ID != except
						 && (m.Status == PettyCashMovementStatuses.Submitted
							 || (m.Status == PettyCashMovementStatuses.Draft && _db.JournalEntries.Any(e => e.ID == m.JournalEntryId && e.Status == "Draft")))
				   select new PendingRow { Kind = m.Kind, Amount = m.Amount };
		}

		internal sealed class PendingRow { public string Kind { get; set; } = ""; public decimal Amount { get; set; } }

		/// The GL accounts money may come from or go back to: those of the company's active bank accounts and cash boxes.
		public async Task<List<(int Id, string Code, string Name, string? NameEn)>> CashSourcesAsync(int companyId)
		{
			var ids = await _db.BankAccounts.AsNoTracking().Where(b => b.CompanyID == companyId && b.IsActive).Select(b => b.GlAccountId)
				.Union(_db.CashBoxes.AsNoTracking().Where(c => c.CompanyID == companyId && c.IsActive).Select(c => c.GlAccountId)).ToListAsync();
			var open = await _db.PettyCashFunds.AsNoTracking().Where(f => f.CompanyID == companyId && f.Status == PettyCashFundStatuses.Open).Select(f => f.AccountId).ToListAsync();
			var rows = await _db.Accounts.AsNoTracking().Where(a => ids.Contains(a.ID) && !open.Contains(a.ID) && a.CompanyID == companyId && a.IsPostable && a.IsActive)
				.OrderBy(a => a.Code).Select(a => new { a.ID, a.Code, a.Name, a.NameEn }).ToListAsync();
			return rows.Select(a => (a.ID, a.Code, a.Name, (string?)a.NameEn)).ToList();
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

		private static bool Fits(decimal v, int dp) => Math.Round(v, dp) == v;

		// ------------------------------------------------------------------ the fund

		public async Task<(PettyCashRefusal? Refusal, int? Id)> CreateFundAsync(int companyId, PettyCashFundForm f, int? userId)
		{
			if (string.IsNullOrWhiteSpace(f.Name)) return (new("name", "The name is required"), null);
			if (f.CustodianEmployeeId == null || !await _db.Employee.AsNoTracking().AnyAsync(e => e.ID == f.CustodianEmployeeId && e.EmpCompanyID == companyId && e.IsActive))
				return (new("custodianEmployeeId", "Pick an active employee of this company"), null);
			var dp = await DecimalsAsync(companyId);
			if (f.FloatLimit is not decimal limit || limit <= 0) return (new("floatLimit", "Enter an amount greater than zero"), null);
			if (!Fits(limit, dp)) return (new("floatLimit", "The amount has more decimals than the currency allows"), null);

			var acc = await AccountAsync(companyId, f.AccountId);
			if (acc == null) return (new("accountId", "Pick a postable account"), null);
			if (acc.Value.Type != "ASSET") return (new("accountId", "Custody cash sits on an asset account"), null);
			if (acc.Value.RequireCostCenter || acc.Value.RequireProject)
				return (new("accountId", "This account requires a cost centre or a project, which a custody line does not carry — choose another account"), null);
			// Its own account: a bank's or a cash box's account already holds other money, and so does an open fund's.
			if (await _db.BankAccounts.AsNoTracking().AnyAsync(b => b.CompanyID == companyId && b.GlAccountId == acc.Value.Id)
				|| await _db.CashBoxes.AsNoTracking().AnyAsync(c => c.CompanyID == companyId && c.GlAccountId == acc.Value.Id))
				return (new("accountId", "This account belongs to a bank account or a cash box — a fund needs an account of its own"), null);
			if (await _db.PettyCashFunds.AsNoTracking().AnyAsync(x => x.CompanyID == companyId && x.AccountId == acc.Value.Id && x.Status == PettyCashFundStatuses.Open))
				return (new("accountId", "Another open fund already uses this account"), null);
			var loans = await _db.PostingRules.AsNoTracking().Where(r => r.CompanyID == companyId && r.SourceType == "Payroll" && r.ComponentCode == "EmployeeLoans")
				.Select(r => r.CreditAccountId ?? r.DebitAccountId).FirstOrDefaultAsync();
			if (loans == acc.Value.Id) return (new("accountId", "This is the employee loans and advances account — a fund needs an account of its own"), null);
			// The fund starts empty: an account that already carries a balance would hand the custodian money nobody gave them.
			var opening = await LedgerBalanceAsync(companyId, acc.Value.Id);
			if (opening != 0m) return (new("accountId", "This account already has a balance of {0} — pick an empty account (the first top-up puts the cash in)", opening), null);

			var fund = new PettyCashFund
			{
				CompanyID = companyId, Name = f.Name!.Trim(), NameEn = string.IsNullOrWhiteSpace(f.NameEn) ? null : f.NameEn.Trim(),
				CustodianEmployeeId = f.CustodianEmployeeId.Value, AccountId = acc.Value.Id, FloatLimit = limit,
				Status = PettyCashFundStatuses.Open, CreatedBy = userId, CreatedAt = DateTime.UtcNow,
			};
			_db.PettyCashFunds.Add(fund);
			try { await _db.SaveChangesAsync(); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return (new("accountId", "Another open fund already uses this account"), null); }
			return (null, fund.ID);
		}

		/// Takes the fund's row lock for the rest of the transaction (SQL Server re-checks the WHERE after the lock, so a
		/// fund closed meanwhile matches 0 rows). Returns the fund, or null when it is not open.
		private async Task<PettyCashFund?> LockOpenFundAsync(int companyId, int fundId, int? userId)
		{
			var n = await _db.PettyCashFunds.Where(x => x.ID == fundId && x.CompanyID == companyId && x.Status == PettyCashFundStatuses.Open)
				.ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedBy, userId).SetProperty(x => x.UpdatedAt, DateTime.UtcNow));
			if (n == 0) return null;
			return await _db.PettyCashFunds.AsNoTracking().FirstAsync(x => x.ID == fundId);
		}

		private async Task<string?> CustodianNameAsync(int employeeId) =>
			await _db.Employee.AsNoTracking().Where(e => e.ID == employeeId).Select(e => e.FullName).FirstOrDefaultAsync();

		// ------------------------------------------------------------------ top-up and return

		public Task<PettyCashRefusal?> TopUpAsync(int companyId, PettyCashCashForm form, int? userId) => CashMoveAsync(companyId, form, PettyCashKinds.TopUp, userId);
		public Task<PettyCashRefusal?> ReturnAsync(int companyId, PettyCashCashForm form, int? userId) => CashMoveAsync(companyId, form, PettyCashKinds.Return, userId);

		private async Task<PettyCashRefusal?> CashMoveAsync(int companyId, PettyCashCashForm f, string kind, int? userId)
		{
			var dp = await DecimalsAsync(companyId);
			if (f.Amount is not decimal amount || amount <= 0) return new("amount", "Enter an amount greater than zero");
			if (!Fits(amount, dp)) return new("amount", "The amount has more decimals than the currency allows");
			if (f.Date == null) return new("date", "The date is required");
			var sources = await CashSourcesAsync(companyId);
			if (f.CashAccountId == null || !sources.Any(s => s.Id == f.CashAccountId))
				return new("cashAccountId", "Pick a bank account or a cash box");

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var fund = await LockOpenFundAsync(companyId, f.FundId, userId);
			if (fund == null) { await tx.RollbackAsync(); return new(null, "The fund was not found or is closed"); }
			var balance = await LedgerBalanceAsync(companyId, fund.AccountId);
			if (kind == PettyCashKinds.TopUp)
			{
				var room = PettyCashMath.TopUpRoom(fund.FloatLimit, balance, (await PendingAsync(fund.ID)).TopUps);
				if (amount > room) { await tx.RollbackAsync(); return new("amount", "This top-up would pass the float limit: at most {0} can be added", room); }
			}
			else
			{
				// Cash a waiting claim has spoken for stays in the fund until that claim is decided.
				var avail = PettyCashMath.Available(balance, (await PendingAsync(fund.ID)).Outflow);
				if (amount > avail) { await tx.RollbackAsync(); return new("amount", "The custodian holds only {0} that no waiting claim needs", avail); }
			}

			var who = await CustodianNameAsync(fund.CustodianEmployeeId);
			var topUp = kind == PettyCashKinds.TopUp;
			var input = new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = f.Date.Value.Date, JournalType = JournalType, SourceType = SourceType, SourceId = fund.ID,
				Description = (topUp ? "تغذية عهدة — " : "رد نقدية عهدة — ") + fund.Name + " — " + who + (string.IsNullOrWhiteSpace(f.Description) ? "" : " — " + f.Description.Trim()),
				DescriptionEn = (topUp ? "Custody top-up — " : "Custody cash returned — ") + (fund.NameEn ?? fund.Name) + " — " + who + (string.IsNullOrWhiteSpace(f.Description) ? "" : " — " + f.Description.Trim()),
				Lines = new List<JournalLineInput>
				{
					new() { AccountId = topUp ? fund.AccountId : f.CashAccountId.Value, Debit = amount, EmployeeId = topUp ? fund.CustodianEmployeeId : null },
					new() { AccountId = topUp ? f.CashAccountId.Value : fund.AccountId, Credit = amount, EmployeeId = topUp ? null : fund.CustodianEmployeeId },
				},
			};
			var m = new PettyCashMovement
			{
				FundId = fund.ID, Kind = kind, MovementDate = f.Date.Value.Date, Amount = amount, CashAccountId = f.CashAccountId,
				Description = string.IsNullOrWhiteSpace(f.Description) ? null : f.Description.Trim(), CreatedBy = userId, CreatedAt = DateTime.UtcNow,
				DecidedBy = userId, DecidedAt = DateTime.UtcNow,
			};
			var err = await PostAsync(companyId, input, m, amount, userId);
			if (err != null) { await tx.RollbackAsync(); return new(null, err); }
			await tx.CommitAsync();
			return null;
		}

		/// Posts (or drafts, above the approval threshold) the entry, then saves the movement pointing at it. Inside the
		/// caller's transaction; returns the writer's error, or null.
		private async Task<string?> PostAsync(int companyId, JournalEntryInput input, PettyCashMovement m, decimal amount, int? userId)
		{
			var decision = await AccountingApproval.DecideJournalAsync(_db, companyId, AccountingApproval.JournalAct.CreateAndPost, amount, userId, userId);
			var post = !decision.ForceDraft;
			var (ok, err, entry) = post ? await _journals.CreateAndPostAsync(input, userId) : await _journals.CreateDraftAsync(input, userId);
			if (!ok || entry == null) return err ?? "The entry could not be saved";
			m.Status = post ? PettyCashMovementStatuses.Posted : PettyCashMovementStatuses.Draft;
			m.JournalEntryId = entry.ID;
			if (m.ID == 0) _db.PettyCashMovements.Add(m);
			await _db.SaveChangesAsync();
			return null;
		}

		// ------------------------------------------------------------------ expense claims

		public async Task<(PettyCashRefusal? Refusal, int? Id)> SubmitClaimAsync(int companyId, PettyCashClaimForm f, int? userId)
		{
			if (f.Date == null) return (new("date", "The date is required"), null);
			var lines = (f.Lines ?? new()).Where(l => l.AccountId != null || l.Amount != null || !string.IsNullOrWhiteSpace(l.Description)).ToList();
			if (lines.Count == 0) return (new("lines", "Add at least one receipt"), null);
			if (lines.Count > 50) return (new("lines", "A claim holds at most 50 receipts"), null);
			var dp = await DecimalsAsync(companyId);
			for (var i = 0; i < lines.Count; i++)
			{
				var l = lines[i]; var row = i + 1;
				var acc = await AccountAsync(companyId, l.AccountId);
				if (acc == null) return (new("lines", "Receipt {0}: pick an expense account", row), null);
				if (acc.Value.Type != "EXP") return (new("lines", "Receipt {0}: a petty-cash receipt is charged to an expense account", row), null);
				if (l.Amount is not decimal a || a <= 0) return (new("lines", "Receipt {0}: enter an amount greater than zero", row), null);
				if (!Fits(a, dp)) return (new("lines", "Receipt {0}: the amount has more decimals than the currency allows", row), null);
				if (l.CostCenterId != null && !await _db.CostCenters.AsNoTracking().AnyAsync(c => c.ID == l.CostCenterId && c.CompanyID == companyId && c.IsActive))
					return (new("lines", "Receipt {0}: pick a cost centre of this company", row), null);
				if (l.CostCenterId == null && acc.Value.RequireCostCenter) return (new("lines", "Receipt {0}: this account requires a cost centre", row), null);
				if (acc.Value.RequireProject) return (new("lines", "Receipt {0}: this account requires a project, which a claim does not carry — choose another account", row), null);
			}
			var total = lines.Sum(l => l.Amount!.Value);

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var fund = await LockOpenFundAsync(companyId, f.FundId, userId);
			if (fund == null) { await tx.RollbackAsync(); return (new(null, "The fund was not found or is closed"), null); }
			// A custodian cannot spend cash they do not hold: the claim must fit in what no other waiting claim needs.
			var avail = PettyCashMath.Available(await LedgerBalanceAsync(companyId, fund.AccountId), (await PendingAsync(fund.ID)).Outflow);
			if (total > avail) { await tx.RollbackAsync(); return (new("lines", "The receipts total {0}, but the custodian holds only {1} that no waiting claim needs — top the fund up first", total, avail), null); }

			var m = new PettyCashMovement
			{
				FundId = fund.ID, Kind = PettyCashKinds.Claim, MovementDate = f.Date.Value.Date, Amount = total, CashAccountId = null,
				Description = string.IsNullOrWhiteSpace(f.Description) ? null : f.Description.Trim(), Status = PettyCashMovementStatuses.Submitted,
				CreatedBy = userId, CreatedAt = DateTime.UtcNow,
			};
			foreach (var l in lines)
				m.Lines.Add(new PettyCashClaimLine
				{
					AccountId = l.AccountId!.Value, Amount = l.Amount!.Value, CostCenterId = l.CostCenterId,
					Description = string.IsNullOrWhiteSpace(l.Description) ? null : l.Description.Trim(),
					ReceiptNo = string.IsNullOrWhiteSpace(l.ReceiptNo) ? null : l.ReceiptNo.Trim(),
				});
			_db.PettyCashMovements.Add(m);
			await _db.SaveChangesAsync();
			await tx.CommitAsync();
			return (null, m.ID);
		}

		public async Task<PettyCashRefusal?> ApproveClaimAsync(int companyId, int movementId, int? userId)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var head = await (from mv in _db.PettyCashMovements.AsNoTracking()
							  join fd in _db.PettyCashFunds.AsNoTracking() on mv.FundId equals fd.ID
							  where mv.ID == movementId && fd.CompanyID == companyId && mv.Kind == PettyCashKinds.Claim
							  select new { mv.FundId }).FirstOrDefaultAsync();
			if (head == null) { await tx.RollbackAsync(); return new(null, "The claim was not found"); }
			var fund = await LockOpenFundAsync(companyId, head.FundId, userId);
			if (fund == null) { await tx.RollbackAsync(); return new(null, "The fund was not found or is closed"); }
			// The claim's own lock: a second approval waits here, then finds it no longer Submitted.
			var claimed = await _db.PettyCashMovements.Where(x => x.ID == movementId && x.Status == PettyCashMovementStatuses.Submitted)
				.ExecuteUpdateAsync(u => u.SetProperty(x => x.DecidedBy, userId).SetProperty(x => x.DecidedAt, DateTime.UtcNow));
			if (claimed == 0) { await tx.RollbackAsync(); return new(null, "This claim was already decided"); }

			var m = await _db.PettyCashMovements.Include(x => x.Lines).FirstAsync(x => x.ID == movementId);
			// What the fund holds that no OTHER waiting movement has spoken for.
			var free = PettyCashMath.Available(await LedgerBalanceAsync(companyId, fund.AccountId), (await PendingAsync(fund.ID, m.ID)).Outflow);
			if (m.Amount > free) { await tx.RollbackAsync(); return new(null, "The claim is {0} but the fund holds only {1} for it — top it up before approving", m.Amount, free); }

			var who = await CustodianNameAsync(fund.CustodianEmployeeId);
			var lines = m.Lines.OrderBy(l => l.ID).Select(l => new JournalLineInput
			{
				AccountId = l.AccountId, Debit = l.Amount, CostCenterId = l.CostCenterId,
				Description = string.Join(" — ", new[] { l.Description, l.ReceiptNo == null ? null : "#" + l.ReceiptNo }.Where(s => !string.IsNullOrWhiteSpace(s))),
			}).ToList();
			lines.Add(new JournalLineInput { AccountId = fund.AccountId, Credit = m.Amount, EmployeeId = fund.CustodianEmployeeId });
			var input = new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = m.MovementDate, JournalType = JournalType, SourceType = SourceType, SourceId = fund.ID,
				Description = "مصروفات من العهدة — " + fund.Name + " — " + who + (m.Description == null ? "" : " — " + m.Description),
				DescriptionEn = "Expenses paid from custody — " + (fund.NameEn ?? fund.Name) + " — " + who + (m.Description == null ? "" : " — " + m.Description),
				Lines = lines,
			};
			var err = await PostAsync(companyId, input, m, m.Amount, userId);
			if (err != null) { await tx.RollbackAsync(); return new(null, err); }
			await tx.CommitAsync();
			return null;
		}

		public async Task<PettyCashRefusal?> RejectClaimAsync(int companyId, int movementId, string? reason, int? userId)
		{
			if (string.IsNullOrWhiteSpace(reason)) return new("reason", "Write why the claim is rejected");
			var r = reason.Trim(); if (r.Length > 400) r = r[..400];
			var n = await _db.PettyCashMovements
				.Where(x => x.ID == movementId && x.Kind == PettyCashKinds.Claim && x.Status == PettyCashMovementStatuses.Submitted
							&& _db.PettyCashFunds.Any(fd => fd.ID == x.FundId && fd.CompanyID == companyId))
				.ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, PettyCashMovementStatuses.Rejected).SetProperty(x => x.RejectReason, r)
					.SetProperty(x => x.DecidedBy, userId).SetProperty(x => x.DecidedAt, DateTime.UtcNow));
			return n == 0 ? new(null, "This claim was already decided") : null;
		}

		public async Task<PettyCashRefusal?> CloseFundAsync(int companyId, int fundId, int? userId)
		{
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var fund = await LockOpenFundAsync(companyId, fundId, userId);
			if (fund == null) { await tx.RollbackAsync(); return new(null, "The fund was not found or is closed"); }
			var pending = await PendingAsync(fundId);
			if (pending.Outflow != 0m || pending.TopUps != 0m)
			{ await tx.RollbackAsync(); return new(null, "Decide the waiting claims and entries first"); }
			var balance = await LedgerBalanceAsync(companyId, fund.AccountId);
			if (balance != 0m) { await tx.RollbackAsync(); return new(null, "The custodian still holds {0} — return it to a bank account or a cash box first", balance); }
			var n = await _db.PettyCashFunds.Where(x => x.ID == fundId && x.Status == PettyCashFundStatuses.Open)
				.ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, PettyCashFundStatuses.Closed).SetProperty(x => x.ClosedBy, userId).SetProperty(x => x.ClosedAt, DateTime.UtcNow));
			if (n == 0) { await tx.RollbackAsync(); return new(null, "The fund was not found or is closed"); }
			await tx.CommitAsync();
			return null;
		}

		// ------------------------------------------------------------------ reads

		private IQueryable<PettyCashFundRow> Rows(int companyId) =>
			from fd in _db.PettyCashFunds.AsNoTracking()
			where fd.CompanyID == companyId
			select new PettyCashFundRow
			{
				Id = fd.ID, Name = fd.Name, NameEn = fd.NameEn, CustodianId = fd.CustodianEmployeeId,
				CustodianName = _db.Employee.Where(e => e.ID == fd.CustodianEmployeeId).Select(e => e.FullName).FirstOrDefault() ?? "",
				CustodianNameEn = _db.Employee.Where(e => e.ID == fd.CustodianEmployeeId).Select(e => e.FullNameEn).FirstOrDefault(),
				AccountId = fd.AccountId,
				AccountCode = _db.Accounts.Where(a => a.ID == fd.AccountId).Select(a => a.Code).FirstOrDefault() ?? "",
				FloatLimit = fd.FloatLimit, Status = fd.Status,
				// The account's ledger balance belongs to the OPEN fund on it. A fund closes only at zero, and its account may
				// then carry a later fund: shown against the closed one, that money would be counted twice.
				Balance = fd.Status != PettyCashFundStatuses.Open ? 0m : (from l in _db.JournalEntryLines
						   join e in _db.JournalEntries on l.JournalEntryId equals e.ID
						   where l.AccountId == fd.AccountId && e.CompanyID == companyId && (e.Status == "Posted" || e.Status == "Reversed")
						   select (decimal?)(l.Debit - l.Credit)).Sum() ?? 0m,
				PendingOutflow = _db.PettyCashMovements.Where(m => m.FundId == fd.ID && m.Kind != PettyCashKinds.TopUp
						&& (m.Status == PettyCashMovementStatuses.Submitted || (m.Status == PettyCashMovementStatuses.Draft && _db.JournalEntries.Any(e => e.ID == m.JournalEntryId && e.Status == "Draft"))))
					.Sum(m => (decimal?)m.Amount) ?? 0m,
				SubmittedCount = _db.PettyCashMovements.Count(m => m.FundId == fd.ID && m.Kind == PettyCashKinds.Claim && m.Status == PettyCashMovementStatuses.Submitted),
				PendingTopUps = _db.PettyCashMovements.Where(m => m.FundId == fd.ID && m.Kind == PettyCashKinds.TopUp
						&& m.Status == PettyCashMovementStatuses.Draft && _db.JournalEntries.Any(e => e.ID == m.JournalEntryId && e.Status == "Draft"))
					.Sum(m => (decimal?)m.Amount) ?? 0m,
			};

		public async Task<(List<PettyCashFundRow> Rows, int Total)> ListAsync(int companyId, string? q, int page, int pageSize)
		{
			var query = Rows(companyId);
			if (!string.IsNullOrWhiteSpace(q))
			{
				var t = q.Trim();
				query = query.Where(x => x.Name.Contains(t) || (x.NameEn != null && x.NameEn.Contains(t)) || x.CustodianName.Contains(t)
										 || (x.CustodianNameEn != null && x.CustodianNameEn.Contains(t)) || x.AccountCode.Contains(t));
			}
			var total = await query.CountAsync();
			pageSize = Math.Clamp(pageSize, 5, 100); page = Math.Max(1, page);
			var rows = await query.OrderBy(x => x.Status == PettyCashFundStatuses.Open ? 0 : 1).ThenByDescending(x => x.SubmittedCount).ThenBy(x => x.Name)
				.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
			return (rows, total);
		}

		public async Task<PettyCashFundDetail?> GetAsync(int companyId, int id)
		{
			var row = await Rows(companyId).FirstOrDefaultAsync(x => x.Id == id);
			if (row == null) return null;
			var acc = await _db.Accounts.AsNoTracking().Where(a => a.ID == row.AccountId).Select(a => new { a.Name, a.NameEn }).FirstAsync();
			var moves = await (from m in _db.PettyCashMovements.AsNoTracking()
							   where m.FundId == id
							   orderby m.MovementDate descending, m.ID descending
							   select new PettyCashMovementRow
							   {
								   Id = m.ID, Kind = m.Kind, Date = m.MovementDate, Amount = m.Amount, Description = m.Description, Status = m.Status,
								   JournalEntryId = m.JournalEntryId, RejectReason = m.RejectReason,
								   CashAccountCode = _db.Accounts.Where(a => a.ID == m.CashAccountId).Select(a => a.Code).FirstOrDefault(),
								   EntryNo = _db.JournalEntries.Where(e => e.ID == m.JournalEntryId).Select(e => e.EntryNo).FirstOrDefault(),
								   EntryStatus = _db.JournalEntries.Where(e => e.ID == m.JournalEntryId).Select(e => e.Status).FirstOrDefault(),
							   }).ToListAsync();
			var ids = moves.Select(m => m.Id).ToList();
			var lines = await (from l in _db.PettyCashClaimLines.AsNoTracking()
							   join a in _db.Accounts.AsNoTracking() on l.AccountId equals a.ID
							   where ids.Contains(l.MovementId)
							   orderby l.ID
							   select new
							   {
								   l.MovementId,
								   Row = new PettyCashClaimLineRow
								   {
									   AccountCode = a.Code, AccountName = a.Name, AccountNameEn = a.NameEn, Amount = l.Amount, Description = l.Description, ReceiptNo = l.ReceiptNo,
									   CostCenterCode = _db.CostCenters.Where(c => c.ID == l.CostCenterId).Select(c => c.Code).FirstOrDefault(),
								   },
							   }).ToListAsync();
			foreach (var m in moves) m.Lines = lines.Where(x => x.MovementId == m.Id).Select(x => x.Row).ToList();
			return new PettyCashFundDetail { Fund = row, AccountName = acc.Name, AccountNameEn = acc.NameEn, Decimals = await DecimalsAsync(companyId), Movements = moves };
		}

		// ------------------------------------------------------------------ employee advances (HR's, read only)

		public async Task<EmployeeAdvancesView> AdvancesAsync(int companyId, string? q, bool openOnly, int page, int pageSize)
		{
			var hr = new Hr.HrLoanService(_db);
			var all = (await hr.ListAsync(companyId)).Where(r => r.Loan.Status != "Cancelled").ToList();
			var view = new EmployeeAdvancesView { OutstandingTotal = all.Sum(r => r.Outstanding) };
			view.LoanAccountId = await hr.LoanAccountAsync(companyId);
			if (view.LoanAccountId is int la)
			{
				view.LoanAccountCode = await _db.Accounts.AsNoTracking().Where(a => a.ID == la).Select(a => a.Code).FirstOrDefaultAsync();
				view.LedgerBalance = await LedgerBalanceAsync(companyId, la);
			}

			var empIds = all.Select(r => r.Loan.EmployeeID).Distinct().ToList();
			var names = await _db.Employee.AsNoTracking().Where(e => empIds.Contains(e.ID)).Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToDictionaryAsync(e => e.ID);
			var custody = (await Rows(companyId).Where(fd => fd.Status == PettyCashFundStatuses.Open && empIds.Contains(fd.CustodianId))
				.Select(fd => new { fd.CustodianId, fd.Balance }).ToListAsync()).GroupBy(x => x.CustodianId).ToDictionary(g => g.Key, g => g.Sum(x => x.Balance));

			var rows = all.Select(r => new EmployeeAdvanceRow
			{
				LoanId = r.Loan.ID, EmployeeId = r.Loan.EmployeeID,
				EmployeeName = names.TryGetValue(r.Loan.EmployeeID, out var n) ? n.FullName ?? "" : "#" + r.Loan.EmployeeID,
				EmployeeNameEn = names.TryGetValue(r.Loan.EmployeeID, out var n2) ? n2.FullNameEn : null,
				Kind = r.Loan.Kind, DisbursedOn = r.Loan.DisbursedOn, Principal = r.Loan.Principal, Repaid = r.Paid, Outstanding = r.Outstanding,
				Installment = r.Loan.Installment, Status = r.Loan.Status, DisbursementEntryId = r.Loan.DisbursementEntryId,
				CustodyHeld = custody.TryGetValue(r.Loan.EmployeeID, out var c) ? c : 0m,
			});
			if (openOnly) rows = rows.Where(r => r.Outstanding > 0);
			if (!string.IsNullOrWhiteSpace(q))
			{
				var t = q.Trim();
				rows = rows.Where(r => r.EmployeeName.Contains(t, StringComparison.OrdinalIgnoreCase) || (r.EmployeeNameEn?.Contains(t, StringComparison.OrdinalIgnoreCase) ?? false));
			}
			var list = rows.OrderByDescending(r => r.Outstanding).ThenByDescending(r => r.LoanId).ToList();
			view.Total = list.Count;
			pageSize = Math.Clamp(pageSize, 5, 100); page = Math.Max(1, page);
			view.Rows = list.Skip((page - 1) * pageSize).Take(pageSize).ToList();
			return view;
		}
	}
}
