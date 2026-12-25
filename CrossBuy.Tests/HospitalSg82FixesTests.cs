using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg82 — a name a script only shows (a confirm's text, a modal's title) goes into its data-* attribute through
	// HospitalUi.Name, so «جناح ١» reads «جناح 3» there too. One attribute keeps the stored spelling: ConsentSign's
	// data-name is copied into the procedure name, which is saved. And three layouts: the prescription number on one
	// line (F23), the ward's name in «Occupancy by ward» (F24), the antenatal visits table at full width below xxl (F25).
	// The views read through TestSourceRoot (a staged root in the landing run).
	// ==========================================================================================
	public class HospitalSg82FixesTests
	{
		static string View(string name) => File.ReadAllText(Path.Combine(TestSourceRoot.Find(), "CrossBuy", "Views", "Hospital", name));

		[Fact]
		public void A_name_in_a_data_attribute_goes_through_HospitalUi_Name()
		{
			var root = TestSourceRoot.Find();
			var v = Path.Combine(root, "CrossBuy", "Views");
			var files = Directory.GetFiles(Path.Combine(v, "Hospital"), "*.cshtml", SearchOption.AllDirectories)
				.Concat(Directory.GetFiles(Path.Combine(v, "ConsultPortal"), "*.cshtml", SearchOption.AllDirectories))
				.Concat(Directory.GetFiles(Path.Combine(v, "Shared"), "_Hospital*.cshtml"));
			var found = new List<string>(); int n = 0;
			foreach (var f in files)
			{
				n++;
				var rel = Path.GetRelativePath(v, f).Replace('\\', '/');
				var lines = File.ReadAllLines(f);
				for (int i = 0; i < lines.Length; i++)
					foreach (Match m in Regex.Matches(lines[i], @"DisplayName\.Of\("))
					{
						var before = lines[i][..m.Index];
						var a = Regex.Matches(before, @"\s(data-[\w-]+)=""@").LastOrDefault();
						if (a == null || before[a.Index..].Contains('>')) continue;   // not inside a data-* attribute
						if (rel == "Hospital/ConsentSign.cshtml" && a.Groups[1].Value == "data-name") continue;   // copied into a saved field
						found.Add($"{rel}:{i + 1} {a.Groups[1].Value}");
					}
			}
			Assert.True(n > 250, "the views were not found");
			Assert.True(found.Count == 0, "show the name through HospitalUi.Name: " + string.Join("; ", found));
		}

		[Fact]
		public void The_consent_procedure_name_keeps_its_stored_spelling()
		{
			Assert.Matches(@"data-name=""@[^""\n]*DisplayName\.Of\(", View("ConsentSign.cshtml"));
		}

		[Fact]
		public void The_formulary_request_names_the_drug_through_HospitalUi_Name()
		{
			Assert.Contains("var drug = HospitalUi.Name(x.ItemName, x.ItemNameEn);", View("_FormularyRequestRows.cshtml"), StringComparison.Ordinal);
		}

		[Fact]
		public void The_prescription_number_stays_on_one_line()   // F23
		{
			Assert.Contains("<td class=\"ps-4 text-nowrap\"><a href=\"@(Url.Action(\"Pharmacy\", new { rx = r.Id, status }))#rx-detail\"", View("Pharmacy.cshtml"), StringComparison.Ordinal);
		}

		[Fact]
		public void The_ward_column_keeps_room_for_the_name()   // F24
		{
			var s = View("Dashboard.cshtml");
			Assert.Contains("<th class=\"ps-4 rounded-start min-w-175px\">@T[\"Ward\"]</th>", s, StringComparison.Ordinal);
			Assert.DoesNotContain("<th class=\"w-200px pe-4 rounded-end\">@T[\"hd:occupancy\"]</th>", s, StringComparison.Ordinal);
		}

		[Fact]
		public void The_visits_table_has_the_full_width_below_xxl()   // F25
		{
			var s = View("Pregnancy.cshtml");
			Assert.Contains("<div class=\"col-xxl-8\"><div class=\"card card-flush h-100\">", s, StringComparison.Ordinal);
			Assert.DoesNotContain("<div class=\"col-xl-8\">", s, StringComparison.Ordinal);
			Assert.DoesNotContain("<div class=\"col-xl-4\">", s, StringComparison.Ordinal);
		}
	}
}
