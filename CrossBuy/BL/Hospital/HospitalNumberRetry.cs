using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL — A RUNNING NUMBER THAT TWO DESKS REACH AT ONCE (load test round 2, 2026-12-29). A file number, a bill
	// number and a receipt number are "one past the highest issued"; two requests in the same moment compute the same
	// one and the unique index refuses the second. Measured with 10 users writing at once: 2 of 98 registrations and 2 of
	// 82 payments failed with a raw database error, and 8 of 90 signed visits were left WITHOUT A BILL (the bill opener
	// took the number clash for "another request opened this visit's bill", found none, and the signature went on).
	// The unique index stays the judge; the loser takes the next number and saves again, a few times, after a short
	// random pause so the two do not meet again. Any other refusal is thrown as before.
	// ==========================================================================================
	public static class HospitalNumberRetry
	{
		public const int Attempts = 8;
		public const string MrnIndex = "UX_HospitalPatients_Mrn";
		public const string BillNoIndex = "UX_HospitalBills_No";
		public const string ReceiptIndex = "UX_HospitalPayments_Receipt";

		/// The refusal is this unique index (the number), not another key.
		public static bool IsClash(DbUpdateException ex, string index)
		{
			for (Exception? e = ex; e != null; e = e.InnerException)
				if (e.Message.Contains(index, StringComparison.Ordinal)) return true;
			return false;
		}

		public static Task PauseAsync(int attempt, CancellationToken ct) => Task.Delay(Random.Shared.Next(5, 15 + 20 * attempt), ct);

		/// Saves; on a clash of `index` calls `renumber` (which sets the next number) and saves again, up to Attempts times.
		public static async Task SaveAsync(DbContext db, string index, Func<Task> renumber, CancellationToken ct)
		{
			for (int attempt = 1; ; attempt++)
			{
				try { await db.SaveChangesAsync(ct); return; }
				catch (DbUpdateException ex) when (attempt < Attempts && IsClash(ex, index))
				{
					await PauseAsync(attempt, ct);
					await renumber();
				}
			}
		}
	}
}
