using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// Dental phase 1d: the root canal record's rules. DB-free (no test database: owner's rule) — the CHECKs themselves
	/// were proven on the local database by the slice's rolled-back guard run; here the C# and the slice are held together.
	public class HospitalRootCanalTests
	{
		[Theory]
		[InlineData(16, "MB,DB,P")]     // upper molar
		[InlineData(27, "MB,DB,P")]
		[InlineData(36, "MB,ML,D")]     // lower molar
		[InlineData(48, "MB,ML,D")]
		[InlineData(14, "B,P")]         // upper first premolar: two canals
		[InlineData(24, "B,P")]
		[InlineData(15, "C")]           // upper second premolar
		[InlineData(44, "C")]           // lower premolar
		[InlineData(13, "C")]           // canine
		[InlineData(31, "C")]           // incisor
		[InlineData(55, "MB,DB,P")]     // primary upper molar
		[InlineData(75, "MB,ML,D")]     // primary lower molar
		[InlineData(53, "C")]           // primary canine
		public void A_new_treatment_offers_the_canals_the_tooth_usually_has(int fdi, string canals) =>
			Assert.Equal(canals, string.Join(",", HospitalRootCanalRules.UsualCanals(fdi)));

		[Fact]
		public void Every_usual_canal_is_a_canal_the_record_accepts()
		{
			foreach (var t in HospitalToothNotation.PermanentTeeth.Concat(HospitalToothNotation.PrimaryTeeth))
				Assert.All(HospitalRootCanalRules.UsualCanals(t), c => Assert.Contains(c, HospitalRootCanalNames.All));
		}

		[Theory]
		[InlineData("MB", null, null, null, null, null)]                     // a canal found, nothing measured yet
		[InlineData("MB2", "21.5", "ApexLocator", 25, 6, null)]
		[InlineData("C", "5", "Radiograph", 6, null, null)]
		[InlineData("D", "35", "Both", 140, 10, null)]
		[InlineData("XX", null, null, null, null, "canal")]
		[InlineData("mb", null, null, null, null, "canal")]                   // codes are exact (the slice compares them binary)
		[InlineData(null, null, null, null, null, "canal")]
		[InlineData("MB", "4.9", "ApexLocator", null, null, "length")]
		[InlineData("MB", "35.1", "ApexLocator", null, null, "length")]
		[InlineData("MB", "21.55", "ApexLocator", null, null, "length")]     // to a tenth of a millimetre
		[InlineData("MB", "21.5", null, null, null, "lengthBy")]             // a length says how it was found
		[InlineData("MB", null, "Guess", null, null, "lengthBy")]
		[InlineData("MB", null, null, 12, null, "file")]                     // not an ISO size
		[InlineData("MB", null, null, 25, 5, "taper")]
		public void A_canal_is_refused_on_the_field_that_is_wrong(string? canal, string? wl, string? by, int? file, int? taper, string? field)
		{
			var (error, f) = HospitalRootCanalRules.CanalRefusal(canal, wl == null ? null : decimal.Parse(wl, System.Globalization.CultureInfo.InvariantCulture), by, file, taper);
			Assert.Equal(field, f);
			Assert.Equal(field == null, error == null);
		}

		[Fact]
		public void The_canals_are_filled_only_when_each_has_its_length_and_master_file()
		{
			Assert.Equal("Record the canals first", HospitalRootCanalRules.ObturationRefusal(Array.Empty<HospitalRootCanalLine>()));
			var done = new HospitalRootCanalLine { Canal = "MB", WorkingLength = 21.5m, FileSize = 25 };
			Assert.Null(HospitalRootCanalRules.ObturationRefusal(new[] { done }));
			Assert.NotNull(HospitalRootCanalRules.ObturationRefusal(new[] { done, new HospitalRootCanalLine { Canal = "DB", WorkingLength = 20m } }));
			Assert.NotNull(HospitalRootCanalRules.ObturationRefusal(new[] { done, new HospitalRootCanalLine { Canal = "P", FileSize = 30 } }));
		}

		/// Filling marks the tooth "root canal, done here" — unless its plan line marks it (with the bill) or it already shows one.
		[Theory]
		[InlineData(null, false, true)]
		[InlineData(12, false, false)]
		[InlineData(null, true, false)]
		[InlineData(12, true, false)]
		public void Filling_marks_the_chart_once_and_only_when_no_plan_line_carries_it(int? planLineId, bool alreadyShown, bool marks) =>
			Assert.Equal(marks, HospitalRootCanalRules.MarksTheChartWhenFilled(planLineId, alreadyShown));

		[Theory]
		[InlineData(25, 6, "25/.06")]
		[InlineData(40, 10, "40/.10")]
		[InlineData(30, null, "30")]
		[InlineData(null, 6, null)]
		public void The_master_file_reads_as_dentists_write_it(int? size, int? taper, string? shown) =>
			Assert.Equal(shown, HospitalRootCanalRules.File(size, taper));

		/// The slice's CHECKs and the C# lists are one domain: a code only one side knows is refused by the database
		/// after the screen offered it (or offered by the screen to nobody).
		[Fact]
		public void The_slice_checks_hold_exactly_the_codes_the_screen_offers()
		{
			var sql = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "deploy", "sql", "hospital_dental_p1d_root_canal_records.sql"));
			string Check(string name)
			{
				var m = System.Text.RegularExpressions.Regex.Match(sql, "CONSTRAINT " + name + @" CHECK \((.*?)\),?\r?\n");
				Assert.True(m.Success, name);
				return m.Groups[1].Value;
			}
			IEnumerable<string> Codes(string check) => System.Text.RegularExpressions.Regex.Matches(check, @"'([^']+)'").Select(x => x.Groups[1].Value);
			IEnumerable<int> Numbers(string check) => System.Text.RegularExpressions.Regex.Match(check, @"IN \(([\d, ]+)\)").Groups[1].Value.Split(',').Select(x => int.Parse(x.Trim()));
			Assert.Equal(HospitalRootCanalPulp.All, Codes(Check("CK_HospitalDentalEndoRecords_Pulp")));
			Assert.Equal(HospitalRootCanalPeriapical.All, Codes(Check("CK_HospitalDentalEndoRecords_Periapical")));
			Assert.Equal(new[] { HospitalRootCanalStatus.Open, HospitalRootCanalStatus.Obturated, HospitalRootCanalStatus.Abandoned }, Codes(Check("CK_HospitalDentalEndoRecords_Status")));
			Assert.Equal(HospitalRootCanalObturation.All, Codes(Check("CK_HospitalDentalEndoRecords_Method")));
			Assert.Equal(HospitalRootCanalNames.All, Codes(Check("CK_HospitalDentalEndoCanals_Canal")));
			Assert.Equal(HospitalRootCanalLengthBy.All, Codes(Check("CK_HospitalDentalEndoCanals_LengthBy")));
			Assert.Equal(HospitalRootCanalNames.FileSizes, Numbers(Check("CK_HospitalDentalEndoCanals_File")));
			Assert.Equal(HospitalRootCanalNames.Tapers, Numbers(Check("CK_HospitalDentalEndoCanals_Taper")));
		}

		/// Every code the screen shows has its words in all four hospital resx files.
		[Fact]
		public void Every_code_has_its_words_in_each_language()
		{
			var keys = HospitalRootCanalPulp.All.Select(x => "rcp:" + x).Concat(HospitalRootCanalPeriapical.All.Select(x => "rca:" + x))
				.Concat(HospitalRootCanalObturation.All.Select(x => "rco:" + x)).Concat(HospitalRootCanalLengthBy.All.Select(x => "rcl:" + x))
				.Concat(new[] { "rcs:Open", "rcs:Obturated", "rcs:Abandoned" }).ToList();
			foreach (var suffix in new[] { "", ".en", ".ar", ".fr" })
			{
				var resx = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Resources", "HospitalResources" + suffix + ".resx"));
				Assert.All(keys, k => Assert.Contains("<data name=\"" + k + "\"", resx));
			}
		}

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy"))) d = d.Parent;
			return d!.FullName;
		}
	}
}
