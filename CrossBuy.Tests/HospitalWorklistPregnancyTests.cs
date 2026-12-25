using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using FellowOakDicom;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL p120 — the worklist tells the machine the patient's pregnancy (SQL-170). What must never happen: a man, or
	// a patient whose sex is not recorded as female, described as pregnant or not; «not pregnant» said when nothing
	// recorded it; a pregnancy told when the company did not choose it; an ended pregnancy told as active.
	// ==========================================================================================
	public class HospitalWorklistPregnancyTests
	{
		private static HospitalPregnancy Active(DateTime? lmp, DateTime? usEdd = null, string status = HospitalPregnancyStatus.Active) =>
			new() { ID = 2, CompanyId = 1, PatientId = 40, Lmp = lmp, UltrasoundEdd = usEdd, Status = status };

		private static HospitalWorklistItem Item(HospitalWorklistPregnancy? pg) =>
			new("RAD-000020", "MRN-100040", "Pregnancy Test", "US", "Obstetric ultrasound", new DateTime(2026, 12, 25, 9, 30, 0, DateTimeKind.Utc), "Routine", "MSH|...", pg);

		[Theory]
		[InlineData("M")]
		[InlineData("")]
		[InlineData(null)]
		[InlineData("f")]
		[InlineData("O")]
		[InlineData("U")]
		public void A_patient_not_recorded_as_female_gets_neither_tag(string? sex)
		{
			Assert.Null(HospitalDicomWorklistRules.Pregnancy(sex, null));
			Assert.Null(HospitalDicomWorklistRules.Pregnancy(sex, Active(new DateTime(2026, 8, 7))));   // even with a pregnancy row
			var d = HospitalDicomWorklistRules.Answer(Item(HospitalDicomWorklistRules.Pregnancy(sex, Active(new DateTime(2026, 8, 7)))), 1, "US01");
			Assert.False(d.Contains(DicomTag.PregnancyStatus));
			Assert.False(d.Contains(DicomTag.LastMenstrualDate));
		}

		[Fact]
		public void A_woman_with_an_active_pregnancy_is_definitely_pregnant_with_her_lmp()
		{
			var pg = HospitalDicomWorklistRules.Pregnancy("F", Active(new DateTime(2026, 8, 7, 13, 0, 0)));
			Assert.Equal(new HospitalWorklistPregnancy(3, new DateTime(2026, 8, 7)), pg);
			var d = HospitalDicomWorklistRules.Answer(Item(pg), 1, "US01");
			Assert.Equal((ushort)3, d.GetSingleValue<ushort>(DicomTag.PregnancyStatus));
			Assert.Equal("20260807", d.GetSingleValue<string>(DicomTag.LastMenstrualDate));
			Assert.Equal(DicomVR.US, d.GetDicomItem<DicomElement>(DicomTag.PregnancyStatus).ValueRepresentation);
			Assert.Equal(DicomVR.DA, d.GetDicomItem<DicomElement>(DicomTag.LastMenstrualDate).ValueRepresentation);
		}

		[Fact]
		public void Only_the_ultrasound_due_date_gives_the_lmp_280_days_before_it()
		{
			Assert.Equal(new HospitalWorklistPregnancy(3, new DateTime(2026, 8, 7)), HospitalDicomWorklistRules.Pregnancy("F", Active(null, new DateTime(2027, 5, 14))));
			// a recorded LMP wins over the ultrasound date: the machine is told what was recorded
			Assert.Equal(new DateTime(2026, 8, 1), HospitalDicomWorklistRules.Pregnancy("F", Active(new DateTime(2026, 8, 1), new DateTime(2027, 5, 14)))!.Lmp);
			// an active pregnancy with neither date is still pregnant, with no date
			Assert.Equal(new HospitalWorklistPregnancy(3, null), HospitalDicomWorklistRules.Pregnancy("F", Active(null)));
			var d = HospitalDicomWorklistRules.Answer(Item(new HospitalWorklistPregnancy(3, null)), 1, "US01");
			Assert.True(d.Contains(DicomTag.PregnancyStatus));
			Assert.False(d.Contains(DicomTag.LastMenstrualDate));
		}

		[Theory]
		[InlineData(null)]
		[InlineData(HospitalPregnancyStatus.Delivered)]
		[InlineData(HospitalPregnancyStatus.Loss)]
		public void A_woman_without_an_active_pregnancy_is_unknown_never_not_pregnant(string? ended)
		{
			var pg = HospitalDicomWorklistRules.Pregnancy("F", ended == null ? null : Active(new DateTime(2026, 1, 1), null, ended));
			Assert.Equal(new HospitalWorklistPregnancy(4, null), pg);
			var d = HospitalDicomWorklistRules.Answer(Item(pg), 1, "US01");
			Assert.Equal((ushort)4, d.GetSingleValue<ushort>(DicomTag.PregnancyStatus));
			Assert.False(d.Contains(DicomTag.LastMenstrualDate));
			Assert.Equal((3, 4), (HospitalDicomWorklistRules.PregnancyDefinite, HospitalDicomWorklistRules.PregnancyUnknown));
		}

		[Fact]
		public void Without_the_companys_choice_nothing_is_told()
		{
			var d = HospitalDicomWorklistRules.Answer(Item(null), 1, "US01");
			Assert.False(d.Contains(DicomTag.PregnancyStatus));
			Assert.False(d.Contains(DicomTag.LastMenstrualDate));
			// the list reads the setting and asks for the pregnancy only when it is on, and only for women
			var src = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Hospital", "HospitalInterfaceService.cs")).Replace("\r\n", "\n");
			Assert.Contains("if (settings?.WorklistSendsPregnancy == true)", src);
			Assert.Contains("rows.Where(x => x.p.Sex == HospitalPatientSex.Female)", src);
			Assert.Contains("g.CompanyId == ctx.CompanyId && women.Contains(g.PatientId) && g.Status == HospitalPregnancyStatus.Active && g.EndedAt == null", src);
			Assert.Contains("settings?.WorklistSendsPregnancy == true ? HospitalDicomWorklistRules.Pregnancy(x.p.Sex, pregnancies.GetValueOrDefault(x.p.ID)) : null", src);
			// «not pregnant» (1) is never written anywhere
			var rules = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Hospital", "HospitalDicomWorklist.cs"));
			Assert.DoesNotContain("new HospitalWorklistPregnancy(1", rules);
		}

		[Fact]
		public void The_slice_adds_one_nullable_bit_and_reads_it_back()
		{
			var s = HospitalSliceParity.Slice("hospital_rad_worklist_pregnancy.sql");
			Assert.Contains("ALTER TABLE dbo.HospitalPacsSettings ADD WorklistSendsPregnancy bit NULL;", s);
			Assert.Contains("THROW 53607", s); Assert.Contains("THROW 53608", s);
			Assert.All(s, ch => Assert.True(ch < 128, "the slice is ASCII"));
		}

		// p120 B2: the switch on the imaging archive card, saved through the card's own save (Manage, the themed confirm)
		[Fact]
		public void The_switch_is_on_the_archive_card_and_an_older_page_keeps_what_is_stored()
		{
			string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");
			var v = Src("Views", "Hospital", "RadiologySetup.cshtml");
			Assert.Contains("data-k=\"worklistSendsPregnancy\" @(pacs.WorklistSendsPregnancy ? \"checked\" : \"\") @ro", v);
			Assert.True(v.IndexOf("data-k=\"worklistSendsPregnancy\"", StringComparison.Ordinal) > v.IndexOf("data-pacs", StringComparison.Ordinal));
			var c = Src("Controllers", "HospitalController.Pacs.cs");
			Assert.Contains("public bool? WorklistSendsPregnancy { get; set; }", c);
			Assert.Contains("input.DoseAlertMsv, input.DoseWindowDays, input.WorklistSendsPregnancy,", c);   // p121 B2 follows it
			Assert.Contains("[HttpPost(\"RadiologySetup/Pacs\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]", c);
			var s = Src("BL", "Hospital", "HospitalPacsService.cs");
			Assert.Contains("if (worklistSendsPregnancy != null) s.WorklistSendsPregnancy = worklistSendsPregnancy;", s);
			Assert.Contains("s?.WorklistSendsPregnancy == true,", s);   // p121 B2 follows it
			Assert.False(new HospitalPacsView(null, null, true).WorklistSendsPregnancy);   // off unless chosen
		}

		static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy", "sql"))) return d.FullName;
			throw new InvalidOperationException("the repository root was not found");
		}
	}
}
