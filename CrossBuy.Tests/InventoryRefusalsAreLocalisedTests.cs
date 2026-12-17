using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// The inventory and work-order screens put the service's refusal into TempData["InvErr"]. StockService and
	// ManufService answer in English by convention (no localizer in the writers), so a raw `: err;` showed
	// "The work order is already complete" in English on the Arabic screen. Every such line now goes through the
	// localizer; a message with no key still renders its own English text, so nothing that worked changes.
	public class InventoryRefusalsAreLocalisedTests
	{
		[Fact]
		public void No_inventory_refusal_reaches_the_screen_untranslated()
		{
			var src = Src("Controllers", "InventoryController.cs");
			Assert.Empty(Regex.Matches(src, @"TempData\[ok \? ""InvMsg"" : ""InvErr""\] = ok \? L\[""[^""]+""\]\.Value : err;"));
			Assert.DoesNotMatch(@"\.Value, produced\)\)\s*:\s*err;", src);
			Assert.True(Regex.Matches(src, Regex.Escape(@": L[err ?? """"].Value;")).Count >= 28);
		}

		[Theory]
		[InlineData("The work order is already complete", "أمر التشغيل مكتمل بالفعل")]
		[InlineData("A completed order cannot be cancelled", "لا يمكن إلغاء أمر مكتمل")]
		[InlineData("Release the order first so the materials are charged to WIP", "أطلق الأمر أولًا حتى تُحمَّل المواد على الإنتاج تحت التشغيل")]
		public void The_work_order_refusals_have_arabic(string key, string arabic)
		{
			var ar = Src("Resources", "SharedResources.ar.resx");
			Assert.Contains("name=\"" + key + "\"", ar);
			Assert.Contains(arabic, ar);
		}

		private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(parts).ToArray()));
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy"))) d = d.Parent;
			return d!.FullName;
		}
	}
}
