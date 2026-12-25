using System.IO;
using System.Linq;
using System.Xml.Linq;
using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg87 — the hundred form for the count families whose Arabic many form carries tanween. 100, 101, 102, 200, 1000 read
	// «100 بند», never «100 بندًا»: bedsfree, billlines, diagask, setask (HospitalResources) and depConfirm (SharedResources, the
	// depreciation confirm, which also read 103 as many: «103 أصلًا» for «103 أصول»). The minutes and the ages need no hundred
	// form («100 دقيقة», «100 سنة» are already right); they are pinned unchanged, and 1–99 are pinned unchanged for every family.
	// The resx are read as files through TestSourceRoot, so the pins fail on a tree without the change.
	// ==========================================================================================
	public class HospitalSg87HundredFormTests
	{
		static string Root => TestSourceRoot.Find();
		static Dictionary<string, string> Load(string file) => XDocument.Load(Path.Combine(Root, "CrossBuy", "Resources", file)).Root!.Elements("data")
			.ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
		static Func<string, string> Loc(string file) { var m = Load(file); return k => m.TryGetValue(k, out var v) ? v : k; }
		static readonly Func<string, string> Ar = Loc("HospitalResources.ar.resx");
		static readonly Func<string, string> En = Loc("HospitalResources.en.resx");
		static readonly Func<string, string> SharedAr = Loc("SharedResources.ar.resx");

		static readonly string[] Hospital = { "bedsfree", "billlines", "diagask", "setask" };

		[Theory]
		[InlineData(100)] [InlineData(101)] [InlineData(102)] [InlineData(200)] [InlineData(1000)] [InlineData(1001)]
		public void The_tanween_families_take_the_hundred_form(long n)
		{
			foreach (var f in Hospital) Assert.Equal("hundred", HospitalUi.FamilyForm(Ar, f, n));
		}

		[Theory]
		[InlineData(103, "few")] [InlineData(110, "few")] [InlineData(111, "many")] [InlineData(199, "many")]
		public void Past_the_hundred_the_last_two_digits_still_decide(long n, string form)
		{
			foreach (var f in Hospital) Assert.Equal(form, HospitalUi.FamilyForm(Ar, f, n));
		}

		[Fact]
		public void From_1_to_99_every_family_reads_as_before()
		{
			foreach (var f in Hospital.Concat(new[] { "mins", "min", "age" }))
				for (int n = 0; n <= 99; n++) Assert.Equal(HospitalUi.CountForm(n), HospitalUi.FamilyForm(Ar, f, n));
		}

		[Fact]
		public void A_family_without_a_hundred_entry_reads_as_before()
		{
			foreach (var f in new[] { "mins", "min", "age" })
				Assert.Equal("many", HospitalUi.FamilyForm(Ar, f, 100));
		}

		[Theory]   // the minutes need no hundred form: their many form has no tanween
		[InlineData(1, "دقيقة واحدة")] [InlineData(2, "دقيقتان")] [InlineData(3, "3 دقائق")] [InlineData(11, "11 دقيقة")] [InlineData(27, "27 دقيقة")]
		[InlineData(100, "100 دقيقة")] [InlineData(101, "101 دقيقة")] [InlineData(102, "102 دقيقة")] [InlineData(103, "103 دقائق")] [InlineData(200, "200 دقيقة")] [InlineData(1000, "1000 دقيقة")]
		public void The_minutes_read_as_Fusha_counts_them(int n, string shown) => Assert.Equal(shown, HospitalUi.Minutes(n, Ar));

		[Fact]
		public void The_hundred_forms_drop_the_tanween_and_keep_the_placeholders()
		{
			var cases = Hospital.Select(f => (Ar, f)).Append((SharedAr, "depConfirm"));
			foreach (var (t, f) in cases)
			{
				var h = t(f + ":hundred"); var many = t(f + ":many");
				Assert.NotEqual(f + ":hundred", h);
				Assert.Contains('\u064b', many);
				Assert.DoesNotContain('\u064b', h);
				Assert.Equal(System.Text.RegularExpressions.Regex.Matches(many, @"\{\d\}").Select(m => m.Value).OrderBy(x => x),
					System.Text.RegularExpressions.Regex.Matches(h, @"\{\d\}").Select(m => m.Value).OrderBy(x => x));
			}
			Assert.Equal("{0} بند", Ar("billlines:hundred"));
			Assert.Equal("سرير متاح", Ar("bedsfree:hundred"));
			Assert.Equal(En("billlines:many"), En("billlines:hundred"));
		}

		[Fact]
		public void Every_Arabic_many_form_with_tanween_has_a_hundred_form()
		{
			// the sweep Primary asked for, kept as a ratchet: no count family in an Arabic resx may carry tanween without its hundred form
			var missing = Directory.GetFiles(Path.Combine(Root, "CrossBuy", "Resources"), "*.ar.resx", SearchOption.AllDirectories)
				.SelectMany(file =>
				{
					var m = XDocument.Load(file).Root!.Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
					return m.Where(kv => kv.Key.EndsWith(":many") && kv.Value.Contains('\u064b') && !m.ContainsKey(kv.Key[..^5] + ":hundred"))
						.Select(kv => Path.GetFileName(file) + " " + kv.Key);
				}).ToList();
			Assert.Empty(missing);
		}

		static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root }.Concat(p).ToArray()));

		[Fact]
		public void The_screens_ask_for_the_hundred_form()
		{
			Assert.Contains("T[\"billlines:\" + HospitalUi.FamilyForm(k => T[k].Value, \"billlines\", Model.Lines.Count)]", Src("CrossBuy", "Views", "Hospital", "Bill.cshtml"), StringComparison.Ordinal);
			var nursing = Src("CrossBuy", "Views", "Hospital", "Nursing.cshtml");
			Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(nursing, System.Text.RegularExpressions.Regex.Escape("return n >= 100 && h <= 2 ? 'hundred' : n === 1 ? 'one'")).Count);
			Assert.Contains("hundred: @Json.Serialize(T[\"setask:hundred\"].Value)", nursing, StringComparison.Ordinal);
			Assert.Contains("hundred: @Json.Serialize(T[\"diagask:hundred\"].Value)", nursing, StringComparison.Ordinal);
			Assert.Contains("\"bedsfree:hundred\",", Src("CrossBuy", "Views", "Hospital", "_HospitalAdmit.cshtml"), StringComparison.Ordinal);
			Assert.Contains("n >= 100 && m <= 2 && W['bedsfree:hundred'] ? 'bedsfree:hundred'", Src("CrossBuy", "wwwroot", "js", "hospital", "hospital-admit.js"), StringComparison.Ordinal);
			var dep = Src("CrossBuy", "Views", "Accounting", "DepreciationRuns.cshtml");
			Assert.Contains("\"depConfirm:\" + (CrossBuy.BL.Hospital.HospitalUi.CountFormFull(n) switch { \"one\" => \"1\", \"two\" => \"2\", var f => f })", dep, StringComparison.Ordinal);
			Assert.DoesNotContain("<= 10 => \"depConfirm:few\"", dep, StringComparison.Ordinal);
		}

		[Fact]
		public void Every_form_of_every_family_is_in_all_four_files()
		{
			string[] forms = { "one", "two", "few", "many", "hundred" };
			foreach (var (stem, fams) in new[] { ("HospitalResources", Hospital), ("SharedResources", new[] { "depConfirm" }) })
				foreach (var suf in new[] { "", ".en", ".ar", ".fr" })
				{
					var m = Load(stem + suf + ".resx");
					foreach (var f in fams)
						foreach (var form in forms.Where(x => f != "depConfirm" || x is not ("one" or "two")))
							Assert.True(m.ContainsKey(f + ":" + form), $"{stem}{suf}.resx lacks {f}:{form}");
				}
		}

		// the rule DepreciationRuns.cshtml held before sg87, kept here word for word as the reference
		static string OldDepKey(int n) => n switch { 0 => "depConfirm:0", 1 => "depConfirm:1", 2 => "depConfirm:2", <= 10 => "depConfirm:few", _ => "depConfirm:many" };
		static string NewDepKey(int n) => n <= 0 ? "depConfirm:0" : "depConfirm:" + (HospitalUi.CountFormFull(n) switch { "one" => "1", "two" => "2", var f => f });

		[Fact]
		public void The_depreciation_confirm_reads_1_to_99_exactly_as_before()
		{
			for (int n = 0; n <= 99; n++) Assert.Equal(OldDepKey(n), NewDepKey(n));
		}

		[Fact]
		public void Past_99_the_depreciation_confirm_changes_only_where_the_last_two_digits_say()
		{
			for (int n = 100; n <= 1200; n++)
			{
				int m = n % 100;
				var expected = m <= 2 ? "depConfirm:hundred" : m <= 10 ? "depConfirm:few" : OldDepKey(n);
				Assert.Equal(expected, NewDepKey(n));
				if (m > 10) Assert.Equal(OldDepKey(n), NewDepKey(n));   // 111, 199, 1050 ... unchanged
			}
			Assert.Equal("أتحتسب إهلاك شهر {0} وترحِّله على {1} أصول نشطة؟", SharedAr(NewDepKey(103)));
			Assert.Equal("أتحتسب إهلاك شهر {0} وترحِّله على {1} أصل نشط؟", SharedAr(NewDepKey(100)));
		}

		[Theory]   // the depreciation confirm's key, as the view computes it
		[InlineData(1, "1")] [InlineData(2, "2")] [InlineData(3, "few")] [InlineData(11, "many")] [InlineData(100, "hundred")]
		[InlineData(102, "hundred")] [InlineData(103, "few")] [InlineData(111, "many")]
		public void The_depreciation_confirm_reads_the_last_two_digits(int n, string form)
			=> Assert.Equal(form, HospitalUi.CountFormFull(n) switch { "one" => "1", "two" => "2", var f => f });
	}
}
