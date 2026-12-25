using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg86 — a sentence that counts something agrees with its number in Arabic, by the Fusha rule on the last two digits:
	// 1 «بند واحد», 2 «بندان», 3–10 «5 بنود», 11–99 «11 بندًا», and from 100 a last two digits of 00/01/02 «100 بند».
	// The forms live in HospitalResources as «cnt:<id>:<form>»; HospitalUi.Count picks one on the server, cbCountForm in a page
	// script. CountForm, which the minute phrases of sg81 and ten other screens use, is pinned unchanged. The localizers here
	// read the real resx files. The views read through TestSourceRoot.
	// ==========================================================================================
	public class HospitalSg86CountTests
	{
		static string Root => TestSourceRoot.Find();
		static string ResxPath(string f) => Path.Combine(Root, "CrossBuy", "Resources", f);

		static Dictionary<string, string> Load(string file) => XDocument.Load(ResxPath(file)).Root!.Elements("data")
			.ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
		static Func<string, string> Loc(string file) { var m = Load(file); return k => m.TryGetValue(k, out var v) ? v : k; }

		static readonly Func<string, string> Ar = Loc("HospitalResources.ar.resx");
		static readonly Func<string, string> En = Loc("HospitalResources.resx");

		[Theory]
		[InlineData(0, "few")] [InlineData(1, "one")] [InlineData(2, "two")] [InlineData(3, "few")] [InlineData(10, "few")]
		[InlineData(11, "many")] [InlineData(99, "many")] [InlineData(100, "hundred")] [InlineData(101, "hundred")] [InlineData(102, "hundred")]
		[InlineData(103, "few")] [InlineData(110, "few")] [InlineData(111, "many")] [InlineData(200, "hundred")] [InlineData(1000, "hundred")]
		[InlineData(1001, "hundred")] [InlineData(1011, "many")]
		public void The_form_follows_the_last_two_digits(long n, string form) => Assert.Equal(form, HospitalUi.CountFormFull(n));

		[Theory]   // sg81's rule, unchanged: the minute phrases and ten screens read it
		[InlineData(0, "few")] [InlineData(1, "one")] [InlineData(2, "two")] [InlineData(3, "few")] [InlineData(11, "many")]
		[InlineData(100, "many")] [InlineData(101, "many")] [InlineData(103, "few")]
		public void CountForm_is_unchanged(int n, string form) => Assert.Equal(form, HospitalUi.CountForm(n));

		[Theory]
		[InlineData(1, "بند واحد يحتاج موافقة الجهة الدافعة وليس له موافقة")]
		[InlineData(2, "بندان يحتاجان موافقة الجهة الدافعة وليس لهما موافقة")]
		[InlineData(3, "3 بنود تحتاج موافقة الجهة الدافعة وليس لها موافقة")]
		[InlineData(10, "10 بنود تحتاج موافقة الجهة الدافعة وليس لها موافقة")]
		[InlineData(11, "11 بندًا تحتاج موافقة الجهة الدافعة وليس لها موافقة")]
		[InlineData(100, "100 بند تحتاج موافقة الجهة الدافعة وليس لها موافقة")]
		[InlineData(101, "101 بند تحتاج موافقة الجهة الدافعة وليس لها موافقة")]
		[InlineData(102, "102 بند تحتاج موافقة الجهة الدافعة وليس لها موافقة")]
		[InlineData(103, "103 بنود تحتاج موافقة الجهة الدافعة وليس لها موافقة")]
		[InlineData(111, "111 بندًا تحتاج موافقة الجهة الدافعة وليس لها موافقة")]
		[InlineData(200, "200 بند تحتاج موافقة الجهة الدافعة وليس لها موافقة")]
		[InlineData(1000, "1000 بند تحتاج موافقة الجهة الدافعة وليس لها موافقة")]
		public void An_Arabic_count_sentence_agrees_with_its_number(long n, string shown) => Assert.Equal(shown, HospitalUi.Count(Ar, "claimFlagged", n));

		[Fact]
		public void English_reads_one_and_other()
		{
			Assert.Equal("1 line needs the payer's approval and has none", HospitalUi.Count(En, "claimFlagged", 1));
			Assert.Equal("2 lines need the payer's approval and have none", HospitalUi.Count(En, "claimFlagged", 2));
			Assert.Equal("101 lines need the payer's approval and have none", HospitalUi.Count(En, "claimFlagged", 101));
		}

		[Fact]
		public void A_count_held_by_another_placeholder_picks_the_form_by_it()
		{
			Assert.Equal("0 من سرير واحد عامل", HospitalUi.Count(Ar, "bedsInService", 1, 0, 1));
			Assert.Equal("4 من 12 سريرًا عاملًا", HospitalUi.Count(Ar, "bedsInService", 12, 4, 12));
			Assert.Equal("3 من 5 أسرّة عاملة", HospitalUi.Count(Ar, "bedsInService", 5, 3, 5));
			Assert.Equal("4 of 12 beds in service", HospitalUi.Count(En, "bedsInService", 12, 4, 12));
		}

		[Fact]
		public void Two_counts_in_one_line_each_agree()
			=> Assert.Equal("5 صور في جلستين", HospitalUi.Count(Ar, "orthoPhotosIn", 5, 5, HospitalUi.Count(Ar, "orthoSessions", 2)));

		[Fact]
		public void A_missing_form_reads_the_many_form()
		{
			Func<string, string> noHundred = k => k.EndsWith(":hundred") ? k : Ar(k);
			Assert.Equal("100 بندًا تحتاج موافقة الجهة الدافعة وليس لها موافقة", HospitalUi.Count(noHundred, "claimFlagged", 100));
		}

		[Fact]
		public void Every_counted_sentence_has_all_five_forms_in_every_language_with_its_placeholders()
		{
			string[] forms = { "one", "two", "few", "many", "hundred" };
			var ph = new Regex(@"\{\d\}");
			var files = new[] { "HospitalResources.resx", "HospitalResources.en.resx", "HospitalResources.ar.resx", "HospitalResources.fr.resx" }.ToDictionary(f => f, Load);
			var ids = files["HospitalResources.ar.resx"].Keys.Where(k => k.StartsWith("cnt:") && k.Count(c => c == ':') == 2).Select(k => k.Split(':')[1]).Distinct().ToList();
			Assert.True(ids.Count >= 31, "ids: " + ids.Count);
			foreach (var (file, map) in files)
				foreach (var id in ids)
				{
					var many = ph.Matches(map["cnt:" + id + ":many"]).Select(m => m.Value).ToHashSet();
					foreach (var f in forms)
					{
						Assert.True(map.ContainsKey($"cnt:{id}:{f}"), $"{file} cnt:{id}:{f}");
						var got = ph.Matches(map[$"cnt:{id}:{f}"]).Select(m => m.Value).ToHashSet();
						// only the Arabic one/two forms may drop the count («بند واحد»); everything else keeps the sentence's placeholders
						if (file.Contains(".ar.") && (f == "one" || f == "two")) Assert.True(got.IsSubsetOf(many) && many.Count - got.Count <= 1, $"{file} {id}:{f}");
						else Assert.True(got.SetEquals(many), $"{file} {id}:{f}");
					}
				}
		}

		// --- the views and the page script ---

		static string View(string name) => File.ReadAllText(Path.Combine(Root, "CrossBuy", "Views", "Hospital", name));

		public static readonly TheoryData<string> OldKeys = new()
		{
			"{0} lines need the payer's approval and have none", "of {0} freed up",
			"{0} critical results not yet acknowledged by the doctor", "Placed: {0} lines", "{0} visits", "Built: {0} visits", "Clinic: {0} visits",
			"{0} messages", "{0} results filed", "{0} cases", "{0} active medicines", "{0} patients in beds", "{0} alerts", "{0} episodes",
			"{0} studies", "{0} of {1} beds in service", "{0} files in the day", "{0} services added", "Approve the new prices on {0} lines",
			"Add the {0} new main-list items", "Add the {0} chosen items to {1}?", "Add the {0} chosen inventory items",
			"Remove this series ({0} images)", "{0} missed of {1} visits due", "{0} preventive visits done", "{0} photos in {1} sessions",
			"Record the care bundle of {1} for {0}", "The system confirmed keeping {0} of {1} pictures",
		};

		[Theory, MemberData(nameof(OldKeys))]
		public void No_hospital_view_reads_a_counted_sentence_in_one_fixed_form(string key)
		{
			var hits = Directory.GetFiles(Path.Combine(Root, "CrossBuy", "Views", "Hospital"), "*.cshtml")
				.Where(f => File.ReadAllText(f).Contains("[\"" + key, StringComparison.Ordinal) || File.ReadAllText(f).Contains("(\"" + key, StringComparison.Ordinal))
				.Select(Path.GetFileName).ToList();
			Assert.Empty(hits);
		}

		[Fact]
		public void The_page_script_knows_the_hundred_form_and_the_placeholder_of_the_count()
		{
			var js = File.ReadAllText(Path.Combine(Root, "CrossBuy", "wwwroot", "js", "hospital", "hospital-ui.js"));
			Assert.Contains("if (n >= 100 && m <= 2 && forms.hundred != null) k = 'hundred';", js, StringComparison.Ordinal);
			Assert.Contains(".split('{' + (at || 0) + '}')", js, StringComparison.Ordinal);
		}

		[Fact]
		public void MedRouting_writes_the_dose_only_when_it_adds_to_the_name()
		{
			var v = View("MedRouting.cshtml");
			Assert.Contains("bool showDose = CrossBuy.BL.Hospital.HospitalUi.DrugDose(drug, r.Dose, k => T[k].Value) != HospitalUi.LatinDigits(drug);", v, StringComparison.Ordinal);
			Assert.Contains("!showDose ? drug : string.Format(T[\"{0} · dose {1}\"].Value", v, StringComparison.Ordinal);
			Assert.Contains("@if (showDose) {<text> <bdi>", v, StringComparison.Ordinal);
		}

		[Theory]   // the label follows DrugDose: dropped when the name holds the dose, kept otherwise, none without a dose
		[InlineData("Amoxicillin 500 mg — 21 capsules", "500 mg", false)]
		[InlineData("Amoxicillin", "500 mg", true)]
		[InlineData("Amoxicillin 500 mg — 21 capsules", "1 g", true)]
		[InlineData("Amoxicillin 500 mg — 21 capsules", "", false)]
		public void The_dose_label_shows_by_DrugDose(string drug, string dose, bool shown)
			=> Assert.Equal(shown, HospitalUi.DrugDose(drug, dose, En) != HospitalUi.LatinDigits(drug));
	}
}
