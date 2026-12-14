namespace CrossBuy.BL
{
	// =================================================================================================
	// AGING, ONCE, FOR BOTH SIDES OF THE BOOKS.
	//
	// Receivables and payables used to age by INVOICE DATE, over EVERY document ever posted, applying every
	// receipt FIFO. Three defects followed:
	//
	//   * Terms ignored. An invoice on 60-day terms showed as 31-60 days old the day after it was due in
	//     the customer's eyes, so the collections list chased people who were not late.
	//   * Not point-in-time. "Aging as of 31 March" counted April's invoices and April's receipts, so a
	//     month-end aging could not be reproduced and did not tie to the month-end ledger.
	//   * Allocations ignored. A receipt the cashier applied to a specific invoice was spread FIFO over the
	//     oldest ones instead, so the invoice that was actually paid still showed as open.
	//
	// The rules here:
	//   1. Only documents dated on or before asOf take part.
	//   2. A credit tied to an invoice (a receipt allocation, a return against its original invoice) settles
	//      THAT invoice first; whatever it does not need joins the party's unallocated pool.
	//   3. The unallocated pool settles the oldest-DUE invoices first.
	//   4. What is left is bucketed by days PAST THE DUE DATE (invoice date + the party's payment terms):
	//      Current = not yet due or up to 30 days late; then 31-60, 61-90, 90+.
	// All amounts are in the functional currency.
	// =================================================================================================
	public static class AgingEngine
	{
		public sealed record Invoice(int Id, int PartyId, DateTime Date, DateTime Due, decimal Amount);

		/// A credit against a party: a receipt/payment (or the unallocated part of one), a return. InvoiceId
		/// set when the credit is tied to a specific invoice.
		public sealed record Credit(int PartyId, DateTime Date, decimal Amount, int? InvoiceId);

		public static DateTime DueDate(DateTime invoiceDate, int? paymentTermsDays)
			=> invoiceDate.Date.AddDays(Math.Max(0, paymentTermsDays ?? 0));

		/// What is still open on one invoice as of the day, after rules 1-3. The aging buckets these; payment reminders
		/// (Phase 1 item 14) list them, so the two never disagree about what a customer owes.
		public sealed record OpenItem(int InvoiceId, int PartyId, DateTime Date, DateTime Due, decimal Open);

		public static List<OpenItem> OpenItems(IEnumerable<Invoice> invoices, IEnumerable<Credit> credits, DateTime asOf)
		{
			var day = asOf.Date;
			var creditsByParty = credits.Where(c => c.Date.Date <= day && c.Amount != 0).GroupBy(c => c.PartyId).ToDictionary(g => g.Key, g => g.ToList());
			var result = new List<OpenItem>();
			foreach (var g in invoices.Where(i => i.Date.Date <= day).GroupBy(i => i.PartyId))
			{
				var invs = g.ToList();
				var open = invs.ToDictionary(i => i.Id, i => i.Amount);
				decimal pool = 0;

				foreach (var c in creditsByParty.GetValueOrDefault(g.Key) ?? new())
				{
					if (c.InvoiceId is int target && open.TryGetValue(target, out var left) && left > 0)
					{
						var used = Math.Min(left, c.Amount);
						open[target] = left - used;
						pool += c.Amount - used;   // an over-allocation spills into the pool, never vanishes
					}
					else pool += c.Amount;
				}

				foreach (var inv in invs.OrderBy(i => i.Due).ThenBy(i => i.Date).ThenBy(i => i.Id))
				{
					if (pool <= 0) break;
					var left = open[inv.Id];
					if (left <= 0) continue;
					var used = Math.Min(left, pool);
					open[inv.Id] = left - used;
					pool -= used;
				}

				foreach (var inv in invs)
					if (open[inv.Id] > 0) result.Add(new OpenItem(inv.Id, inv.PartyId, inv.Date, inv.Due, open[inv.Id]));
			}
			return result;
		}

		public static List<AgingRow> Age(IEnumerable<(int Id, string Name)> parties, IEnumerable<Invoice> invoices, IEnumerable<Credit> credits, DateTime asOf)
		{
			var day = asOf.Date;
			var byParty = OpenItems(invoices, credits, day).GroupBy(i => i.PartyId).ToDictionary(g => g.Key, g => g.ToList());

			var rows = new List<AgingRow>();
			foreach (var (id, name) in parties)
			{
				if (!byParty.TryGetValue(id, out var items)) continue;
				var row = new AgingRow { PartyId = id, Name = name };
				foreach (var it in items)
				{
					var late = (day - it.Due.Date).Days;
					if (late <= 30) row.Current += it.Open;
					else if (late <= 60) row.D30 += it.Open;
					else if (late <= 90) row.D60 += it.Open;
					else row.D90 += it.Open;
				}
				if (row.Total > 0) rows.Add(row);
			}
			return rows.OrderByDescending(r => r.Total).ToList();
		}
	}
}
