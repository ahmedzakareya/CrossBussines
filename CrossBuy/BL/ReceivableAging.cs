using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// =================================================================================================
	// WHAT THE CUSTOMERS OWE, LOADED ONCE: the customers, their posted invoices and every credit against them (receipt
	// allocations at the invoice rate, the unallocated rest of a receipt at its own rate, posted returns against their
	// original invoice), all in the functional currency and dated on or before the day. The receivables aging buckets
	// it; payment reminders (Phase 1 item 14) list its open invoices. One loader, so the two never disagree.
	// =================================================================================================
	public static class ReceivableAging
	{
		public sealed record CustomerRef(int Id, string Name, string? NameEn, int? PaymentTermsDays);

		public sealed record Input(List<CustomerRef> Customers, List<AgingEngine.Invoice> Invoices, List<AgingEngine.Credit> Credits);

		public static async Task<Input> LoadAsync(CrossDbContext db, int companyId, DateTime asOf, CancellationToken ct = default)
		{
			var day = asOf.Date;
			var customers = await db.Customers.AsNoTracking().Where(c => c.CompanyID == companyId)
				.Select(c => new CustomerRef(c.ID, c.Name, c.NameEn, c.PaymentTermsDays)).ToListAsync(ct);
			var terms = customers.ToDictionary(c => c.Id, c => c.PaymentTermsDays);
			// Multi-Currency: age in the functional currency (base columns)
			var invoices = await db.SalesInvoices.AsNoTracking()
				.Where(i => i.CompanyID == companyId && i.Status == "Posted" && i.InvoiceDate <= day)
				.Select(i => new { i.ID, i.CustomerId, i.InvoiceDate, Amount = i.GrandTotalBase ?? i.GrandTotal }).ToListAsync(ct);
			var receipts = await db.Receipts.AsNoTracking()
				.Where(r => r.CompanyID == companyId && r.Status == "Posted" && r.CustomerId != null && r.ReceiptDate <= day)
				.Select(r => new { r.ID, CustomerId = r.CustomerId!.Value, r.ReceiptDate, r.Amount, Base = r.AmountBase ?? r.Amount }).ToListAsync(ct);
			var receiptIds = receipts.Select(r => r.ID).ToList();
			var allocs = await db.ReceiptAllocations.AsNoTracking()
				.Where(a => a.CompanyID == companyId && receiptIds.Contains(a.ReceiptId))
				.Select(a => new { a.ReceiptId, a.SalesInvoiceId, a.ForeignAmount, a.ArBase }).ToListAsync(ct);
			// a posted sales return is a credit to the customer exactly like a receipt, applied to its own invoice first
			var returns = await db.SalesReturns.AsNoTracking()
				.Where(s => s.CompanyID == companyId && s.Status == "Posted" && s.ReturnDate <= day)
				.Select(s => new { s.CustomerId, s.ReturnDate, s.OriginalInvoiceId, Amount = s.GrandTotalBase ?? s.GrandTotal }).ToListAsync(ct);

			var credits = new List<AgingEngine.Credit>();
			foreach (var r in receipts)
			{
				var mine = allocs.Where(a => a.ReceiptId == r.ID).ToList();
				// each allocation clears its invoice at the INVOICE rate (ArBase); the unallocated rest of the
				// receipt is valued at the receipt's own rate.
				foreach (var a in mine) credits.Add(new(r.CustomerId, r.ReceiptDate, a.ArBase, a.SalesInvoiceId));
				var foreignLeft = r.Amount - mine.Sum(a => a.ForeignAmount);
				if (foreignLeft > 0 && r.Amount != 0) credits.Add(new(r.CustomerId, r.ReceiptDate, foreignLeft * (r.Base / r.Amount), null));
			}
			credits.AddRange(returns.Select(s => new AgingEngine.Credit(s.CustomerId, s.ReturnDate, s.Amount, s.OriginalInvoiceId)));

			return new Input(customers,
				invoices.Select(i => new AgingEngine.Invoice(i.ID, i.CustomerId, i.InvoiceDate, AgingEngine.DueDate(i.InvoiceDate, terms.GetValueOrDefault(i.CustomerId)), i.Amount)).ToList(),
				credits);
		}
	}
}
