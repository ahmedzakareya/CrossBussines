using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// =================================================================================================
	// WHAT HAS BEEN ORDERED, WHAT HAS NOT ARRIVED, AND WHAT ARRIVED WITHOUT A BILL.
	//
	// The purchase-order list is a table of documents with a status column. It answers "which orders
	// exist". It does not answer any of the three questions a buyer actually has:
	//   · WHAT IS STILL COMING — ordered, not fully received.
	//   · WHO IS LATE — the expected date has passed and the goods are not all here. This is the only
	//     figure in the module that names a supplier who has let somebody down.
	//   · WHAT CAME WITHOUT A BILL — goods received, posted into stock, and no supplier invoice
	//     against them. The stock is on the shelf and the liability is real and unrecorded.
	//
	// THE THIRD ONE HAS NO SCREEN AT ALL. It is the goods-received-not-invoiced exposure, and the
	// only way to see it today is to open receipts one at a time and look for a missing invoice link.
	// An accountant closing a month needs exactly this number and the product has never shown it.
	//
	// RECEIVED IS COMPUTED FROM THE LINES, NOT READ OFF THE STATUS. PurchaseOrder.Status goes to
	// "Received" only when EVERY line is complete; a half-delivered order sits at "Approved" and is
	// indistinguishable by status from one where nothing has arrived. The line's own ReceivedQty is
	// what tells them apart, so "still coming" is summed from the lines.
	//
	// READ-ONLY. ProcurementService writes purchasing; this reads it.
	// =================================================================================================
	public sealed record PurchOrderRow(
		int Id, string OrderNo, DateTime OrderDate, DateTime? ExpectedDate,
		int VendorId, string Vendor, string VendorEn,
		string Status, decimal GrandTotal,
		decimal OrderedQty, decimal ReceivedQty, bool AnyReceipt)
	{
		/// Ordered and not all here. A cancelled or closed order is not waiting on anybody.
		public bool Open => Status is "Approved" or "Received" && ReceivedQty < OrderedQty;
		public bool Cancelled => Status == "Cancelled";
		public bool Invoiced => Status == "Closed";
		public decimal Outstanding => Math.Max(0m, OrderedQty - ReceivedQty);

		/// Promised for a date that has gone by, with something still to come.
		public bool Late(DateTime today) => Open && ExpectedDate is DateTime d && d.Date < today;
		public int DaysLate(DateTime today) =>
			ExpectedDate is DateTime d ? Math.Max(0, (int)(today - d.Date).TotalDays) : 0;

		/// <summary>Could this order be turned into a supplier invoice right now?</summary>
		/// <remarks>
		/// MIRRORS ProcurementService.ConvertToInvoiceAsync, which refuses "Closed", refuses
		/// "Cancelled", and requires "Approved" or "Received". Written beside the data rather than
		/// inside the act so the REPORT can count what is ready without asking the writer, and so
		/// the two cannot answer differently. The writer stays the authority: it re-checks all of
		/// this, plus the receipt history the report does not carry.
		/// </remarks>
		public bool CouldInvoice => Status is "Approved" or "Received";
	}

	public sealed record PurchReceiptRow(
		int Id, string ReceiptNo, DateTime ReceiptDate,
		int? VendorId, string Vendor, string VendorEn,
		string Status, decimal TotalCost, int? PurchaseOrderId);

	/// <param name="Counts">
	/// THE EXACT COUNTS, TAKEN BEFORE THE ROWS WERE CLIPPED.
	///
	/// Orders carries only the worst few hundred, because nobody reads further down a list than
	/// that. A COUNT taken from a clipped list is simply wrong, and wrong in the direction that
	/// hides work — it under-reports exactly when there is most of it. The inventory board already
	/// had to learn this and grew a separate CountsAsync for it; doing the same here by carrying
	/// the numbers alongside the rows means the report cannot accidentally count the clipped list.
	/// </param>
	public sealed record PurchBoard(
		IReadOnlyList<PurchOrderRow> Orders,
		IReadOnlyList<PurchReceiptRow> Uninvoiced,
		decimal OnOrderValue,
		decimal UninvoicedValue,
		int VendorCount,
		PurchCounts Counts);

	/// <summary>How many orders of each kind exist, across every row and not just the shown ones.</summary>
	public sealed record PurchCounts(int Open, int Late, int PartlyDelivered, int ReadyToInvoice, int Uninvoiced);

	public sealed class PurchasingBoardService
	{
		private readonly CrossDbContext _db;
		public PurchasingBoardService(CrossDbContext db) { _db = db; }

		private const int MaxRows = 400;

		public async Task<PurchBoard> BoardAsync(int companyId, DateTime today, CancellationToken ct = default)
		{
			var vendors = await _db.Vendors.AsNoTracking()
				.Where(v => v.CompanyID == companyId)
				.Select(v => new { v.ID, v.Name, v.NameEn })
				.ToListAsync(ct);
			var vendorById = vendors.ToDictionary(v => v.ID);

			var orders = await _db.PurchaseOrders.AsNoTracking()
				.Where(p => p.CompanyID == companyId)
				.Select(p => new { p.ID, p.OrderNo, p.OrderDate, p.ExpectedDate, p.VendorId, p.Status, p.GrandTotal })
				.ToListAsync(ct);

			var orderIds = orders.Select(o => o.ID).ToList();
			var lineSums = await _db.PurchaseOrderLines.AsNoTracking()
				.Where(l => orderIds.Contains(l.PurchaseOrderId))
				.GroupBy(l => l.PurchaseOrderId)
				.Select(g => new { Id = g.Key, Ordered = g.Sum(x => x.Qty), Received = g.Sum(x => x.ReceivedQty) })
				.ToListAsync(ct);
			var sumById = lineSums.ToDictionary(x => x.Id);

			// Which orders have a posted receipt at all — "nothing has arrived" and "some has" read
			// very differently to a buyer chasing a supplier.
			var withReceipt = (await _db.GoodsReceipts.AsNoTracking()
				.Where(g => g.CompanyID == companyId && g.PurchaseOrderId != null && g.Status == "Posted")
				.Select(g => g.PurchaseOrderId!.Value).Distinct().ToListAsync(ct)).ToHashSet();

			string VName(int id) => vendorById.TryGetValue(id, out var v) ? v.Name : "#" + id;
			string VNameEn(int id) => vendorById.TryGetValue(id, out var v)
				? DisplayName.Or(v.NameEn, v.Name) : "#" + id;

			var rows = orders.Select(o =>
			{
				var s = sumById.GetValueOrDefault(o.ID);
				return new PurchOrderRow(
					o.ID, o.OrderNo ?? ("#" + o.ID), o.OrderDate, o.ExpectedDate,
					o.VendorId, VName(o.VendorId), VNameEn(o.VendorId),
					o.Status, o.GrandTotal,
					s?.Ordered ?? 0m, s?.Received ?? 0m, withReceipt.Contains(o.ID));
			}).ToList();

			// ---- received, posted into stock, and no supplier invoice against it --------------------
			//
			// InvoiceId null AND the status not already marked Invoiced: the two are set together by
			// ConvertToInvoiceAsync, but a receipt invoiced by another route may carry only the
			// status, and one that carries only the id is still invoiced. Either mark is enough to
			// take it out of the exposure; requiring both would overstate it.
			var uninvoicedRaw = await _db.GoodsReceipts.AsNoTracking()
				.Where(g => g.CompanyID == companyId && g.Status == "Posted"
							&& g.InvoiceId == null)
				.OrderBy(g => g.ReceiptDate)
				.Select(g => new { g.ID, g.ReceiptNo, g.ReceiptDate, g.VendorId, g.Status, g.TotalCost, g.PurchaseOrderId })
				.ToListAsync(ct);

			var uninvoiced = uninvoicedRaw.Select(g => new PurchReceiptRow(
				g.ID, g.ReceiptNo ?? ("#" + g.ID), g.ReceiptDate,
				g.VendorId,
				g.VendorId is int vid ? VName(vid) : "—",
				g.VendorId is int vid2 ? VNameEn(vid2) : "—",
				g.Status, g.TotalCost, g.PurchaseOrderId)).ToList();

			// Counted over EVERY row, before any clipping. See PurchBoard.Counts.
			var counts = new PurchCounts(
				Open: rows.Count(r => r.Open),
				Late: rows.Count(r => r.Late(today)),
				PartlyDelivered: rows.Count(r => r.Open && r.AnyReceipt),
				ReadyToInvoice: rows.Count(r => r.CouldInvoice && r.AnyReceipt),
				Uninvoiced: uninvoiced.Count);

			return new PurchBoard(
				Orders: rows.OrderByDescending(r => r.Late(today))
							.ThenByDescending(r => r.DaysLate(today))
							.ThenByDescending(r => r.Id)
							.Take(MaxRows).ToList(),
				Uninvoiced: uninvoiced.Take(MaxRows).ToList(),
				// Summed over EVERY open row, not the clipped list, for the same reason the counts are.
				// THE VALUE STILL COMING, pro-rated by what has not arrived. A half-received order is
				// not fully outstanding, and counting its whole total would double the exposure
				// against the stock that is already on the shelf.
				OnOrderValue: rows.Where(r => r.Open).Sum(r =>
					r.OrderedQty > 0 ? r.GrandTotal * (r.Outstanding / r.OrderedQty) : r.GrandTotal),
				UninvoicedValue: uninvoiced.Sum(u => u.TotalCost),
				VendorCount: vendors.Count,
				Counts: counts);
		}

		/// <summary>One order with everything the act needs, read fresh.</summary>
		public async Task<PurchOrderRow?> OrderAsync(int companyId, int id, CancellationToken ct = default)
		{
			var board = await BoardAsync(companyId, DateTime.Today, ct);
			var hit = board.Orders.FirstOrDefault(o => o.Id == id);
			if (hit != null) return hit;

			// BoardAsync clips its list; an order outside the worst few hundred is still a real
			// order somebody may name by number, so fall back to reading just that one.
			var o = await _db.PurchaseOrders.AsNoTracking()
				.Where(p => p.CompanyID == companyId && p.ID == id)
				.Select(p => new { p.ID, p.OrderNo, p.OrderDate, p.ExpectedDate, p.VendorId, p.Status, p.GrandTotal })
				.FirstOrDefaultAsync(ct);
			if (o == null) return null;

			var sums = await _db.PurchaseOrderLines.AsNoTracking()
				.Where(l => l.PurchaseOrderId == id)
				.GroupBy(l => l.PurchaseOrderId)
				.Select(g => new { Ordered = g.Sum(x => x.Qty), Received = g.Sum(x => x.ReceivedQty) })
				.FirstOrDefaultAsync(ct);
			var v = await _db.Vendors.AsNoTracking()
				.Where(x => x.ID == o.VendorId && x.CompanyID == companyId)
				.Select(x => new { x.Name, x.NameEn }).FirstOrDefaultAsync(ct);
			bool anyReceipt = await _db.GoodsReceipts.AsNoTracking()
				.AnyAsync(g => g.CompanyID == companyId && g.PurchaseOrderId == id && g.Status == "Posted", ct);

			return new PurchOrderRow(
				o.ID, o.OrderNo ?? ("#" + o.ID), o.OrderDate, o.ExpectedDate,
				o.VendorId, v?.Name ?? ("#" + o.VendorId), DisplayName.Or(v?.NameEn, v?.Name) ?? ("#" + o.VendorId),
				o.Status, o.GrandTotal, sums?.Ordered ?? 0m, sums?.Received ?? 0m, anyReceipt);
		}

		/// <summary>A stock item on this order that has no warehouse to be received into.</summary>
		/// <remarks>
		/// ASKED BEFORE THE PLAN SAYS "READY". PayableService refuses an invoice line whose item
		/// REQUIRES STOCK and carries no warehouse, because the entry would debit inventory for
		/// goods that never enter stock — a real balance against nothing on a shelf. The warehouse
		/// comes from the purchase order, so an order raised without one cannot be invoiced at all
		/// while any of its lines is a stock item.
		///
		/// Returns the first offending item's code, or null when nothing blocks. Mirrors
		/// PayableService's own condition — item type requires stock AND no warehouse — rather than
		/// guessing at it, because a plan that promises what the writer refuses is worse than a
		/// plan that refuses early: the person has already decided by the time it fails.
		/// </remarks>
		public async Task<string?> StockLineWithoutWarehouseAsync(int companyId, int poId, CancellationToken ct = default)
		{
			var po = await _db.PurchaseOrders.AsNoTracking()
				.Where(x => x.ID == poId && x.CompanyID == companyId)
				.Select(x => new { x.WarehouseId }).FirstOrDefaultAsync(ct);
			if (po == null || po.WarehouseId != null) return null;   // a warehouse on the order covers every line

			var itemIds = await _db.PurchaseOrderLines.AsNoTracking()
				.Where(l => l.PurchaseOrderId == poId && l.ItemId != null && l.Qty > 0)
				.Select(l => l.ItemId!.Value).Distinct().ToListAsync(ct);
			if (itemIds.Count == 0) return null;

			var items = await _db.Items.AsNoTracking()
				.Where(i => itemIds.Contains(i.ID) && i.CompanyID == companyId)
				.Select(i => new { i.ItemCode, i.ItemType }).ToListAsync(ct);

			foreach (var i in items)
				if (Models.Context.Inventory.ItemTypes.RequiresStock(i.ItemType))
					return i.ItemCode;
			return null;
		}

		/// <summary>Do this order's receipts already carry invoice history?</summary>
		/// <remarks>
		/// The writer refuses on exactly this and the report cannot see it, so the PLAN asks before
		/// it says "ready" — the alternative is a filled-in plan that fails after the confirmation,
		/// which is the trap the transfer act already fell into once.
		/// </remarks>
		public Task<bool> ReceiptsAlreadyInvoicedAsync(int companyId, int poId, CancellationToken ct = default) =>
			_db.GoodsReceipts.AsNoTracking()
				.AnyAsync(g => g.CompanyID == companyId && g.PurchaseOrderId == poId
							   && (g.InvoiceId != null || g.Status == "Invoiced"), ct);
	}
}
