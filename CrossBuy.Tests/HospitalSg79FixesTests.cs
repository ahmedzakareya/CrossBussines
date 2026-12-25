using System.Collections;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg79 — what the case-six walk-through and the digit sweep found. The resource pins read the compiled satellite
	// resources; the style pin reads hospital.css through TestSourceRoot (a staged root in the landing run).
	// ==========================================================================================
	public class HospitalSg79FixesTests
	{
		static readonly ResourceManager Rm = new("CrossBuy.Resources.HospitalResources", typeof(CrossBuy.HospitalResources).Assembly);
		static string Ar(int m) => HospitalUi.Duration(m, k => Rm.GetString(k, new CultureInfo("ar")) ?? k);
		static string En(int m) => HospitalUi.Duration(m, k => Rm.GetString(k, new CultureInfo("en")) ?? k);

		[Theory]
		[InlineData(1, "دقيقة واحدة")]
		[InlineData(2, "دقيقتان")]
		[InlineData(5, "5 دقائق")]
		[InlineData(27, "27 دقيقة")]
		[InlineData(30, "30 دقيقة")]
		public void Minutes_read_as_Arabic_counts_them(int m, string ar)
		{
			// F15: the pharmacy read «تنتظر منذ الدقائق: 27» and «فوري (الدقائق: 30)», a form label, not a count
			Assert.Equal(ar, Ar(m));
			Assert.Equal($"{m} min", En(m));
		}

		[Fact]
		public void Hours_and_days_are_as_before()
		{
			Assert.Equal(En(60), string.Format(Rm.GetString("{0} h", new CultureInfo("en"))!, 1));
			Assert.Equal(En(1440), string.Format(Rm.GetString("{0} d", new CultureInfo("en"))!, 1));
		}

		[Fact]
		public void No_Arabic_text_is_written_with_Arabic_Indic_digits()
		{
			// A: 96 values were written «٥ ميجابايت», «خلال ٦٠ يوماً», «٣ أشهر»; the screens show Western digits
			var set = Rm.GetResourceSet(new CultureInfo("ar"), true, false);
			Assert.NotNull(set);
			var bad = new List<string>();
			int seen = 0;
			foreach (DictionaryEntry e in set!)
			{
				seen++;
				if (e.Value is string v && Regex.IsMatch(v, "[\u0660-\u0669]")) bad.Add((string)e.Key);
			}
			Assert.True(seen > 10000, "the Arabic resources were not read");
			Assert.True(bad.Count == 0, "Arabic-Indic digits in: " + string.Join(", ", bad.Take(10)));
		}

		[Fact]
		public void A_number_span_takes_its_direction_from_its_own_first_letter()
		{
			// F16: `.hp-num` forced left-to-right, so «3 من 5» read «5 من 3» and «64 كجم» «كجم 64» in Arabic.
			// plaintext lets a span that starts with an Arabic letter read right-to-left; ltr stays for a span of digits only.
			var css = File.ReadAllText(Path.Combine(TestSourceRoot.Find(), "CrossBuy", "wwwroot", "css", "hospital.css"));
			var rule = Regex.Match(css, @"(^|\n)\.hp-num\s*\{([^}]*)\}").Groups[2].Value;
			Assert.Contains("unicode-bidi: plaintext", rule);
			Assert.Contains("direction: ltr", rule);
		}
	}
}
