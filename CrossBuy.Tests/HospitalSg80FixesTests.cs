using System.Globalization;
using System.IO;
using System.Resources;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg80 — a name typed with Arabic-Indic digits («جناح ١», «أموكسيسيلين ٥٠٠ ملغ») is shown with Latin ones, through
	// HospitalUi.Name. The views read through TestSourceRoot (a staged root in the landing run).
	// ==========================================================================================
	public class HospitalSg80FixesTests
	{
		// Sites that keep DisplayName.Of on purpose: the name goes into a data-* attribute, a script or JSON that a script
		// may send back, so the stored spelling stays. A file may hold at most this many; a new call shows text through Name.
		static readonly Dictionary<string, int> Kept = new()
		{
			["Hospital/BreakGlassGate.cshtml"] = 1,
			["Hospital/Calls.cshtml"] = 1,
			["Hospital/ConsentSign.cshtml"] = 1,
			["Hospital/Consult.cshtml"] = 3,
			["Hospital/DentalPlan.cshtml"] = 1,
			["Hospital/Map.cshtml"] = 1,
			["Hospital/Nursing.cshtml"] = 1,
			["Shared/_HospitalCalls.cshtml"] = 1,
		};

		static IEnumerable<string> Views(string root)
		{
			var v = Path.Combine(root, "CrossBuy", "Views");
			return Directory.GetFiles(Path.Combine(v, "Hospital"), "*.cshtml", SearchOption.AllDirectories)
				.Concat(Directory.GetFiles(Path.Combine(v, "ConsultPortal"), "*.cshtml", SearchOption.AllDirectories))
				.Concat(Directory.GetFiles(Path.Combine(v, "Shared"), "_Hospital*.cshtml"));
		}

		[Fact]
		public void Hospital_views_show_names_through_HospitalUi_Name()
		{
			var root = TestSourceRoot.Find();
			var over = new List<string>(); int files = 0;
			foreach (var f in Views(root))
			{
				files++;
				var rel = Path.GetRelativePath(Path.Combine(root, "CrossBuy", "Views"), f).Replace('\\', '/');
				var n = Regex.Matches(File.ReadAllText(f), @"DisplayName\.Of\(").Count;
				if (n > Kept.GetValueOrDefault(rel)) over.Add($"{rel}: {n} > {Kept.GetValueOrDefault(rel)}");
			}
			Assert.True(files > 250, "the views were not found");
			Assert.True(over.Count == 0, "show the name through HospitalUi.Name: " + string.Join("; ", over));
		}

		[Theory]
		[InlineData("جناح ١ — باطنة رجال", "Ward 1", "جناح 1 — باطنة رجال")]
		[InlineData("أموكسيسيلين ٥٠٠ ملغ — ٢١ كبسولة", null, "أموكسيسيلين 500 ملغ — 21 كبسولة")]
		[InlineData(null, "Room ۲", "Room 2")]
		public void A_name_is_shown_with_Latin_digits(string? ar, string? en, string shown)
		{
			var was = CultureInfo.CurrentUICulture;
			try { CultureInfo.CurrentUICulture = new CultureInfo("ar"); Assert.Equal(shown, HospitalUi.Name(ar, en)); }
			finally { CultureInfo.CurrentUICulture = was; }
		}

		[Fact]
		public void Zero_minutes_read_as_Arabic_counts_zero()
		{
			// F19: «0 دقائق» on the support desk and the pharmacy queue
			var rm = new ResourceManager("CrossBuy.Resources.HospitalResources", typeof(CrossBuy.HospitalResources).Assembly);
			Assert.Equal("0 دقيقة", HospitalUi.Duration(0, k => rm.GetString(k, new CultureInfo("ar")) ?? k));
			Assert.Equal("سم", rm.GetString("cm", new CultureInfo("ar")));
		}
	}
}
