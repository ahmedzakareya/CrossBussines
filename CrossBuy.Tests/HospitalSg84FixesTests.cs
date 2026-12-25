using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg84 — the names a page's script or a Razor block only shows (a confirm's sentence, a modal's title, a row's text)
	// go through HospitalUi.Name, so their digits read Latin there too. Ten sites keep the stored spelling on purpose,
	// each pinned below: the name is posted, compared, filtered on, searched for, handed to the calls script, or is a
	// mask. And F24b: «Occupancy by ward» sits beside its neighbour only from xxl. The views read through TestSourceRoot.
	// ==========================================================================================
	public class HospitalSg84FixesTests
	{
		static string Root => TestSourceRoot.Find();
		static string View(string rel) => File.ReadAllText(Path.Combine(Root, "CrossBuy", "Views", rel));

		// the sites that keep DisplayName.Of, by the text of their line; nothing else in the hospital views may call it
		public static readonly TheoryData<string, string> Kept = new()
		{
			{ "Hospital/ConsentSign.cshtml", "data-name=\"@" },                                                   // sg82: copied into the saved procedure name
			{ "Hospital/DentalPlan.cshtml", "name: @Json.Serialize(DisplayName.Of(r.PatientName, r.PatientNameEn)) };" },   // the prompt's default value, posted
			{ "Shared/_HospitalCalls.cshtml", "name: @Json.Serialize(DisplayName.Of(me.FullName" },              // handed to the calls script
			{ "Hospital/Consult.cshtml", "var shown = HospitalUi.LatinDigits(DisplayName.Of(f.Name, f.NameEn));" },   // compared with the raw name
			{ "Hospital/BreakGlassGate.cshtml", "DisplayName.Of(CrossBuy.BL.Hospital.HospitalNameMask.Ar" },     // a constant mask
			{ "Hospital/Calls.cshtml", "string? Dept(HospitalCallPerson p)" },                                    // the department filter's key
			{ "Hospital/Map.cshtml", "string Label(HospitalRoomView r)" },                                        // inside data-search
			{ "Hospital/Nursing.cshtml", "var shown = CrossBuy.BL.DisplayName.Of(f.Name, f.NameEn); var other = shown == f.Nam" },   // compared with the raw name
		};

		[Theory, MemberData(nameof(Kept))]
		public void A_kept_site_still_shows_the_stored_spelling(string view, string line)
		{
			var hit = File.ReadAllLines(Path.Combine(Root, "CrossBuy", "Views", view)).Where(l => l.Contains(line, StringComparison.Ordinal)).ToList();
			Assert.NotEmpty(hit);
			Assert.All(hit, l => Assert.Contains("DisplayName.Of(", l, StringComparison.Ordinal));
		}

		[Fact]
		public void Only_the_kept_sites_call_DisplayName_Of()
		{
			var v = Path.Combine(Root, "CrossBuy", "Views");
			var files = Directory.GetFiles(Path.Combine(v, "Hospital"), "*.cshtml", SearchOption.AllDirectories)
				.Concat(Directory.GetFiles(Path.Combine(v, "ConsultPortal"), "*.cshtml", SearchOption.AllDirectories))
				.Concat(Directory.GetFiles(Path.Combine(v, "Shared"), "_Hospital*.cshtml"));
			var allowed = Kept.Select(k => ((string)k[0], (string)k[1])).ToList();
			var found = new List<string>(); int n = 0;
			foreach (var f in files)
			{
				n++;
				var rel = Path.GetRelativePath(v, f).Replace('\\', '/');
				var lines = File.ReadAllLines(f);
				for (int i = 0; i < lines.Length; i++)
					if (lines[i].Contains("DisplayName.Of(", StringComparison.Ordinal) && !allowed.Any(a => a.Item1 == rel && lines[i].Contains(a.Item2, StringComparison.Ordinal)))
						found.Add($"{rel}:{i + 1}");
			}
			Assert.True(n > 250, "the views were not found");
			Assert.True(found.Count == 0, "show the name through HospitalUi.Name: " + string.Join("; ", found));
		}

		[Fact]
		public void A_confirm_sentence_names_the_patient_through_HospitalUi_Name()
		{
			Assert.Contains("string.Format(T[\"Save this antenatal visit of {0}?\"].Value, HospitalUi.Name(Model.Name, Model.NameEn))", View("Hospital/Pregnancy.cshtml"), StringComparison.Ordinal);
		}

		[Fact]
		public void The_ward_card_sits_beside_its_neighbour_only_from_xxl()   // F24b
		{
			var s = View("Hospital/Dashboard.cshtml");
			Assert.Contains("<div class=\"col-xxl-7\">", s, StringComparison.Ordinal);
			Assert.Contains("<div class=\"col-xxl-5\">", s, StringComparison.Ordinal);
			Assert.DoesNotContain("<div class=\"col-xl-7\">", s, StringComparison.Ordinal);
		}
	}
}
