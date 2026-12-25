using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	public class PurchaseLineInput
	{
		public string ItemDescription { get; set; } = "";
		public decimal Qty { get; set; } = 1;
		public decimal UnitPrice { get; set; }
		public decimal DiscountAmount { get; set; }
		public decimal TaxRate { get; set; }
		public int ExpenseAccountId { get; set; }
		public int? CostCenterId { get; set; }
		public int? ItemId { get; set; }          // when set → posts a stock receipt + uses the category inventory account
		public int? WarehouseId { get; set; }
		public int? BinLocationId { get; set; }   // section/rack the goods are put away on (optional)
		// HM-16: when set → this line SETTLES a posted goods receipt (Dr GRNI / Cr AP, NO stock movement). The caller
		// passes ExpenseAccountId = the category GRNI account and ItemId = null (the stock was already received on the GRN).
		// CreatePurchaseInvoiceAsync validates the GRN is Posted+un-invoiced (set-once) and stamps it Invoiced in-tx.
		public int? GoodsReceiptId { get; set; }
	}

	public interface IPayableService
	{
		Task<List<Vendor>> GetVendorsAsync(int companyId);
		Task<(List<Vendor> rows, int total)> SearchVendorsAsync(int companyId, string? q, bool? active, int page, int pageSize);
		Task<List<(string value, string name)>> SuggestVendorsAsync(int companyId, string? term, int take = 10);
		Task<Vendor> CreateVendorAsync(int companyId, string name, string? nameEn, string? taxNo);
		Task<(bool ok, string? error)> SaveVendorAsync(int companyId, Vendor dto);
		Task<(bool ok, string? error, PurchaseInvoice? inv)> CreatePurchaseInvoiceAsync(int companyId, int vendorId, DateTime date, List<PurchaseLineInput> lines, string? notes, int? userId, int? currencyId = null, decimal? exchangeRate = null, int? projectId = null);
		// P3: edit a POSTED purchase invoice = reverse the original GL + stock (at the exact received cost), then re-post — same invoice number.
		Task<(bool ok, string? error, PurchaseInvoice? inv)> EditPurchaseInvoiceAsync(int companyId, int invoiceId, int vendorId, DateTime date, List<PurchaseLineInput> lines, string? notes, int? userId, int? currencyId = null, decimal? exchangeRate = null, int? projectId = null);
		// HM-16: match a POSTED goods receipt to a NEW purchase invoice that clears its GRNI (Dr GRNI / Cr AP, no re-receipt). 1:1 minimal.
		Task<(bool ok, string? error, PurchaseInvoice? inv)> MatchGoodsReceiptToInvoiceAsync(int companyId, int goodsReceiptId, DateTime invoiceDate, decimal invoiceAmount, int? userId);
		Task<(bool ok, string? error)> CreatePaymentAsync(int companyId, int vendorId, DateTime date, decimal amount, string method, int cashAccountId, string? notes, int? userId, decimal whtRate = 0, int? currencyId = null, decimal? exchangeRate = null, int? projectId = null);
		// Item 17b: the same, naming the document's branch (one of the company's own, or null). The default bodies let test
		// doubles keep compiling; the real service stores the branch on the document and tags its entries with it. The edit
		// without a branch keeps the branch the invoice already has.
		Task<(bool ok, string? error, PurchaseInvoice? inv)> CreatePurchaseInvoiceAsync(int companyId, int vendorId, DateTime date, List<PurchaseLineInput> lines, string? notes, int? userId, int? currencyId, decimal? exchangeRate, int? projectId, int? branchId)
			=> CreatePurchaseInvoiceAsync(companyId, vendorId, date, lines, notes, userId, currencyId, exchangeRate, projectId);
		Task<(bool ok, string? error, PurchaseInvoice? inv)> EditPurchaseInvoiceAsync(int companyId, int invoiceId, int vendorId, DateTime date, List<PurchaseLineInput> lines, string? notes, int? userId, int? currencyId, decimal? exchangeRate, int? projectId, int? branchId)
			=> EditPurchaseInvoiceAsync(companyId, invoiceId, vendorId, date, lines, notes, userId, currencyId, exchangeRate, projectId);
		Task<(bool ok, string? error)> CreatePaymentAsync(int companyId, int vendorId, DateTime date, decimal amount, string method, int cashAccountId, string? notes, int? userId, decimal whtRate, int? currencyId, decimal? exchangeRate, int? projectId, int? branchId)
			=> CreatePaymentAsync(companyId, vendorId, date, amount, method, cashAccountId, notes, userId, whtRate, currencyId, exchangeRate, projectId);
		Task<List<PurchaseInvoice>> GetInvoicesAsync(int companyId);
		Task<List<AgingRow>> AgingAsync(int companyId, DateTime asOf);
		// P3-3b: purchase returns / debit notes
		Task<List<PurchaseReturn>> GetPurchaseReturnsAsync(int companyId);
		Task<PurchaseReturn?> GetPurchaseReturnAsync(int companyId, int id);
		Task<(bool ok, string? error, PurchaseReturn? ret)> CreatePurchaseReturnAsync(int companyId, int vendorId, int? originalInvoiceId, DateTime date, List<PurchaseLineInput> lines, string? notes, int? userId);
		Task<(bool ok, string? error, PurchaseReturn? ret)> EditPurchaseReturnAsync(int companyId, int returnId, int vendorId, int? originalInvoiceId, DateTime date, List<PurchaseLineInput> lines, string? notes, int? userId);
	}


	/// One item/warehouse position a purchase invoice still accounts for in stock.
	/// Qty is signed: positive means the invoice is still holding stock that an edit must
	/// take out; negative means an earlier edit removed more than it ever put in.
	public readonly record struct InvoiceStockOutstanding(
		int ItemId, int WarehouseId, decimal Qty, decimal Cost);
	public class PayableService : IPayableService
	{
		private readonly CrossDbContext _context;
		private readonly IJournalEntryService _journals;
		private readonly IStockService _stock;
		private readonly INotificationService _notify;
		private readonly ICurrencyService _currency;
		private readonly ICurrencyRounding _rounding;
		private readonly CrossBuy.BL.Platform.IBusinessEventService _events;   // Platform Kernel: durable business facts (in-transaction)
		// sg60: the refusals that carry a value are said in the reader's language. Optional and last, so a hand-built
		// service (the SqlServer tests) still compiles and answers in English; DI always supplies it.
		private readonly Microsoft.Extensions.Localization.IStringLocalizer<CrossBuy.SharedResources>? _l;
		public PayableService(CrossDbContext context, IJournalEntryService journals, IStockService stock, INotificationService notify, ICurrencyService currency, ICurrencyRounding rounding, CrossBuy.BL.Platform.IBusinessEventService events,
			Microsoft.Extensions.Localization.IStringLocalizer<CrossBuy.SharedResources>? localizer = null) { _context = context; _journals = journals; _stock = stock; _notify = notify; _currency = currency; _rounding = rounding; _events = events; _l = localizer; }

		// The English sentence is the key; without a localizer it is formatted as it always read.
		private string Say(string key, params object?[] args) =>
			_l != null ? _l[key, args].Value : string.Format(System.Globalization.CultureInfo.CurrentCulture, key, args);

		private static decimal R4(decimal v) => Math.Round(v, 4, MidpointRounding.AwayFromZero);

		/// What a purchase invoice still accounts for in stock, per item and warehouse: every
		/// movement it has ever made, receipts and the reversals of earlier edits alike, netted.
		/// Zero rows are dropped - an item that balances needs no correction.
		///
		/// BOTH SOURCE TYPES ARE PART OF THE QUESTION. Counting only "PurchaseInvoice" rows reads
		/// the gross received and ignores everything already taken back out, which is exactly the
		/// mistake that made each edit reverse the previous edit's receipt a second time.
		///
		/// Public on the concrete service - NOT on IPayableService - so the arithmetic AND the
		/// source-type filter can be tested directly. A test that re-derived the netting itself
		/// would prove only that it can do arithmetic, and would survive the filter being wrong,
		/// which is where the defect actually lived.
		public async Task<List<InvoiceStockOutstanding>> OutstandingStockAsync(int companyId, int invoiceId)
		{
			var moved = await _context.StockMovements.AsNoTracking()
				.Where(m => m.CompanyID == companyId && m.SourceId == invoiceId
						 && (m.SourceType == "PurchaseInvoice" || m.SourceType == "PurchaseInvoiceEdit"))
				.Select(m => new { m.ItemId, m.WarehouseId, m.QtyBase, m.UnitCost, m.Direction })
				.ToListAsync();

			return moved
				.GroupBy(m => new { m.ItemId, m.WarehouseId })
				.Select(g => new InvoiceStockOutstanding(
					g.Key.ItemId,
					g.Key.WarehouseId,
					g.Sum(m => m.QtyBase * m.Direction),
					// BACK OUT AT WHAT CAME IN. The quantity-weighted average of the receipts, so
					// the value removed matches the value this invoice added rather than the
					// warehouse's current moving average - which other documents move.
					g.Where(m => m.Direction == 1).Sum(m => m.QtyBase) > 0
						? g.Where(m => m.Direction == 1).Sum(m => m.QtyBase * m.UnitCost)
						  / g.Where(m => m.Direction == 1).Sum(m => m.QtyBase)
						: 0m))
				.Where(x => x.Qty != 0)
				.OrderBy(x => x.ItemId).ThenBy(x => x.WarehouseId)
				.ToList();
		}
		// item 20: roles a company may map (AP control) resolve through the account map, not a code
		private AccountMap? _accountMap;
		private AccountMap Map => _accountMap ??= new AccountMap(_context);
		private static readonly string ApDefault = AccountRoles.Info(AccountRole.ApControl).DefaultCode;

		private async Task<int?> AccIdAsync(int companyId, string code) =>
			await _context.Accounts.Where(a => a.CompanyID == companyId && a.Code == code).Select(a => (int?)a.ID).FirstOrDefaultAsync();

		public async Task<List<Vendor>> GetVendorsAsync(int companyId) =>
			await _context.Vendors.AsNoTracking().Where(v => v.CompanyID == companyId).OrderBy(v => v.Name).ToListAsync();

		// server-side paged vendor search (Tagify multi-tag OR over name/tax/phone/segment/contact/email)
		public async Task<(List<Vendor> rows, int total)> SearchVendorsAsync(int companyId, string? q, bool? active, int page, int pageSize)
		{
			var query = _context.Vendors.AsNoTracking().Where(v => v.CompanyID == companyId);
			var terms = SearchTerms.Parse(q);
			if (terms.Count > 0)
			{
				var pred = PredicateBuilder.AnyTerm<Vendor>(terms, s =>
					v => v.Name.Contains(s) || (v.NameEn != null && v.NameEn.Contains(s)) || (v.TaxRegNo != null && v.TaxRegNo.Contains(s))
						|| (v.Phone != null && v.Phone.Contains(s)) || (v.Segment != null && v.Segment.Contains(s))
						|| (v.ContactPerson != null && v.ContactPerson.Contains(s)) || (v.Email != null && v.Email.Contains(s)));
				if (pred != null) query = query.Where(pred);
			}
			if (active.HasValue) query = query.Where(v => v.IsActive == active.Value);
			var total = await query.CountAsync();
			if (page < 1) page = 1;
			if (pageSize < 1) pageSize = 25; else if (pageSize > 100000) pageSize = 100000;
			var rows = await query.OrderBy(v => v.Name).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
			return (rows, total);
		}

		public async Task<List<(string value, string name)>> SuggestVendorsAsync(int companyId, string? term, int take = 10)
		{
			var t = (term ?? "").Trim();
			var query = _context.Vendors.AsNoTracking().Where(v => v.CompanyID == companyId && v.IsActive);
			if (t.Length > 0)
				query = query.Where(v => v.Name.Contains(t) || (v.NameEn != null && v.NameEn.Contains(t))
					|| (v.TaxRegNo != null && v.TaxRegNo.Contains(t)) || (v.Phone != null && v.Phone.Contains(t)) || (v.Segment != null && v.Segment.Contains(t)));
			var rows = await query.OrderBy(v => v.Name).Take(take <= 0 ? 10 : take)
				.Select(v => new { v.Name, v.Segment, v.Phone }).ToListAsync();
			return rows.Select(v => (v.Name, v.Segment ?? v.Phone ?? "")).ToList();
		}

		public async Task<Vendor> CreateVendorAsync(int companyId, string name, string? nameEn, string? taxNo)
		{
			// NO SILENT ZERO - same reason as the customer path. A supplier with no payables account
			// saves, lists and edits, then fails at its first purchase invoice.
			var control = await Map.IdAsync(companyId, AccountRole.ApControl)
				?? throw new InvalidOperationException(
					CrossBuy.BL.ReceivableService.ControlAccountMissing(companyId, ApDefault, "payables"));
			var v = new Vendor { CompanyID = companyId, Name = name, NameEn = nameEn, TaxRegNo = taxNo, ControlAccountId = control, IsActive = true, CreatedAt = DateTime.UtcNow };
			_context.Vendors.Add(v);
			await _context.SaveChangesAsync();
			return v;
		}

		public async Task<(bool ok, string? error)> SaveVendorAsync(int companyId, Vendor dto)
		{
			if (string.IsNullOrWhiteSpace(dto.Name)) return (false, "Supplier name is required");
			var v = dto.ID > 0 ? await _context.Vendors.FirstOrDefaultAsync(x => x.ID == dto.ID && x.CompanyID == companyId) : null;
			if (v == null)
			{
				var ap = await Map.ResolveAsync(companyId, AccountRole.ApControl);
				if (ap.Refusal != null) return (false, ap.Refusal);
				var apControl = ap.AccountId;
				if (apControl == null)
					return (false, CrossBuy.BL.ReceivableService.ControlAccountMissing(companyId, ApDefault, "payables"));
				v = new Vendor { CompanyID = companyId, ControlAccountId = apControl.Value, IsActive = true, CreatedAt = DateTime.UtcNow };
				_context.Vendors.Add(v);
			}
			v.Name = dto.Name; v.NameEn = dto.NameEn; v.TaxRegNo = dto.TaxRegNo; v.Address = dto.Address;
			v.PaymentTermsDays = dto.PaymentTermsDays; v.Phone = dto.Phone; v.Email = dto.Email;
			v.ContactPerson = dto.ContactPerson; v.Segment = dto.Segment; v.IsActive = dto.IsActive;
			await _context.SaveChangesAsync();
			return (true, null);
		}

		public async Task<List<PurchaseInvoice>> GetInvoicesAsync(int companyId) =>
			await _context.PurchaseInvoices.AsNoTracking().Where(i => i.CompanyID == companyId).OrderByDescending(i => i.ID).ToListAsync();

		private async Task<int?> InvoiceBranchAsync(int companyId, int? invoiceId) => invoiceId is not int id ? null
			: await _context.PurchaseInvoices.AsNoTracking().Where(i => i.ID == id && i.CompanyID == companyId).Select(i => i.BranchId).FirstOrDefaultAsync();

		public Task<(bool ok, string? error, PurchaseInvoice? inv)> CreatePurchaseInvoiceAsync(
			int companyId, int vendorId, DateTime date, List<PurchaseLineInput> lines, string? notes, int? userId, int? currencyId = null, decimal? exchangeRate = null, int? projectId = null)
			=> CreatePurchaseInvoiceAsync(companyId, vendorId, date, lines, notes, userId, currencyId, exchangeRate, projectId, null);

		public async Task<(bool ok, string? error, PurchaseInvoice? inv)> CreatePurchaseInvoiceAsync(
			int companyId, int vendorId, DateTime date, List<PurchaseLineInput> lines, string? notes, int? userId, int? currencyId, decimal? exchangeRate, int? projectId, int? branchId)
		{
			var ven = await _context.Vendors.FirstOrDefaultAsync(v => v.ID == vendorId && v.CompanyID == companyId);
			if (ven == null) return (false, "Supplier not found", null);
			if (lines == null || lines.Count == 0) return (false, "The invoice must contain at least one line", null);
			if (await DocumentBranch.RefusalAsync(_context, companyId, branchId) is string branchRefusal) return (false, branchRefusal, null);

			// A STOCKABLE LINE WITHOUT A WAREHOUSE WOULD POST TO THE LEDGER AND NOT TO THE STOCK.
			// The GL posting below is filtered by neither ItemId nor WarehouseId; the stock loop is
			// filtered by both. So a line carrying a stockable item but no warehouse debits the category
			// inventory account and records no movement - the control account and the stock ledger then
			// disagree, permanently and silently. Measured: invoice 6070 posted Dr 1103 = 75.00 with zero
			// movements for the item.
			//
			// The warehouse is optional on a purchase order, which is how a blank one reaches here.
			// Refusing is right: the alternative is a book that cannot be reconciled to the shelf.
			{
				var __stockIds = lines.Where(l => l.ItemId != null && l.Qty > 0).Select(l => l.ItemId!.Value).Distinct().ToList();
				if (__stockIds.Count > 0)
				{
					var __types = await _context.Items.AsNoTracking()
						.Where(i => __stockIds.Contains(i.ID) && i.CompanyID == companyId)
						.Select(i => new { i.ID, i.ItemCode, i.ItemType }).ToListAsync();
					foreach (var l in lines.Where(x => x.ItemId != null && x.Qty > 0 && x.WarehouseId == null))
					{
						var __t = __types.FirstOrDefault(x => x.ID == l.ItemId!.Value);
						if (__t == null || !CrossBuy.Models.Context.Inventory.ItemTypes.RequiresStock(__t.ItemType)) continue;
						return (false, Say("Item ({0}) is a stock item, so its line needs a warehouse - without one the invoice would post to the inventory account while the goods never enter stock. Set the receiving warehouse on the purchase order, or on the line.", __t.ItemCode), null);
					}
				}
			}

			// HM-16: some lines may SETTLE posted goods receipts (vendor-invoice matching). Load + validate those GRNs and
			// enforce SET-ONCE *before* any posting, so a failed match leaves zero effect. Loaded TRACKED so we can stamp
			// them Invoiced inside the same transaction below (they share the invoice's fate).
			var grnIds = lines.Where(l => l.GoodsReceiptId is int).Select(l => l.GoodsReceiptId!.Value).Distinct().ToList();
			var grns = new List<CrossBuy.Models.Context.Inventory.GoodsReceipt>();
			if (grnIds.Count > 0)
			{
				grns = await _context.GoodsReceipts.Where(g => grnIds.Contains(g.ID) && g.CompanyID == companyId).ToListAsync();
				foreach (var id in grnIds)
				{
					var g = grns.FirstOrDefault(x => x.ID == id);
					if (g == null) return (false, Say("Goods receipt ({0}) not found", id), null);
					if (g.Status != "Posted") return (false, Say("Goods receipt ({0}) is not posted — it cannot be invoiced", g.ReceiptNo), null);
					if (g.InvoiceId != null) return (false, Say("Goods receipt ({0}) is already invoiced — it cannot be invoiced twice", g.ReceiptNo), null);   // SET-ONCE guard
					if (g.VendorId != null && g.VendorId != vendorId) return (false, Say("Goods receipt ({0}) belongs to a different supplier", g.ReceiptNo), null);
				}
			}

			var vatIn = await AccIdAsync(companyId, "110401");

			// Multi-Currency (1-3): document is in `cur`; books/GL/stock are in the branch functional currency.
			// rate = foreign→functional (EGP per unit when functional is EGP). Convert AT SOURCE → GL & stock stay base.
			var functional = await _currency.GetFunctionalCurrencyIdAsync(companyId, null);
			var cur = currencyId ?? functional;
			decimal rate;
			if (cur == functional) rate = 1m;
			else if (exchangeRate.HasValue && exchangeRate.Value > 0) rate = exchangeRate.Value;
			else { var (_, r) = await _currency.ToBaseAsync(1m, cur, functional, date, "Buy"); rate = r; }
			// HM-2 (3-ج): document totals round to document dp (Rd); the base is FUNCTIONAL (Rf). The purchase invoice JE has NO eligible
			// P&L line for a pure-stockable invoice (Dr 1103 / Cr 2101 / Dr VAT are all reconciled), so it must balance BY CONSTRUCTION:
			// GrandTotalBase (= Σ Rf line bases + Rf VAT) is BOTH the stored column AND the single 2101 line, and the Dr lines are those
			// same Rf bases ⇒ Σ Dr = 2101 exactly, no remainder reaches JES. No distribution onto a reconciled account (no stock_gl drift).
			int __ddp = await _rounding.DecimalsAsync(companyId, cur);
			int __fdp = await _rounding.DecimalsAsync(companyId, null);
			decimal Rd(decimal v) => Math.Round(v, __ddp, MidpointRounding.AwayFromZero);
			decimal Rf(decimal v) => Math.Round(v, __fdp, MidpointRounding.AwayFromZero);
			decimal ToBase(decimal foreignAmt) => Rf(foreignAmt * rate);   // functional base per component

			var inv = new PurchaseInvoice { CompanyID = companyId, VendorId = vendorId, InvoiceDate = date.Date, Status = "Posted", Notes = notes, CreatedAt = DateTime.UtcNow, CurrencyId = cur, ExchangeRate = rate, ProjectId = projectId, BranchId = branchId };
			var ln = 1; decimal sub = 0, tax = 0;
			foreach (var l in lines)
			{
				var lineTotal = Rd(l.Qty * l.UnitPrice - l.DiscountAmount);   // document
				var lineTax = Rd(lineTotal * l.TaxRate / 100m);
				sub += lineTotal; tax += lineTax;
				// for an inventory item, the line debits the category inventory account (perpetual)
				var acct = l.ExpenseAccountId;
				if (l.ItemId != null)
				{
					var invAcc = await _context.Items.AsNoTracking().Where(i => i.ID == l.ItemId && i.CompanyID == companyId)
						.Join(_context.ItemCategories, i => i.ItemCategoryId, c => c.ID, (i, c) => c.InventoryAccountId)
						.FirstOrDefaultAsync();
					if (invAcc != null) acct = invAcc.Value;
				}
				// NO ACCOUNT RESOLVED => REFUSE HERE, naming what to configure. ExpenseAccountId is 0 by
				// design on the not-yet-received path and the category's inventory account is meant to
				// supply it; that column is nullable, so a category left unset sent a literal 0 into the
				// journal, which failed with "Account 0 does not exist in this company" - an id the user
				// cannot act on, raised far from the missing setting.
				//
				// Refusing beats falling back to a default account: a purchase posted silently to the
				// wrong account costs more to find than an invoice that would not save.
				if (acct <= 0)
				{
					var __am = l.ItemId == null ? null : await _context.Items.AsNoTracking()
						.Where(i => i.ID == l.ItemId && i.CompanyID == companyId)
						.Join(_context.ItemCategories, i => i.ItemCategoryId, c => c.ID,
							(i, c) => new { i.ItemCode, Category = c.Name })
						.FirstOrDefaultAsync();
					var __subj = __am != null
						? Say("item ({0}) in category ({1})", __am.ItemCode, __am.Category)
						: (string.IsNullOrWhiteSpace(l.ItemDescription) ? Say("a line on this invoice") : Say("line ({0})", l.ItemDescription));
					return (false, Say("No account could be determined for {0} - set the inventory account on that item category, or choose an expense account on the line", __subj), null);
				}
				inv.Lines.Add(new PurchaseInvoiceLine { LineNo = ln++, ItemDescription = l.ItemDescription, Qty = l.Qty, UnitPrice = l.UnitPrice, DiscountAmount = l.DiscountAmount, TaxRate = l.TaxRate, ExpenseAccountId = acct, CostCenterId = l.CostCenterId, ItemId = l.ItemId, WarehouseId = l.WarehouseId, BinLocationId = l.BinLocationId, LineTotal = lineTotal });
			}
			inv.SubTotal = Rd(sub); inv.TaxTotal = Rd(tax); inv.GrandTotal = Rd(sub + tax);   // document totals
			// base totals: sum of per-line functional bases so the GL balances exactly (Σ Dr = GrandTotalBase = 2101)
			decimal subBase = inv.Lines.Sum(l => ToBase(l.LineTotal));
			decimal taxBase = inv.Lines.Sum(l => ToBase(Rd(l.LineTotal * l.TaxRate / 100m)));
			inv.SubTotalBase = subBase; inv.TaxTotalBase = taxBase; inv.GrandTotalBase = subBase + taxBase;
			// HM-1-أ ب-3: ONE ambient transaction — the invoice + its GL + the stock receipt are all-or-nothing.
			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);
			_context.PurchaseInvoices.Add(inv);
			await _context.SaveChangesAsync();
			inv.InvoiceNo = $"PI-{date:yyyy}-{inv.ID:D5}";
			await _context.SaveChangesAsync();

			// auto journal (in functional currency): Dr expense/inventory per line / Dr VAT input / Cr AP (grand base)
			var jlines = new List<JournalLineInput>();
			foreach (var l in inv.Lines)
				jlines.Add(new JournalLineInput { AccountId = l.ExpenseAccountId, Debit = ToBase(l.LineTotal), Credit = 0, CostCenterId = l.CostCenterId, ProjectId = projectId, Description = l.ItemDescription });
			if (taxBase > 0 && vatIn != null)
				jlines.Add(new JournalLineInput { AccountId = vatIn.Value, Debit = taxBase, Credit = 0, ProjectId = projectId, Description = "Input VAT" });
			jlines.Add(new JournalLineInput { AccountId = ven.ControlAccountId, Debit = 0, Credit = inv.GrandTotalBase.Value, ProjectId = projectId, Description = $"Purchase invoice {inv.InvoiceNo}" });

			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = date, JournalType = "Auto", SourceType = "PurchaseInvoice", SourceId = inv.ID, CurrencyId = cur, BranchId = inv.BranchId,
				Description = $"فاتورة شراء {inv.InvoiceNo} - {ven.Name}", DescriptionEn = $"Purchase invoice {inv.InvoiceNo}", Lines = jlines,
			}, userId);
			if (!ok) return (false, err, null);
			inv.JournalEntryId = entry!.ID;
			// Bind the invoice lines to their actual persisted journal identities at the writer boundary.
			// BuildEntry assigns input ordinals to LineNo; VAT/AP are appended after the net inputs.
			// This receipt is transient: older invoices never acquire guessed lineage on retry.
			foreach (var invoiceLine in inv.Lines)
			{
				var postedLine = entry.Lines.SingleOrDefault(x => x.LineNo == invoiceLine.LineNo);
				if (postedLine == null || postedLine.ID <= 0 || postedLine.AccountId != invoiceLine.ExpenseAccountId ||
					postedLine.ProjectId != projectId || postedLine.CostCenterId != invoiceLine.CostCenterId)
				{
					inv.CreatedNetLineage.Clear();
					break; // A caller requiring provenance must refuse an incomplete writer receipt.
				}
				inv.CreatedNetLineage.Add(new(invoiceLine.LineNo - 1, invoiceLine.ID, postedLine.ID));
			}
			await _context.SaveChangesAsync();

			// HM-1-أ ب-3/ب-4: receive stock — Stockable only, deterministic order, EVERY result CHECKED.
			var recItemIds = inv.Lines.Where(x => x.ItemId != null).Select(x => x.ItemId!.Value).Distinct().ToList();
			var recItemTypes = await _context.Items.AsNoTracking().Where(i => recItemIds.Contains(i.ID)).ToDictionaryAsync(i => i.ID, i => i.ItemType);
			foreach (var l in inv.Lines.Where(x => x.ItemId != null && x.WarehouseId != null && x.Qty > 0).OrderBy(x => x.ItemId).ThenBy(x => x.WarehouseId))
			{
				if (!CrossBuy.Models.Context.Inventory.ItemTypes.RequiresStock(recItemTypes.GetValueOrDefault(l.ItemId!.Value))) continue;
				var unitCost = Rf(ToBase(l.LineTotal) / l.Qty);   // FUNCTIONAL base cost (converted) net of discount, excl. tax
				var (sok, serr, _) = await _stock.PostMovementAsync(companyId, new MovementRequest
				{
					Date = date, ItemId = l.ItemId!.Value, WarehouseId = l.WarehouseId!.Value, Direction = 1,
					// What the line said, or nothing - StockService resolves the item’s default when it is null.
					BinLocationId = l.BinLocationId,
					Qty = l.Qty, UnitCostInBase = unitCost, SourceType = "PurchaseInvoice", SourceId = inv.ID, SourceLineId = l.ID,
					PostToGl = false, Notes = $"Receipt for purchase invoice {inv.InvoiceNo}"
				}, userId?.ToString());
				if (!sok) return (false, serr ?? "Could not receive the stock", null);
			}

			// HM-16: stamp each settled goods receipt as Invoiced — SET-ONCE, inside this transaction so the link shares
			// the invoice's fate (a rolled-back invoice leaves the GRN open). Re-verify un-invoiced under the tx to keep
			// the guard honest against a racing match (the earlier read was pre-tx). grns were loaded tracked above.
			foreach (var g in grns)
			{
				if (g.InvoiceId != null) return (false, Say("Goods receipt ({0}) is already invoiced — it cannot be invoiced twice", g.ReceiptNo), null);
				g.InvoiceId = inv.ID;
			}
			if (grns.Count > 0) await _context.SaveChangesAsync();

			// Platform Kernel (ADR-001): the durable fact, INSIDE this transaction and BEFORE the commit, so
			// the event shares the fate of the invoice, its journal entry AND its stock receipt. No try/catch:
			// if the event cannot be written the purchase must not stand.
			await _events.RecordAsync(new BusinessEventRecord
			{
				EntityCode = CrossBuy.BL.Platform.EntityRegistry.PurchaseInvoice,
				EntityId = inv.ID,
				EventType = CrossBuy.BL.Platform.PurchaseInvoiceEvents.Created,
				PayloadVersion = PurchaseInvoiceEventPayload.Version,
				Visibility = BusinessEventVisibility.Internal,
				DedupKey = $"PurchaseInvoice.Created:{inv.ID}",   // one Created per invoice, forever
				Payload = new PurchaseInvoiceEventPayload
				{
					InvoiceNumber = inv.InvoiceNo,
					SupplierId = inv.VendorId,
					SupplierName = ven.Name,
					InvoiceDate = inv.InvoiceDate,
					NewStatus = inv.Status,
					TotalAfter = inv.GrandTotal,
				},
			});

			await tx.CommitAsync();

			// Platform Kernel slice 2: the legacy after-commit NotifyRoleAsync that used to sit here was
			// REMOVED — NotificationProjection now produces it from the event above, with the same audience
			// ("acc"/ChiefAccountant), the same catalog type ("purchase_invoice") and the same wording.
			// Keeping both would double-notify. See ADR-006.
			return (true, null, inv);
		}

		// HM-16: match a POSTED goods receipt to a NEW purchase invoice that CLEARS its GRNI (Dr GRNI / Cr AP, NO second
		// stock movement — the goods were received on the GRN). 1:1 minimal: the billed amount MUST equal the received
		// value; price/tax variance is deferred, so a mismatch is REFUSED (no partial/held difference). The invoice is
		// booked in the branch FUNCTIONAL currency (GRNI is a functional balance) so the receipt's functional line costs
		// pass straight through with no re-conversion. Set-once is enforced inside CreatePurchaseInvoiceAsync (it stamps
		// GoodsReceipt.InvoiceId in-tx). Reuses CreatePurchaseInvoiceAsync — no re-implementation of the GRNI posting.
		// Hardcoded Arabic (this file's convention — every PayableService message is hardcoded Arabic).
		public async Task<(bool ok, string? error, PurchaseInvoice? inv)> MatchGoodsReceiptToInvoiceAsync(
			int companyId, int goodsReceiptId, DateTime invoiceDate, decimal invoiceAmount, int? userId)
		{
			var gr = await _context.GoodsReceipts.AsNoTracking().Include(g => g.Lines)
				.FirstOrDefaultAsync(g => g.ID == goodsReceiptId && g.CompanyID == companyId);
			if (gr == null) return (false, "Goods receipt not found", null);
			if (gr.Status != "Posted" || gr.InvoiceId != null) return (false, "The goods receipt is not posted, or is already invoiced", null);
			if (gr.VendorId == null) return (false, "The goods receipt has no supplier to invoice", null);
			// value guard: price variance is deferred — the billed amount must equal the received value or the match is refused.
			int __fdp = await _rounding.DecimalsAsync(companyId, null);
			decimal Rf(decimal v) => Math.Round(v, __fdp, MidpointRounding.AwayFromZero);
			if (Rf(invoiceAmount) != Rf(gr.TotalCost))
				return (false, Say("The invoice value ({0}) differs from the received value ({1}); price-variance matching is not supported — the match was rejected", Rf(invoiceAmount), Rf(gr.TotalCost)), null);
			// build the GRNI-clearing lines from the receipt: ExpenseAccountId = category GRNI, ItemId = null (no re-receipt),
			// GoodsReceiptId set so CreatePurchaseInvoiceAsync enforces set-once and stamps the GRN Invoiced in-transaction.
			var lines = new List<PurchaseLineInput>();
			foreach (var l in gr.Lines)
			{
				// THE GRNI ACCOUNT, never the inventory account. This used to read
				//     (c.GrniAccountId ?? c.InventoryAccountId)
				// so a category with no GRNI account cleared its received goods against INVENTORY instead - and
				// because the clearing line carries ItemId = null, no stock movement is created with it. The
				// inventory control account is debited for goods that never enter stock, nothing can ever credit
				// it back, and the stock-vs-GL reconciliation is broken permanently by one unconfigured category.
				// Every category carries a GRNI account today, so this refusal costs nothing now and stops the
				// next one that does not from poisoning the control account silently.
				var grniCat = await _context.Items.AsNoTracking().Where(i => i.ID == l.ItemId && i.CompanyID == companyId)
					.Join(_context.ItemCategories, i => i.ItemCategoryId, c => c.ID, (i, c) => new { c.Code, c.GrniAccountId }).FirstOrDefaultAsync();
				var grni = grniCat?.GrniAccountId;
				if (grni == null || grni == 0)
					return (false, Say("Category ({0}) has no goods-received-not-invoiced account. Receiving against inventory instead would debit stock value for goods that never enter stock, and nothing could ever clear it - configure the category's GRNI account first.", grniCat?.Code), null);
				var name = await _context.Items.AsNoTracking().Where(i => i.ID == l.ItemId).Select(i => i.Name).FirstOrDefaultAsync();
				lines.Add(new PurchaseLineInput { ItemDescription = name ?? $"GRN {gr.ReceiptNo} #{l.LineNo}", Qty = l.Qty, UnitPrice = l.UnitCost, DiscountAmount = 0, TaxRate = 0, ExpenseAccountId = grni.Value, ItemId = null, WarehouseId = null, GoodsReceiptId = gr.ID });
			}
			if (lines.Count == 0) return (false, "The goods receipt has no lines to invoice", null);
			return await CreatePurchaseInvoiceAsync(companyId, gr.VendorId.Value, invoiceDate, lines, $"Match of goods receipt {gr.ReceiptNo}", userId);
		}

		// P3: EDIT a posted purchase invoice — reverse the original postings (stock at the EXACT received cost), then re-post on the same row/number.
		public Task<(bool ok, string? error, PurchaseInvoice? inv)> EditPurchaseInvoiceAsync(
			int companyId, int invoiceId, int vendorId, DateTime date, List<PurchaseLineInput> lines, string? notes, int? userId, int? currencyId = null, decimal? exchangeRate = null, int? projectId = null)
			=> EditPurchaseInvoiceCoreAsync(companyId, invoiceId, vendorId, date, lines, notes, userId, currencyId, exchangeRate, projectId, null, setBranch: false);

		public Task<(bool ok, string? error, PurchaseInvoice? inv)> EditPurchaseInvoiceAsync(
			int companyId, int invoiceId, int vendorId, DateTime date, List<PurchaseLineInput> lines, string? notes, int? userId, int? currencyId, decimal? exchangeRate, int? projectId, int? branchId)
			=> EditPurchaseInvoiceCoreAsync(companyId, invoiceId, vendorId, date, lines, notes, userId, currencyId, exchangeRate, projectId, branchId, setBranch: true);

		private async Task<(bool ok, string? error, PurchaseInvoice? inv)> EditPurchaseInvoiceCoreAsync(
			int companyId, int invoiceId, int vendorId, DateTime date, List<PurchaseLineInput> lines, string? notes, int? userId, int? currencyId, decimal? exchangeRate, int? projectId,
			int? branchId, bool setBranch)
		{
			var inv = await _context.PurchaseInvoices.Include(i => i.Lines).FirstOrDefaultAsync(i => i.ID == invoiceId && i.CompanyID == companyId);
			if (inv == null) return (false, "Invoice not found", null);
			if (inv.Status != "Posted") return (false, "An invoice that is not posted, or is cancelled, cannot be edited", null);
			if (await _context.Set<CrossBuy.Models.Context.Inventory.PurchaseOrderInvoiceLineLink>().AsNoTracking()
				.AnyAsync(x => x.CompanyID == companyId && x.PurchaseInvoiceId == invoiceId))
				return (false, "A purchase order invoice with historical line provenance requires an amendment workflow", null);
			if (await _context.PaymentAllocations.AsNoTracking().AnyAsync(a => a.CompanyID == companyId && a.PurchaseInvoiceId == invoiceId))
				return (false, "The invoice cannot be edited because a payment is allocated to it — unallocate it first", null);
			var ven = await _context.Vendors.FirstOrDefaultAsync(v => v.ID == vendorId && v.CompanyID == companyId);
			if (ven == null) return (false, "Supplier not found", null);
			if (lines == null || lines.Count == 0) return (false, "The invoice must contain at least one line", null);
			if (setBranch && await DocumentBranch.RefusalAsync(_context, companyId, branchId) is string branchRefusal) return (false, branchRefusal, null);

			// A STOCKABLE LINE WITHOUT A WAREHOUSE WOULD POST TO THE LEDGER AND NOT TO THE STOCK.
			// The GL posting below is filtered by neither ItemId nor WarehouseId; the stock loop is
			// filtered by both. So a line carrying a stockable item but no warehouse debits the category
			// inventory account and records no movement - the control account and the stock ledger then
			// disagree, permanently and silently. Measured: invoice 6070 posted Dr 1103 = 75.00 with zero
			// movements for the item.
			//
			// The warehouse is optional on a purchase order, which is how a blank one reaches here.
			// Refusing is right: the alternative is a book that cannot be reconciled to the shelf.
			{
				var __stockIds = lines.Where(l => l.ItemId != null && l.Qty > 0).Select(l => l.ItemId!.Value).Distinct().ToList();
				if (__stockIds.Count > 0)
				{
					var __types = await _context.Items.AsNoTracking()
						.Where(i => __stockIds.Contains(i.ID) && i.CompanyID == companyId)
						.Select(i => new { i.ID, i.ItemCode, i.ItemType }).ToListAsync();
					foreach (var l in lines.Where(x => x.ItemId != null && x.Qty > 0 && x.WarehouseId == null))
					{
						var __t = __types.FirstOrDefault(x => x.ID == l.ItemId!.Value);
						if (__t == null || !CrossBuy.Models.Context.Inventory.ItemTypes.RequiresStock(__t.ItemType)) continue;
						return (false, Say("Item ({0}) is a stock item, so its line needs a warehouse - without one the invoice would post to the inventory account while the goods never enter stock. Set the receiving warehouse on the purchase order, or on the line.", __t.ItemCode), null);
					}
				}
			}

			// Platform Kernel slice 2: snapshot the header BEFORE any mutation so the event can carry a change
			// SUMMARY (field names + total delta) instead of the entity graph.
			var beforeVendorId = inv.VendorId;
			var beforeInvoiceDate = inv.InvoiceDate;
			var beforeCurrencyId = inv.CurrencyId;
			var beforeExchangeRate = inv.ExchangeRate;
			var beforeProjectId = inv.ProjectId;
			var beforeNotes = inv.Notes;
			var beforeStatus = inv.Status;
			var beforeGrandTotal = inv.GrandTotal;
			var beforeLineSignature = LineSignature(inv.Lines);

			var vatIn = await AccIdAsync(companyId, "110401");
			var functional = await _currency.GetFunctionalCurrencyIdAsync(companyId, null);
			var cur = currencyId ?? functional;
			decimal rate;
			if (cur == functional) rate = 1m;
			else if (exchangeRate.HasValue && exchangeRate.Value > 0) rate = exchangeRate.Value;
			else { var (_, r) = await _currency.ToBaseAsync(1m, cur, functional, date, "Buy"); rate = r; }
			// HM-2 (3-ج): same as create — document Rd, base Rf; balance by construction (Σ Dr = GrandTotalBase = 2101). Reverse+repost
			// use the SAME rate resolution, so a KWD edit leaves no artifact in 2101 or stock_gl.
			int __ddp = await _rounding.DecimalsAsync(companyId, cur);
			int __fdp = await _rounding.DecimalsAsync(companyId, null);
			decimal Rd(decimal v) => Math.Round(v, __ddp, MidpointRounding.AwayFromZero);
			decimal Rf(decimal v) => Math.Round(v, __fdp, MidpointRounding.AwayFromZero);
			decimal ToBase(decimal foreignAmt) => Rf(foreignAmt * rate);

			// HM-1-أ ب-3: ONE ambient transaction wraps the whole reverse+repost so an edit is all-or-nothing.
			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);
			// (1) TAKE THIS INVOICE'S STOCK CONTRIBUTION BACK TO ZERO before re-receiving.
			//
			// WHAT WAS HERE, AND WHY IT CORRUPTED STOCK. This selected every movement with
			// SourceType "PurchaseInvoice" for the invoice and reversed each one. The problem is
			// that step (6) writes the RE-RECEIPT with that same SourceType - correctly, it is a
			// receipt for this invoice - so each edit left behind one more row for the NEXT edit to
			// reverse again. The second edit reversed two receipts, the third three, and the
			// quantity ran away:
			//
			//     post +5 | edit −5 +5 | edit −5 −5 +9 | edit −5 −5 −9 +9 | edit −5 −5 −9 −9 +5
			//
			// Measured on a real invoice: +33 received, −62 reversed, a net of −29 where the
			// invoice says +5. Silent, and it moves inventory, not just a report.
			//
			// THE INVARIANT, NOT THE HISTORY. What has to be true after this step is that the
			// invoice accounts for no stock at all; then (6) receives the new lines and the
			// invoice accounts for exactly them. So the quantity to post is the NET of everything
			// this invoice has ever moved - receipts and the reversals of earlier edits together -
			// per item and warehouse. Reversing rows one by one can only be correct while no row
			// has ever been reversed before; netting is correct on the first edit and every one
			// after it, and it repairs an invoice a previous edit already skewed.
			var outstanding = await OutstandingStockAsync(companyId, invoiceId);

			foreach (var o in outstanding)
			{
				// Qty > 0 is the ordinary case: this invoice is still holding stock, take it out.
				// Qty < 0 means an earlier edit removed more than it ever put in - the defect above.
				// Putting that back is not a new decision; it is the same invariant, and without it
				// the first edit after the fix would leave the skew in place forever.
				bool putBack = o.Qty < 0;
				var amount = Math.Abs(o.Qty);
				var (rok, rerr, _) = await _stock.PostMovementAsync(companyId, new MovementRequest {
					Date = date, ItemId = o.ItemId, WarehouseId = o.WarehouseId,
					Direction = (short)(putBack ? 1 : -1),
					Qty = amount, UoMId = null,
					UnitCostInBase = putBack ? o.Cost : (decimal?)null,
					OutCostOverride = putBack ? (decimal?)null : o.Cost,
					PostToGl = false,
					SourceType = "PurchaseInvoiceEdit", SourceId = invoiceId,
					Notes = putBack
						? $"Correction of the stock skew left by an earlier edit of invoice {inv.InvoiceNo}"
						: $"Reversal of the receipt for the edit of invoice {inv.InvoiceNo}"
				}, userId?.ToString());
				if (!rok) return (false, rerr ?? "Could not reverse the stock receipt", null);
			}
			// (2) reverse the original GL entry (mirror; inventory/expense + VAT + AP all back out at the original amounts)
			if (inv.JournalEntryId.HasValue)
			{
				var (rjok, rjerr, _) = await _journals.ReverseAsync(inv.JournalEntryId.Value, userId, $"Edit of invoice {inv.InvoiceNo}");
				if (!rjok) return (false, rjerr ?? "Could not reverse the invoice entry", null);
			}

			// (3) drop old lines
			_context.PurchaseInvoiceLines.RemoveRange(inv.Lines);
			inv.Lines.Clear();

			// (4) recompute + update the invoice row (keep ID + InvoiceNo)
			var ln = 1; decimal sub = 0, tax = 0;
			foreach (var l in lines)
			{
				var lineTotal = Rd(l.Qty * l.UnitPrice - l.DiscountAmount);   // document
				var lineTax = Rd(lineTotal * l.TaxRate / 100m);
				sub += lineTotal; tax += lineTax;
				var acct = l.ExpenseAccountId;
				if (l.ItemId != null)
				{
					var invAcc = await _context.Items.AsNoTracking().Where(i => i.ID == l.ItemId && i.CompanyID == companyId)
						.Join(_context.ItemCategories, i => i.ItemCategoryId, c => c.ID, (i, c) => c.InventoryAccountId).FirstOrDefaultAsync();
					if (invAcc != null) acct = invAcc.Value;
				}
				// NO ACCOUNT RESOLVED => REFUSE HERE, naming what to configure. ExpenseAccountId is 0 by
				// design on the not-yet-received path and the category's inventory account is meant to
				// supply it; that column is nullable, so a category left unset sent a literal 0 into the
				// journal, which failed with "Account 0 does not exist in this company" - an id the user
				// cannot act on, raised far from the missing setting.
				//
				// Refusing beats falling back to a default account: a purchase posted silently to the
				// wrong account costs more to find than an invoice that would not save.
				if (acct <= 0)
				{
					var __am = l.ItemId == null ? null : await _context.Items.AsNoTracking()
						.Where(i => i.ID == l.ItemId && i.CompanyID == companyId)
						.Join(_context.ItemCategories, i => i.ItemCategoryId, c => c.ID,
							(i, c) => new { i.ItemCode, Category = c.Name })
						.FirstOrDefaultAsync();
					var __subj = __am != null
						? Say("item ({0}) in category ({1})", __am.ItemCode, __am.Category)
						: (string.IsNullOrWhiteSpace(l.ItemDescription) ? Say("a line on this invoice") : Say("line ({0})", l.ItemDescription));
					return (false, Say("No account could be determined for {0} - set the inventory account on that item category, or choose an expense account on the line", __subj), null);
				}
				inv.Lines.Add(new PurchaseInvoiceLine { LineNo = ln++, ItemDescription = l.ItemDescription, Qty = l.Qty, UnitPrice = l.UnitPrice, DiscountAmount = l.DiscountAmount, TaxRate = l.TaxRate, ExpenseAccountId = acct, CostCenterId = l.CostCenterId, ItemId = l.ItemId, WarehouseId = l.WarehouseId, BinLocationId = l.BinLocationId, LineTotal = lineTotal });
			}
			decimal subBase = inv.Lines.Sum(l => ToBase(l.LineTotal));
			decimal taxBase = inv.Lines.Sum(l => ToBase(Rd(l.LineTotal * l.TaxRate / 100m)));
			inv.VendorId = vendorId; inv.InvoiceDate = date.Date; inv.Notes = notes; inv.CurrencyId = cur; inv.ExchangeRate = rate; inv.ProjectId = projectId;
			if (setBranch) inv.BranchId = branchId;
			inv.SubTotal = Rd(sub); inv.TaxTotal = Rd(tax); inv.GrandTotal = Rd(sub + tax);   // document totals
			inv.SubTotalBase = subBase; inv.TaxTotalBase = taxBase; inv.GrandTotalBase = subBase + taxBase;   // Σ Dr = 2101 by construction
			await _context.SaveChangesAsync();

			// (5) new GL entry
			var jlines = new List<JournalLineInput>();
			foreach (var l in inv.Lines)
				jlines.Add(new JournalLineInput { AccountId = l.ExpenseAccountId, Debit = ToBase(l.LineTotal), Credit = 0, CostCenterId = l.CostCenterId, ProjectId = projectId, Description = l.ItemDescription });
			if (taxBase > 0 && vatIn != null)
				jlines.Add(new JournalLineInput { AccountId = vatIn.Value, Debit = taxBase, Credit = 0, ProjectId = projectId, Description = "Input VAT" });
			jlines.Add(new JournalLineInput { AccountId = ven.ControlAccountId, Debit = 0, Credit = inv.GrandTotalBase.Value, ProjectId = projectId, Description = $"Purchase invoice {inv.InvoiceNo} (edited)" });
			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = date, JournalType = "Auto", SourceType = "PurchaseInvoice", SourceId = inv.ID, CurrencyId = cur, BranchId = inv.BranchId,
				Description = $"فاتورة شراء {inv.InvoiceNo} (معدّلة) - {ven.Name}", DescriptionEn = $"Purchase invoice {inv.InvoiceNo} (edited)", Lines = jlines,
			}, userId);
			if (!ok) return (false, err, null);
			inv.JournalEntryId = entry!.ID;
			await _context.SaveChangesAsync();

			// (6) re-receive stock — Stockable only, deterministic order, results CHECKED
			var recItemIds = inv.Lines.Where(x => x.ItemId != null).Select(x => x.ItemId!.Value).Distinct().ToList();
			var recItemTypes = await _context.Items.AsNoTracking().Where(i => recItemIds.Contains(i.ID)).ToDictionaryAsync(i => i.ID, i => i.ItemType);
			foreach (var l in inv.Lines.Where(x => x.ItemId != null && x.WarehouseId != null && x.Qty > 0).OrderBy(x => x.ItemId).ThenBy(x => x.WarehouseId))
			{
				if (!CrossBuy.Models.Context.Inventory.ItemTypes.RequiresStock(recItemTypes.GetValueOrDefault(l.ItemId!.Value))) continue;
				var unitCost = Rf(ToBase(l.LineTotal) / l.Qty);   // FUNCTIONAL base cost
				var (sok, serr, _) = await _stock.PostMovementAsync(companyId, new MovementRequest
				{
					Date = date, ItemId = l.ItemId!.Value, WarehouseId = l.WarehouseId!.Value, Direction = 1,
					// What the line said, or nothing - StockService resolves the item’s default when it is null.
					BinLocationId = l.BinLocationId,
					Qty = l.Qty, UnitCostInBase = unitCost, SourceType = "PurchaseInvoice", SourceId = inv.ID, SourceLineId = l.ID,
					PostToGl = false, Notes = $"Receipt for purchase invoice {inv.InvoiceNo} (edited)"
				}, userId?.ToString());
				if (!sok) return (false, serr ?? "Could not receive the stock", null);
			}

			// Platform Kernel (ADR-001): the durable fact, inside this transaction and before the commit.
			// Field NAMES only. No DedupKey — an invoice may legitimately be edited more than once.
			var changedFields = new List<string>();
			if (beforeVendorId != inv.VendorId) changedFields.Add(nameof(inv.VendorId));
			if (beforeInvoiceDate != inv.InvoiceDate) changedFields.Add(nameof(inv.InvoiceDate));
			if (beforeCurrencyId != inv.CurrencyId) changedFields.Add(nameof(inv.CurrencyId));
			if (beforeExchangeRate != inv.ExchangeRate) changedFields.Add(nameof(inv.ExchangeRate));
			if (beforeProjectId != inv.ProjectId) changedFields.Add(nameof(inv.ProjectId));
			if (beforeNotes != inv.Notes) changedFields.Add(nameof(inv.Notes));
			if (beforeLineSignature != LineSignature(inv.Lines)) changedFields.Add(nameof(inv.Lines));
			if (beforeGrandTotal != inv.GrandTotal) changedFields.Add(nameof(inv.GrandTotal));

			await _events.RecordAsync(new BusinessEventRecord
			{
				EntityCode = CrossBuy.BL.Platform.EntityRegistry.PurchaseInvoice,
				EntityId = inv.ID,
				EventType = CrossBuy.BL.Platform.PurchaseInvoiceEvents.Updated,
				PayloadVersion = PurchaseInvoiceEventPayload.Version,
				Visibility = BusinessEventVisibility.Internal,
				Payload = new PurchaseInvoiceEventPayload
				{
					InvoiceNumber = inv.InvoiceNo,
					SupplierId = inv.VendorId,
					SupplierName = ven.Name,
					InvoiceDate = inv.InvoiceDate,
					ChangedFields = changedFields.Count > 0 ? changedFields.ToArray() : null,
					OldStatus = beforeStatus,
					NewStatus = inv.Status,
					TotalBefore = beforeGrandTotal,
					TotalAfter = inv.GrandTotal,
				},
			});

			await tx.CommitAsync();
			return (true, null, inv);
		}

		// Platform Kernel: a stable fingerprint of the invoice lines, used only to decide whether "Lines"
		// belongs in an edit's changed-field list. Never stored in the event payload.
		private static string LineSignature(IEnumerable<PurchaseInvoiceLine> lines) => string.Join("|",
			lines.OrderBy(l => l.LineNo)
				 .Select(l => $"{l.ItemId}:{l.ItemDescription}:{l.Qty}:{l.UnitPrice}:{l.DiscountAmount}:{l.TaxRate}:{l.WarehouseId}:{l.BinLocationId}"));

		// ---------------- P3-3b: Purchase returns / debit notes ----------------
		public async Task<List<PurchaseReturn>> GetPurchaseReturnsAsync(int companyId) =>
			await _context.PurchaseReturns.AsNoTracking().Where(r => r.CompanyID == companyId).OrderByDescending(r => r.ID).ToListAsync();

		public async Task<PurchaseReturn?> GetPurchaseReturnAsync(int companyId, int id) =>
			await _context.PurchaseReturns.AsNoTracking().Include(r => r.Lines).FirstOrDefaultAsync(r => r.ID == id && r.CompanyID == companyId);

		// Gaps §13 0.2: a return against an invoice never takes more than is left of it, nor an item it never had, nor another
		// supplier's invoice. WHICH COST it leaves at is the company's choice (AccountingSettings.PurchaseReturnCostBasis):
		// the moving average (default, the behaviour before the setting) or that invoice's own cost. Per item: the functional
		// cost per base unit the invoice received the goods at
		// (its lines' LineTotal — net of discount, excl. tax — × the invoice's own rate, exactly as the receipt valued them),
		// and the quantity still returnable (invoiced − returned by the other POSTED returns against it).
		// Null invoice ⇒ null basis: the caller gave no invoice (a programmatic disposal) and the old average-cost path stands.
		private async Task<(string? error, Dictionary<int, (decimal unitCost, decimal left)>? basis)> ReturnBasisAsync(
			int companyId, int vendorId, int? invoiceId, int? excludeReturnId, List<PurchaseLineInput> itemLines)
		{
			if (invoiceId is not int id) return (null, null);
			var inv = await _context.PurchaseInvoices.AsNoTracking().Include(i => i.Lines).FirstOrDefaultAsync(i => i.ID == id && i.CompanyID == companyId);
			if (inv == null) return ("The original invoice was not found", null);
			if (inv.VendorId != vendorId) return ("The original invoice belongs to another supplier", null);
			if (inv.Status != "Posted") return ("The original invoice is not posted", null);
			var fdp = await _rounding.DecimalsAsync(companyId, null);
			decimal Rf(decimal v) => Math.Round(v, fdp, MidpointRounding.AwayFromZero);
			var rate = inv.ExchangeRate is decimal r && r > 0 ? r : 1m;
			int? invId = id; int excl = excludeReturnId ?? 0;
			var otherReturns = _context.PurchaseReturns.AsNoTracking()
				.Where(pr => pr.CompanyID == companyId && pr.OriginalInvoiceId == invId && pr.Status == "Posted" && pr.ID != excl).Select(pr => pr.ID);
			var returned = (await _context.PurchaseReturnLines.AsNoTracking().Where(rl => otherReturns.Contains(rl.PurchaseReturnId))
				.Select(rl => new { rl.ItemId, rl.Qty }).ToListAsync())
				.GroupBy(x => x.ItemId).ToDictionary(g => g.Key, g => g.Sum(x => x.Qty));
			var basis = new Dictionary<int, (decimal unitCost, decimal left)>();
			foreach (var g in inv.Lines.Where(l => l.ItemId != null && l.Qty > 0).GroupBy(l => l.ItemId!.Value))
			{
				var qty = g.Sum(l => l.Qty);
				// each line's unit cost exactly as the receipt stamped it (Rf(base / qty)), weighted by quantity across lines
				basis[g.Key] = (g.Sum(l => Rf(Rf(l.LineTotal * rate) / l.Qty) * l.Qty) / qty, qty - returned.GetValueOrDefault(g.Key));
			}
			foreach (var want in itemLines.GroupBy(l => l.ItemId!.Value))
			{
				if (!basis.TryGetValue(want.Key, out var b)) return ("An item on the return is not on the original invoice", null);
				if (want.Sum(l => l.Qty) > b.left) return ("The returned quantity is more than what is left of the original invoice", null);
			}
			return (null, basis);
		}

		// The company's return-cost policy (§13 0.2). Read once per return; a change applies to the next return only.
		private async Task<bool> ReturnsAtInvoiceCostAsync(int companyId) =>
			await _context.AccountingSettings.AsNoTracking().Where(s => s.CompanyID == companyId)
				.Select(s => s.PurchaseReturnCostBasis).FirstOrDefaultAsync() == Models.Context.Accounting.AccountingSettings.ReturnCostInvoice;

		// Lines must reference items+warehouse. Valued at the moving average, or - when the company chose it - at the original
		// invoice's cost (§13 0.2; a FIFO item still leaves at its layer cost, §13 0.5). Stock-out posts Dr GRNI/Cr Inventory;
		// the debit note posts Dr AP / Cr GRNI / Cr VAT-input → GRNI nets to zero.
		public async Task<(bool ok, string? error, PurchaseReturn? ret)> CreatePurchaseReturnAsync(
			int companyId, int vendorId, int? originalInvoiceId, DateTime date, List<PurchaseLineInput> lines, string? notes, int? userId)
		{
			var ven = await _context.Vendors.FirstOrDefaultAsync(v => v.ID == vendorId && v.CompanyID == companyId);
			if (ven == null) return (false, "Supplier not found", null);
			var itemLines = (lines ?? new()).Where(l => l.ItemId != null && l.WarehouseId != null && l.Qty > 0).ToList();
			if (itemLines.Count == 0) return (false, "The return must contain at least one item line (with a warehouse)", null);
			// §13 0.2: ONE transaction — a refusal anywhere (stock, cap, journal) leaves no return, no movement and no entry behind.
			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);
			var (berr, basis) = await ReturnBasisAsync(companyId, vendorId, originalInvoiceId, null, itemLines);
			if (berr != null) return (false, berr, null);
			var atInvoiceCost = await ReturnsAtInvoiceCostAsync(companyId);
			var returnBranchId = await InvoiceBranchAsync(companyId, originalInvoiceId);   // item 17b: a return carries its invoice's branch
			var grniAcc = await AccIdAsync(companyId, "210203");
			var vatIn = await AccIdAsync(companyId, "110401");
			if (grniAcc == null) return (false, "The invoices-not-received account (210203) does not exist", null);
			// HM-2: a purchase return is valued at the item's STORED COST (functional — from mv.TotalCost via StockService), NOT the
			// document/purchase amount (that would be HM-D16 territory). So all values are functional ⇒ round to the functional dp (Rf).
			int __fdp = await _rounding.DecimalsAsync(companyId, null);
			decimal Rf(decimal v) => Math.Round(v, __fdp, MidpointRounding.AwayFromZero);

			var ret = new PurchaseReturn { CompanyID = companyId, VendorId = vendorId, OriginalInvoiceId = originalInvoiceId, ReturnDate = date.Date, WarehouseId = itemLines[0].WarehouseId, Status = "Posted", Notes = notes, CreatedAt = DateTime.UtcNow };
			_context.PurchaseReturns.Add(ret);
			await _context.SaveChangesAsync();
			ret.ReturnNo = $"DN-{date:yyyy}-{ret.ID:D5}";

			int ln = 1; decimal costTotal = 0, vatTotal = 0;
			foreach (var l in itemLines)
			{
				// stock-OUT at cost → Dr GRNI / Cr Inventory (via the "PurchaseReturn" GL mapping)
				var (sok, serr, mv) = await _stock.PostMovementAsync(companyId, new MovementRequest
				{
					Date = date, ItemId = l.ItemId!.Value, WarehouseId = l.WarehouseId!.Value, Direction = -1,
					Qty = l.Qty, SourceType = "PurchaseReturn", SourceId = ret.ID, PostToGl = true, BranchId = returnBranchId, Notes = $"Purchase return {ret.ReturnNo}",
					OutCostOverride = atInvoiceCost ? basis?[l.ItemId.Value].unitCost : null,
				}, userId?.ToString());
				if (!sok || mv == null) return (false, serr ?? "Could not issue the goods out of stock", null);   // tx rolls the return back
				var lineCost = Rf(mv.TotalCost);
				var lineVat = Rf(lineCost * l.TaxRate / 100m);
				costTotal += lineCost; vatTotal += lineVat;
				var item = await _context.Items.AsNoTracking().FirstOrDefaultAsync(i => i.ID == l.ItemId.Value);
				_context.PurchaseReturnLines.Add(new PurchaseReturnLine { PurchaseReturnId = ret.ID, LineNo = ln++, ItemId = l.ItemId.Value, ItemDescription = string.IsNullOrWhiteSpace(l.ItemDescription) ? (item?.Name ?? "") : l.ItemDescription, Qty = l.Qty, WarehouseId = l.WarehouseId.Value, TaxRate = l.TaxRate, UnitCost = l.Qty > 0 ? Rf(lineCost / l.Qty) : 0, LineTotal = lineCost });
			}
			ret.SubTotal = Rf(costTotal); ret.TaxTotal = Rf(vatTotal); ret.GrandTotal = Rf(costTotal + vatTotal);
			// functional-cost values ⇒ the base columns equal the document columns; ap_sub uses GrandTotalBase (= the single 2101 line value)
			ret.SubTotalBase = ret.SubTotal; ret.TaxTotalBase = ret.TaxTotal; ret.GrandTotalBase = ret.GrandTotal;
			await _context.SaveChangesAsync();

			// debit-note JE (all functional): Dr AP (grandBase) / Cr GRNI (cost) / Cr VAT-input (vat) — 2101 from the single GrandTotal
			var jlines = new List<JournalLineInput> { new() { AccountId = ven.ControlAccountId, Debit = ret.GrandTotal, Credit = 0, Description = $"إشعار مدين {ret.ReturnNo}", DescriptionEn = $"Debit note {ret.ReturnNo}" } };
			jlines.Add(new JournalLineInput { AccountId = grniAcc.Value, Debit = 0, Credit = Rf(costTotal), Description = "عكس استلام (GRNI)", DescriptionEn = "GRNI reversal" });
			if (vatTotal > 0 && vatIn != null)
				jlines.Add(new JournalLineInput { AccountId = vatIn.Value, Debit = 0, Credit = Rf(vatTotal), Description = "عكس ض.ق.م مدخلات", DescriptionEn = "Input VAT reversal" });
			else if (vatTotal > 0) { jlines[0].Debit = Rf(costTotal); ret.TaxTotal = 0; ret.GrandTotal = Rf(costTotal); ret.GrandTotalBase = ret.GrandTotal; await _context.SaveChangesAsync(); }

			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = date, JournalType = "Auto", SourceType = "PurchaseReturn", SourceId = ret.ID, BranchId = returnBranchId,
				Description = $"إشعار مدين {ret.ReturnNo} - {ven.Name}", DescriptionEn = $"Debit note {ret.ReturnNo}", Lines = jlines,
			}, userId);
			if (!ok) return (false, err, null);   // JE refused → the tx takes the stock movement and the return back with it
			ret.JournalEntryId = entry!.ID;
			await _context.SaveChangesAsync();
			// Platform Kernel: this writer has no transaction of its own, so the fact gets one (or joins the caller's).
			await using (var etx = await ScopedTx.BeginOrJoinAsync(_context))
			{
				await _events.RecordAsync(new CrossBuy.Models.Platform.BusinessEventRecord
				{
					EntityCode = CrossBuy.BL.Platform.EntityRegistry.PurchaseReturn,
					EntityId = ret.ID,
					EventType = CrossBuy.BL.Platform.PurchaseReturnEvents.Created,
					PayloadVersion = CrossBuy.Models.Platform.ReturnDocEventPayload.Version,
					Visibility = CrossBuy.Models.Platform.BusinessEventVisibility.Internal,
					DedupKey = $"PurchaseReturn.Created:{ret.ID}:{entry.ID}",
					Payload = new CrossBuy.Models.Platform.ReturnDocEventPayload
					{
						ReturnNo = ret.ReturnNo, Total = ret.GrandTotal, PartyName = ven.Name,
						AgainstInvoiceNo = ret.OriginalInvoiceId == null ? null : await _context.PurchaseInvoices.AsNoTracking().Where(i => i.ID == ret.OriginalInvoiceId && i.CompanyID == companyId).Select(i => i.InvoiceNo).FirstOrDefaultAsync(),
						JournalNumber = entry.EntryNo,
					},
				});
				await etx.CommitAsync();
			}
			await tx.CommitAsync();
			return (true, null, ret);
		}

		// P3: EDIT a posted purchase return — reverse the original postings (stock subledger at exact cost + all GL via mirror entries), then re-post on the same row/number.
		public async Task<(bool ok, string? error, PurchaseReturn? ret)> EditPurchaseReturnAsync(
			int companyId, int returnId, int vendorId, int? originalInvoiceId, DateTime date, List<PurchaseLineInput> lines, string? notes, int? userId)
		{
			var ret = await _context.PurchaseReturns.Include(r => r.Lines).FirstOrDefaultAsync(r => r.ID == returnId && r.CompanyID == companyId);
			if (ret == null) return (false, "Return not found", null);
			if (ret.Status != "Posted") return (false, "A return that is not posted cannot be edited", null);
			var ven = await _context.Vendors.FirstOrDefaultAsync(v => v.ID == vendorId && v.CompanyID == companyId);
			if (ven == null) return (false, "Supplier not found", null);
			var itemLines = (lines ?? new()).Where(l => l.ItemId != null && l.WarehouseId != null && l.Qty > 0).ToList();
			if (itemLines.Count == 0) return (false, "The return must contain at least one item line (with a warehouse)", null);
			// §13 0.2: the edited return is held to the same invoice rules; its own old lines do not count against the cap.
			var (berr, basis) = await ReturnBasisAsync(companyId, vendorId, originalInvoiceId, returnId, itemLines);
			if (berr != null) return (false, berr, null);
			var atInvoiceCost = await ReturnsAtInvoiceCostAsync(companyId);
			var returnBranchId = await InvoiceBranchAsync(companyId, originalInvoiceId);   // item 17b: a return carries its invoice's branch
			var grniAcc = await AccIdAsync(companyId, "210203");
			var vatIn = await AccIdAsync(companyId, "110401");
			if (grniAcc == null) return (false, "The invoices-not-received account (210203) does not exist", null);
			int __fdp = await _rounding.DecimalsAsync(companyId, null);   // HM-2: functional-cost values
			decimal Rf(decimal v) => Math.Round(v, __fdp, MidpointRounding.AwayFromZero);

			// HM-1-أ ب-3: ONE ambient transaction wraps the whole reverse+repost so an edit is all-or-nothing.
			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);
			// (1) reverse original stock (goods had gone OUT → bring them back IN at the exact cost; GL reversed via the movement's own entry)
			var moves = await _context.StockMovements.AsNoTracking()
				.Where(m => m.CompanyID == companyId && m.SourceType == "PurchaseReturn" && m.SourceId == returnId && m.Direction == -1)
				.OrderBy(m => m.ItemId).ThenBy(m => m.WarehouseId).ToListAsync();
			foreach (var m in moves)
			{
				var (rok, rerr, _) = await _stock.PostMovementAsync(companyId, new MovementRequest {
					Date = date, ItemId = m.ItemId, WarehouseId = m.WarehouseId, Direction = 1,
					Qty = m.QtyBase, UnitCostInBase = m.UnitCost, PostToGl = false,
					SourceType = "PurchaseReturnEdit", SourceId = returnId, Notes = $"Reversal of return {ret.ReturnNo}"
				}, userId?.ToString());
				if (!rok) return (false, rerr ?? "Could not reverse the return's stock", null);
				if (m.JournalEntryId.HasValue) { var (jr, je, _) = await _journals.ReverseAsync(m.JournalEntryId.Value, userId, $"Edit of return {ret.ReturnNo}"); if (!jr) return (false, je ?? "Could not reverse the inventory entry", null); }
			}
			// (2) reverse the debit-note GL
			if (ret.JournalEntryId.HasValue) { var (jr2, je2, _) = await _journals.ReverseAsync(ret.JournalEntryId.Value, userId, $"Edit of return {ret.ReturnNo}"); if (!jr2) return (false, je2 ?? "Could not reverse the credit-note entry", null); }

			// (3) drop old lines
			_context.PurchaseReturnLines.RemoveRange(ret.Lines); ret.Lines.Clear();
			ret.VendorId = vendorId; ret.OriginalInvoiceId = originalInvoiceId; ret.ReturnDate = date.Date; ret.Notes = notes; ret.WarehouseId = itemLines[0].WarehouseId;
			await _context.SaveChangesAsync();

			// (4) re-post: stock OUT at cost (Dr GRNI / Cr Inventory) → build the value from the actual moving-avg cost
			int ln = 1; decimal costTotal = 0, vatTotal = 0;
			foreach (var l in itemLines)
			{
				var (sok, serr, mv) = await _stock.PostMovementAsync(companyId, new MovementRequest
				{
					Date = date, ItemId = l.ItemId!.Value, WarehouseId = l.WarehouseId!.Value, Direction = -1,
					Qty = l.Qty, SourceType = "PurchaseReturn", SourceId = ret.ID, PostToGl = true, BranchId = returnBranchId, Notes = $"Purchase return {ret.ReturnNo} (edited)",
					OutCostOverride = atInvoiceCost ? basis?[l.ItemId.Value].unitCost : null,
				}, userId?.ToString());
				if (!sok || mv == null) return (false, serr ?? "Could not issue the goods out of stock", null);
				var lineCost = Rf(mv.TotalCost); var lineVat = Rf(lineCost * l.TaxRate / 100m);
				costTotal += lineCost; vatTotal += lineVat;
				var item = await _context.Items.AsNoTracking().FirstOrDefaultAsync(i => i.ID == l.ItemId.Value);
				_context.PurchaseReturnLines.Add(new PurchaseReturnLine { PurchaseReturnId = ret.ID, LineNo = ln++, ItemId = l.ItemId.Value, ItemDescription = string.IsNullOrWhiteSpace(l.ItemDescription) ? (item?.Name ?? "") : l.ItemDescription, Qty = l.Qty, WarehouseId = l.WarehouseId.Value, TaxRate = l.TaxRate, UnitCost = l.Qty > 0 ? Rf(lineCost / l.Qty) : 0, LineTotal = lineCost });
			}
			ret.SubTotal = Rf(costTotal); ret.TaxTotal = Rf(vatTotal); ret.GrandTotal = Rf(costTotal + vatTotal);
			ret.SubTotalBase = ret.SubTotal; ret.TaxTotalBase = ret.TaxTotal; ret.GrandTotalBase = ret.GrandTotal;
			await _context.SaveChangesAsync();

			// (5) new debit-note JE (all functional): Dr AP (single GrandTotal) / Cr GRNI / Cr VAT-input
			var jlines = new List<JournalLineInput> { new() { AccountId = ven.ControlAccountId, Debit = ret.GrandTotal, Credit = 0, Description = $"إشعار مدين {ret.ReturnNo} (معدّل)", DescriptionEn = $"Debit note {ret.ReturnNo} (edited)" } };
			jlines.Add(new JournalLineInput { AccountId = grniAcc.Value, Debit = 0, Credit = Rf(costTotal), Description = "عكس استلام (GRNI)", DescriptionEn = "GRNI reversal" });
			if (vatTotal > 0 && vatIn != null)
				jlines.Add(new JournalLineInput { AccountId = vatIn.Value, Debit = 0, Credit = Rf(vatTotal), Description = "عكس ض.ق.م مدخلات", DescriptionEn = "Input VAT reversal" });
			else if (vatTotal > 0) { jlines[0].Debit = Rf(costTotal); ret.TaxTotal = 0; ret.GrandTotal = Rf(costTotal); ret.GrandTotalBase = ret.GrandTotal; await _context.SaveChangesAsync(); }
			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = date, JournalType = "Auto", SourceType = "PurchaseReturn", SourceId = ret.ID, BranchId = returnBranchId,
				Description = $"إشعار مدين {ret.ReturnNo} (معدّل) - {ven.Name}", DescriptionEn = $"Debit note {ret.ReturnNo} (edited)", Lines = jlines,
			}, userId);
			if (!ok) return (false, err, null);
			ret.JournalEntryId = entry!.ID;
			await _context.SaveChangesAsync();
			await using (var etx = await ScopedTx.BeginOrJoinAsync(_context))
			{
				await _events.RecordAsync(new CrossBuy.Models.Platform.BusinessEventRecord
				{
					EntityCode = CrossBuy.BL.Platform.EntityRegistry.PurchaseReturn,
					EntityId = ret.ID,
					EventType = CrossBuy.BL.Platform.PurchaseReturnEvents.Updated,
					PayloadVersion = CrossBuy.Models.Platform.ReturnDocEventPayload.Version,
					Visibility = CrossBuy.Models.Platform.BusinessEventVisibility.Internal,
					DedupKey = $"PurchaseReturn.Updated:{ret.ID}:{entry.ID}",
					Payload = new CrossBuy.Models.Platform.ReturnDocEventPayload
					{
						ReturnNo = ret.ReturnNo, Total = ret.GrandTotal, PartyName = ven.Name,
						AgainstInvoiceNo = ret.OriginalInvoiceId == null ? null : await _context.PurchaseInvoices.AsNoTracking().Where(i => i.ID == ret.OriginalInvoiceId && i.CompanyID == companyId).Select(i => i.InvoiceNo).FirstOrDefaultAsync(),
						JournalNumber = entry.EntryNo,
					},
				});
				await etx.CommitAsync();
			}
			await tx.CommitAsync();
			return (true, null, ret);
		}

		// projectId (optional, P6-ج): tags the payment's JE lines — used by subcontractor retention (cashAccountId=2105) to route
		// the withheld amount as a ProjectId-tagged settlement (Dr AP / Cr 2105). null = default behaviour.
		public Task<(bool ok, string? error)> CreatePaymentAsync(int companyId, int vendorId, DateTime date, decimal amount, string method, int cashAccountId, string? notes, int? userId, decimal whtRate = 0, int? currencyId = null, decimal? exchangeRate = null, int? projectId = null)
			=> CreatePaymentAsync(companyId, vendorId, date, amount, method, cashAccountId, notes, userId, whtRate, currencyId, exchangeRate, projectId, null);

		public async Task<(bool ok, string? error)> CreatePaymentAsync(int companyId, int vendorId, DateTime date, decimal amount, string method, int cashAccountId, string? notes, int? userId, decimal whtRate, int? currencyId, decimal? exchangeRate, int? projectId, int? branchId)
		{
			var ven = await _context.Vendors.FirstOrDefaultAsync(v => v.ID == vendorId && v.CompanyID == companyId);
			if (ven == null) return (false, "Supplier not found");
			if (await DocumentBranch.RefusalAsync(_context, companyId, branchId) is string branchRefusal) return (false, branchRefusal);
			if (amount <= 0) return (false, "The amount must be greater than zero");
			if (whtRate < 0 || whtRate > 100) return (false, "Invalid withholding and collection rate");
			// HM-1-أ (هـ): payment row + its JE + the JournalEntryId back-ref must be ATOMIC (own-or-join) — closes the standalone 2-commit gap.
			await using var tx = await ScopedTx.BeginOrJoinAsync(_context);

			// Multi-Currency (1-5): `amount` is the gross liability settled in `cur`. FIFO-allocate to open same-currency
			// purchase invoices, clearing AP at each invoice's rate → rate diff vs the payment rate is realized FX.
			var functional = await _currency.GetFunctionalCurrencyIdAsync(companyId, null);
			var cur = currencyId ?? functional;
			decimal rate;
			if (cur == functional) rate = 1m;
			else if (exchangeRate.HasValue && exchangeRate.Value > 0) rate = exchangeRate.Value;
			else { var (_, r) = await _currency.ToBaseAsync(1m, cur, functional, date, "Buy"); rate = r; }
			// HM-2: document amounts round to document dp (Rd); base to functional (Rf). Like the receipt, the payment JE has no eligible
			// P&L line (cash/AP/WHT/FX all forbidden), so it balances by construction — fxNet absorbs the conversion sub-unit as realized FX.
			int __ddp = await _rounding.DecimalsAsync(companyId, cur);
			int __fdp = await _rounding.DecimalsAsync(companyId, null);
			decimal Rd(decimal v) => Math.Round(v, __ddp, MidpointRounding.AwayFromZero);
			decimal Rf(decimal v) => Math.Round(v, __fdp, MidpointRounding.AwayFromZero);

			// "amount" (gross, foreign) — WHT withheld, net paid in cash (both translated at the payment rate).
			var whtForeign = Rd(amount * whtRate / 100m);
			var netForeign = Rd(amount - whtForeign);
			var whtAcc = whtForeign > 0 ? await AccIdAsync(companyId, "210202") : null;   // Withholding Tax Payable
			if (whtForeign > 0 && whtAcc == null) return (false, "The withholding and collection tax account (210202) does not exist");

			var pay = new Payment { CompanyID = companyId, VendorId = vendorId, PaymentDate = date.Date, Amount = Rd(amount), Method = method, CashAccountId = cashAccountId, Status = "Posted", Notes = notes, CreatedAt = DateTime.UtcNow, CurrencyId = cur, ExchangeRate = rate, BranchId = branchId };
			_context.Payments.Add(pay);
			await _context.SaveChangesAsync();
			pay.PaymentNo = $"PY-{date:yyyy}-{pay.ID:D5}";

			// FIFO allocation to open purchase invoices (same currency) → AP cleared at each invoice's rate
			var openInvoices = await (from i in _context.PurchaseInvoices.AsNoTracking()
									  where i.CompanyID == companyId && i.VendorId == vendorId && i.Status == "Posted" && (i.CurrencyId ?? functional) == cur
									  orderby i.InvoiceDate, i.ID
									  select new { i.ID, i.GrandTotal, i.ExchangeRate, i.InvoiceNo }).ToListAsync();
			var settledByInv = (await _context.PaymentAllocations.AsNoTracking().Where(a => a.CompanyID == companyId)
								.GroupBy(a => a.PurchaseInvoiceId).Select(g => new { Inv = g.Key, F = g.Sum(x => x.ForeignAmount) }).ToListAsync())
								.ToDictionary(x => x.Inv, x => x.F);

			decimal left = Rd(amount), apBaseTotal = 0m;
			var allocs = new List<PaymentAllocation>();
			foreach (var inv in openInvoices)
			{
				if (left <= 0) break;
				var remaining = Rd(inv.GrandTotal - (settledByInv.TryGetValue(inv.ID, out var s) ? s : 0m));   // document
				if (remaining <= 0) continue;
				var take = Math.Min(remaining, left);
				var invRate = (inv.ExchangeRate.HasValue && inv.ExchangeRate.Value > 0) ? inv.ExchangeRate.Value : 1m;
				var apBase = Rf(take * invRate);           // AP cleared at the INVOICE rate (functional) — matches GrandTotalBase
				apBaseTotal += apBase; left = Rd(left - take);
				allocs.Add(new PaymentAllocation { CompanyID = companyId, PaymentId = pay.ID, PurchaseInvoiceId = inv.ID, ForeignAmount = take, InvoiceRate = CurrencyService.RoundRate(invRate), PaymentRate = CurrencyService.RoundRate(rate),   /* §18 0.3: 8 places, as stored */ ApBase = apBase, FxDiff = apBase - Rf(take * rate), CreatedAt = DateTime.UtcNow });
			}
			if (left > 0) apBaseTotal += Rf(left * rate);   // unallocated (advance) → AP at payment rate, no FX

			decimal cashBase = Rf(netForeign * rate);
			decimal whtBase = Rf(whtForeign * rate);
			pay.AmountBase = apBaseTotal;                  // AP cleared = subledger basis (single source → the 2101 JE line)
			decimal fxNet = Rf(apBaseTotal - cashBase - whtBase);   // gain(+) when we settle for less base than the liability

			var lines = new List<JournalLineInput>
			{
				new() { AccountId = ven.ControlAccountId, Debit = apBaseTotal, Credit = 0, Description = "سداد مورد", DescriptionEn = "Vendor settlement", ProjectId = projectId },
				new() { AccountId = cashAccountId, Debit = 0, Credit = cashBase, Description = "دفع نقدي", DescriptionEn = "Cash payment", ProjectId = projectId },
			};
			if (whtBase > 0) lines.Add(new() { AccountId = whtAcc!.Value, Debit = 0, Credit = whtBase, Description = "ضريبة خصم وتحصيل مستحقة", DescriptionEn = "Withholding tax payable", ProjectId = projectId });
			if (fxNet != 0)
			{
				var fxAcc = await AccIdAsync(companyId, fxNet > 0 ? "4902" : "5902");
				if (fxAcc == null) { if (_context.Database.CurrentTransaction == null) { _context.Payments.Remove(pay); await _context.SaveChangesAsync(); } return (false,"The realised exchange-difference account (4902/5902) is not configured"); }
				if (fxNet > 0) lines.Add(new() { AccountId = fxAcc.Value, Debit = 0, Credit = fxNet, Description = "Realised exchange gain", ProjectId = projectId });
				else lines.Add(new() { AccountId = fxAcc.Value, Debit = -fxNet, Credit = 0, Description = "Realised exchange loss", ProjectId = projectId });
			}

			var (ok, err, entry) = await _journals.CreateAndPostAsync(new JournalEntryInput
			{
				CompanyID = companyId, EntryDate = date, JournalType = "Auto", SourceType = "Payment", SourceId = pay.ID, CurrencyId = cur, BranchId = pay.BranchId,
				Description = $"سند دفع {pay.PaymentNo} - {ven.Name}", DescriptionEn = $"Payment {pay.PaymentNo}", Lines = lines,
			}, userId);
			if (!ok) { if (_context.Database.CurrentTransaction == null) { _context.Payments.Remove(pay); await _context.SaveChangesAsync(); } return (false,err); }
			pay.JournalEntryId = entry!.ID;
			if (allocs.Count > 0) _context.PaymentAllocations.AddRange(allocs);
			await _context.SaveChangesAsync();
			// Platform Kernel: the durable fact, inside this transaction and before the commit (no swallow).
			await _events.RecordAsync(new CrossBuy.Models.Platform.BusinessEventRecord
			{
				EntityCode = CrossBuy.BL.Platform.EntityRegistry.Payment,
				EntityId = pay.ID,
				EventType = CrossBuy.BL.Platform.PaymentEvents.Created,
				PayloadVersion = CrossBuy.Models.Platform.MoneyDocEventPayload.Version,
				Visibility = CrossBuy.Models.Platform.BusinessEventVisibility.Internal,
				DedupKey = $"Payment.Created:{pay.ID}",
				Payload = new CrossBuy.Models.Platform.MoneyDocEventPayload
				{
					DocNo = pay.PaymentNo, Amount = pay.Amount, Method = method, PartyName = ven.Name,
					JournalNumber = entry.EntryNo,
				},
			});
			// What it settled: one fact per invoice, so the voucher's history names each one (same moment, same fate).
			var invNo = openInvoices.ToDictionary(i => i.ID, i => i.InvoiceNo);
			foreach (var a in allocs)
				await _events.RecordAsync(new CrossBuy.Models.Platform.BusinessEventRecord
				{
					EntityCode = CrossBuy.BL.Platform.EntityRegistry.Payment,
					EntityId = pay.ID,
					EventType = CrossBuy.BL.Platform.PaymentEvents.Allocated,
					PayloadVersion = CrossBuy.Models.Platform.MoneyDocEventPayload.Version,
					Visibility = CrossBuy.Models.Platform.BusinessEventVisibility.Internal,
					DedupKey = $"Payment.Allocated:{a.ID}",
					Payload = new CrossBuy.Models.Platform.MoneyDocEventPayload
					{
						DocNo = pay.PaymentNo, Amount = a.ForeignAmount, Method = method,
						AppliedToId = a.PurchaseInvoiceId, AppliedToNo = invNo.GetValueOrDefault(a.PurchaseInvoiceId) ?? ("#" + a.PurchaseInvoiceId),
					},
				});
			await tx.CommitAsync();
			return (true, null);
		}

		// Point-in-time, by due date, honouring allocations — the rules are AgingEngine's, shared with receivables.
		public async Task<List<AgingRow>> AgingAsync(int companyId, DateTime asOf)
		{
			var day = asOf.Date;
			// culture-aware party name: English (NameEn) when UI is not Arabic, fall back to Arabic
			var isEn = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ar";
			var vendors = await _context.Vendors.AsNoTracking().Where(v => v.CompanyID == companyId)
				.Select(v => new { v.ID, v.Name, v.NameEn, v.PaymentTermsDays }).ToListAsync();
			var terms = vendors.ToDictionary(v => v.ID, v => v.PaymentTermsDays);
			// Multi-Currency: age in the functional currency (base columns)
			var invoices = await _context.PurchaseInvoices.AsNoTracking()
				.Where(i => i.CompanyID == companyId && i.Status == "Posted" && i.InvoiceDate <= day)
				.Select(i => new { i.ID, i.VendorId, i.InvoiceDate, Amount = i.GrandTotalBase ?? i.GrandTotal }).ToListAsync();
			var payments = await _context.Payments.AsNoTracking()
				.Where(p => p.CompanyID == companyId && p.Status == "Posted" && p.VendorId != null && p.PaymentDate <= day)
				.Select(p => new { p.ID, VendorId = p.VendorId!.Value, p.PaymentDate, p.Amount, Base = p.AmountBase ?? p.Amount }).ToListAsync();
			var paymentIds = payments.Select(p => p.ID).ToList();
			var allocs = await _context.PaymentAllocations.AsNoTracking()
				.Where(a => a.CompanyID == companyId && paymentIds.Contains(a.PaymentId))
				.Select(a => new { a.PaymentId, a.PurchaseInvoiceId, a.ForeignAmount, a.ApBase }).ToListAsync();
			// a posted purchase return is a credit from the vendor exactly like a payment, applied to its own invoice first
			var returns = await _context.PurchaseReturns.AsNoTracking()
				.Where(s => s.CompanyID == companyId && s.Status == "Posted" && s.ReturnDate <= day)
				.Select(s => new { s.VendorId, s.ReturnDate, s.OriginalInvoiceId, Amount = s.GrandTotalBase ?? s.GrandTotal }).ToListAsync();

			var credits = new List<AgingEngine.Credit>();
			foreach (var p in payments)
			{
				var mine = allocs.Where(a => a.PaymentId == p.ID).ToList();
				foreach (var a in mine) credits.Add(new(p.VendorId, p.PaymentDate, a.ApBase, a.PurchaseInvoiceId));
				var foreignLeft = p.Amount - mine.Sum(a => a.ForeignAmount);
				if (foreignLeft > 0 && p.Amount != 0) credits.Add(new(p.VendorId, p.PaymentDate, foreignLeft * (p.Base / p.Amount), null));
			}
			credits.AddRange(returns.Select(s => new AgingEngine.Credit(s.VendorId, s.ReturnDate, s.Amount, s.OriginalInvoiceId)));

			return AgingEngine.Age(
				vendors.Select(v => (v.ID, (isEn && !string.IsNullOrWhiteSpace(v.NameEn)) ? v.NameEn! : v.Name)),
				invoices.Select(i => new AgingEngine.Invoice(i.ID, i.VendorId, i.InvoiceDate, AgingEngine.DueDate(i.InvoiceDate, terms.GetValueOrDefault(i.VendorId)), i.Amount)),
				credits, day);
		}
	}
}
