using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ETA e-invoice integration is isolated behind this interface and intentionally deferred.
	// The stub records nothing on the wire; a real implementation would call the ETA API.
	public class EtaSubmitResult
	{
		public bool Submitted { get; set; }
		public string? Uuid { get; set; }
		public string Status { get; set; } = "NotConfigured";
		public string? Message { get; set; }
	}

	public interface IEtaInvoiceService
	{
		bool IsEnabled(EtaSettings? settings);
		Task<EtaSubmitResult> SubmitSalesInvoiceAsync(int companyId, int salesInvoiceId);
	}

	public class EtaInvoiceServiceStub : IEtaInvoiceService
	{
		public bool IsEnabled(EtaSettings? settings) => settings?.Enabled == true;
		public Task<EtaSubmitResult> SubmitSalesInvoiceAsync(int companyId, int salesInvoiceId) =>
			Task.FromResult(new EtaSubmitResult { Submitted = false, Status = "NotConfigured", Message = "The tax authority integration is not enabled (deferred)" });
	}

	/// One line of the VAT breakdown: what a rate contributed, in the functional currency, read from the
	/// posted documents of the period. The ledger figure stays authoritative; this explains it.
	public sealed record VatRateLine(string Direction, decimal Rate, string? TaxCode, decimal TaxableBase, decimal Tax);

	public sealed class VatBreakdown
	{
		public List<VatRateLine> Lines { get; init; } = new();
		public decimal LedgerOutput { get; init; }
		public decimal LedgerInput { get; init; }
		public decimal DocumentOutput => Lines.Where(l => l.Direction == "Output").Sum(l => l.Tax);
		public decimal DocumentInput => Lines.Where(l => l.Direction == "Input").Sum(l => l.Tax);
		/// VAT on the ledger that no posted document explains (a manual VAT entry, say). Shown, never hidden.
		public decimal UnexplainedOutput => LedgerOutput - DocumentOutput;
		public decimal UnexplainedInput => LedgerInput - DocumentInput;
	}

	public interface ITaxService
	{
		Task<List<TaxCode>> GetCodesAsync(int companyId);
		Task<(bool ok, string? error)> CreateCodeAsync(int companyId, string code, string name, string? nameEn, string kind, decimal rate, bool isDefault);
		Task<(bool ok, string? error)> UpdateCodeAsync(int companyId, int id, string name, string? nameEn, decimal rate, bool isDefault);
		Task<(bool ok, string? error)> ToggleCodeAsync(int companyId, int id);
		Task<List<VatReturn>> GetReturnsAsync(int companyId);
		Task<VatReturn?> GetReturnAsync(int companyId, int id);
		Task<(decimal output, decimal input)> PreviewVatAsync(int companyId, DateTime from, DateTime to);
		/// The return's figures split by tax rate, from the period's posted invoices and returns.
		Task<VatBreakdown> BreakdownAsync(int companyId, DateTime from, DateTime to);
		/// The VAT credit carried forward from earlier settlements that a new return may still use.
		Task<decimal> CarryForwardAvailableAsync(int companyId);
		Task<(bool ok, string? error, VatReturn? ret)> FileVatReturnAsync(int companyId, DateTime from, DateTime to, string? notes);
		Task<(bool ok, string? error)> SettleVatReturnAsync(int companyId, int returnId, DateTime settleDate, int? userId);
		Task<EtaSettings> GetEtaSettingsAsync(int companyId);
	}

	public class TaxService : ITaxService
	{
		private readonly CrossDbContext _context;
		private readonly IJournalEntryService _journals;
		private readonly ICurrencyRounding? _rounding;
		public TaxService(CrossDbContext context, IJournalEntryService journals, ICurrencyRounding? rounding = null)
		{ _context = context; _journals = journals; _rounding = rounding; }

		// The VAT accounts. JournalEntryService reads the same two codes to lock a filed period, so they
		// are named once here. (Phase 1 replaces hardcoded codes with a per-company account mapping.)
		public const string OutputVatCode = "210201";
		public const string InputVatCode = "110401";
		// item 20: the carry-forward and the settlement payable are mapped roles (AccountMap); this is the default code
		public static readonly string CarryForwardCode = AccountRoles.Info(AccountRole.VatCarryForward).DefaultCode;
		private AccountMap? _accountMap;
		private AccountMap Map => _accountMap ??= new AccountMap(_context);

		// A mapped role's account, else the default code's account, created on first use as before.
		private async Task<int> RoleAccAsync(int companyId, AccountRole role, string ar, string en, string typeCode, string parentCode)
			=> await Map.IdAsync(companyId, role) ?? await EnsureAccAsync(companyId, AccountRoles.Info(role).DefaultCode, ar, en, typeCode, parentCode);

		// Precision is the company's functional currency (KWD = 3), resolved once per company per call.
		private int _dp = 2; private int _dpCompany;
		private async Task UseCompanyAsync(int companyId)
		{
			if (_rounding == null || _dpCompany == companyId) return;
			_dp = await _rounding.DecimalsAsync(companyId, null);
			_dpCompany = companyId;
		}
		private decimal R(decimal v) => Math.Round(v, _dp, MidpointRounding.AwayFromZero);
		private async Task<int?> AccIdAsync(int companyId, string code) =>
			await _context.Accounts.Where(a => a.CompanyID == companyId && a.Code == code).Select(a => (int?)a.ID).FirstOrDefaultAsync();

		private async Task<int> EnsureAccAsync(int companyId, string code, string ar, string en, string typeCode, string parentCode)
		{
			var existing = await AccIdAsync(companyId, code);
			if (existing != null) return existing.Value;
			var typeId = await _context.AccountTypes.Where(t => t.Code == typeCode).Select(t => t.ID).FirstOrDefaultAsync();
			var parentId = await AccIdAsync(companyId, parentCode);
			var acc = new Account { CompanyID = companyId, Code = code, Name = ar, NameEn = en, AccountTypeId = typeId, ParentId = parentId, IsPostable = true, IsActive = true, CreatedAt = DateTime.UtcNow };
			_context.Accounts.Add(acc);
			await _context.SaveChangesAsync();
			return acc.ID;
		}

		public async Task<List<TaxCode>> GetCodesAsync(int companyId) =>
			await _context.TaxCodes.AsNoTracking().Where(c => c.CompanyID == companyId).OrderBy(c => c.Kind).ThenBy(c => c.Code).ToListAsync();

		public async Task<(bool ok, string? error)> CreateCodeAsync(int companyId, string code, string name, string? nameEn, string kind, decimal rate, bool isDefault)
		{
			if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name)) return (false, "Code and name are required");
			if (rate < 0 || rate > 100) return (false, "The rate must be between 0 and 100");
			if (await _context.TaxCodes.AnyAsync(c => c.CompanyID == companyId && c.Code == code)) return (false, "That tax code is already in use");
			kind = kind == "WHT" ? "WHT" : "VAT";
			if (isDefault)
			{
				var others = await _context.TaxCodes.Where(c => c.CompanyID == companyId && c.Kind == kind && c.IsDefault).ToListAsync();
				foreach (var o in others) o.IsDefault = false;
			}
			_context.TaxCodes.Add(new TaxCode { CompanyID = companyId, Code = code.Trim(), Name = name.Trim(), NameEn = nameEn, Kind = kind, Rate = rate, IsActive = true, IsDefault = isDefault, CreatedAt = DateTime.UtcNow });
			await _context.SaveChangesAsync();
			return (true, null);
		}

		public async Task<(bool ok, string? error)> UpdateCodeAsync(int companyId, int id, string name, string? nameEn, decimal rate, bool isDefault)
		{
			var c = await _context.TaxCodes.FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == companyId);
			if (c == null) return (false, "Tax code not found");
			if (string.IsNullOrWhiteSpace(name)) return (false, "Name is required");
			if (rate < 0 || rate > 100) return (false, "The rate must be between 0 and 100");
			// only one default per kind (Code + Kind stay immutable — they may be referenced by posted transactions)
			if (isDefault && !c.IsDefault)
			{
				var others = await _context.TaxCodes.Where(x => x.CompanyID == companyId && x.Kind == c.Kind && x.IsDefault && x.ID != id).ToListAsync();
				foreach (var o in others) o.IsDefault = false;
			}
			c.Name = name.Trim(); c.NameEn = nameEn; c.Rate = rate; c.IsDefault = isDefault;
			await _context.SaveChangesAsync();
			return (true, null);
		}

		public async Task<(bool ok, string? error)> ToggleCodeAsync(int companyId, int id)
		{
			var c = await _context.TaxCodes.FirstOrDefaultAsync(x => x.ID == id && x.CompanyID == companyId);
			if (c == null) return (false, "Tax code not found");
			c.IsActive = !c.IsActive;
			if (!c.IsActive) c.IsDefault = false;   // an inactive code can't stay the default
			await _context.SaveChangesAsync();
			return (true, null);
		}

		public async Task<List<VatReturn>> GetReturnsAsync(int companyId) =>
			await _context.VatReturns.AsNoTracking().Where(r => r.CompanyID == companyId).OrderByDescending(r => r.PeriodEnd).ToListAsync();

		public async Task<VatReturn?> GetReturnAsync(int companyId, int id) =>
			await _context.VatReturns.AsNoTracking().FirstOrDefaultAsync(r => r.ID == id && r.CompanyID == companyId);

		// movement on the VAT accounts within the period
		//
		// The SETTLEMENT entries are excluded: a settlement clears the VAT accounts, it is not VAT activity.
		// Counted, a settlement dated inside the next period wiped that period's output tax off its return.
		private async Task<(decimal output, decimal input)> ComputeAsync(int companyId, DateTime fromDate, DateTime toDate)
		{
			await UseCompanyAsync(companyId);
			var outAcc = await AccIdAsync(companyId, OutputVatCode);   // VAT output payable (credit-normal)
			var inAcc = await AccIdAsync(companyId, InputVatCode);     // VAT input (debit-normal)
			var start = fromDate.Date; var end = toDate.Date;
			var lines = await (from l in _context.JournalEntryLines.AsNoTracking()
							   join e in _context.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
							   where e.CompanyID == companyId && (e.Status == "Posted" || e.Status == "Reversed")
									 && e.EntryDate >= start && e.EntryDate <= end
									 && (e.SourceType == null || e.SourceType != "VatReturn")
									 && (l.AccountId == outAcc || l.AccountId == inAcc)
							   select new { l.AccountId, l.Debit, l.Credit }).ToListAsync();
			var output = R(lines.Where(x => x.AccountId == outAcc).Sum(x => x.Credit - x.Debit));
			var input = R(lines.Where(x => x.AccountId == inAcc).Sum(x => x.Debit - x.Credit));
			return (output, input);
		}

		public async Task<(decimal output, decimal input)> PreviewVatAsync(int companyId, DateTime from, DateTime to) =>
			await ComputeAsync(companyId, from, to);

		// The carry-forward credit (110402) that earlier settlements booked and no later return has used
		// yet. A settlement posts the excess input VAT there; until now no return ever read it back, so the
		// credit sat on the balance sheet forever while the company paid full VAT. Credit already promised
		// to a return that is filed but not yet settled is not available a second time.
		public async Task<decimal> CarryForwardAvailableAsync(int companyId)
		{
			await UseCompanyAsync(companyId);
			var carry = await Map.IdAsync(companyId, AccountRole.VatCarryForward);
			if (carry == null) return 0m;
			var balance = await (from l in _context.JournalEntryLines.AsNoTracking()
								 join e in _context.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
								 where e.CompanyID == companyId && (e.Status == "Posted" || e.Status == "Reversed") && l.AccountId == carry
								 select (decimal?)(l.Debit - l.Credit)).SumAsync() ?? 0m;
			var promised = await _context.VatReturns.AsNoTracking()
				.Where(r => r.CompanyID == companyId && r.Status == "Filed").SumAsync(r => (decimal?)r.CarryForwardApplied) ?? 0m;
			var available = R(balance - promised);
			return available > 0 ? available : 0m;
		}

		// The return split by rate, from the posted documents of the period: sales invoices minus sales
		// returns (output), purchase invoices minus purchase returns (input). Amounts are converted to the
		// functional currency with each document's own rate. Whatever the ledger holds beyond what the
		// documents explain is reported as unexplained, so a manual VAT entry is visible on the return.
		public async Task<VatBreakdown> BreakdownAsync(int companyId, DateTime from, DateTime to)
		{
			var (ledgerOut, ledgerIn) = await ComputeAsync(companyId, from, to);
			var start = from.Date; var end = to.Date;

			var sales = await (from l in _context.SalesInvoiceLines.AsNoTracking()
							   join h in _context.SalesInvoices.AsNoTracking() on l.SalesInvoiceId equals h.ID
							   where h.CompanyID == companyId && h.JournalEntryId != null && h.Status != "Draft" && h.Status != "Cancelled"
									 && h.InvoiceDate >= start && h.InvoiceDate <= end
							   select new { l.TaxRate, Base = l.LineTotal * (h.ExchangeRate ?? 1m) }).ToListAsync();
			var salesRet = await (from l in _context.SalesReturnLines.AsNoTracking()
								  join h in _context.SalesReturns.AsNoTracking() on l.SalesReturnId equals h.ID
								  where h.CompanyID == companyId && h.JournalEntryId != null && h.Status != "Draft" && h.Status != "Cancelled"
										&& h.ReturnDate >= start && h.ReturnDate <= end
								  select new { l.TaxRate, Base = -l.LineTotal * (h.ExchangeRate ?? 1m) }).ToListAsync();
			var purch = await (from l in _context.PurchaseInvoiceLines.AsNoTracking()
							   join h in _context.PurchaseInvoices.AsNoTracking() on l.PurchaseInvoiceId equals h.ID
							   where h.CompanyID == companyId && h.JournalEntryId != null && h.Status != "Draft" && h.Status != "Cancelled"
									 && h.InvoiceDate >= start && h.InvoiceDate <= end
							   select new { l.TaxRate, Base = l.LineTotal * (h.ExchangeRate ?? 1m) }).ToListAsync();
			var purchRet = await (from l in _context.PurchaseReturnLines.AsNoTracking()
								  join h in _context.PurchaseReturns.AsNoTracking() on l.PurchaseReturnId equals h.ID
								  where h.CompanyID == companyId && h.JournalEntryId != null && h.Status != "Draft" && h.Status != "Cancelled"
										&& h.ReturnDate >= start && h.ReturnDate <= end
								  select new { l.TaxRate, Base = -l.LineTotal * (h.ExchangeRate ?? 1m) }).ToListAsync();

			// A rate names its code only when exactly one active VAT code carries it.
			var codes = (await _context.TaxCodes.AsNoTracking().Where(c => c.CompanyID == companyId && c.Kind == "VAT").ToListAsync())
				.GroupBy(c => c.Rate).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First().Code);

			List<VatRateLine> Group(string direction, IEnumerable<(decimal Rate, decimal Base)> rows) =>
				rows.GroupBy(r => r.Rate).OrderBy(g => g.Key)
					.Select(g => new VatRateLine(direction, g.Key, codes.TryGetValue(g.Key, out var c) ? c : null,
						R(g.Sum(x => x.Base)), R(g.Sum(x => x.Base * x.Rate / 100m))))
					.Where(x => x.TaxableBase != 0 || x.Tax != 0).ToList();

			var lines = Group("Output", sales.Select(x => (x.TaxRate, x.Base)).Concat(salesRet.Select(x => (x.TaxRate, x.Base))));
			lines.AddRange(Group("Input", purch.Select(x => (x.TaxRate, x.Base)).Concat(purchRet.Select(x => (x.TaxRate, x.Base)))));
			return new VatBreakdown { Lines = lines, LedgerOutput = ledgerOut, LedgerInput = ledgerIn };
		}

		public async Task<(bool ok, string? error, VatReturn? ret)> FileVatReturnAsync(int companyId, DateTime from, DateTime to, string? notes)
		{
			if (to.Date < from.Date) return (false, "The period end is before its start", null);
			var start = from.Date; var end = to.Date;
			// ANY overlap is refused, not only the identical period: two returns covering the same day
			// declare that day's VAT twice.
			var clash = await _context.VatReturns.AsNoTracking()
				.Where(r => r.CompanyID == companyId && r.PeriodStart <= end && r.PeriodEnd >= start)
				.OrderBy(r => r.PeriodStart).Select(r => new { r.PeriodStart, r.PeriodEnd }).FirstOrDefaultAsync();
			if (clash != null)
				return (false, $"This period overlaps the return already filed for {clash.PeriodStart:yyyy-MM-dd} – {clash.PeriodEnd:yyyy-MM-dd}", null);
			var (output, input) = await ComputeAsync(companyId, from, to);
			var net = R(output - input);
			// Credit carried forward from earlier returns reduces what is due now, never below zero.
			var applied = net > 0 ? Math.Min(net, await CarryForwardAvailableAsync(companyId)) : 0m;
			var ret = new VatReturn
			{
				CompanyID = companyId, PeriodStart = start, PeriodEnd = end, OutputVat = output, InputVat = input,
				CarryForwardApplied = applied, NetDue = R(net - applied),
				Status = "Filed", FiledAt = DateTime.UtcNow, Notes = notes, CreatedAt = DateTime.UtcNow,
			};
			_context.VatReturns.Add(ret);
			await _context.SaveChangesAsync();
			return (true, null, ret);
		}

		public async Task<(bool ok, string? error)> SettleVatReturnAsync(int companyId, int returnId, DateTime settleDate, int? userId)
		{
			var ret = await _context.VatReturns.FirstOrDefaultAsync(r => r.ID == returnId && r.CompanyID == companyId);
			if (ret == null) return (false, "Return not found");
			if (ret.Status == "Settled") return (false, "The return has already been settled");
			await UseCompanyAsync(companyId);

			var outAcc = await AccIdAsync(companyId, OutputVatCode);
			var inAcc = await AccIdAsync(companyId, InputVatCode);
			if (outAcc == null || inAcc == null) return (false, "The VAT accounts are not configured");

			var jlines = new List<JournalLineInput>();
			if (ret.OutputVat != 0) jlines.Add(new() { AccountId = outAcc.Value, Debit = ret.OutputVat, Credit = 0, Description = "Closing of output VAT" });
			if (ret.InputVat != 0) jlines.Add(new() { AccountId = inAcc.Value, Debit = 0, Credit = ret.InputVat, Description = "Closing of input VAT" });

			// The carry-forward this return used is released from 110402 now.
			if (ret.CarryForwardApplied > 0)
			{
				var carryUsed = await RoleAccAsync(companyId, AccountRole.VatCarryForward, "رصيد ض.ق.م مُرحَّل", "VAT Credit Carryforward", "ASSET", "1104");
				jlines.Add(new() { AccountId = carryUsed, Debit = 0, Credit = ret.CarryForwardApplied, Description = "Carried-forward VAT credit used" });
			}
			var net = R(ret.OutputVat - ret.InputVat - ret.CarryForwardApplied);
			if (net > 0)
			{
				var payable = await RoleAccAsync(companyId, AccountRole.VatSettlementPayable, "ض.ق.م مستحقة السداد للمصلحة", "VAT Payable to Authority", "LIAB", "2102");
				jlines.Add(new() { AccountId = payable, Debit = 0, Credit = net, Description = "Net VAT payable" });
			}
			else if (net < 0)
			{
				var carry = await RoleAccAsync(companyId, AccountRole.VatCarryForward, "رصيد ض.ق.م مُرحَّل", "VAT Credit Carryforward", "ASSET", "1104");
				jlines.Add(new() { AccountId = carry, Debit = -net, Credit = 0, Description = "Tax credit carried forward" });
			}
			if (jlines.Count < 2) return (false, "There is no tax activity in this period to settle");

			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = settleDate.Date, JournalType = "Auto", SourceType = "VatReturn", SourceId = ret.ID,
				Description = $"تسوية ض.ق.م للفترة {ret.PeriodStart.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture)} - {ret.PeriodEnd.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture)}", DescriptionEn = "VAT settlement", Lines = jlines,
			}, userId);
			if (!ok) return (false, err);
			ret.Status = "Settled"; ret.JournalEntryId = entry!.ID;
			await _context.SaveChangesAsync();
			return (true, null);
		}

		public async Task<EtaSettings> GetEtaSettingsAsync(int companyId)
		{
			var s = await _context.EtaSettings.FirstOrDefaultAsync(x => x.CompanyID == companyId);
			if (s == null)
			{
				s = new EtaSettings { CompanyID = companyId, Enabled = false, Environment = "Preprod", UpdatedAt = DateTime.UtcNow };
				_context.EtaSettings.Add(s);
				await _context.SaveChangesAsync();
			}
			return s;
		}
	}
}
