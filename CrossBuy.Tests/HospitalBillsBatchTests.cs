using System.IO;
using Xunit;

namespace CrossBuy.Tests
{
	/// Load test 2026-12-29: the bills list computed each bill on its own (about 12-15 queries a bill, up to 300 bills, on
	/// every open of the list and every page of its table). The list now reads what every bill reads the same way once,
	/// and still computes each bill through the one copy of the arithmetic.
	public class HospitalBillsBatchTests
	{
		private static string Src()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
			{
				var f = Path.Combine(d.FullName, "CrossBuy", "BL", "Hospital", "HospitalBillingService.cs");
				if (File.Exists(f)) return File.ReadAllText(f).Replace("\r\n", "\n");
			}
			throw new FileNotFoundException("HospitalBillingService.cs");
		}

		[Fact]
		public void One_bill_and_the_list_share_one_computation()
		{
			var s = Src();
			Assert.Contains("=> BillCoreAsync(ctx, billId, nowUtc, null, ct);", s);
			Assert.Contains("var batch = await BatchAsync(ctx, rows.Select(x => x.b).ToList(), rows.Select(x => x.p), ct);", s);
			Assert.Contains("var v = await BillCoreAsync(ctx, x.b.ID, nowUtc, batch, ct);", s);
			// the totals line is written once
			Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(s, @"new HospitalBillTotals\(").Count);
		}

		[Fact]
		public void The_batch_reads_what_the_single_bill_reads()
		{
			var s = Src();
			// charity: approved grants only, as HospitalCharityService.WaivedAsync; a missing table reads 0
			Assert.Contains("g.Status == HospitalCharityStatus.Approved)", s);
			Assert.Contains("catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { waived = new(); }", s);
			Assert.Contains("catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208) { credited = new(); }", s);
			// lines and payments keep their order
			Assert.Contains("batch.Lines[bill.ID].OrderBy(l => l.ID).ToList()", s);
			Assert.Contains("batch.Payments[bill.ID].OrderBy(p => p.ReceivedAt).ToList()", s);
			// what depends on the bill itself is still read per bill
			Assert.Contains("lines.AddRange(await RunningAccommodationAsync(ctx, bill, settings, nowUtc, ct));", s);
			Assert.Contains("var (cover, amounts, insurer) = await CoverAsync(ctx, bill, lines, nowUtc, ct);", s);
		}
	}
}
