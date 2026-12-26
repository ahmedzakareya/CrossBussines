using System.IO;
using System.Linq;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg90 — H272e stopped pre-choosing a nationality on a new patient file (the desk picks it), but the two register screens
	// still read the company's country into ViewBag.DefaultNationality on every load, and no view read it: one database query
	// per open, for nothing. Both are gone; this keeps them gone and keeps the nationality unchosen.
	// ==========================================================================================
	public class HospitalSg90NationalityTests
	{
		static string Root => TestSourceRoot.Find();

		[Fact]
		public void No_hospital_controller_or_view_carries_a_default_nationality()
		{
			var files = Directory.GetFiles(Path.Combine(Root, "CrossBuy", "Controllers"), "HospitalController*.cs")
				.Concat(Directory.GetFiles(Path.Combine(Root, "CrossBuy", "Views", "Hospital"), "*.cshtml"));
			var hits = files.Where(f => File.ReadAllText(f).Contains("DefaultNationality")).Select(Path.GetFileName).ToList();
			Assert.Empty(hits);
		}

		[Theory]
		[InlineData("HospitalController.FrontDeskRegister.cs")]
		[InlineData("HospitalController.Patients.cs")]
		public void The_register_screens_still_load_the_country_list(string file)
		{
			var s = File.ReadAllText(Path.Combine(Root, "CrossBuy", "Controllers", file));
			Assert.Contains("ViewBag.Countries = await CountriesAsync(ct);", s);
		}
	}
}
