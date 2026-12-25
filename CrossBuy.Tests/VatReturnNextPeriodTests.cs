using CrossBuy.BL.Platform.Orchestration;
using Xunit;

namespace CrossBuy.Tests
{
	// sg58 B4 — the new VAT return form offers the period after the latest return, for the same length (the company's own
	// cycle, read the way the Tasks hub reads it); no return, or an irregular latest period, offers six months. It was a fixed
	// 2026-01-01..2026-06-30 whatever the date. Pure: no database.
	public class VatReturnNextPeriodTests
	{
		private static (DateTime, DateTime) P(int y1, int m1, int d1, int y2, int m2, int d2) => (new DateTime(y1, m1, d1), new DateTime(y2, m2, d2));

		[Fact]
		public void No_return_offers_the_half_year_that_contains_today()
		{
			Assert.Equal(P(2026, 1, 1, 2026, 6, 30), VatPeriods.NextOf(Array.Empty<(DateTime, DateTime)>(), new DateTime(2026, 3, 15)));
			Assert.Equal(P(2026, 1, 1, 2026, 6, 30), VatPeriods.NextOf(Array.Empty<(DateTime, DateTime)>(), new DateTime(2026, 6, 30)));
			Assert.Equal(P(2026, 7, 1, 2026, 12, 31), VatPeriods.NextOf(Array.Empty<(DateTime, DateTime)>(), new DateTime(2026, 7, 1)));
			Assert.Equal(P(2027, 7, 1, 2027, 12, 31), VatPeriods.NextOf(Array.Empty<(DateTime, DateTime)>(), new DateTime(2027, 12, 25)));
		}

		[Fact]
		public void The_next_period_follows_the_latest_return_with_its_length()
		{
			// quarterly, out of order in the list: the LATEST end wins
			var q = new[] { P(2026, 4, 1, 2026, 6, 30), P(2026, 1, 1, 2026, 3, 31) };
			Assert.Equal(P(2026, 7, 1, 2026, 9, 30), VatPeriods.NextOf(q, new DateTime(2026, 1, 1)));
			// monthly across the year end
			Assert.Equal(P(2027, 1, 1, 2027, 1, 31), VatPeriods.NextOf(new[] { P(2026, 12, 1, 2026, 12, 31) }, new DateTime(2026, 5, 5)));
			// half-yearly, and a month that ends on the 28th
			Assert.Equal(P(2027, 1, 1, 2027, 6, 30), VatPeriods.NextOf(new[] { P(2026, 7, 1, 2026, 12, 31) }, DateTime.Today));
			Assert.Equal(P(2027, 3, 1, 2027, 3, 31), VatPeriods.NextOf(new[] { P(2027, 2, 1, 2027, 2, 28) }, DateTime.Today));
		}

		[Fact]
		public void An_irregular_latest_period_offers_six_months_from_the_day_after()
		{
			Assert.Equal(P(2026, 3, 16, 2026, 9, 15), VatPeriods.NextOf(new[] { P(2026, 1, 10, 2026, 3, 15) }, DateTime.Today));
		}

		[Fact]
		public void The_form_reads_the_default_and_writes_it_invariant()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			var view = File.ReadAllText(Path.Combine(d!.FullName, "CrossBuy", "Views", "Accounting", "VatReturns.cshtml"));
			Assert.Contains("VatPeriods.NextOf(Model.Select(r => (r.PeriodStart, r.PeriodEnd)), DateTime.Today)", view);
			Assert.Contains("value=\"@nextPeriod.Start.ToString(\"yyyy-MM-dd\", System.Globalization.CultureInfo.InvariantCulture)\"", view);
			Assert.Contains("value=\"@nextPeriod.End.ToString(\"yyyy-MM-dd\", System.Globalization.CultureInfo.InvariantCulture)\"", view);
			Assert.DoesNotContain("2026-01-01", view);
			Assert.DoesNotContain("2026-06-30", view);
		}
	}
}
