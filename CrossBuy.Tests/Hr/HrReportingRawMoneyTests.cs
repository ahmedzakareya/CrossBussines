using CrossBuy.BL.Hr;
using Xunit;

namespace CrossBuy.Tests.Hr
{
	// Follow-up to §8 P0-1 (9599c930): the HR gratuity reporting source had started injecting ICurrencyRounding, which
	// broke ReportingDiWiringTests. Reporting sources emit raw decimals and the Viewer rounds (HyperDatasets.cs rule).
	// Pure + source pins: no database.
	public class HrReportingRawMoneyTests
	{
		[Fact] public void Raw_never_rounds() => Assert.Equal(1m / 3m, HrMoney.Raw.R(1m / 3m));

		[Fact]
		public void Hr_reporting_sources_inject_no_currency_rounding()
		{
			var d = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
			while (d != null && !System.IO.Directory.Exists(System.IO.Path.Combine(d.FullName, "CrossBuy", "Controllers"))) d = d.Parent;
			Assert.NotNull(d);
			var s = System.IO.File.ReadAllText(System.IO.Path.Combine(d!.FullName, "CrossBuy/BL/Reporting/HrAnalyticsDatasets.cs"));
			// no rounding service injected: neither a constructor parameter nor a field of that type (a comment may name it)
			Assert.DoesNotMatch(@"ICurrencyRounding\??\s+\w+\s*[,)]", s);
			Assert.DoesNotMatch(@"readonly\s+ICurrencyRounding", s);
			Assert.Contains("HrGratuityProvisionService.RawForReporting(_db)", s);
		}
	}
}
