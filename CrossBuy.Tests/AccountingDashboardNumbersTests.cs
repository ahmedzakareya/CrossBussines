using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL;
using Xunit;

namespace CrossBuy.Tests
{
	// Six defects Primary found on the dashboards and the asset card after 900b2227: a minus drawn after the number
	// on an Arabic page, DSO/DPO of «-50» and «149566» days, an asset card with no decimals, «Auto» in English,
	// an orphan chart on the expense card, and a % axis over the bars of the aging chart.
	public class AccountingDashboardNumbersTests
	{
		private static T InCulture<T>(string name, Func<T> f)
		{
			var (c, u) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
			try { CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = AppCulture(name); return f(); }
			finally { CultureInfo.CurrentCulture = c; CultureInfo.CurrentUICulture = u; }
		}

		// The Arabic culture as Program.cs builds it (FixNumbers): Latin digits, "." and "," — but the NEGATIVE SIGN is
		// left as the culture has it, which is exactly why the page printed U+061C before the minus.
		private static CultureInfo AppCulture(string name)
		{
			var c = new CultureInfo(name);
			if (!name.StartsWith("ar")) return c;
			var nf = c.NumberFormat;
			nf.NumberDecimalSeparator = nf.CurrencyDecimalSeparator = nf.PercentDecimalSeparator = ".";
			nf.NumberGroupSeparator = nf.CurrencyGroupSeparator = nf.PercentGroupSeparator = ",";
			nf.NativeDigits = new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" };
			nf.DigitSubstitution = DigitShapes.None;
			return c;
		}

		private static MoneyFormat Kwd() { var f = new MoneyFormat(null!, null!); f.Use(3); return f; }

		[Fact]
		public void TheCause_ArabicCultureWritesTheMinusBehindAnArabicLetterMark()
		{
			// What the page printed: U+061C then "-". The mark is strong right-to-left, so the sign is drawn after.
			var s = InCulture("ar", () => (-18742.179m).ToString("N3"));
			Assert.Contains('؜', s);
		}

		[Theory]
		[InlineData("ar")] [InlineData("ar-KW")] [InlineData("en")] [InlineData("fr")]
		public void Money_PutsAPlainMinusInFront_InsideALeftToRightIsolate(string culture)
		{
			var s = InCulture(culture, () => Kwd().Money(-18742.179m));
			Assert.DoesNotContain('؜', s);
			Assert.StartsWith("⁦-", s);
			Assert.EndsWith("⁩", s);
			Assert.Equal(InCulture(culture, () => 18742.179m.ToString("N3")), s.Substring(2, s.Length - 3));
		}

		[Fact]
		public void Money_PositiveAndRoundedToZero_AreBare()
		{
			InCulture("ar", () =>
			{
				Assert.Equal(738073.782m.ToString("N3"), Kwd().Money(738073.782m));
				Assert.Equal(0m.ToString("N3"), Kwd().Money(-0.0004m));   // not «-0.000»
				Assert.StartsWith("⁦-", Kwd().Money(-0.0005m));      // rounds away from zero to -0.001
				return 0;
			});
		}

		[Fact]
		public void Signed_CarriesASuffixInsideTheIsolate()
		{
			Assert.Equal("⁦-43.1%⁩", InCulture("ar", () => MoneyFormat.Signed(-43.14m, "0.0", 1, "%")));
			Assert.Equal("81.8%", InCulture("ar", () => MoneyFormat.Signed(81.8m, "0.0", 1, "%")));
		}

		[Theory]
		[InlineData(-18742.179, 130071.107, 349, null)]   // customers in credit: no meaning — the «-50» on screen
		[InlineData(5000, 0, 349, null)]                  // no flow yet
		[InlineData(0, 1000, 349, null)]
		[InlineData(1000, 36500, 365, 10.0)]              // 1000 ÷ (36500 ÷ 365) = 10 days
		[InlineData(638631.486, 1486, 348, 149558.0)]     // a tiny flow: returned as it is; the screen caps at «> 365»
		public void DaysOutstanding_IsNullWhenMeaningless(double balance, double flow, int days, double? want)
		{
			var got = ExecutiveDashboardService.DaysOutstanding((decimal)balance, (decimal)flow, days);
			Assert.Equal(want is double w ? (decimal?)Math.Round((decimal)w) : null, got);
		}

		[Fact]
		public void Executive_ShowsDashForNull_AndCapsPastAYear()
		{
			var src = Src("Views", "Accounting", "Executive.cshtml");
			Assert.Contains("@Days(Model.Dso)", src);
			Assert.Contains("@Days(Model.Dpo)", src);
			Assert.Contains("v is not decimal d ? \"—\" : d > 365 ?", src);
			Assert.DoesNotContain("Model.Dso.ToString", src);
		}

		[Theory]
		[InlineData("Index.cshtml")] [InlineData("Executive.cshtml")]
		public void Dashboards_FormatThroughTheSignedMoney_AndNoEgyptianPound(string view)
		{
			var src = Src("Views", "Accounting", view);
			Assert.Contains("string Money(decimal v) => Fmt.Money(v);", src);
			Assert.DoesNotContain("Localizer[\"EGP\"]", src);   // «ج.م» in the tooltips of a Kuwaiti company
			Assert.Contains("minimumFractionDigits: @Fmt.Decimals", src);
		}

		[Fact]
		public void Executive_RatiosAndPercents_AreSigned_AndParetoIsLeftToRight()
		{
			var src = Src("Views", "Accounting", "Executive.cshtml");
			Assert.Contains("string Pct(decimal v) => MoneyFormat.Signed(v, \"0.0\", 1, \"%\");", src);
			Assert.Contains("string Ratio(decimal v) => MoneyFormat.Signed(v, \"0.00\", 2);", src);
			Assert.Contains("host.setAttribute('dir', 'ltr')", src);
		}

		// Every chart host draws left-to-right: inside the Arabic page ApexCharts mirrored its axes, so the trend
		// chart's y-axis read «80,000-» and the Pareto % axis lay on the bars.
		[Theory]
		[InlineData("Index.cshtml", "acc_trend_chart")] [InlineData("Index.cshtml", "acc_pos_chart")]
		[InlineData("Executive.cshtml", "exec_rev_chart")] [InlineData("Executive.cshtml", "exec_exp_chart")] [InlineData("Executive.cshtml", "exec_net_chart")]
		public void ChartHosts_DrawLeftToRight(string view, string id)
		{
			Assert.Contains("<div id=\"" + id + "\" dir=\"ltr\"", Src("Views", "Accounting", view));
		}

		[Fact]
		public void ExpenseCard_HasNoOrphanChart()
		{
			var src = Src("Views", "Accounting", "Index.cshtml");
			Assert.DoesNotContain("acc_exp_chart", src);
		}

		[Fact]
		public void AssetCard_CountUpsKeepTheCompanyDecimals()
		{
			var src = Src("Views", "Accounting", "FixedAssetDetail.cshtml");
			var ups = Regex.Matches(src, @"<[^>]*data-kt-countup=""true""[^>]*>").Select(m => m.Value).ToList();
			Assert.Equal(4, ups.Count);
			Assert.All(ups, u => Assert.Contains("data-kt-countup-decimal-places=\"@Fmt.Decimals\"", u));
		}

		[Fact]
		public void JournalType_EveryCodeTheCodeWrites_HasAWordInArEnFr()
		{
			// every JournalType the services write, by literal or by constant
			var codes = new HashSet<string>();
			foreach (var f in Directory.GetFiles(Path.Combine(Root(), "CrossBuy", "BL"), "*.cs", SearchOption.AllDirectories)
				.Concat(Directory.GetFiles(Path.Combine(Root(), "CrossBuy", "Controllers"), "*.cs", SearchOption.AllDirectories)))
				foreach (Match m in Regex.Matches(File.ReadAllText(f), @"JournalType\s*=\s*""([A-Za-z]+)"""))
					codes.Add(m.Groups[1].Value);
			Assert.Contains("Auto", codes);
			var missing = codes.Where(c => JournalTypeText.Key(c) == null).ToList();
			Assert.True(missing.Count == 0, "no word for: " + string.Join(", ", missing));
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var resx = Src("Resources", "SharedResources." + lang + ".resx");
				var have = new HashSet<string>(Regex.Matches(resx, @"<data name=""([^""]+)""").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)));
				var absent = JournalTypeText.Keys.Values.Where(k => !have.Contains(k)).ToList();
				Assert.True(absent.Count == 0, lang + " lacks: " + string.Join(", ", absent));
			}
		}

		[Theory]
		[InlineData("Index.cshtml", "@e.JournalType<")] [InlineData("MovementSummary.cshtml", "@j.JournalType<")]
		public void NoScreenPrintsTheRawTypeCode(string view, string raw)
		{
			var src = Src("Views", "Accounting", view);
			Assert.DoesNotContain(raw, src);
			Assert.Contains("JournalTypeText.Key(", src);
		}

		[Fact]
		public void JournalList_UsesTheSharedMap_NotASecondCopy()
		{
			var src = Src("Views", "Accounting", "_JournalRows.cshtml");
			Assert.Contains("JournalTypeText.Key(t)", src);
			Assert.DoesNotContain("\"Auto\" => SR[\"Auto\"]", src);
		}

		private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(parts).ToArray()));
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root not found");
		}
	}
}
