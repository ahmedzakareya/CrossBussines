using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using FellowOakDicom;
using Xunit;

namespace CrossBuy.Tests
{
	// p149: a modality's worklist answer had no birth date, sex or referring physician, so the technologist typed them at
	// the console (or the study went to the archive without them), and a modality that asks by the accession it scanned
	// from the paper order got every order of the day. The answer now carries the three keys (empty when not recorded,
	// as type 2 keys are), and Accession Number matches. Pure: no database.
	public class HospitalWorklistKeysTests
	{
		private static string Src(params string[] p)
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			return File.ReadAllText(Path.Combine(new[] { root, "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");   // a Windows checkout is CRLF
		}

		private static HospitalWorklistItem Item(string acc = "RAD-000041", DateTime? dob = null, string? sex = null, string? referring = null) =>
			new(acc, "MRN-100004", "Mona Ibrahim", "CT", "CT chest", new DateTime(2026, 12, 28, 9, 30, 0, DateTimeKind.Local).ToUniversalTime(), "Routine", "MSH|...",
				null, null, dob, sex, referring);

		[Fact]
		public void Birth_date_sex_and_referring_physician_are_answered()
		{
			var d = HospitalDicomWorklistRules.Answer(Item(dob: new DateTime(1980, 3, 7), sex: HospitalPatientSex.Female, referring: "Dr Hany Mostafa"), 1, "CT01");
			Assert.Equal("19800307", d.GetString(DicomTag.PatientBirthDate));
			Assert.Equal("F", d.GetString(DicomTag.PatientSex));
			Assert.Equal("Dr Hany Mostafa", d.GetString(DicomTag.ReferringPhysicianName));
		}

		[Fact]
		public void Unknown_values_are_present_and_empty()
		{
			var d = HospitalDicomWorklistRules.Answer(Item(), 1, "CT01");
			foreach (var t in new[] { DicomTag.PatientBirthDate, DicomTag.PatientSex, DicomTag.ReferringPhysicianName })
			{
				Assert.True(d.Contains(t));
				Assert.Equal("", d.GetString(t));
			}
		}

		[Theory]
		[InlineData("M", "M")]
		[InlineData("F", "F")]
		[InlineData("X", "O")]
		[InlineData("", "")]
		[InlineData(null, "")]
		public void Sex_is_said_in_dicom_terms(string? sex, string dicom) => Assert.Equal(dicom, HospitalDicomWorklistRules.SexOf(sex));

		[Fact]
		public void A_long_referring_name_is_clipped_to_64()
		{
			var d = HospitalDicomWorklistRules.Answer(Item(referring: new string('R', 90)), 1, "CT01");
			Assert.Equal(64, d.GetString(DicomTag.ReferringPhysicianName).Length);
		}

		[Fact]
		public void The_accession_matches_whole_or_by_its_start()
		{
			Assert.True(HospitalDicomWorklistRules.Matches(Item(), new(null, null, null, null, "RAD-000041")));
			Assert.True(HospitalDicomWorklistRules.Matches(Item(), new(null, null, null, null, "rad-000041")));
			Assert.True(HospitalDicomWorklistRules.Matches(Item(), new(null, null, null, null, "RAD-0000*")));
			Assert.True(HospitalDicomWorklistRules.Matches(Item(), new(null, null, null, null, "*")));
			Assert.True(HospitalDicomWorklistRules.Matches(Item(), new(null, null, null, null, null)));
			Assert.False(HospitalDicomWorklistRules.Matches(Item(), new(null, null, null, null, "RAD-00004")));   // a part is not the whole
			Assert.False(HospitalDicomWorklistRules.Matches(Item(), new(null, null, null, null, "RAD-000042")));
		}

		[Fact]
		public void The_request_accession_is_read()
		{
			var rq = new DicomDataset { { DicomTag.AccessionNumber, "RAD-000041" }, { DicomTag.PatientID, "" } };
			Assert.Equal("RAD-000041", HospitalDicomWorklistRules.QueryOf(rq).Accession);
			Assert.Null(HospitalDicomWorklistRules.QueryOf(new DicomDataset { { DicomTag.AccessionNumber, "" } }).Accession);
		}

		[Fact]
		public void The_list_fills_the_keys_from_the_patient_and_the_ordering_doctor()
		{
			var s = Src("BL", "Hospital", "HospitalInterfaceService.cs");
			Assert.Contains("x.p.BirthDate, x.p.Sex, x.o.OrderedByEmployeeId is int by ? referring.GetValueOrDefault(by) : null)).ToList();", s);
			Assert.Contains("e.EmpCompanyID == ctx.CompanyId && orderers.Contains(e.ID)", s);   // never another company's employee
			Assert.Contains("EmployeeNames.EnglishOf(e.FullName, e.FullNameEn)", s);
		}
	}
}
