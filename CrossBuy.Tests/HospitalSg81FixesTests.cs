using System.Collections;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg81 — minutes counted as Arabic counts them in every sentence that names them, one count rule for page scripts,
	// the strength unit in the reader's language. Resources are read from the compiled satellites; the script through
	// TestSourceRoot (a staged root in the landing run).
	// ==========================================================================================
	public class HospitalSg81FixesTests
	{
		static readonly ResourceManager Rm = new("CrossBuy.Resources.HospitalResources", typeof(CrossBuy.HospitalResources).Assembly);
		static Func<string, string> T(string c) => k => Rm.GetString(k, new CultureInfo(c)) ?? k;

		[Theory]
		[InlineData(0, "0 دقيقة", "0 minutes")]
		[InlineData(1, "دقيقة واحدة", "1 minute")]
		[InlineData(2, "دقيقتان", "2 minutes")]
		[InlineData(5, "5 دقائق", "5 minutes")]
		[InlineData(11, "11 دقيقة", "11 minutes")]
		[InlineData(30, "30 دقيقة", "30 minutes")]
		public void Minutes_agree_with_their_number(int n, string ar, string en)
		{
			Assert.Equal(ar, HospitalUi.Minutes(n, T("ar")));
			Assert.Equal(en, HospitalUi.Minutes(n, T("en")));
			Assert.Equal("التصعيد بعد 5 دقائق", string.Format(T("ar")("Escalation after {0}"), HospitalUi.Minutes(5, T("ar"))));
		}

		[Fact]
		public void No_Arabic_sentence_puts_a_number_after_a_minutes_label()
		{
			// it read «التصعيد بعد (بالدقائق): 5», «الدقائق: 27»; a label that only names its unit («المدة (بالدقائق)») is right and stays
			var set = Rm.GetResourceSet(new CultureInfo("ar"), true, false)!;
			var bad = new List<string>();
			foreach (DictionaryEntry e in set)
				if (e.Value is string v && Regex.IsMatch(v, @"(?:بالدقائق|الدقائق)[^{.،؛<]*:\s*\S*\s*\{\d\}")) bad.Add((string)e.Key);
			Assert.True(bad.Count == 0, "label form left in: " + string.Join(", ", bad));
		}

		[Theory]
		[InlineData(0, "few")]
		[InlineData(1, "one")]
		[InlineData(2, "two")]
		[InlineData(5, "few")]
		[InlineData(11, "many")]
		[InlineData(27, "many")]
		public void The_count_rule_the_scripts_share_is_the_one_the_pages_use(int n, string form)
		{
			Assert.Equal(form, HospitalUi.CountForm(n));
			// cbCountForm in hospital-ui.js holds the same rule, written once for every page script
			var js = File.ReadAllText(Path.Combine(TestSourceRoot.Find(), "CrossBuy", "wwwroot", "js", "hospital", "hospital-ui.js"));
			Assert.Contains("var k = n === 0 && forms.zero ? 'zero' : n === 1 ? 'one' : n === 2 ? 'two' : m >= 3 && m <= 10 ? 'few' : n === 0 ? 'few' : 'many';", js);
			Assert.Contains("var m = n % 100;", js);
		}

		[Fact]
		public void The_strength_reads_its_unit_in_the_readers_language()
		{
			var d = new HospitalDrug { Strength = 500m, StrengthUnit = "mg" };
			Assert.Equal("500 مجم", HospitalDrugRules.StrengthText(d, T("ar")));
			Assert.Equal("500 mg", HospitalDrugRules.StrengthText(d, T("en")));
			Assert.Equal("500 mg", HospitalDrugRules.StrengthText(d));   // the stored unit is unchanged for other readers
			foreach (var u in HospitalStrengthUnit.All) Assert.NotNull(Rm.GetString("su:" + u, new CultureInfo("ar")));
		}
	}
}
