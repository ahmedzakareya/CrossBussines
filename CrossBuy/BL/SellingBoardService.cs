using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// =================================================================================================
	// WHAT WAS SOLD, WHAT LEFT THE WAREHOUSE, AND WHAT LEFT WITHOUT A BILL.
	//
	// The mirror of the purchasing board, and the mirror matters: the buying side's worst number was
	// goods received with no supplier invoice — a liability outside the books. The SELLING side has
	// the same shape pointing the other way, and it is worse for the company:
	//
	//     GOODS DELIVERED TO A CUSTOMER WITH NO SALES INVOICE AGAINST THEM.
	//
	// That is stock that has left the building and revenue nobody has asked for. The customer has
	// their goods; the company has neither the goods nor the money nor a document saying it is owed
	// anything. An unbilled delivery does not age into a debt — it ages into nothing at all, because
	// no receivable exists to chase.
	//
	// Nowhere in the product shows it. DeliveryNote.InvoiceId is simply null, and the deliveries
	// list has no column for it.
	//
	// "DELIVERED" IS COMPUTED FROM THE LINES, exactly as "received" is on the buying side:
	// SalesOrder.Status reaches "Closed" only on conversion, so a half-shipped order is
	// indistinguishable by status from one where nothing has gone out. SalesOrderLine.DeliveredQty
	// is what tells them apart.
	//
	// READ-ONLY. SellingService writes; this reads.
	// =================================================================================================
	public sealed record SellOrderRow(
		int Id, string OrderNo, DateTime OrderDate, DateTime? ExpectedDate,
		int CustomerId, string Customer, string CustomerEn,
		string Status, decimal GrandTotal,
		decimal OrderedQty, decimal DeliveredQty, bool AnyDelivery)
	{
		/// Sold and not all gone out. A cancelled or invoiced order owes nobody a delivery.
		public bool Open => Status is not ("Closed" or "Cancelled") && DeliveredQty < OrderedQty;
		public bool Cancelled => Status == "Cancelled";
		public bool Invoiced => Status == "Closed";
		public decimal Outstanding => Math.Max(0m, OrderedQty - DeliveredQty);

		/// Promised for a date that has gone by, with something still to ship. This is the figure a
		/// customer telephones about.
		public bool Late(DateTime today) => Open && ExpectedDate is DateTime d && d.Date < today;
		public int DaysLate(DateTime today) =>
			ExpectedDate is DateTime d ? Math.Max(0, (int)(today - d.Date).TotalDays) : 0;

		/// <summary>Could this order become a sales invoice right now?</summary>
		/// <remarks>
		/// Mirrors SellingService.ConvertToInvoiceAsync, which refuses "Closed" and "Cancelled".
		/// It ALSO refuses when every posted delivery on the order has already been invoiced — that
		/// one needs a second query and lives in UninvoicedDeliveryAsync, because the report counts
		/// with this and the plan must not say "ready" on something the writer will turn down.
		/// </remarks>
		public bool CouldInvoice => Status is not ("Closed" or "Cancelled");
	}

	public sealed record SellDeliveryRow(
		int Id, string DeliveryNo, DateTime DeliveryDate,
		int? CustomerId, string Customer, string CustomerEn,
		decimal TotalCost, int? SalesOrderId);

	public sealed record SellCounts(int Open, int Late, int PartlyDelivered, int Uninvoiced);

	public sealed record SellBoard(
		IReadOnlyList<SellOrderRow> Orders,
		IReadOnlyList<SellDeliveryRow> Uninvoiced,
		decimal OpenValue,
		decimal UninvoicedValue,
		int CustomerCount,
		SellCounts Counts);

	public sealed class SellingBoardService
	{
		private readonly CrossDbContext _db;
		public SellingBoardService(CrossDbContext db) { _db = db; }

		private const int MaxRows = 400;

		public async Task<SellBoard> BoardAsync(int companyId, DateTime today, CancellationToken ct = default)
		{
			var customers = await _db.Customers.AsNoTracking()
				.Where(c => c.CompanyID == companyId)
				.Select(c => new { c.ID, c.Name, c.NameEn })
				.ToListAsync(ct);
			var byId = customers.ToDictionary(c => c.ID);
			string CName(int id) => byId.TryGetValue(id, out var c) ? c.Name : "#" + id;
			string CNameEn(int id) => byId.TryGetValue(id, out var c) ? DisplayName.Or(c.NameEn, c.Name) : "#" + id;

			var orders = await _db.SalesOrders.AsNoTracking()
				.Where(o => o.CompanyID == companyId)
				.Select(o => new { o.ID, o.OrderNo, o.OrderDate, o.ExpectedDate, o.CustomerId, o.Status, o.GrandTotal })
				.ToListAsync(ct);

			var ids = orders.Select(o => o.ID).ToList();
			var sums = (await _db.SalesOrderLines.AsNoTracking()
					.Where(l => ids.Contains(l.SalesOrderId) && l.ItemId != null)   // goods only: a fee line never ships
					.GroupBy(l => l.SalesOrderId)
					.Select(g => new { Id = g.Key, Ordered = g.Sum(x => x.Qty), Delivered = g.Sum(x => x.DeliveredQty) })
					.ToListAsync(ct))
				.ToDictionary(x => x.Id);

			var shipped = (await _db.DeliveryNotes.AsNoTracking()
				.Where(d => d.CompanyID == companyId && d.SalesOrderId != null && d.Status == "Posted")
				.Select(d => d.SalesOrderId!.Value).Distinct().ToListAsync(ct)).ToHashSet();

			var rows = orders.Select(o =>
			{
				var s = sums.GetValueOrDefault(o.ID);
				return new SellOrderRow(
					o.ID, o.OrderNo ?? ("#" + o.ID), o.OrderDate, o.ExpectedDate,
					o.CustomerId, CName(o.CustomerId), CNameEn(o.CustomerId),
					o.Status, o.GrandTotal,
					s?.Ordered ?? 0m, s?.Delivered ?? 0m, shipped.Contains(o.ID));
			}).ToList();

			// ---- OUT OF THE DOOR AND NEVER BILLED ----------------------------------------------------
			var raw = await _db.DeliveryNotes.AsNoTracking()
				.Where(d => d.CompanyID == companyId && d.Status == "Posted" && d.InvoiceId == null)
				.OrderBy(d => d.DeliveryDate)
				.Select(d => new { d.ID, d.DeliveryNo, d.DeliveryDate, d.CustomerId, d.TotalCost, d.SalesOrderId })
				.ToListAsync(ct);

			var uninvoiced = raw.Select(d => new SellDeliveryRow(
				d.ID, d.DeliveryNo ?? ("#" + d.ID), d.DeliveryDate,
				d.CustomerId,
				d.CustomerId is int ci ? CName(ci) : "—",
				d.CustomerId is int ci2 ? CNameEn(ci2) : "—",
				d.TotalCost, d.SalesOrderId)).ToList();

			// Counted over EVERY row, before clipping. A count off a clipped list under-reports
			// exactly when there is most to report.
			var counts = new SellCounts(
				Open: rows.Count(r => r.Open),
				Late: rows.Count(r => r.Late(today)),
				PartlyDelivered: rows.Count(r => r.Open && r.AnyDelivery),
				Uninvoiced: uninvoiced.Count);

			return new SellBoard(
				Orders: rows.OrderByDescending(r => r.Late(today))
							.ThenByDescending(r => r.DaysLate(today))
							.ThenByDescending(r => r.Id)
							.Take(MaxRows).ToList(),
				Uninvoiced: uninvoiced.Take(MaxRows).ToList(),
				// Pro-rated by what has NOT gone out, so a half-shipped order is not counted whole.
				OpenValue: rows.Where(r => r.Open).Sum(r =>
					r.OrderedQty > 0 ? r.GrandTotal * (r.Outstanding / r.OrderedQty) : r.GrandTotal),
				UninvoicedValue: uninvoiced.Sum(u => u.TotalCost),
				CustomerCount: customers.Count,
				Counts: counts);
		}

		public async Task<SellOrderRow?> OrderAsync(int companyId, int id, CancellationToken ct = default)
		{
			var board = await BoardAsync(companyId, DateTime.Today, ct);
			var hit = board.Orders.FirstOrDefault(o => o.Id == id);
			if (hit != null) return hit;

			var o = await _db.SalesOrders.AsNoTracking()
				.Where(x => x.CompanyID == companyId && x.ID == id)
				.Select(x => new { x.ID, x.OrderNo, x.OrderDate, x.ExpectedDate, x.CustomerId, x.Status, x.GrandTotal })
				.FirstOrDefaultAsync(ct);
			if (o == null) return null;

			var s = await _db.SalesOrderLines.AsNoTracking()
				.Where(l => l.SalesOrderId == id && l.ItemId != null)   // goods only: a fee line never ships
				.GroupBy(l => l.SalesOrderId)
				.Select(g => new { Ordered = g.Sum(x => x.Qty), Delivered = g.Sum(x => x.DeliveredQty) })
				.FirstOrDefaultAsync(ct);
			var c = await _db.Customers.AsNoTracking()
				.Where(x => x.ID == o.CustomerId && x.CompanyID == companyId)
				.Select(x => new { x.Name, x.NameEn }).FirstOrDefaultAsync(ct);
			bool any = await _db.DeliveryNotes.AsNoTracking()
				.AnyAsync(d => d.CompanyID == companyId && d.SalesOrderId == id && d.Status == "Posted", ct);

			return new SellOrderRow(
				o.ID, o.OrderNo ?? ("#" + o.ID), o.OrderDate, o.ExpectedDate,
				o.CustomerId, c?.Name ?? ("#" + o.CustomerId), DisplayName.Or(c?.NameEn, c?.Name) ?? ("#" + o.CustomerId),
				o.Status, o.GrandTotal, s?.Ordered ?? 0m, s?.Delivered ?? 0m, any);
		}

		/// <summary>Is there a posted delivery on this order that has NOT been invoiced yet?</summary>
		/// <remarks>
		/// SellingService refuses with "Every delivery on this order has already been invoiced.
		/// Deliver the remaining quantity first, then invoice it." when an order HAS deliveries and
		/// all of them are billed. The plan asks first, so the refusal arrives before the person
		/// commits rather than after — the same lesson the transfer and the purchase-invoice acts
		/// each had to learn once.
		///
		/// An order with NO deliveries at all is a different case and is not blocked here: the
		/// writer allows it, and the act warns instead.
		/// </remarks>
		public async Task<(bool anyDelivery, bool anyUninvoiced)> DeliveryStateAsync(
			int companyId, int soId, CancellationToken ct = default)
		{
			var rows = await _db.DeliveryNotes.AsNoTracking()
				.Where(d => d.CompanyID == companyId && d.SalesOrderId == soId && d.Status == "Posted")
				.Select(d => d.InvoiceId)
				.ToListAsync(ct);
			return (rows.Count > 0, rows.Any(x => x == null));
		}
	}
}
