using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Inventory;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	public class IntegrityCheck
	{
		public string Key { get; set; } = "";
		public string NameAr { get; set; } = "";
		public string NameEn { get; set; } = "";
		public decimal Expected { get; set; }
		public decimal Actual { get; set; }
		public bool Ok { get; set; }
		public string? Note { get; set; }
		public string? Detail { get; set; }       // drill-down URL
		public decimal Diff => Actual - Expected;   // both sides are already rounded at the check's own precision (money: the company's decimals)
	}

	public interface IIntegrityCheckService
	{
		Task<List<IntegrityCheck>> RunAsync(int companyId);
		Task<(IntegrityCheckRun run, List<IntegrityCheck> checks)> RunAndLogAsync(int companyId, string source);
		Task<List<IntegrityCheckRun>> RecentRunsAsync(int companyId, int take = 30);
	}

	public class IntegrityCheckService : IIntegrityCheckService
	{
		private readonly CrossDbContext _db;
		private readonly INotificationService _notify;
		private readonly ICurrencyRounding _rounding;
		public IntegrityCheckService(CrossDbContext db, INotificationService notify, ICurrencyRounding rounding) { _db = db; _notify = notify; _rounding = rounding; }

		// Money is compared at the company's functional decimals (KWD: 3), the number MoneyFormat shows. At a fixed 2, a
		// difference under half a fils vanished from a KWD ledger and every figure grew a false trailing 0. Quantities keep
		// two places, as before.
		public static decimal Money(decimal d, int decimals) => Math.Round(d, decimals, MidpointRounding.AwayFromZero);
		public static bool Agrees(decimal expected, decimal actual, int decimals) => Money(expected, decimals) == Money(actual, decimals);
		private static decimal Q(decimal d) => Math.Round(d, 2);

		// THE SAME LENS THE PRODUCT'S OWN TRIAL BALANCE USES (2026-11-10).
		//
		// This summed EVERY line on the account whatever its entry's status, while every subledger it is
		// compared against filters Status == "Posted". So a DRAFT journal entry touching a control account
		// broke ar_sub, ap_sub, stock_gl or grni with no document anywhere able to explain the difference.
		// GeneralLedgerService.TrialBalanceAsync (line 63) takes Posted OR Reversed, which is the correct
		// accounting treatment: a reversed entry still happened and its mirror cancels it, while a draft
		// has not happened at all. Matching that lens is what makes these checks reconcilable.
		//
		// companyId WAS ACCEPTED AND NEVER USED. accIds is company-filtered upstream so the totals were
		// right, but a method whose whole job is a company-scoped sum must not depend on every caller
		// remembering that - it is the shape that becomes a leak the first time someone passes a wider
		// account list. The join is the same one TrialBalanceAsync writes, deliberately.
		private async Task<decimal> GlNetAsync(int companyId, List<int> accIds)
		{
			if (accIds.Count == 0) return 0;
			return await (from l in _db.JournalEntryLines.AsNoTracking()
			              join e in _db.JournalEntries.AsNoTracking() on l.JournalEntryId equals e.ID
			              where accIds.Contains(l.AccountId) && e.CompanyID == companyId
			                    && (e.Status == "Posted" || e.Status == "Reversed")
			              select (decimal?)(l.Debit - l.Credit)).SumAsync() ?? 0m;
		}
		private async Task<List<int>> AccByCodeAsync(int companyId, params string[] codes) =>
			await _db.Accounts.AsNoTracking().Where(a => a.CompanyID == companyId && codes.Contains(a.Code)).Select(a => a.ID).ToListAsync();

		public async Task<List<IntegrityCheck>> RunAsync(int companyId)
		{
			var res = new List<IntegrityCheck>();
			var dp = await _rounding.DecimalsAsync(companyId, null);
			decimal R(decimal d) => Money(d, dp);

			// ---- 1) stock valuation == inventory GL ----
			var invAccIds = await _db.ItemCategories.AsNoTracking().Where(c => c.CompanyID == companyId && c.InventoryAccountId != null).Select(c => c.InventoryAccountId!.Value).Distinct().ToListAsync();
			decimal stockVal = await _db.StockBalances.AsNoTracking().Where(b => b.CompanyID == companyId).SumAsync(b => (decimal?)b.TotalValue) ?? 0m;
			decimal invGl = await GlNetAsync(companyId, invAccIds);
			res.Add(new IntegrityCheck { Key = "stock_gl", NameAr = "قيمة المخزون تساوي رصيد حساب المخزون في الدفاتر العامة", NameEn = "Stock value equals the inventory account in the general ledger", Expected = R(invGl), Actual = R(stockVal), Ok = R(stockVal) == R(invGl), Detail = "/Inventory/StockBalances" });

			// ---- 2) FIFO cost layers == on-hand qty (FIFO items) ----
			var fifoItems = await _db.Items.AsNoTracking().Where(i => i.CompanyID == companyId && i.CostingMethod == "FIFO").Select(i => i.ID).ToListAsync();
			decimal layerQty = await _db.StockCostLayers.AsNoTracking().Where(l => l.CompanyID == companyId && fifoItems.Contains(l.ItemId)).SumAsync(l => (decimal?)l.QtyRemaining) ?? 0m;
			decimal fifoOnHand = await _db.StockBalances.AsNoTracking().Where(b => b.CompanyID == companyId && fifoItems.Contains(b.ItemId)).SumAsync(b => (decimal?)b.QtyOnHand) ?? 0m;
			res.Add(new IntegrityCheck { Key = "fifo_layers", NameAr = "طبقات تكلفة الأصناف المسعرة بالوارد أولا تساوي رصيد هذه الأصناف", NameEn = "FIFO cost layers add up to the quantity on hand of FIFO items", Expected = Q(fifoOnHand), Actual = Q(layerQty), Ok = Q(layerQty) == Q(fifoOnHand), Detail = "/Inventory/Batches" });

			// ---- 2b) rack balances == warehouse balance, FOR LOCATED ITEMS ONLY ----
			//
			// BinStock is a pure locational split of a quantity that StockBalance already holds, so the
			// two must agree. Nothing guarded that until now, and nothing needed to: no movement in the
			// database carried a location, so BinStock was empty and there was nothing to disagree with.
			// Locations are recorded from this version on, which is exactly when the guard has to exist -
			// a drift invented today would otherwise be discovered as history.
			//
			// SCOPED TO ITEMS THAT HAVE AT LEAST ONE BIN ROW, deliberately. An item holding stock with no
			// bin row at all is not corrupt, it is NOT YET LOCATED - stock received before locations were
			// recorded. Failing on those would make this check red on day one for a reason nobody can fix
			// by correcting data, and a check that is permanently red is a check nobody reads. The count
			// of them is reported in the note instead, where it is a migration backlog rather than a fault.
			//
			// AdjustBinStockAsync clamps a bin at zero, so an issue against an unseeded rack silently
			// loses quantity. That is the failure this check is actually here to catch.
			var binRows = await _db.BinStocks.AsNoTracking().Where(b => b.CompanyID == companyId)
				.Select(b => new { b.ItemId, b.WarehouseId, b.QtyOnHand }).ToListAsync();
			var located = binRows.Select(b => (b.ItemId, b.WarehouseId)).Distinct().ToHashSet();

			var whBalances = await _db.StockBalances.AsNoTracking().Where(b => b.CompanyID == companyId)
				.Select(b => new { b.ItemId, b.WarehouseId, b.QtyOnHand }).ToListAsync();

			decimal locatedBinQty = binRows.Sum(b => b.QtyOnHand);
			decimal locatedWhQty = whBalances.Where(b => located.Contains((b.ItemId, b.WarehouseId))).Sum(b => b.QtyOnHand);

			// the backlog: holds stock, has no location at all
			int unlocated = whBalances.Count(b => b.QtyOnHand > 0 && !located.Contains((b.ItemId, b.WarehouseId)));

			res.Add(new IntegrityCheck
			{
				Key = "bin_vs_warehouse",
				NameAr = "أرصدة الرفوف تساوي رصيد المستودع للأصناف المحددة المواقع",
				NameEn = "Shelf balances add up to the warehouse balance for items kept on shelves",
				Expected = Q(locatedWhQty), Actual = Q(locatedBinQty), Ok = Q(locatedBinQty) == Q(locatedWhQty),
				Note = $"located pairs={located.Count} · holding stock with no location={unlocated}",
				Detail = "/Inventory/RackBalances"
			});

			// ---- 3) AR control == customer subledger ----
			var arIds = await _db.Customers.AsNoTracking().Where(c => c.CompanyID == companyId).Select(c => c.ControlAccountId).Distinct().ToListAsync();
			decimal arGl = await GlNetAsync(companyId, arIds);
			// Multi-Currency: subledger compares in functional currency — use the *Base columns (fall back to source for legacy rows)
			decimal arSub = (await _db.SalesInvoices.AsNoTracking().Where(i => i.CompanyID == companyId && i.Status == "Posted").SumAsync(i => (decimal?)(i.GrandTotalBase ?? i.GrandTotal)) ?? 0m)
						  - (await _db.Receipts.AsNoTracking().Where(r => r.CompanyID == companyId && r.Status == "Posted").SumAsync(r => (decimal?)(r.AmountBase ?? r.Amount)) ?? 0m)
						  - (await _db.SalesReturns.AsNoTracking().Where(s => s.CompanyID == companyId && s.Status == "Posted").SumAsync(s => (decimal?)(s.GrandTotalBase ?? s.GrandTotal)) ?? 0m);   // credit notes reduce AR
			res.Add(new IntegrityCheck { Key = "ar_sub", NameAr = "رصيد دفتر العملاء يساوي حساب العملاء في الدفاتر العامة", NameEn = "The customer ledger equals the receivables account in the general ledger", Expected = R(arSub), Actual = R(arGl), Ok = R(arGl) == R(arSub), Detail = "/Accounting/Journals" });

			// ---- 4) AP control == vendor subledger (credit-normal) ----
			var apIds = await _db.Vendors.AsNoTracking().Where(v => v.CompanyID == companyId).Select(v => v.ControlAccountId).Distinct().ToListAsync();
			decimal apGl = -await GlNetAsync(companyId, apIds);
			decimal apSub = (await _db.PurchaseInvoices.AsNoTracking().Where(i => i.CompanyID == companyId && i.Status == "Posted").SumAsync(i => (decimal?)(i.GrandTotalBase ?? i.GrandTotal)) ?? 0m)
						  - (await _db.Payments.AsNoTracking().Where(p => p.CompanyID == companyId && p.Status == "Posted").SumAsync(p => (decimal?)(p.AmountBase ?? p.Amount)) ?? 0m)
						  - (await _db.PurchaseReturns.AsNoTracking().Where(r => r.CompanyID == companyId && r.Status == "Posted").SumAsync(r => (decimal?)(r.GrandTotalBase ?? r.GrandTotal)) ?? 0m);   // debit notes reduce AP
			res.Add(new IntegrityCheck { Key = "ap_sub", NameAr = "رصيد دفتر الموردين يساوي حساب الموردين في الدفاتر العامة", NameEn = "The supplier ledger equals the payables account in the general ledger", Expected = R(apSub), Actual = R(apGl), Ok = R(apGl) == R(apSub), Detail = "/Accounting/Journals" });

			// ---- 5) goods-in-transit (110302) == 0 (completed transfers net to zero) ----
			var transitIds = await AccByCodeAsync(companyId, "110302");
			decimal transit = await GlNetAsync(companyId, transitIds);
			res.Add(new IntegrityCheck { Key = "transit_zero", NameAr = "لا بضاعة عالقة في الطريق بين المستودعات", NameEn = "No goods left in transit between warehouses", Expected = 0m, Actual = R(transit), Ok = R(transit) == 0m, Detail = "/Inventory/StockTransfers" });

			// ---- 6) GRNI == value of received-but-unbilled goods ----
			var grniIds = await _db.ItemCategories.AsNoTracking().Where(c => c.CompanyID == companyId && c.GrniAccountId != null).Select(c => c.GrniAccountId!.Value).Distinct().ToListAsync();
			decimal grniGl = -await GlNetAsync(companyId, grniIds);     // GRNI is a credit-normal liability
			decimal unbilled = await _db.GoodsReceipts.AsNoTracking().Where(g => g.CompanyID == companyId && g.Status == "Posted" && g.InvoiceId == null).SumAsync(g => (decimal?)g.TotalCost) ?? 0m;
			res.Add(new IntegrityCheck { Key = "grni", NameAr = "حساب البضاعة المستلمة غير المفوترة يساوي قيمة الاستلامات التي لم تصل فواتيرها", NameEn = "The received-not-invoiced account equals the value of receipts still awaiting an invoice", Expected = R(unbilled), Actual = R(grniGl), Ok = R(grniGl) == R(unbilled), Detail = "/Inventory/GoodsReceipts" });

			// ---- 7) WIP control (1105) == Σ WipBalance of open work orders ----
			// With staged work orders, materials are issued to WIP at Release and cleared at completion, so WIP
			// is legitimately non-zero while orders are in progress. The invariant: the 1105 GL balance must equal
			// the WIP held by all open orders (Released / InProgress / Done-not-Closed). Immediate + direct-complete
			// orders issue & clear in one transaction → their WipBalance is 0, contributing nothing. This guards
			// manual JEs on 1105 and any partial-posting bug that strands WIP.
			var wipIds = await AccByCodeAsync(companyId, "1105");
			decimal wipGl = await GlNetAsync(companyId, wipIds);
			decimal openWip = await _db.ManufWorkOrders.AsNoTracking()
				.Where(w => w.CompanyID == companyId && w.Status != "Completed" && w.Status != "Cancelled" && w.Status != "Closed")
				.SumAsync(w => (decimal?)w.WipBalance) ?? 0m;
			res.Add(new IntegrityCheck { Key = "wip_gl", NameAr = "حساب الإنتاج تحت التشغيل يساوي تكلفة أوامر العمل المفتوحة", NameEn = "The work-in-progress account equals the cost of open work orders", Expected = R(openWip), Actual = R(wipGl), Ok = R(wipGl) == R(openWip), Detail = "/Inventory/WorkOrders" });

			// ---- 8) trial balance balanced (ΣDr == ΣCr) ----
			decimal td = await _db.JournalEntryLines.AsNoTracking().SumAsync(l => (decimal?)l.Debit) ?? 0m;
			decimal tc = await _db.JournalEntryLines.AsNoTracking().SumAsync(l => (decimal?)l.Credit) ?? 0m;
			res.Add(new IntegrityCheck { Key = "tb_balanced", NameAr = "ميزان المراجعة متوازن: مجموع المدين يساوي مجموع الدائن", NameEn = "The trial balance balances: total debits equal total credits", Expected = R(td), Actual = R(tc), Ok = R(td) == R(tc), Detail = "/Accounting/Journals" });

			// ============================================================================================
			// HM-1-أ ب-3 — three permanent checks. Baselines FROZEN at fix-apply (see deploy/AUDIT-DEVIATIONS.md).
			// Legacy (pre-fix) findings are COUNTED and shown but never raise failedCount; only NEW violations fail.
			var cutoff = new DateTime(2026, 7, 28, 0, 0, 0, DateTimeKind.Utc);   // fix-apply date (legacy = before this)
			const int JvBaselineMaxNo = 1162;         // JV numbers ≤ this predate the fix (the 254 documented gaps live here)
			const int PosOrderBaselineMaxId = 3352;   // ReceiptNo dups among orders ≤ this are the documented legacy dups
			// Invoices 6233 and 6235 (both 2026-07-30) join the frozen set, and the reason is checked not
			// assumed: they are the last of the SWALLOWED STOCK-ISSUE debt, raised in the days between the
			// cutoff above and the fix actually landing. ReceivableService now returns
			//     if (!sok) return (false, serr ?? "Could not issue the stock", null);
			// so a posted invoice CANNOT carry a stockable line with a warehouse and no movement - the whole
			// invoice fails instead. Verified 2026-11-25 by posting one and reading back its movement and its
			// COGS entry. These two are closed history, not a live defect, and the cutoff DATE simply predates
			// the fix; excluding them by ID is the same device this file already uses for dev2026_008.
			var testInvoiceIds = new HashSet<int> { 26, 27, 6174, 6175, 6176, 6177, 6178, 6179, 6233, 6235 };   // frozen test-data + closed swallowed-issue debt (exclude by ID)

			// ---- 9) COGS impact: every STOCKABLE sale line has a stock movement WITH a COGS effect (JE posted) ----
			var saleLines = await (from l in _db.SalesInvoiceLines.AsNoTracking()
								   join inv in _db.SalesInvoices.AsNoTracking() on l.SalesInvoiceId equals inv.ID
								   join it in _db.Items.AsNoTracking() on l.ItemId equals it.ID
								   where inv.CompanyID == companyId && inv.Status == "Posted" && l.ItemId != null && l.WarehouseId != null && l.Qty > 0
								   select new { LineId = l.ID, InvId = l.SalesInvoiceId, it.ItemType, inv.CreatedAt }).ToListAsync();
			var saleMoves = await _db.StockMovements.AsNoTracking().Where(m => m.CompanyID == companyId && m.SourceType == "SalesInvoice")
				.Select(m => new { m.SourceId, m.SourceLineId, m.JournalEntryId }).ToListAsync();
			var moveByLine = saleMoves.Where(m => m.SourceLineId != null)
				.GroupBy(m => $"{m.SourceId}:{m.SourceLineId}").ToDictionary(g => g.Key, g => g.First());
			int newNoCogs = 0, legacyNoCogs = 0, zeroCostCounted = 0, anomalyNonStock = 0;
			foreach (var s in saleLines)
			{
				if (!ItemTypes.RequiresStock(s.ItemType)) { anomalyNonStock++; continue; }   // class: non-stockable carrying a warehouse
				moveByLine.TryGetValue($"{s.InvId}:{s.LineId}", out var mv);
				if (mv == null)
				{
					// NEW only when the invoice is dated on/after the fix AND is not frozen test data; null date ⇒ legacy.
					bool isNew = s.CreatedAt.HasValue && s.CreatedAt.Value >= cutoff && !testInvoiceIds.Contains(s.InvId);
					if (isNew) newNoCogs++;          // class: NEW failure
					else legacyNoCogs++;             // class: legacy debt (pre-fix or frozen test data)
				}
				else if (mv.JournalEntryId == null) zeroCostCounted++;   // class: zero-cost movement (no COGS) — default Allow, counted
			}
			res.Add(new IntegrityCheck { Key = "cogs_impact", NameAr = "كل بيع لصنف مخزني سجل تكلفة البضاعة المبيعة", NameEn = "Every sale of a stocked item recorded its cost of goods sold",
				Expected = 0, Actual = newNoCogs, Ok = newNoCogs == 0,
				Note = $"new(fail)={newNoCogs} · legacy(no-COGS)={legacyNoCogs} · zero-cost(counted)={zeroCostCounted} · non-stock-with-wh(anomaly)={anomalyNonStock}", Detail = "/Accounting/Journals" });

			// ---- 10) Journal numbering: NO duplicates (fail); gaps are counted (legacy vs new) never fail; gap-rate warns ----
			var jvNums = (await _db.JournalEntries.AsNoTracking().Where(e => e.EntryNo != null && e.EntryNo.StartsWith("JV-")).Select(e => e.EntryNo!).ToListAsync())
				.Select(s => int.TryParse(s.Substring(Math.Max(0, s.Length - 6)), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : -1).Where(n => n > 0).ToList();
			int jvTotal = jvNums.Count, jvDistinct = jvNums.Distinct().Count(), jvDup = jvTotal - jvDistinct;
			int jvMax = jvNums.Count > 0 ? jvNums.Max() : 0;
			int jvGaps = jvMax - jvDistinct;
			int newIssued = jvMax > JvBaselineMaxNo ? jvMax - JvBaselineMaxNo : 0;
			int newGaps = newIssued > 0 ? newIssued - jvNums.Where(n => n > JvBaselineMaxNo).Distinct().Count() : 0;
			double gapRate = newIssued > 0 ? (double)newGaps / newIssued : 0;
			// A gap = a JV number allocated (in the isolated context) for a transaction that then ROLLED BACK, so the
			// new-period gap rate IS the transaction rollback rate. After fixing the swallowed stock-issue, a healthy system
			// rolls back only on genuine operational rejections (out-of-stock with negative disabled, closed period, unmapped
			// account) — well under a couple of %. Warn above 10% (≈1 in 10 sale attempts failing is operationally abnormal —
			// investigate stock availability / account config / period status, NOT the ledger, which stays perfect), and only
			// once the sample is meaningful (≥50 new numbers) so a single early rollback doesn't trip a false alarm.
			bool rateWarn = newIssued >= 50 && gapRate > 0.10;
			res.Add(new IntegrityCheck { Key = "entryno_dup", NameAr = "لا يتكرر رقم أي قيد (الأرقام المتخطاة مقبولة)", NameEn = "No journal entry number is used twice (skipped numbers are fine)",
				Expected = 0, Actual = jvDup, Ok = jvDup == 0,
				Note = $"dup(fail)={jvDup} · gaps total={jvGaps} (legacy≤{JvBaselineMaxNo}, new>{JvBaselineMaxNo}={newGaps})" + (rateWarn ? $" · WARN new-period rollback rate {gapRate:P0} (>10%)" : ""), Detail = "/Accounting/Journals" });

			// ---- 11) No DUPLICATE ReceiptNo within a terminal (detective — replaces the cancelled unique index) ----
			var recOrders = await _db.PosOrders.AsNoTracking().Where(o => o.ReceiptNo != null).Select(o => new { o.ID, o.TerminalId, o.ReceiptNo }).ToListAsync();
			var dupGroups = recOrders.GroupBy(o => new { o.TerminalId, o.ReceiptNo }).Where(g => g.Count() > 1).ToList();
			// DEV-2026-008 (baseline amendment): 3 dup groups on terminal 1004 (T1-OFF001/002, T1-9E01) were created by the
			// offline-sync dev tests that hardcoded ReceiptNos onto an EXISTING terminal. The tests are now fixed (dedicated ZZ
			// terminal + AllocateReceiptNoAsync — no re-run can add more), but these 3 groups are paid orders with invoices/JEs/
			// movements (a ReceiptNo is a tax document) so they are NOT deleted — they are documented legacy, like the JV baseline.
			var dev2026_008 = new HashSet<string> { "1004|T1-OFF001", "1004|T1-OFF002", "1004|T1-9E01" };
			int legacyRecDup = dupGroups.Count(g => g.Max(o => o.ID) <= PosOrderBaselineMaxId || dev2026_008.Contains($"{g.Key.TerminalId}|{g.Key.ReceiptNo}"));
			int newRecDup = dupGroups.Count(g => g.Max(o => o.ID) > PosOrderBaselineMaxId && !dev2026_008.Contains($"{g.Key.TerminalId}|{g.Key.ReceiptNo}"));
			res.Add(new IntegrityCheck { Key = "receiptno_dup", NameAr = "لا يتكرر رقم إيصال في نقطة البيع الواحدة", NameEn = "No receipt number is used twice at the same till",
				Expected = 0, Actual = newRecDup, Ok = newRecDup == 0,
				Note = $"new(fail)={newRecDup} · legacy(baseline)={legacyRecDup}", Detail = "/Pos/Terminals" });

			// ---- 12) receipts OUT OF their terminal's series (HM-D5-أ): after the scrape fix a mismatched offline order is
			//         still posted under its ORIGINAL number, leaving a row whose ReceiptNo isn't in its terminal's prefix
			//         series (e.g. T1-9E01 on terminal 1004 = RC6-). receiptno_dup can't see this (it looks for duplicates).
			//         COUNTED, legacy (≤ baseline order id) vs new shown separately; never raises failedCount. ----
			var termPfx = await _db.PosTerminals.AsNoTracking().ToDictionaryAsync(t => t.ID, t => t.ReceiptPrefix ?? "");
			var recSeries = await _db.PosOrders.AsNoTracking().Where(o => o.ReceiptNo != null && o.TerminalId != null)
				.Select(o => new { o.ID, o.TerminalId, o.ReceiptNo }).ToListAsync();
			int legacyOoS = 0, newOoS = 0; var oosSample = new List<string>();
			foreach (var o in recSeries)
			{
				var pfx = termPfx.TryGetValue(o.TerminalId!.Value, out var p) ? p : "";
				if (pfx.Length > 0 && o.ReceiptNo!.StartsWith(pfx, StringComparison.OrdinalIgnoreCase)) continue;   // in series
				if (o.ID <= PosOrderBaselineMaxId) legacyOoS++; else newOoS++;
				if (oosSample.Count < 6) oosSample.Add($"#{o.ID} {o.ReceiptNo}→term{o.TerminalId}({pfx})");
			}
			res.Add(new IntegrityCheck { Key = "receiptno_out_of_series", NameAr = "عدد الإيصالات الخارجة عن تسلسل نقطة البيع التي أصدرتها", NameEn = "Number of receipts outside their till's numbering",
				Expected = 0, Actual = newOoS, Ok = true,   // COUNTED — legacy AND new both counted, never fails
				Note = $"legacy(≤{PosOrderBaselineMaxId})={legacyOoS} · new={newOoS}" + (oosSample.Count > 0 ? " · " + string.Join(", ", oosSample) : ""), Detail = "/Pos/Terminals" });

			// ---- 13) POS sync conflicts (POS-9e + HM-D5-أ ReceiptNoMismatch): COUNTED, never fails. Shown by status
			//         (Open / Acknowledged) AND type, so a resolvable-by-ACK conflict doesn't sit unseen on a screen nobody opens. ----
			var conflictRows = await _db.PosSyncConflicts.AsNoTracking().Where(c => c.CompanyId == companyId)
				.GroupBy(c => new { c.Status, c.ConflictType }).Select(g => new { g.Key.Status, g.Key.ConflictType, N = g.Count() }).ToListAsync();
			int openTotal = conflictRows.Where(x => x.Status == "Open").Sum(x => x.N);
			int ackTotal = conflictRows.Where(x => x.Status == "Acknowledged").Sum(x => x.N);
			string byType = conflictRows.Count == 0 ? "لا تعارضات" : string.Join(" · ", conflictRows.Select(x => $"{x.ConflictType}[{x.Status}]={x.N}"));
			res.Add(new IntegrityCheck { Key = "sync_conflicts", NameAr = "عدد تعارضات المزامنة في نقاط البيع", NameEn = "Number of till synchronisation conflicts",
				Expected = 0, Actual = openTotal, Ok = true,   // COUNTED — Actual = still-OPEN count; Acknowledged shown in Note; never raises failedCount
				Note = $"مفتوح={openTotal} · مُقَرّ به={ackTotal} · {byType}", Detail = "/Pos/SyncConflicts" });

			// ==================== HM-D6: per-item balance integrity ====================
			var balRows = await _db.StockBalances.AsNoTracking().Where(b => b.CompanyID == companyId).Select(b => new { b.ItemId, b.WarehouseId, b.QtyOnHand, b.TotalValue }).ToListAsync();
			var moveAgg = (await _db.StockMovements.AsNoTracking().Where(m => m.CompanyID == companyId).Select(m => new { m.ItemId, m.WarehouseId, m.Direction, m.QtyBase, m.TotalCost }).ToListAsync())
				.GroupBy(m => (m.ItemId, m.WarehouseId)).ToDictionary(g => g.Key, g => (Qty: g.Sum(x => x.Direction * x.QtyBase), Val: g.Sum(x => x.Direction * x.TotalCost)));
			var codeById = await _db.Items.AsNoTracking().Where(i => i.CompanyID == companyId).ToDictionaryAsync(i => i.ID, i => i.ItemCode);
			var valBaselineCodes = new HashSet<string> { "ITM-0001", "MFGT-FIN" };   // frozen VALUE baseline (documented; see deploy/AUDIT-DEVIATIONS.md)
			int qtyFail = 0, valBaseline = 0, valNew = 0; var qtyBad = new List<string>(); var valNewList = new List<string>();
			foreach (var b in balRows)
			{
				moveAgg.TryGetValue((b.ItemId, b.WarehouseId), out var mv);
				if (Math.Abs(b.QtyOnHand - mv.Qty) > 0.001m) { qtyFail++; if (qtyBad.Count < 8) qtyBad.Add($"{codeById.GetValueOrDefault(b.ItemId, b.ItemId.ToString())} wh{b.WarehouseId}: bal {b.QtyOnHand:0.##}≠mv {mv.Qty:0.##}"); }
				if (R(b.TotalValue) != R(mv.Val))   // at the company's decimals, as the money checks above
				{
					var code = codeById.GetValueOrDefault(b.ItemId, "");
					if (valBaselineCodes.Contains(code)) valBaseline++;
					else { valNew++; if (valNewList.Count < 8) valNewList.Add($"{code} wh{b.WarehouseId}: Δ{R(b.TotalValue - mv.Val)}"); }
				}
			}
			// (a) QTY: balance == net movements — a QUANTITY diff is a REAL failure (raises failedCount). "الرقم الحرج".
			res.Add(new IntegrityCheck { Key = "bal_qty_vs_moves", NameAr = "رصيد كل صنف يساوي صافي حركاته", NameEn = "Each item's balance equals the net of its movements",
				Expected = 0, Actual = qtyFail, Ok = qtyFail == 0,
				Note = qtyFail == 0 ? "متطابق" : string.Join(" · ", qtyBad), Detail = "/Inventory/StockBalances" });
			// (b) FIFO layers per item == on-hand (FIFO items only; Average items have no layers) — REAL failure.
			var fifoSet = (await _db.Items.AsNoTracking().Where(i => i.CompanyID == companyId && i.CostingMethod == "FIFO").Select(i => i.ID).ToListAsync()).ToHashSet();
			var layerByItem = (await _db.StockCostLayers.AsNoTracking().Where(l => l.CompanyID == companyId).Select(l => new { l.ItemId, l.WarehouseId, l.QtyRemaining }).ToListAsync())
				.GroupBy(l => (l.ItemId, l.WarehouseId)).ToDictionary(g => g.Key, g => g.Sum(x => x.QtyRemaining));
			int layerFail = 0; var layerBad = new List<string>();
			foreach (var b in balRows.Where(b => fifoSet.Contains(b.ItemId)))
			{ layerByItem.TryGetValue((b.ItemId, b.WarehouseId), out var lq); if (Math.Abs(b.QtyOnHand - lq) > 0.001m) { layerFail++; if (layerBad.Count < 8) layerBad.Add($"{codeById.GetValueOrDefault(b.ItemId, b.ItemId.ToString())}: bal {b.QtyOnHand:0.##}≠layers {lq:0.##}"); } }
			res.Add(new IntegrityCheck { Key = "fifo_layers_per_item", NameAr = "رصيد كل صنف مسعر بالوارد أولا يساوي مجموع طبقات تكلفته", NameEn = "Each FIFO item's balance equals the sum of its cost layers",
				Expected = 0, Actual = layerFail, Ok = layerFail == 0, Note = layerFail == 0 ? "متطابق" : string.Join(" · ", layerBad), Detail = "/Inventory/Batches" });
			// (b2) BATCH-tracked items: StockBatches has NO quantity column (it is a BatchNo/Expiry DEFINITION table), so the
			// per-batch quantity lives in the movements' BatchId. The batch-integrity invariant is therefore "no batch's net
			// movements go negative" (a real FEFO/oversell failure); the "Σ per-batch == balance" identity is already the
			// bal_qty_vs_moves universal check. Covers the TrackExpiry/TrackBatch slice.
			var batchItems = (await _db.Items.AsNoTracking().Where(i => i.CompanyID == companyId && (i.TrackExpiry || i.TrackBatch)).Select(i => i.ID).ToListAsync()).ToHashSet();
			var batchMoves = await _db.StockMovements.AsNoTracking().Where(m => m.CompanyID == companyId && m.BatchId != null && batchItems.Contains(m.ItemId))
				.Select(m => new { m.ItemId, m.WarehouseId, m.BatchId, m.Direction, m.QtyBase }).ToListAsync();
			int negBatch = 0; var negBatchBad = new List<string>();
			foreach (var g in batchMoves.GroupBy(m => (m.ItemId, m.WarehouseId, m.BatchId)))
			{ var net = g.Sum(x => x.Direction * x.QtyBase); if (net < -0.001m) { negBatch++; if (negBatchBad.Count < 8) negBatchBad.Add($"{codeById.GetValueOrDefault(g.Key.ItemId, g.Key.ItemId.ToString())} batch#{g.Key.BatchId}: {net:0.##}"); } }
			res.Add(new IntegrityCheck { Key = "batch_no_negative", NameAr = "لا رصيد سالب لأي دفعة من الأصناف المتتبعة بالدفعة أو الصلاحية", NameEn = "No batch of a batch- or expiry-tracked item is below zero",
				Expected = 0, Actual = negBatch, Ok = negBatch == 0, Note = negBatch == 0 ? "لا دفعة سالبة" : string.Join(" · ", negBatchBad), Detail = "/Inventory/Batches" });
			// (c) VALUE diff — COUNTED (never raises failedCount). Frozen baseline = {ITM-0001, MFGT-FIN}. "new" is an
			// UNATTRIBUTED value diff: we do NOT name a cause (e.g. "HM-D7") until one is proven — same discipline as the
			// stock_gl label correction. A candidate cause (the landed-cost lost update) exists but is not yet attributed.
			res.Add(new IntegrityCheck { Key = "bal_value_diff", NameAr = "عدد الأرصدة التي تختلف قيمتها عن قيمة حركاتها", NameEn = "Number of balances whose value differs from their movements",
				Expected = 0, Actual = valNew, Ok = true,
				Note = $"baseline(ITM-0001/MFGT-FIN)={valBaseline} · new={valNew} [new = unattributed value diff — cause not yet proven]" + (valNewList.Count > 0 ? " · " + string.Join(" · ", valNewList) : ""), Detail = "/Inventory/StockBalances" });
			// (d) locked-read guard trips — COUNTED tripwire (process-lifetime); must stay 0 in prod.
			res.Add(new IntegrityCheck { Key = "stock_guard_trips", NameAr = "عدد مرات تدخل الحماية عند قراءة رصيد مقفل", NameEn = "Number of times the locked-stock safeguard stepped in",
				Expected = 0, Actual = StockService.LockReadGuardTrips, Ok = true,
				Note = StockService.LockReadGuardTrips == 0 ? "لم يُطلَق (سليم)" : "أُطلِق — راجع السجلّ التطبيقي", Detail = "/Inventory/StockBalances" });
			// (g) inv-reconcile / inv-resync-item usage — COUNTED (a derived-cache repair leaves a permanent row; repeated use
			// must be visible, not silent). Never raises failedCount.
			int reconTotal = await _db.InventoryReconcileLogs.CountAsync(r => r.CompanyID == companyId);
			var reconSince = DateTime.UtcNow.AddDays(-30);
			int recon30 = await _db.InventoryReconcileLogs.CountAsync(r => r.CompanyID == companyId && r.RanAt >= reconSince);
			res.Add(new IntegrityCheck { Key = "reconcile_log", NameAr = "عدد تسويات المخزون المسجلة", NameEn = "Number of recorded stock reconciliations",
				Expected = 0, Actual = reconTotal, Ok = true,
				Note = $"إجمالي={reconTotal} · آخر 30 يومًا={recon30}", Detail = "/Inventory/StockBalances" });

			// HM-D23: sales that PROCEEDED at a stale exchange rate (Warn behavior). COUNTED — visible, never raises failedCount.
			res.Add(new IntegrityCheck { Key = "stale_rate_sales", NameAr = "عدد المبيعات المسجلة بسعر صرف قديم", NameEn = "Number of sales posted at an out-of-date exchange rate",
				Expected = 0, Actual = CurrencyService.StaleRateSales, Ok = true,
				Note = $"count={CurrencyService.StaleRateSales} (منذ الإقلاع)", Detail = "/Currency/ExchangeRates" });

			// HM-1 (HM-D33): cross-company references — a branch/terminal/employee that does not belong to its document's company.
			// COUNTED (visible, never raises failedCount). Three dimensions: orders whose company != branch company; shifts on a
			// terminal whose branch company != the order's company on that terminal; terminals whose cash account company != branch
			// company; employees on a branch of another company. Surfaces the HM-D33 incoherence; must return to 0 after the fix.
			int xOrders = await _db.PosOrders.AsNoTracking().Join(_db.Branches.AsNoTracking(), o => o.BranchId, b => b.ID, (o, b) => new { o.CompanyId, bco = b.CompanyID }).CountAsync(x => x.CompanyId != x.bco);
			int xTerms = await _db.PosTerminals.AsNoTracking().Where(t => t.CashAccountId != null)
				.Join(_db.Branches.AsNoTracking(), t => t.BranchId, b => b.ID, (t, b) => new { t.CashAccountId, bco = b.CompanyID })
				.Join(_db.Accounts.AsNoTracking(), x => x.CashAccountId, a => a.ID, (x, a) => new { x.bco, aco = a.CompanyID }).CountAsync(x => x.bco != x.aco);
			int xEmps = await _db.BranchUserRoles.AsNoTracking().Join(_db.Branches.AsNoTracking(), r => r.BranchId, b => b.ID, (r, b) => new { r.EmployeeId, bco = b.CompanyID })
				.Join(_db.Employee.AsNoTracking(), x => x.EmployeeId, e => e.ID, (x, e) => new { x.bco, eco = e.EmpCompanyID }).CountAsync(x => x.bco != x.eco);
			res.Add(new IntegrityCheck { Key = "branch_company_mismatch", NameAr = "عدد السجلات التي تشير إلى فرع أو نقطة بيع أو موظف من شركة أخرى", NameEn = "Number of records pointing to a branch, till or employee of another company",
				Expected = 0, Actual = xOrders + xTerms + xEmps, Ok = true,
				Note = $"orders={xOrders} · terminals={xTerms} · employees={xEmps}", Detail = "/Pos/Terminals" });

			// HM-2 COUNTED: a barcode registered on more than one item across Items.Barcode + ItemBarcodes (no cross-table
			// uniqueness is enforced, so a scan would be ambiguous — the scan path rejects it; this surfaces the data).
			// Stage 1 Batch B / B5 — COMPANY SCOPE ADDED. This read is raw SQL, and raw SQL is NOT covered by B2's
			// global query filters: EF applies a filter to LINQ over an entity, never to a scalar SqlQueryRaw. As
			// written, it scanned `Items` and `ItemBarcodes` across EVERY company, so on a multi-company install the
			// number reported to one company counted another company's barcodes — a wrong count and a cross-company
			// read in one. The check stays COUNTED (Ok = true), so scoping it changes the number, never a verdict.
			int barcodeDup = await _db.Database.SqlQueryRaw<int>(@"
				SELECT COUNT(*) AS Value FROM (
					SELECT bc FROM (
						SELECT i.Barcode AS bc, i.ID AS itm FROM Items i
							WHERE i.CompanyID = {0} AND i.Barcode IS NOT NULL AND i.Barcode<>''
						UNION ALL SELECT b.Barcode, b.ItemId FROM ItemBarcodes b
							JOIN Items i2 ON b.ItemId = i2.ID WHERE i2.CompanyID = {0}
					) a GROUP BY bc HAVING COUNT(DISTINCT itm) > 1
				) d", companyId).FirstAsync();
			res.Add(new IntegrityCheck { Key = "barcode_cross_table_dup", NameAr = "عدد الباركودات المسجلة على أكثر من صنف", NameEn = "Number of barcodes registered on more than one item",
				Expected = 0, Actual = barcodeDup, Ok = true, Note = $"count={barcodeDup}", Detail = "/Inventory/Items" });

			// HM-2 COUNTED: a non-base unit used with NO defined conversion — on a stock movement OR a POS order line. Would
			// silently deduct a wrong base qty under the old code; now rejected. Barrier check confirmed 0 movements at start.
			int moveNoConv = await _db.StockMovements.AsNoTracking().Join(_db.Items.AsNoTracking(), m => m.ItemId, i => i.ID, (m, i) => new { m.UoMId, i.ID, i.BaseUoMId })
				.Where(x => x.UoMId != null && x.UoMId != x.BaseUoMId
					&& !_db.UoMConversions.Any(cv => cv.ItemId == x.ID && cv.FromUoMId == x.UoMId && cv.ToUoMId == x.BaseUoMId)).CountAsync();
			int lineNoConv = await _db.PosOrderLines.AsNoTracking().Join(_db.Items.AsNoTracking(), l => l.ItemId, i => i.ID, (l, i) => new { l.UoMId, i.ID, i.BaseUoMId })
				.Where(x => x.UoMId != null && x.UoMId != x.BaseUoMId
					&& !_db.UoMConversions.Any(cv => cv.ItemId == x.ID && cv.FromUoMId == x.UoMId && cv.ToUoMId == x.BaseUoMId)).CountAsync();
			res.Add(new IntegrityCheck { Key = "unit_no_conversion", NameAr = "عدد الحركات والأسطر بوحدة فرعية ليس لها معامل تحويل", NameEn = "Number of movements and lines in a secondary unit with no conversion factor",
				Expected = 0, Actual = moveNoConv + lineNoConv, Ok = true, Note = $"movements={moveNoConv} · orderLines={lineNoConv}", Detail = "/Inventory/Units" });

			// HM-3 COUNTED: FIXED product barcodes that fall inside a configured scale-barcode prefix (GS1 reserves that range).
			// Surfaces the HM-D42 data error (4 ITM-000x barcodes once branch 17's prefix is set); the save-guard blocks new ones.
			int fixedInScaleRange = await _db.Database.SqlQueryRaw<int>($@"
				SELECT COUNT(*) AS Value FROM (
					SELECT DISTINCT bc FROM (
						SELECT i.Barcode AS bc FROM Items i WHERE i.CompanyID={companyId} AND i.Barcode IS NOT NULL AND i.Barcode<>''
						UNION SELECT b.Barcode FROM ItemBarcodes b JOIN Items i2 ON b.ItemId=i2.ID WHERE i2.CompanyID={companyId}
					) a WHERE EXISTS (
						SELECT 1 FROM BranchPosSettings s JOIN Branches br ON s.BranchId=br.ID
						WHERE br.CompanyID={companyId} AND s.ScaleBarcodePrefix IS NOT NULL AND s.ScaleBarcodePrefix<>'' AND a.bc LIKE s.ScaleBarcodePrefix + '%')
				) d").FirstAsync();
			res.Add(new IntegrityCheck { Key = "fixed_barcode_in_scale_range", NameAr = "عدد الباركودات الثابتة داخل النطاق المحجوز لباركودات الميزان", NameEn = "Number of fixed barcodes inside the range reserved for scale barcodes",
				Expected = 0, Actual = fixedInScaleRange, Ok = true, Note = $"count={fixedInScaleRange}", Detail = "/Inventory/Items" });

			// ---- HM-D45: every table our WRITER/CORRECTION paths depend on must EXIST in the DB (FAILS if any missing). ----
			// Turns an opaque mid-operation SQL-208 (e.g. a missing BusinessEvents silently breaking a reversal — HM-D53)
			// into a red check BEFORE the operation. EXISTENCE only; column precision is covered by ef_precision_vs_db.
			// Scoped to writer-path tables: parallel-module tables not on our paths (Calendar/Comm/Library) are listed
			// informationally (their SQL may simply be undeployed), never failing.
			var presentTables = (await _db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sys.tables").ToListAsync())
				.ToHashSet(StringComparer.OrdinalIgnoreCase);
			string? TableOf(string clr) => _db.Model.GetEntityTypes().FirstOrDefault(e => e.ClrType.Name == clr)?.GetTableName();
			var criticalTables = new[] { "JournalEntry", "JournalEntryLine", "Account", "StockMovement", "StockBalance", "StockBatch",
					"PosOrder", "PosOrderLine", "SalesInvoice", "SalesInvoiceLine", "Item", "ItemCategory",
					"PriceList", "PriceListLine", "Promotion", "PriceChangeLog", "Branch", "BranchPosSetting", "Currency", "ExchangeRate" }
				.Select(TableOf).Where(t => t != null).Select(t => t!)
				.Concat(new[] { "BusinessEvents", "BusinessEventDispatch" })   // HM-D53: reversal now needs these — referenced by NAME (no compile dependency on their types)
				.ToHashSet(StringComparer.OrdinalIgnoreCase);
			var missingCritical = criticalTables.Where(t => !presentTables.Contains(t)).OrderBy(t => t).ToList();
			var missingOther = _db.Model.GetEntityTypes().Select(e => e.GetTableName()).Where(t => !string.IsNullOrEmpty(t)).Distinct()
				.Where(t => !presentTables.Contains(t!) && !criticalTables.Contains(t!)).OrderBy(t => t).ToList();
			res.Add(new IntegrityCheck { Key = "dbset_tables_exist", NameAr = "جداول تسجيل حركات المخزون والقيود موجودة في قاعدة البيانات", NameEn = "The tables that record stock movements and journal entries exist in the database",
				Expected = 0, Actual = missingCritical.Count, Ok = missingCritical.Count == 0,
				Note = (missingCritical.Count == 0 ? $"{criticalTables.Count} critical tables present" : "MISSING CRITICAL: " + string.Join(", ", missingCritical))
					+ $" · other mapped-not-deployed (info): {missingOther.Count}" + (missingOther.Count > 0 ? " [" + string.Join(", ", missingOther.Take(12)) + "]" : ""),
				Detail = null });

			// ---- HM-D53 detector: a NEW coupling on our two writers (COUNTED, never fails). ----
			// Reflects each writer's constructor and reports any injected dependency OUTSIDE its known allow-list — e.g. the
			// parallel team wiring IBusinessEventService into the GL writer. This RECORDS the coupling, it does not prevent it.
			// LIMITATION: constructor-injection only — reflection cannot see call-sites nor a static service-locator.
			var writerAllow = new (Type svc, string[] allow)[]
			{
				(typeof(JournalEntryService), new[] { "CrossDbContext", "IFiscalPeriodService", "IServiceScopeFactory", "IConfiguration", "ICurrencyRounding", "IStringLocalizer`1", "ILogger`1" }),
				(typeof(StockService),        new[] { "CrossDbContext", "IJournalEntryService", "IFiscalPeriodService", "ICurrencyService", "ILogger`1", "ICurrencyRounding" }),
			};
			var newCouplings = new List<string>();
			foreach (var (svc, allow) in writerAllow)
			{
				var allowSet = new HashSet<string>(allow, StringComparer.Ordinal);
				var ctor = svc.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
				foreach (var p in ctor.GetParameters())
					if (!allowSet.Contains(p.ParameterType.Name)) newCouplings.Add($"{svc.Name}:{p.ParameterType.Name}");
			}
			res.Add(new IntegrityCheck { Key = "writer_coupling", NameAr = "عدد الارتباطات الجديدة على خدمتي تسجيل المخزون والقيود", NameEn = "Number of new dependencies on the two posting services",
				Expected = 0, Actual = newCouplings.Count, Ok = true,
				Note = newCouplings.Count == 0 ? "no dependency outside the allow-list" : string.Join(" · ", newCouplings) + " — constructor-injection only (not call-sites / static locator)",
				Detail = null });

			// ---- COUNTED: a customer or supplier stored with NO control account. ----
			// These post nowhere. The record saves, lists and edits normally and fails only at its first
			// document, with "account 0 does not exist in this company" - which reads as a chart problem
			// rather than a master-data one, so it is looked for in the wrong place. The write guards in
			// ReceivableService/PayableService block new ones, so this count only goes down.
			var custNoControl = await _db.Customers.AsNoTracking()
				.Where(c => c.CompanyID == companyId && c.ControlAccountId == 0)
				.Select(c => c.ID).ToListAsync();
			var venNoControl = await _db.Vendors.AsNoTracking()
				.Where(v => v.CompanyID == companyId && v.ControlAccountId == 0)
				.Select(v => v.ID).ToListAsync();
			int noControl = custNoControl.Count + venNoControl.Count;
			res.Add(new IntegrityCheck { Key = "no_control_account", NameAr = "عدد العملاء والموردين الذين ليس لهم حساب ذمم", NameEn = "Number of customers and suppliers with no receivable or payable account",
				Expected = 0, Actual = noControl, Ok = true,
				Note = noControl == 0
					? "every customer and supplier points at a control account"
					: $"customers={custNoControl.Count} ({string.Join(",", custNoControl.Take(10))}) · suppliers={venNoControl.Count} ({string.Join(",", venNoControl.Take(10))}) — these cannot be invoiced; the write guards block new ones",
				Detail = "/Accounting/Customers" });

			// ---- HM-D8 (COUNTED): inbound stock of an expiry-tracked item that carries NO batch — invisible to FEFO. ----
			// Surfaces the legacy footprint that must be cleaned; documented legacy, NEVER raises failedCount. The HM-D8
			// input guard blocks NEW ones, so this count only decreases (as legacy movements are cleaned/consumed).
			var unbatchedInbound = await (from m in _db.StockMovements.AsNoTracking()
										  join i in _db.Items.AsNoTracking() on m.ItemId equals i.ID
										  where i.CompanyID == companyId && i.TrackExpiry && m.Direction == 1 && m.BatchId == null
										  select m.ItemId).ToListAsync();
			res.Add(new IntegrityCheck { Key = "unbatched_inbound_tracked", NameAr = "عدد الواردات بلا رقم دفعة لأصناف تتبع الصلاحية", NameEn = "Number of receipts with no batch number for expiry-tracked items",
				Expected = 0, Actual = unbatchedInbound.Count, Ok = true,
				Note = $"movements={unbatchedInbound.Count} · items={unbatchedInbound.Distinct().Count()} (legacy — invisible to FEFO; the HM-D8 input guard blocks new ones)", Detail = "/Inventory/StockMovements" });

			// HM-16: open GRNI receipts (Posted, not yet invoiced) — COUNTED, split legacy(≤cutoff) vs new(>cutoff), never
			// raises failedCount. The set-once guard (GoodsReceipt.InvoiceId, enforced in PayableService) prevents a GRN
			// being invoiced twice going forward; this surfaces the still-unbilled-GRNI pipeline the matching screen clears.
			var openGrn = await _db.GoodsReceipts.AsNoTracking()
				.Where(g => g.CompanyID == companyId && g.Status == "Posted" && g.InvoiceId == null)
				.Select(g => new { g.ReceiptDate, g.TotalCost }).ToListAsync();
			int legacyOpenGrn = openGrn.Count(g => g.ReceiptDate < PurchaseModelCutoffUtc);
			int newOpenGrn = openGrn.Count(g => g.ReceiptDate >= PurchaseModelCutoffUtc);
			decimal openGrnVal = openGrn.Sum(g => g.TotalCost);
			res.Add(new IntegrityCheck { Key = "open_grni_receipts", NameAr = "عدد الاستلامات المرحلة التي لم تصل فواتيرها بعد", NameEn = "Number of posted receipts still awaiting an invoice",
				Expected = 0, Actual = openGrn.Count, Ok = true,
				Note = $"open={openGrn.Count} (legacy≤{PurchaseModelCutoffUtc:yyyy-MM-dd}={legacyOpenGrn} · new={newOpenGrn}) · GRNI value={openGrnVal:N2} — set-once guard blocks double-invoicing", Detail = "/Accounting/MatchReceipts" });

			// HM-D58-net: every POSTED subledger document must have a POSTED journal entry (and a Cancelled doc a reversed
			// JE). A doc left Posted with a Reversed JE (or Cancelled with a Posted JE) silently breaks ar_sub/ap_sub — and
			// because THOSE checks compare TOTALS, a positive orphan and a negative one cancel out and vanish (same blind
			// spot we hit on stock_gl). This lists EACH mismatch by id+value (never a sum) so nothing hides, and RAISES
			// failedCount. Legacy prior-session orphans are frozen by id and excluded (kept visible in the Note); only NEW
			// mismatches fail. Covers the six subledger docs the ar_sub/ap_sub sums are built from.
			var docJeLegacy = new HashSet<string> { "PurchaseInvoice:1047", "PurchaseInvoice:1048", "PurchaseReturn:9" };   // frozen legacy (documented, DEV-2026-010)
			var docMis = new List<(string type, int id, decimal amt)>();
			var perType = new Dictionary<string, int>();
			bool Bad(string ds, string js) => (ds == "Posted" && js != "Posted") || (ds == "Cancelled" && js == "Posted");

			var siRows = await (from x in _db.SalesInvoices.AsNoTracking() join je in _db.JournalEntries.AsNoTracking() on x.JournalEntryId equals je.ID where x.CompanyID == companyId select new { x.ID, ds = x.Status, js = je.Status, amt = x.GrandTotalBase ?? x.GrandTotal }).ToListAsync();
			var srRows = await (from x in _db.SalesReturns.AsNoTracking() join je in _db.JournalEntries.AsNoTracking() on x.JournalEntryId equals je.ID where x.CompanyID == companyId select new { x.ID, ds = x.Status, js = je.Status, amt = x.GrandTotalBase ?? x.GrandTotal }).ToListAsync();
			var rcRows = await (from x in _db.Receipts.AsNoTracking() join je in _db.JournalEntries.AsNoTracking() on x.JournalEntryId equals je.ID where x.CompanyID == companyId select new { x.ID, ds = x.Status, js = je.Status, amt = x.AmountBase ?? x.Amount }).ToListAsync();
			var piRows = await (from x in _db.PurchaseInvoices.AsNoTracking() join je in _db.JournalEntries.AsNoTracking() on x.JournalEntryId equals je.ID where x.CompanyID == companyId select new { x.ID, ds = x.Status, js = je.Status, amt = x.GrandTotalBase ?? x.GrandTotal }).ToListAsync();
			var prRows = await (from x in _db.PurchaseReturns.AsNoTracking() join je in _db.JournalEntries.AsNoTracking() on x.JournalEntryId equals je.ID where x.CompanyID == companyId select new { x.ID, ds = x.Status, js = je.Status, amt = x.GrandTotalBase ?? x.GrandTotal }).ToListAsync();
			var payRows = await (from x in _db.Payments.AsNoTracking() join je in _db.JournalEntries.AsNoTracking() on x.JournalEntryId equals je.ID where x.CompanyID == companyId select new { x.ID, ds = x.Status, js = je.Status, amt = x.AmountBase ?? x.Amount }).ToListAsync();
			void Take(string type, IEnumerable<dynamic> rows) { var bad = rows.Where(r => Bad((string)r.ds, (string)r.js)).ToList(); perType[type] = bad.Count; foreach (var b in bad) docMis.Add((type, (int)b.ID, (decimal)b.amt)); }
			Take("SalesInvoice", siRows); Take("SalesReturn", srRows); Take("Receipt", rcRows); Take("PurchaseInvoice", piRows); Take("PurchaseReturn", prRows); Take("Payment", payRows);
			var docNew = docMis.Where(m => !docJeLegacy.Contains($"{m.type}:{m.id}")).ToList();
			res.Add(new IntegrityCheck { Key = "doc_je_status_mismatch", NameAr = "حالة كل مستند توافق حالة قيده المحاسبي", NameEn = "Each document's status matches the status of its journal entry",
				Expected = 0, Actual = docNew.Count, Ok = docNew.Count == 0,
				Note = $"SI={perType["SalesInvoice"]} SR={perType["SalesReturn"]} RCPT={perType["Receipt"]} PI={perType["PurchaseInvoice"]} PR={perType["PurchaseReturn"]} PAY={perType["Payment"]} · legacy(frozen)={docJeLegacy.Count} · new(fail)={docNew.Count}" + (docNew.Count > 0 ? " → " + string.Join(", ", docNew.Select(m => $"{m.type}#{m.id}={m.amt:N2}")) : ""), Detail = "/Accounting/Journals" });

			// HM-7: batches CREATED by a physical count (shelf stock with an unregistered batch). COUNTED — informational,
			// never raises failedCount — but VISIBLE: creation during a count is a door stock enters through with no source
			// document, so a rising count means disguised stock-in masquerading as a count, not a count. By id + qty.
			var createdInCount = await _db.StockCountLines.AsNoTracking()
				.Where(l => l.BatchCreatedInCount && _db.StockCounts.Any(c => c.ID == l.StockCountId && c.CompanyID == companyId))
				.Select(l => new { l.ItemId, l.BatchNo, l.CountedQty }).ToListAsync();
			res.Add(new IntegrityCheck { Key = "batches_created_in_count", NameAr = "عدد الدفعات المنشأة أثناء الجرد", NameEn = "Number of batches created during a stock count",
				Expected = 0, Actual = createdInCount.Count, Ok = true,
				Note = $"created={createdInCount.Count} · qty={createdInCount.Sum(x => x.CountedQty):N3}" + (createdInCount.Count > 0 ? " · " + string.Join(", ", createdInCount.Take(8).Select(x => $"item#{x.ItemId}/{x.BatchNo}={x.CountedQty:N2}")) : "") + " — creation during a count is stock-in without a source; watch the trend", Detail = "/Inventory/StockCounts" });

			return res;
		}

		// DEV-2026-010: documented baseline of the PRE-EXISTING integrity failures, so FailedCount counts only failures ABOVE the
		// baseline — the metric is a live alarm again (0 = clean; any NEW deviation raises it immediately). Explicit key/count only,
		// NO range/tolerance. stock_gl & grni = HM-D16 structural gap whose value moves with every stock/GRNI op → keyed (null).
		// cogs_impact = exactly 2 pre-existing sale lines with no COGS movement; receiptno_dup = exactly 5 pre-existing duplicates →
		// pinned counts, so a RISE adds the excess. Full IDs/values in deploy/AUDIT-DEVIATIONS.md (DEV-2026-010).
		// HM-16: the purchase-model unification go-live. A CONSTANT, not a config setting — a one-time model-change date
		// must not be operator-editable (a config value could be moved forward to hide legacy unbilled-GRNI debt behind
		// the "legacy" bucket). Checks that split before/after this date read it from here. Value = HM-16 apply date.
		public static readonly DateTime PurchaseModelCutoffUtc = new(2026, 8, 3);

		public static readonly Dictionary<string, decimal?> Baseline = new()
		{
			["stock_gl"] = null,     // HM-D16 structural (value fluctuates)
			["grni"] = null,         // HM-D16 structural
			["cogs_impact"] = 2m,    // 2 pre-existing sale lines without a COGS movement
			["receiptno_dup"] = 5m,  // 5 pre-existing duplicate receipt numbers
		};
		// count of failing checks ABOVE the documented baseline (a new failing check, or a pinned-count check that rose)
		/// <summary>The checks that fail ABOVE the documented baseline: a failing check with no baseline entry, or a pinned
		/// count that rose. The one definition the alert, the integrity screen's header and the manual run all count, so
		/// they agree; a failing check at its baseline (keyed structural debt, or a pinned count not exceeded) is known.</summary>
		public static List<IntegrityCheck> AboveBaseline(IEnumerable<IntegrityCheck> checks) =>
			checks.Where(c => !c.Ok && (!Baseline.TryGetValue(c.Key, out var bl) || (bl != null && c.Actual > bl.Value))).ToList();

		/// <summary>The alert a failed run sends, in plain Fusha with the counted noun agreeing with the number
		/// (1 فرقًا واحدًا, 2 فرقين, 3-10 فروق, 11-99 فرقًا, a round hundred فرق), and in English.</summary>
		public static (string TitleAr, string TitleEn, string BodyAr, string BodyEn) AlertText(int n)
		{
			var r = n % 100;
			var countAr = n == 1 ? "فرقًا واحدًا"
				: n == 2 ? "فرقين"
				: r >= 3 && r <= 10 ? n + " فروق"
				: r >= 11 ? n + " فرقًا"
				: n + " فرق";
			return ("تنبيه في مطابقة الحسابات", "Account reconciliation alert",
				"وجد الفحص الدوري " + countAr + " بين الدفاتر الفرعية والحسابات العامة. افتح شاشة فحص السلامة لمعرفة التفاصيل.",
				"The scheduled check found " + n + (n == 1 ? " difference" : " differences") + " between the sub-ledgers and the general ledger. Open the integrity screen for details.");
		}

		public static int BaselineExcess(IEnumerable<IntegrityCheck> checks)
		{
			int excess = 0;
			foreach (var c in checks.Where(x => !x.Ok))
			{
				if (!Baseline.TryGetValue(c.Key, out var bl)) { excess++; continue; }        // a NEW failing check
				if (bl == null) continue;                                                     // keyed structural debt (HM-D16)
				if (c.Actual > bl.Value) excess += (int)Math.Ceiling(c.Actual - bl.Value);    // pinned count rose ⇒ the excess is new
			}
			return excess;
		}

		public async Task<(IntegrityCheckRun run, List<IntegrityCheck> checks)> RunAndLogAsync(int companyId, string source)
		{
			var checks = await RunAsync(companyId);
			int failed = BaselineExcess(checks);   // DEV-2026-010: failures ABOVE the documented baseline only
			var run = new IntegrityCheckRun
			{
				CompanyID = companyId, RunAt = DateTime.UtcNow, Source = source, AllOk = failed == 0, FailedCount = failed,
				Summary = System.Text.Json.JsonSerializer.Serialize(checks.Select(c => new { c.Key, c.NameAr, c.Expected, c.Actual, diff = c.Diff, c.Ok }))
			};
			_db.IntegrityCheckRuns.Add(run);
			await _db.SaveChangesAsync();

			if (failed > 0)
			{
				// notify inventory managers (the financial governance role)
				var managers = await _db.InventoryUserRoles.AsNoTracking().Where(r => r.CompanyID == companyId && r.Role == "InventoryManager").Select(r => r.EmployeeId).Distinct().ToListAsync();
				// plain words for the person who reads it; the check names stay on the integrity screen
				var (titleAr, titleEn, bodyAr, bodyEn) = AlertText(AboveBaseline(checks).Count);   // the screen's header counts the same
				foreach (var m in managers)
					await _notify.NotifyAsync(m, titleAr, titleEn, bodyAr, bodyEn, "Integrity", run.ID);
			}
			return (run, checks);
		}

		public Task<List<IntegrityCheckRun>> RecentRunsAsync(int companyId, int take = 30) =>
			_db.IntegrityCheckRuns.AsNoTracking().Where(r => r.CompanyID == companyId).OrderByDescending(r => r.ID).Take(take).ToListAsync();
	}
}
