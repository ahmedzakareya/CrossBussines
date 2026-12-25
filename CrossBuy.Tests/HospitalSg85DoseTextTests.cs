using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg85 — a dose on the hospital screens: its unit in the screen's language (su:* keys), and a drug's strength never
	// written twice («Paracetamol 500 mg 500 mg»). Medication safety first: the dose is left out ONLY when every
	// «number + unit» of it is already in the name and nothing else is left; a unit with no key (mL/h, mg/kg, units) and
	// any other word stay as typed, never half-converted. The localizer here reads the real resx files, so a changed
	// su:* value is tested as shipped. The views read through TestSourceRoot.
	// ==========================================================================================
	public class HospitalSg85DoseTextTests
	{
		static string Root => TestSourceRoot.Find();

		static Func<string, string> Resx(string file)
		{
			var map = XDocument.Load(Path.Combine(Root, "CrossBuy", "Resources", file)).Root!.Elements("data")
				.Where(d => ((string?)d.Attribute("name"))?.StartsWith("su:", StringComparison.Ordinal) == true)
				.ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
			return k => map.TryGetValue(k, out var v) ? v : k;   // a missing key reads as itself, as the localizer does
		}

		static readonly Func<string, string> Ar = Resx("HospitalResources.ar.resx");
		static readonly Func<string, string> En = Resx("HospitalResources.resx");

		[Theory]
		[InlineData("500 mg", "500 مجم")]
		[InlineData("1 g", "1 جم")]
		[InlineData("1000mL", "1000 مل")]                // no space before the unit
		[InlineData("1000 ml", "1000 مل")]               // the lower-case spelling
		[InlineData("1,000 mL", "1,000 مل")]             // thousands comma: the whole number
		[InlineData("0.5 mg", "0.5 مجم")]
		[InlineData(".5 mg", ".5 مجم")]
		[InlineData("250-500 mg", "250-500 مجم")]         // a range keeps both ends
		[InlineData("10 IU", "10 وحدة دولية")]
		[InlineData("500 mcg", "500 ميكروجرام")]
		[InlineData("500 mg PRN", "500 مجم PRN")]         // a word after the dose stays
		[InlineData("٥٠٠ mg", "500 مجم")]                 // Arabic-Indic digits read Latin
		public void A_strength_unit_reads_in_Arabic(string dose, string shown) => Assert.Equal(shown, HospitalUi.DoseText(dose, Ar));

		[Theory]
		[InlineData("125 mL/h")]
		[InlineData("5 mg/kg")]
		[InlineData("0.1 mcg/kg/min")]
		[InlineData("2 units/h")]
		[InlineData("75 mg/m2")]
		[InlineData("10 units")]
		[InlineData("10 وحدة")]
		[InlineData("twice daily")]
		public void A_unit_with_no_key_stays_exactly_as_typed(string dose) => Assert.Equal(dose, HospitalUi.DoseText(dose, Ar));

		[Fact]
		public void The_English_screen_keeps_the_unit_and_mends_its_spelling()
		{
			Assert.Equal("500 mg", HospitalUi.DoseText("500 mg", En));
			Assert.Equal("1000mL", HospitalUi.DoseText("1000mL", En));       // the unit already reads as the screen writes it: untouched
			Assert.Equal("1000 mL", HospitalUi.DoseText("1000 ml", En));
			Assert.Equal("125 mL/h", HospitalUi.DoseText("125 mL/h", En));
		}

		[Theory]
		[InlineData("Paracetamol 500 mg", "500 mg")]
		[InlineData("سيفترياكسون 1 جم — فيال", "1 g")]      // the same strength, named in Arabic in the item and in English in the dose
		[InlineData("باراسيتامول 500 مجم", "500 mg")]
		[InlineData("Drug 1,000 mg", "1000 mg")]            // one number, two spellings
		[InlineData("Drug 0.5 mg", ".5 mg")]
		[InlineData("Paracetamol 500 mg", "")]
		[InlineData("Paracetamol 500 mg", null)]
		public void The_dose_already_in_the_name_is_not_written_twice(string drug, string? dose) => Assert.Equal(drug, HospitalUi.DrugDose(drug, dose, Ar));

		[Theory]
		[InlineData("Paracetamol 500 mg", "500 mg x2", "Paracetamol 500 mg 500 مجم x2")]
		[InlineData("Paracetamol 500 mg", "500 mg twice", "Paracetamol 500 mg 500 مجم twice")]
		[InlineData("Paracetamol 500 mg", "500 mg PRN", "Paracetamol 500 mg 500 مجم PRN")]
		[InlineData("Paracetamol 500 mg", "2 × 500 mg", "Paracetamol 500 mg 2 × 500 مجم")]
		[InlineData("Paracetamol 500 mg", "500 mcg", "Paracetamol 500 mg 500 ميكروجرام")]   // mcg is never mg
		[InlineData("Paracetamol 500 mg", "1 g", "Paracetamol 500 mg 1 جم")]
		[InlineData("Paracetamol 500 mg", "250-500 mg", "Paracetamol 500 mg 250-500 مجم")]   // a range is not its upper end
		[InlineData("Morphine 10 mg/mL", "2 mg", "Morphine 10 mg/mL 2 مجم")]
		[InlineData("Saline 0.9% 500 mL", "125 mL/h", "Saline 0.9% 500 mL 125 mL/h")]
		[InlineData("محلول ملحي", "1000 mL", "محلول ملحي 1000 مل")]
		[InlineData("Insulin glargine", "10 units", "Insulin glargine 10 units")]
		[InlineData("Insulin glargine 100 IU/mL", "10 IU", "Insulin glargine 100 IU/mL 10 وحدة دولية")]
		public void Anything_more_than_the_name_holds_shows_the_whole_dose(string drug, string dose, string shown)
			=> Assert.Equal(shown, HospitalUi.DrugDose(drug, dose, Ar));

		[Fact]
		public void The_English_screen_also_drops_only_the_exact_repeat()
		{
			Assert.Equal("Paracetamol 500 mg", HospitalUi.DrugDose("Paracetamol 500 mg", "500 mg", En));
			Assert.Equal("Paracetamol 500 mg 500 mg x2", HospitalUi.DrugDose("Paracetamol 500 mg", "500 mg x2", En));
		}

		// --- the views ---

		static string View(string name) => File.ReadAllText(Path.Combine(Root, "CrossBuy", "Views", "Hospital", name));

		[Fact]
		public void No_hospital_view_appends_a_raw_dose_to_a_drug_name()
		{
			var rx = new Regex(@"Drug(?:En)?\)\s+@\w+(?:\.\w+)*\.Dose\b");
			var hits = Directory.GetFiles(Path.Combine(Root, "CrossBuy", "Views", "Hospital"), "*.cshtml")
				.SelectMany(f => File.ReadAllLines(f).Select((l, i) => (f, i, l))).Where(x => rx.IsMatch(x.l))
				.Select(x => Path.GetFileName(x.f) + ":" + (x.i + 1)).ToList();
			Assert.Empty(hits);
		}

		public static readonly TheoryData<string, string, int> Sites = new()
		{
			{ "Nursing.cshtml", "@DD(o.ID, o.Drug, o.Dose)", 10 },
			{ "Nursing.cshtml", "data-dosetxt=\"@DT(o.Dose) · ", 4 },
			{ "Nursing.cshtml", "<bdi>@DT(o.Dose)</bdi>", 1 },
			{ "MedRec.cshtml", "HospitalUi.DoseText(dose, ", 1 },
			{ "MedRouting.cshtml", "HospitalUi.DoseText(r.Dose, ", 2 },
			{ "MedRouting.cshtml", "HospitalUi.DrugDose(HospitalUi.Name(o.Drug, o.DrugEn), o.Dose, ", 1 },
			{ "OrderSet.cshtml", "HospitalUi.DoseText(i.Dose, ", 1 },
			{ "CartFill.cshtml", "HospitalUi.DoseText(l.Dose, ", 1 },
			{ "Stewardship.cshtml", "HospitalUi.DoseText(r.Order.Dose, ", 1 },
			{ "TherapyDevices.cshtml", "HospitalUi.DrugDose(g.Drug, g.Dose, ", 1 },
			{ "SpecialtyVisit.cshtml", "HospitalUi.DrugDose(it.Drug, it.Dose, ", 1 },
		};

		[Theory, MemberData(nameof(Sites))]
		public void A_shown_dose_goes_through_the_helpers(string view, string text, int n)
			=> Assert.Equal(n, Regex.Matches(View(view), Regex.Escape(text)).Count);

		// kept raw on purpose: a posted payload, numbers a script reads, a decimal with its own unit code
		public static readonly TheoryData<string, string> Kept = new()
		{
			{ "OrderSet.cshtml", "dose = i.Dose," },                    // the order set's JSON, posted back to the editor
			{ "_IcuCare.cshtml", "data-dose=\"@D(i.Dose)\"" },          // a number the titration script reads
			{ "_ChemoRegimenRows.cshtml", "dose = d.Dose," },           // the regimen's JSON
		};

		[Theory, MemberData(nameof(Kept))]
		public void A_kept_dose_stays_raw(string view, string text) => Assert.Contains(text, View(view), StringComparison.Ordinal);
	}
}
