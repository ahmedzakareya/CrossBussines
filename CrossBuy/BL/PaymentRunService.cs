using System.Globalization;
using CrossBuy.BL.Hr;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// ==========================================================================================================
	// ACCOUNTING PHASE 1 (item 13): THE SUPPLIER PAYMENT RUN.
	//
	//   PROPOSE — every posted supplier invoice in the company currency that falls due by a chosen date and is not paid,
	//             grouped by supplier. A supplier's invoices are taken OLDEST FIRST and stop at the first one that is not
	//             due or is held by another open run: PayableService.CreatePaymentAsync settles a supplier's oldest open
	//             invoices first, so a run that skipped an older invoice would pay a different invoice than it shows.
	//   CREATE  — a Draft run for the suppliers ticked; each line holds its invoice (one open run per invoice).
	//   APPROVE — by someone other than the person who made it; at or above the approval threshold, by a chief
	//             accountant. Refused while any supplier in it has no valid IBAN: the bank file could not pay them.
	//   FILE    — the bank transfer file, in the company's supplier file format (the salary file's engine, kind Supplier).
	//   PAY     — one payment voucher per supplier through PayableService.CreatePaymentAsync (method Bank, crediting the
	//             bank's GL account), all in ONE transaction. Before each voucher the supplier's open invoices are read
	//             again: if they are not exactly the run's lines with the same amounts (someone paid or changed one), the
	//             whole run is refused. After each voucher its allocations are read back and must equal the lines.
	//   CANCEL  — a Draft or Approved run, with a reason; its invoices are released. Nothing is ever deleted.
	// ==========================================================================================================
	public sealed record PaymentRunRefusal(string? Field, string Message, params object[] Args);

	public sealed record PaymentRunInvoice(int InvoiceId, string? InvoiceNo, string? VendorInvoiceNo, DateTime InvoiceDate, DateTime DueDate, decimal Remaining);

	/// One supplier in a proposal: the invoices the run would pay, and why any later one is left out.
	public sealed record PaymentRunVendor(int VendorId, string Name, string? Iban, string? BankProblem, decimal Total, IReadOnlyList<PaymentRunInvoice> Invoices, string? HeldBy);

	public sealed class PaymentRunForm
	{
		public int? BankAccountId { get; set; }
		public DateTime? PayDate { get; set; }
		public DateTime? DueBy { get; set; }
		public string? Notes { get; set; }
		public int[]? VendorIds { get; set; }
	}

	public sealed record PaymentRunRow(int Id, string? RunNo, string BankName, DateTime PayDate, DateTime DueBy, string Status, decimal Total, int Suppliers, int Invoices, DateTime CreatedAt);

	public sealed record PaymentRunLineView(int VendorId, string VendorName, int InvoiceId, string? InvoiceNo, string? VendorInvoiceNo, DateTime InvoiceDate, decimal Amount, string? PaymentNo);

	public sealed record PaymentRunDetail(PaymentRun Run, string BankName, IReadOnlyList<PaymentRunLineView> Lines, IReadOnlyList<PaymentRunVendor> Bank);

	public sealed class VendorBankForm
	{
		public int? VendorId { get; set; }
		public string? BeneficiaryName { get; set; }
		public string? Iban { get; set; }
		public string? BankName { get; set; }
		public string? SwiftCode { get; set; }
	}

	public sealed record VendorBankRow(int VendorId, string VendorName, string? BeneficiaryName, string? Iban, string? BankName, string? SwiftCode, string? Problem);

	public interface IPaymentRunService
	{
		Task<List<PaymentRunVendor>> ProposeAsync(int companyId, int bankAccountId, DateTime dueBy, int? exceptRunId = null, CancellationToken ct = default);
		Task<(PaymentRunRefusal? Refusal, int? Id)> CreateAsync(int companyId, PaymentRunForm form, int? actorId, CancellationToken ct = default);
		Task<PaymentRunRefusal?> ApproveAsync(int companyId, int runId, int? actorId, CancellationToken ct = default);
		Task<PaymentRunRefusal?> PayAsync(int companyId, int runId, int? actorId, CancellationToken ct = default);
		Task<PaymentRunRefusal?> CancelAsync(int companyId, int runId, string? reason, int? actorId, CancellationToken ct = default);
		Task<(List<PaymentRunRow> Rows, int Total)> ListAsync(int companyId, string? q, string? status, int page, int pageSize, CancellationToken ct = default);
		Task<PaymentRunDetail?> DetailAsync(int companyId, int runId, CancellationToken ct = default);
		Task<(PaymentRunRefusal? Refusal, HrBankFileResult? File)> BankFileAsync(int companyId, int runId, CancellationToken ct = default);
		Task<(List<VendorBankRow> Rows, int Total)> VendorBanksAsync(int companyId, string? q, bool missingOnly, int page, int pageSize, CancellationToken ct = default);
		Task<PaymentRunRefusal?> SaveVendorBankAsync(int companyId, VendorBankForm form, int? actorId, CancellationToken ct = default);
		Task<List<(int Id, string Name)>> BanksAsync(int companyId);
	}

	public sealed class PaymentRunService : IPaymentRunService
	{
		public const string Method = "Bank";
		public const int MaxSuppliers = 500;

		// English keys, localized by the controller (L[...]); {0} placeholders are filled from Args.
		public const string MsgBankRequired = "Pick the bank account the run pays from";
		public const string MsgBankNotFound = "The bank account was not found or is inactive";
		public const string MsgBankForeign = "Only a bank account in the company currency can be used for a payment run for now";
		public const string MsgBankNoGl = "The bank account has no usable ledger account";
		public const string MsgPayDate = "Enter the payment date";
		public const string MsgDueBy = "Enter the date invoices must fall due by";
		public const string MsgNoSuppliers = "Tick at least one supplier";
		public const string MsgNothingDue = "Nothing is due for the suppliers ticked";
		public const string MsgTooMany = "A run pays at most {0} suppliers";
		public const string MsgNotFound = "The payment run was not found";
		public const string MsgNotDraft = "Only a draft run can be approved";
		public const string MsgNotApproved = "Only an approved run can be paid";
		public const string MsgNotOpen = "Only a draft or approved run can be cancelled";
		public const string MsgMaker = "The person who made the run cannot approve it";
		public const string MsgNoActor = "Your sign-in could not be identified: sign in again";
		public const string MsgChief = "The run ({0}) reaches the approval threshold: a chief accountant must approve it";
		public const string MsgBankDetails = "These suppliers have no valid bank account for the transfer: {0}";
		public const string MsgChanged = "The invoices of {0} changed since the run was made: cancel it and make a new one";
		public const string MsgReadBack = "The payment voucher of {0} did not settle exactly the run's invoices; nothing was paid";
		public const string MsgAlreadyChanged = "Someone else changed this run meanwhile; nothing was saved";
		public const string MsgHeld = "An invoice of this supplier is already in another open run";
		public const string MsgCancelReason = "Write why the run is cancelled";
		public const string MsgFileStatus = "The bank file is made from an approved or paid run";
		public const string MsgVendorRequired = "Pick the supplier";
		public const string MsgVendorNotFound = "The supplier was not found";
		public const string MsgBeneficiary = "Enter the beneficiary name as the bank holds it";
		public const string MsgIban = "Enter a valid IBAN (its check digits do not match)";
		public const string MsgSwift = "A SWIFT code has 8 or 11 letters and digits";
		public const string ProblemNoIban = "NoIban";
		public const string ProblemBadIban = "BadIban";

		private readonly CrossDbContext _db;
		private readonly IPayableService _ap;
		private readonly ICurrencyService _currency;

		public PaymentRunService(CrossDbContext db, IPayableService ap, ICurrencyService currency)
		{ _db = db; _ap = ap; _currency = currency; }

		// ---------------------------------------------------------------------------------------------------- pure rules

		public static PaymentRunRefusal? CheckForm(PaymentRunForm f)
		{
			if (f.BankAccountId is not > 0) return new("bankAccountId", MsgBankRequired);
			if (f.PayDate == null) return new("payDate", MsgPayDate);
			if (f.DueBy == null) return new("dueBy", MsgDueBy);
			if (f.VendorIds == null || f.VendorIds.Length == 0) return new("vendorIds", MsgNoSuppliers);
			if (f.VendorIds.Distinct().Count() > MaxSuppliers) return new("vendorIds", MsgTooMany, MaxSuppliers);
			return null;
		}

		public static string? BankProblem(string? iban) =>
			string.IsNullOrWhiteSpace(iban) ? ProblemNoIban : !HrBankFileService.LooksLikeIban(iban) ? ProblemBadIban : null;

		public static string NormIban(string? iban) => (iban ?? "").Replace(" ", "").Trim().ToUpperInvariant();

		public static PaymentRunRefusal? CheckVendorBank(VendorBankForm f)
		{
			if (f.VendorId is not > 0) return new("vendorId", MsgVendorRequired);
			if (string.IsNullOrWhiteSpace(f.BeneficiaryName)) return new("beneficiaryName", MsgBeneficiary);
			if (BankProblem(f.Iban) != null) return new("iban", MsgIban);
			var sw = (f.SwiftCode ?? "").Trim();
			if (sw.Length > 0 && (sw.Length is not (8 or 11) || !sw.All(char.IsLetterOrDigit))) return new("swiftCode", MsgSwift);
			return null;
		}

		/// A supplier's invoices in the order CreatePaymentAsync settles them (oldest first), taken while they are due and
		/// free: the first one that is not due, or that another open run holds, ends the run's share of that supplier.
		public static (List<PaymentRunInvoice> Take, bool StoppedByHold) Prefix(IEnumerable<(PaymentRunInvoice Inv, bool Held)> fifo, DateTime dueBy)
		{
			var take = new List<PaymentRunInvoice>();
			foreach (var (inv, held) in fifo)
			{
				if (held) return (take, true);
				if (inv.DueDate.Date > dueBy.Date) break;
				take.Add(inv);
			}
			return (take, false);
		}

		// ---------------------------------------------------------------------------------------------------- reads

		public async Task<List<(int Id, string Name)>> BanksAsync(int companyId)
		{
			var isAr = EmployeeNames.Arabic;
			var functional = await _currency.GetFunctionalCurrencyIdAsync(companyId, null);
			var rows = await _db.BankAccounts.AsNoTracking().Where(b => b.CompanyID == companyId && b.IsActive && (b.CurrencyId == null || b.CurrencyId == functional))
				.OrderBy(b => b.BankName).Select(b => new { b.ID, b.BankName, b.BankNameEn, b.AccountNumber }).ToListAsync();
			return rows.Select(b => (b.ID, (isAr ? b.BankName : DisplayName.Or(b.BankNameEn, b.BankName)) + (string.IsNullOrWhiteSpace(b.AccountNumber) ? "" : " — " + b.AccountNumber))).ToList();
		}

		/// The open lines of other runs that hold these invoices. The run being paid is excluded through a plain int resolved
		/// HERE: written as (exceptRunId ?? 0) inside the lambda, EF 8 reduces the coalesce of a non-null captured nullable into
		/// that nullable itself while parameterising, and int != int? has no operator (the Pay step's HTTP 500 on :7183).
		public static IQueryable<PaymentRunLine> HeldLines(CrossDbContext db, int companyId, List<int> invoiceIds, int? exceptRunId)
		{
			var except = exceptRunId ?? 0;
			return db.PaymentRunLines.AsNoTracking().Where(l => l.CompanyID == companyId && l.IsOpen && invoiceIds.Contains(l.PurchaseInvoiceId) && l.PaymentRunId != except);
		}

		/// The open invoices of the company's suppliers in the company currency, oldest first per supplier, with what is
		/// left to pay (the same arithmetic as CreatePaymentAsync: total less what payment allocations settled).
		private async Task<Dictionary<int, List<(PaymentRunInvoice Inv, bool Held, int? HeldBy)>>> OpenInvoicesAsync(int companyId, IReadOnlyCollection<int>? vendorIds, int? exceptRunId, CancellationToken ct)
		{
			var functional = await _currency.GetFunctionalCurrencyIdAsync(companyId, null);
			var inv = _db.PurchaseInvoices.AsNoTracking().Where(i => i.CompanyID == companyId && i.Status == "Posted" && (i.CurrencyId ?? functional) == functional);
			if (vendorIds != null) inv = inv.Where(i => vendorIds.Contains(i.VendorId));
			var rows = await inv.OrderBy(i => i.VendorId).ThenBy(i => i.InvoiceDate).ThenBy(i => i.ID)
				.Select(i => new { i.ID, i.VendorId, i.InvoiceNo, i.VendorInvoiceNo, i.InvoiceDate, i.GrandTotal }).ToListAsync(ct);
			var ids = rows.Select(r => r.ID).ToList();
			var settled = (await _db.PaymentAllocations.AsNoTracking().Where(a => a.CompanyID == companyId && ids.Contains(a.PurchaseInvoiceId))
				.GroupBy(a => a.PurchaseInvoiceId).Select(g => new { g.Key, F = g.Sum(x => x.ForeignAmount) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.F);
			var held = (await HeldLines(_db, companyId, ids, exceptRunId)
				.Select(l => new { l.PurchaseInvoiceId, l.PaymentRunId }).ToListAsync(ct)).ToDictionary(x => x.PurchaseInvoiceId, x => x.PaymentRunId);
			var terms = (await _db.Vendors.AsNoTracking().Where(v => v.CompanyID == companyId).Select(v => new { v.ID, v.PaymentTermsDays }).ToListAsync(ct))
				.ToDictionary(v => v.ID, v => v.PaymentTermsDays);
			var result = new Dictionary<int, List<(PaymentRunInvoice, bool, int?)>>();
			foreach (var r in rows)
			{
				var left = r.GrandTotal - settled.GetValueOrDefault(r.ID);
				if (left <= 0) continue;
				var due = AgingEngine.DueDate(r.InvoiceDate, terms.GetValueOrDefault(r.VendorId));
				if (!result.TryGetValue(r.VendorId, out var list)) result[r.VendorId] = list = new();
				var isHeld = held.TryGetValue(r.ID, out var by);
				list.Add((new PaymentRunInvoice(r.ID, r.InvoiceNo, r.VendorInvoiceNo, r.InvoiceDate, due, left), isHeld, isHeld ? by : null));
			}
			return result;
		}

		public async Task<List<PaymentRunVendor>> ProposeAsync(int companyId, int bankAccountId, DateTime dueBy, int? exceptRunId = null, CancellationToken ct = default)
		{
			var open = await OpenInvoicesAsync(companyId, null, exceptRunId, ct);
			var vids = open.Keys.ToList();
			var vendors = await _db.Vendors.AsNoTracking().Where(v => v.CompanyID == companyId && v.IsActive && vids.Contains(v.ID))
				.Select(v => new { v.ID, v.Name, v.NameEn }).ToListAsync(ct);
			var banks = (await _db.VendorBankAccounts.AsNoTracking().Where(b => b.CompanyID == companyId && vids.Contains(b.VendorId))
				.Select(b => new { b.VendorId, b.Iban }).ToListAsync(ct)).ToDictionary(b => b.VendorId, b => b.Iban);
			var runNos = (await _db.PaymentRuns.AsNoTracking().Where(r => r.CompanyID == companyId && (r.Status == PaymentRunStatuses.Draft || r.Status == PaymentRunStatuses.Approved))
				.Select(r => new { r.ID, r.RunNo }).ToListAsync(ct)).ToDictionary(r => r.ID, r => r.RunNo);
			var isAr = EmployeeNames.Arabic;
			var list = new List<PaymentRunVendor>();
			foreach (var v in vendors)
			{
				var fifo = open[v.ID];
				var (take, stopped) = Prefix(fifo.Select(x => (x.Inv, x.Held)), dueBy);
				string? heldBy = null;
				if (stopped) { var h = fifo.First(x => x.Held).HeldBy; heldBy = h is int hid ? (runNos.GetValueOrDefault(hid) ?? ("#" + hid)) : null; }
				if (take.Count == 0 && heldBy == null) continue;
				var iban = banks.GetValueOrDefault(v.ID);
				list.Add(new PaymentRunVendor(v.ID, isAr ? v.Name : DisplayName.Or(v.NameEn, v.Name), iban, BankProblem(iban), take.Sum(i => i.Remaining), take, heldBy));
			}
			return list.OrderBy(v => v.Name).ToList();
		}

		public async Task<(List<PaymentRunRow> Rows, int Total)> ListAsync(int companyId, string? q, string? status, int page, int pageSize, CancellationToken ct = default)
		{
			var runs = _db.PaymentRuns.AsNoTracking().Where(r => r.CompanyID == companyId);
			if (status is PaymentRunStatuses.Draft or PaymentRunStatuses.Approved or PaymentRunStatuses.Paid or PaymentRunStatuses.Cancelled) runs = runs.Where(r => r.Status == status);
			if (!string.IsNullOrWhiteSpace(q))
			{
				var t = q.Trim();
				runs = runs.Where(r => (r.RunNo != null && r.RunNo.Contains(t)) || (r.Notes != null && r.Notes.Contains(t))
					|| _db.PaymentRunLines.Any(l => l.PaymentRunId == r.ID && _db.Vendors.Any(v => v.ID == l.VendorId && (v.Name.Contains(t) || (v.NameEn != null && v.NameEn.Contains(t))))));
			}
			var total = await runs.CountAsync(ct);
			page = Math.Max(1, page);
			var isAr = EmployeeNames.Arabic;
			var rows = await (from r in runs.OrderByDescending(r => r.PayDate).ThenByDescending(r => r.ID).Skip((page - 1) * pageSize).Take(pageSize)
							  join b in _db.BankAccounts.AsNoTracking() on r.BankAccountId equals b.ID
							  select new
							  {
								  r.ID, r.RunNo, b.BankName, b.BankNameEn, r.PayDate, r.DueBy, r.Status, r.Total, r.CreatedAt,
								  Suppliers = _db.PaymentRunLines.Where(l => l.PaymentRunId == r.ID).Select(l => l.VendorId).Distinct().Count(),
								  Invoices = _db.PaymentRunLines.Count(l => l.PaymentRunId == r.ID),
							  }).ToListAsync(ct);
			return (rows.Select(r => new PaymentRunRow(r.ID, r.RunNo, isAr ? r.BankName : DisplayName.Or(r.BankNameEn, r.BankName), r.PayDate, r.DueBy, r.Status, r.Total, r.Suppliers, r.Invoices, r.CreatedAt)).ToList(), total);
		}

		public async Task<PaymentRunDetail?> DetailAsync(int companyId, int runId, CancellationToken ct = default)
		{
			var run = await _db.PaymentRuns.AsNoTracking().FirstOrDefaultAsync(r => r.ID == runId && r.CompanyID == companyId, ct);
			if (run == null) return null;
			var isAr = EmployeeNames.Arabic;
			var bank = await _db.BankAccounts.AsNoTracking().Where(b => b.ID == run.BankAccountId).Select(b => new { b.BankName, b.BankNameEn }).FirstAsync(ct);
			var lines = await (from l in _db.PaymentRunLines.AsNoTracking()
							   where l.PaymentRunId == runId && l.CompanyID == companyId
							   join v in _db.Vendors.AsNoTracking() on l.VendorId equals v.ID
							   join i in _db.PurchaseInvoices.AsNoTracking() on l.PurchaseInvoiceId equals i.ID
							   join p in _db.Payments.AsNoTracking() on l.PaymentId equals (int?)p.ID into pj
							   from p in pj.DefaultIfEmpty()
							   orderby v.Name, i.InvoiceDate, i.ID
							   select new { l.VendorId, v.Name, v.NameEn, i.ID, i.InvoiceNo, i.VendorInvoiceNo, i.InvoiceDate, l.Amount, PaymentNo = p != null ? p.PaymentNo : null }).ToListAsync(ct);
			var vids = lines.Select(l => l.VendorId).Distinct().ToList();
			var banks = (await _db.VendorBankAccounts.AsNoTracking().Where(b => b.CompanyID == companyId && vids.Contains(b.VendorId))
				.Select(b => new { b.VendorId, b.Iban }).ToListAsync(ct)).ToDictionary(b => b.VendorId, b => b.Iban);
			var view = lines.Select(l => new PaymentRunLineView(l.VendorId, isAr ? l.Name : DisplayName.Or(l.NameEn, l.Name), l.ID, l.InvoiceNo, l.VendorInvoiceNo, l.InvoiceDate, l.Amount, l.PaymentNo)).ToList();
			var perVendor = view.GroupBy(l => (l.VendorId, l.VendorName)).Select(g =>
			{
				var iban = banks.GetValueOrDefault(g.Key.VendorId);
				return new PaymentRunVendor(g.Key.VendorId, g.Key.VendorName, iban, BankProblem(iban), g.Sum(x => x.Amount),
					g.Select(x => new PaymentRunInvoice(x.InvoiceId, x.InvoiceNo, x.VendorInvoiceNo, x.InvoiceDate, x.InvoiceDate, x.Amount)).ToList(), null);
			}).ToList();
			return new PaymentRunDetail(run, isAr ? bank.BankName : DisplayName.Or(bank.BankNameEn, bank.BankName), view, perVendor);
		}

		// ---------------------------------------------------------------------------------------------------- writes

		private async Task<(PaymentRunRefusal? Refusal, int GlAccountId)> UsableBankAsync(int companyId, int bankAccountId, CancellationToken ct)
		{
			var b = await _db.BankAccounts.AsNoTracking().Where(x => x.ID == bankAccountId && x.CompanyID == companyId && x.IsActive)
				.Select(x => new { x.GlAccountId, x.CurrencyId }).FirstOrDefaultAsync(ct);
			if (b == null) return (new("bankAccountId", MsgBankNotFound), 0);
			var functional = await _currency.GetFunctionalCurrencyIdAsync(companyId, null);
			if (b.CurrencyId != null && b.CurrencyId != functional) return (new("bankAccountId", MsgBankForeign), 0);
			var gl = await _db.Accounts.AsNoTracking().AnyAsync(a => a.ID == b.GlAccountId && a.CompanyID == companyId && a.IsActive && a.IsPostable, ct);
			if (!gl) return (new("bankAccountId", MsgBankNoGl), 0);
			return (null, b.GlAccountId);
		}

		/// The draft a run starts as: it always names the person who made it.
		public static PaymentRun NewRun(int companyId, PaymentRunForm f, int functional, decimal total, int actorId) => new()
		{
			CompanyID = companyId, BankAccountId = f.BankAccountId!.Value, CurrencyId = functional, PayDate = f.PayDate!.Value.Date, DueBy = f.DueBy!.Value.Date,
			Status = PaymentRunStatuses.Draft, Total = total, Notes = Clip(f.Notes, 400), CreatedBy = actorId, CreatedAt = DateTime.UtcNow,
		};

		public async Task<(PaymentRunRefusal? Refusal, int? Id)> CreateAsync(int companyId, PaymentRunForm f, int? actorId, CancellationToken ct = default)
		{
			// every status names a real person: an unidentified actor is refused, never recorded as employee 0
			if (actorId is not > 0) return (new(null, MsgNoActor), null);
			var r = CheckForm(f);
			if (r != null) return (r, null);
			var (bankRefusal, _) = await UsableBankAsync(companyId, f.BankAccountId!.Value, ct);
			if (bankRefusal != null) return (bankRefusal, null);
			var wanted = f.VendorIds!.Distinct().ToHashSet();
			var proposal = (await ProposeAsync(companyId, f.BankAccountId.Value, f.DueBy!.Value, null, ct)).Where(v => wanted.Contains(v.VendorId) && v.Invoices.Count > 0).ToList();
			if (proposal.Count == 0) return (new("vendorIds", MsgNothingDue), null);
			var functional = await _currency.GetFunctionalCurrencyIdAsync(companyId, null);

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			try
			{
				var run = NewRun(companyId, f, functional, proposal.Sum(v => v.Total), actorId.Value);
				_db.PaymentRuns.Add(run);
				await _db.SaveChangesAsync(ct);
				run.RunNo = $"PR-{run.PayDate:yyyy}-{run.ID:D5}";
				foreach (var v in proposal)
					foreach (var i in v.Invoices)
						_db.PaymentRunLines.Add(new PaymentRunLine { CompanyID = companyId, PaymentRunId = run.ID, VendorId = v.VendorId, PurchaseInvoiceId = i.InvoiceId, Amount = i.Remaining, IsOpen = true });
				await _db.SaveChangesAsync(ct);
				await tx.CommitAsync();
				return (null, run.ID);
			}
			catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
			{
				// another run took one of these invoices between the proposal and the save
				await tx.RollbackAsync();
				return (new("vendorIds", MsgHeld), null);
			}
		}

		public async Task<PaymentRunRefusal?> ApproveAsync(int companyId, int runId, int? actorId, CancellationToken ct = default)
		{
			if (actorId is not > 0) return new(null, MsgNoActor);
			var run = await _db.PaymentRuns.AsNoTracking().FirstOrDefaultAsync(r => r.ID == runId && r.CompanyID == companyId, ct);
			if (run == null) return new(null, MsgNotFound);
			if (run.Status != PaymentRunStatuses.Draft) return new(null, MsgNotDraft);
			if (actorId == run.CreatedBy) return new(null, MsgMaker);
			var threshold = await AccountingApproval.ThresholdAsync(_db, companyId, ct);
			if (AccountingApproval.NeedsChief(threshold, run.Total) && !await AccountingApproval.IsChiefAsync(_db, companyId, actorId, ct))
				return new(null, MsgChief, run.Total);
			var detail = await DetailAsync(companyId, runId, ct);
			var missing = detail!.Bank.Where(v => v.BankProblem != null).Select(v => v.Name).ToList();
			if (missing.Count > 0) return new(null, MsgBankDetails, string.Join("، ", missing));
			var moved = await _db.PaymentRuns.Where(r => r.ID == runId && r.CompanyID == companyId && r.Status == PaymentRunStatuses.Draft)
				.ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, PaymentRunStatuses.Approved).SetProperty(r => r.ApprovedBy, actorId)
					.SetProperty(r => r.ApprovedAt, (DateTime?)DateTime.UtcNow), ct);
			return moved == 1 ? null : new(null, MsgAlreadyChanged);
		}

		public async Task<PaymentRunRefusal?> PayAsync(int companyId, int runId, int? actorId, CancellationToken ct = default)
		{
			if (actorId is not > 0) return new(null, MsgNoActor);
			var run = await _db.PaymentRuns.AsNoTracking().FirstOrDefaultAsync(r => r.ID == runId && r.CompanyID == companyId, ct);
			if (run == null) return new(null, MsgNotFound);
			if (run.Status != PaymentRunStatuses.Approved) return new(null, MsgNotApproved);
			var (bankRefusal, gl) = await UsableBankAsync(companyId, run.BankAccountId, ct);
			if (bankRefusal != null) return bankRefusal with { Field = null };
			var lines = await _db.PaymentRunLines.AsNoTracking().Where(l => l.PaymentRunId == runId && l.CompanyID == companyId && l.IsOpen).ToListAsync(ct);
			var names = (await _db.Vendors.AsNoTracking().Where(v => v.CompanyID == companyId).Select(v => new { v.ID, v.Name, v.NameEn }).ToListAsync(ct))
				.ToDictionary(v => v.ID, v => EmployeeNames.Arabic ? v.Name : DisplayName.Or(v.NameEn, v.Name));
			var functional = await _currency.GetFunctionalCurrencyIdAsync(companyId, null);

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			foreach (var g in lines.GroupBy(l => l.VendorId).OrderBy(g => g.Key))
			{
				var name = names.GetValueOrDefault(g.Key) ?? ("#" + g.Key);
				// the supplier's open invoices NOW, oldest first: the run's lines must be exactly their head, amount for amount
				var open = (await OpenInvoicesAsync(companyId, new[] { g.Key }, runId, ct)).GetValueOrDefault(g.Key) ?? new();
				var mine = g.OrderBy(l => open.FindIndex(o => o.Inv.InvoiceId == l.PurchaseInvoiceId)).ToList();
				bool same = mine.Count <= open.Count && mine.Select((l, k) => open[k].Inv.InvoiceId == l.PurchaseInvoiceId && open[k].Inv.Remaining == l.Amount && !open[k].Held).All(x => x);
				if (!same) { await tx.RollbackAsync(); return new(null, MsgChanged, name); }
				var amount = mine.Sum(l => l.Amount);
				var (ok, err) = await _ap.CreatePaymentAsync(companyId, g.Key, run.PayDate, amount, Method, gl, $"{run.RunNo}", actorId);
				if (!ok) { await tx.RollbackAsync(); return new(null, err ?? MsgReadBack, name); }
				var pay = _db.ChangeTracker.Entries<Payment>().Select(e => e.Entity)
					.Where(p => p.CompanyID == companyId && p.VendorId == g.Key && p.Method == Method && p.CashAccountId == gl && p.Notes == run.RunNo && p.ID > 0)
					.OrderByDescending(p => p.ID).FirstOrDefault();
				if (pay == null) { await tx.RollbackAsync(); return new(null, MsgReadBack, name); }
				// the voucher's allocations, read back from the database: they must be exactly the run's lines
				var alloc = await _db.PaymentAllocations.AsNoTracking().Where(a => a.PaymentId == pay.ID).Select(a => new { a.PurchaseInvoiceId, a.ForeignAmount }).ToListAsync(ct);
				bool exact = alloc.Count == mine.Count && mine.All(l => alloc.Any(a => a.PurchaseInvoiceId == l.PurchaseInvoiceId && a.ForeignAmount == l.Amount));
				if (!exact) { await tx.RollbackAsync(); return new(null, MsgReadBack, name); }
				var paid = await _db.PaymentRunLines.Where(l => l.PaymentRunId == runId && l.VendorId == g.Key && l.IsOpen)
					.ExecuteUpdateAsync(s => s.SetProperty(l => l.IsOpen, false).SetProperty(l => l.PaymentId, (int?)pay.ID), ct);
				if (paid != mine.Count) { await tx.RollbackAsync(); return new(null, MsgAlreadyChanged); }
			}
			var moved = await _db.PaymentRuns.Where(r => r.ID == runId && r.CompanyID == companyId && r.Status == PaymentRunStatuses.Approved)
				.ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, PaymentRunStatuses.Paid).SetProperty(r => r.PaidBy, actorId).SetProperty(r => r.PaidAt, (DateTime?)DateTime.UtcNow), ct);
			if (moved != 1) { await tx.RollbackAsync(); return new(null, MsgAlreadyChanged); }
			await tx.CommitAsync();
			return null;
		}

		public async Task<PaymentRunRefusal?> CancelAsync(int companyId, int runId, string? reason, int? actorId, CancellationToken ct = default)
		{
			if (actorId is not > 0) return new(null, MsgNoActor);
			if (string.IsNullOrWhiteSpace(reason)) return new("reason", MsgCancelReason);
			var why = Clip(reason, 400)!;
			var run = await _db.PaymentRuns.AsNoTracking().FirstOrDefaultAsync(r => r.ID == runId && r.CompanyID == companyId, ct);
			if (run == null) return new(null, MsgNotFound);
			if (run.Status is not (PaymentRunStatuses.Draft or PaymentRunStatuses.Approved)) return new(null, MsgNotOpen);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var moved = await _db.PaymentRuns.Where(r => r.ID == runId && r.CompanyID == companyId && (r.Status == PaymentRunStatuses.Draft || r.Status == PaymentRunStatuses.Approved))
				.ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, PaymentRunStatuses.Cancelled).SetProperty(r => r.CancelledBy, actorId)
					.SetProperty(r => r.CancelledAt, (DateTime?)DateTime.UtcNow).SetProperty(r => r.CancelReason, why), ct);
			if (moved != 1) { await tx.RollbackAsync(); return new(null, MsgAlreadyChanged); }
			await _db.PaymentRunLines.Where(l => l.PaymentRunId == runId && l.IsOpen).ExecuteUpdateAsync(s => s.SetProperty(l => l.IsOpen, false), ct);
			await tx.CommitAsync();
			return null;
		}

		public async Task<(PaymentRunRefusal? Refusal, HrBankFileResult? File)> BankFileAsync(int companyId, int runId, CancellationToken ct = default)
		{
			var d = await DetailAsync(companyId, runId, ct);
			if (d == null) return (new(null, MsgNotFound), null);
			if (d.Run.Status is not (PaymentRunStatuses.Approved or PaymentRunStatuses.Paid)) return (new(null, MsgFileStatus), null);
			// the file must pay the whole run: the engine leaves out a line with a problem, so a bank account that became
			// invalid after approval would drop that supplier from the file without a word. Refuse instead, and name them.
			var broken = d.Bank.Where(v => v.BankProblem != null).Select(v => v.Name).ToList();
			if (broken.Count > 0) return (new(null, MsgBankDetails, string.Join("، ", broken)), null);
			var vids = d.Bank.Select(v => v.VendorId).ToList();
			var vb = (await _db.VendorBankAccounts.AsNoTracking().Where(b => b.CompanyID == companyId && vids.Contains(b.VendorId)).ToListAsync(ct)).ToDictionary(b => b.VendorId);
			var (fmt, _) = await new HrBankFileService(_db).FormatAsync(companyId, HrBankFileFields.Supplier, ct);
			int seq = 0;
			var lines = d.Bank.Select(v =>
			{
				var b = vb.GetValueOrDefault(v.VendorId);
				var reference = d.Run.RunNo + " " + string.Join(" ", v.Invoices.Select(i => i.VendorInvoiceNo ?? i.InvoiceNo));
				return new HrBankFileLine(++seq, v.VendorId, b?.BeneficiaryName ?? v.Name, b?.BeneficiaryName ?? v.Name, null, b?.Iban, b?.BankName,
					0, 0, v.Total, 0, v.Total, BankProblem(b?.Iban), Reference: reference.Length > 140 ? reference[..140] : reference);
			}).ToList();
			var cur = await _db.Currencies.AsNoTracking().Where(c => c.ID == d.Run.CurrencyId).Select(c => c.Code).FirstOrDefaultAsync(ct) ?? "";
			// the value date is the run's payment date: the engine reads it from PaymentDay of the run's month
			var dated = new Models.Context.Admin.HrBankFileFormat
			{
				CompanyID = fmt.CompanyID, Kind = fmt.Kind, BankName = fmt.BankName, Delimiter = fmt.Delimiter, WithBom = fmt.WithBom, HeaderRow = fmt.HeaderRow,
				DateFormat = fmt.DateFormat, DecimalPlaces = fmt.DecimalPlaces, TrailerRow = fmt.TrailerRow, CompanyAccount = fmt.CompanyAccount, EmployerCode = fmt.EmployerCode,
				ColumnsJson = fmt.ColumnsJson, PaymentDay = d.Run.PayDate.Day, FileNamePattern = fmt.FileNamePattern.Replace("{run}", d.Run.RunNo ?? d.Run.ID.ToString(CultureInfo.InvariantCulture)),
			};
			var file = HrBankFileService.Build(dated, lines, d.Run.PayDate.Year, d.Run.PayDate.Month, cur);
			await _db.PaymentRuns.Where(r => r.ID == runId && r.CompanyID == companyId).ExecuteUpdateAsync(s => s.SetProperty(r => r.FileExportedAt, (DateTime?)DateTime.UtcNow), ct);
			return (null, file);
		}

		public async Task<(List<VendorBankRow> Rows, int Total)> VendorBanksAsync(int companyId, string? q, bool missingOnly, int page, int pageSize, CancellationToken ct = default)
		{
			var isAr = EmployeeNames.Arabic;
			var src = from v in _db.Vendors.AsNoTracking()
					  where v.CompanyID == companyId && v.IsActive
					  join b in _db.VendorBankAccounts.AsNoTracking().Where(x => x.CompanyID == companyId) on v.ID equals b.VendorId into bj
					  from b in bj.DefaultIfEmpty()
					  select new { v.ID, v.Name, v.NameEn, BeneficiaryName = b != null ? b.BeneficiaryName : null, Iban = b != null ? b.Iban : null, BankName = b != null ? b.BankName : null, SwiftCode = b != null ? b.SwiftCode : null };
			if (missingOnly) src = src.Where(x => x.Iban == null);
			if (!string.IsNullOrWhiteSpace(q))
			{
				var t = q.Trim();
				src = src.Where(x => x.Name.Contains(t) || (x.NameEn != null && x.NameEn.Contains(t)) || (x.Iban != null && x.Iban.Contains(t)) || (x.BeneficiaryName != null && x.BeneficiaryName.Contains(t)));
			}
			var total = await src.CountAsync(ct);
			page = Math.Max(1, page);
			var rows = await src.OrderBy(x => x.Name).ThenBy(x => x.ID).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
			return (rows.Select(x => new VendorBankRow(x.ID, isAr ? x.Name : DisplayName.Or(x.NameEn, x.Name), x.BeneficiaryName, x.Iban, x.BankName, x.SwiftCode, BankProblem(x.Iban))).ToList(), total);
		}

		public async Task<PaymentRunRefusal?> SaveVendorBankAsync(int companyId, VendorBankForm f, int? actorId, CancellationToken ct = default)
		{
			var r = CheckVendorBank(f);
			if (r != null) return r;
			if (!await _db.Vendors.AsNoTracking().AnyAsync(v => v.ID == f.VendorId && v.CompanyID == companyId, ct)) return new("vendorId", MsgVendorNotFound);
			var row = await _db.VendorBankAccounts.FirstOrDefaultAsync(b => b.CompanyID == companyId && b.VendorId == f.VendorId, ct);
			if (row == null) { row = new VendorBankAccount { CompanyID = companyId, VendorId = f.VendorId!.Value }; _db.VendorBankAccounts.Add(row); }
			row.BeneficiaryName = Clip(f.BeneficiaryName, 200)!; row.Iban = NormIban(f.Iban); row.BankName = Clip(f.BankName, 120);
			var sw = (f.SwiftCode ?? "").Trim().ToUpperInvariant(); row.SwiftCode = sw.Length == 0 ? null : sw;
			row.UpdatedBy = actorId; row.UpdatedAt = DateTime.UtcNow;
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 }) { return new(null, MsgAlreadyChanged); }
			return null;
		}

		private static string? Clip(string? s, int max)
		{
			if (string.IsNullOrWhiteSpace(s)) return null;
			s = s.Trim();
			return s.Length > max ? s[..max] : s;
		}
	}
}
