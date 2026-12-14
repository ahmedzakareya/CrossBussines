using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Localization;
using Microsoft.Extensions.Localization;
using Xunit;

namespace CrossBuy.Tests
{
	// The Accounting dashboard (Index) and the executive dashboard (Executive): Design found green on the first (the
	// fiscal-year badge, «Balanced», the Revenue line, the AR/Profit/Liquid chips) and a tile titled «Net Income {0}»
	// with the year never filled in. The cause of the second is the localizer: Localizer["key", args] is a
	// LocalizedHtmlString whose .Value is the raw format string — the arguments are applied only when Razor writes it.
	// A tuple field takes .Value, so the year was lost. GetString(key, args) formats at once.
	public class AccountingDashboardBrandTests
	{
		private sealed class FakeStrings : IStringLocalizer
		{
			public LocalizedString this[string name] => new(name, name);
			public LocalizedString this[string name, params object[] arguments] => new(name, string.Format(name, arguments));
			public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => Array.Empty<LocalizedString>();
		}

		[Fact]
		public void IndexerValue_IsTheRawFormat_GetStringFillsTheYear()
		{
			var L = new HtmlLocalizer(new FakeStrings());
			// The trap the two views fell into: .Value of the indexer keeps «{0}».
			Assert.Equal("Net Income {0}", L["Net Income {0}", 2026].Value);
			// The fix the views now use.
			Assert.Equal("Net Income 2026", L.GetString("Net Income {0}", 2026).Value);
		}

		public static IEnumerable<object[]> Views => new[] { new object[] { "Index.cshtml" }, new object[] { "Executive.cshtml" } };

		[Theory, MemberData(nameof(Views))]
		public void NoFormattedLabel_IsReadThroughIndexerValue(string view)
		{
			var src = Src("Views", "Accounting", view);
			var bad = Regex.Matches(src, @"Localizer\[""[^""]*\{0\}[^""]*""\s*,[^\]]*\]\.Value").Select(m => m.Value).ToList();
			Assert.True(bad.Count == 0, view + ": " + string.Join(" | ", bad));
			Assert.Contains("Localizer.GetString(\"Net Income {0}\", Model.Year).Value", src);
		}

		[Theory, MemberData(nameof(Views))]
		public void NoGreenAndNoAmber(string view)
		{
			// No exception, not even «Posted»: the owner's no-green ban overrides the theme's green-means-posted.
			// "info" is the theme's cyan/purple: not a brand colour either (no per-item rainbow).
			var src = Src("Views", "Accounting", view);
			var bad = Regex.Matches(src, @"""success""|""warning""|""info""|\b(text|bg|badge|badge-light|bg-light|btn|btn-light)-(success|warning|info)\b|#2f9e6e|#17C653|#F6C000|#ffc107", RegexOptions.IgnoreCase)
				.Select(m => m.Value).ToList();
			Assert.True(bad.Count == 0, view + ": " + string.Join(" | ", bad));
		}

		[Fact]
		public void PostedEntries_ReadAsDone_InTheBrandShade()
		{
			Assert.Contains("\"Posted\" => \"primary\"", Src("Views", "Accounting", "Index.cshtml"));
		}

		[Fact]
		public void BalancedBadge_StaysLegibleOnTheBlueCard()
		{
			// «Balanced» sits on the #145DBF card; a solid primary badge would vanish into it, so it is the light badge.
			var src = Src("Views", "Accounting", "Index.cshtml");
			Assert.Contains("badge-@(Model.IsBalanced ? \"light\" : \"light-danger\")", src);
		}

		// IViewLocalizer reads the view's OWN resx (Resources/Views/Accounting/<View>.ar.resx), not SharedResources: a key
		// that lives only in SharedResources falls through and the page shows the English key — the asset card showed
		// «Cost center» on an Arabic page this way. Every Localizer["…"] key of these views must be in the view's resx.
		[Theory]
		[InlineData("Index")] [InlineData("Executive")] [InlineData("FixedAssets")] [InlineData("FixedAssetDetail")] [InlineData("AssetCategories")]
		public void EveryViewLocalizerKey_IsInTheViewsOwnArabicResx(string view)
		{
			var src = Src("Views", "Accounting", view + ".cshtml");
			var resx = Src("Resources", "Views", "Accounting", view + ".ar.resx");
			var have = new HashSet<string>(Regex.Matches(resx, @"<data name=""([^""]+)""").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)));
			var missing = Regex.Matches(src, @"\bLocalizer(?:\.GetString\(|\[)""([^""]+)""").Select(m => m.Groups[1].Value).Distinct().Where(k => !have.Contains(k)).ToList();
			Assert.True(missing.Count == 0, view + " missing: " + string.Join(" | ", missing));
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
