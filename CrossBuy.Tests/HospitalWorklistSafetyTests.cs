using System.Globalization;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using FellowOakDicom;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL p121 — the worklist tells the machine the patient's safety facts (SQL-171). What must never happen: a
	// contrast allergy missed because the order's alert and the worklist read two different rules; an allergy listed
	// twice; a value cut through a letter; a weight or height that cannot be a person's, or an old one, told as today's;
	// another company's allergy or vitals told for a patient with the same number; anything told when the company did
	// not choose it.
	// ==========================================================================================
	public class HospitalWorklistSafetyTests
	{
		private static readonly DateTime Now = new(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc);

		private static HospitalAllergyItem A(string? code, string? text = null, string? severity = null) =>
			new() { Code = code, Text = text, Severity = severity };

		private static HospitalWorklistItem Item(HospitalWorklistSafety? sf) =>
			new("RAD-000021", "MRN-100040", "Safety Test", "CT", "CT abdomen with contrast", Now, "Routine", "MSH|...", null, sf);

		private static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy", "sql"))) return d.FullName;
			throw new InvalidOperationException("the repository root was not found");
		}

		[Theory]
		[InlineData("Iodinated contrast (hives)")]
		[InlineData("حساسية من صبغة الأشعة")]
		[InlineData("GADOLINIUM")]
		[InlineData("Penicillin")]
		[InlineData("")]
		[InlineData(null)]
		public void The_order_alert_and_the_worklist_read_one_contrast_rule(string? text)
		{
			Assert.Equal(HospitalRadiologyService.ContrastAlert(true, text), HospitalRadiologyService.MentionsContrast(text));
			Assert.False(HospitalRadiologyService.ContrastAlert(false, text));
			var src = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Hospital", "HospitalRadiologyService.cs")).Replace("\r\n", "\n");
			Assert.Contains("=> contrast && MentionsContrast(allergies);", src);
		}

		[Fact]
		public void A_contrast_allergy_goes_to_contrast_allergies_and_never_also_to_the_alerts()
		{
			var sf = HospitalDicomWorklistRules.Safety(new[] { A("DRUG-IODINE", severity: "Severe"), A(null, "Gadolinium", "Severe") }, null, null)!;
			Assert.Equal(new[] { "صبغة اليود", "Gadolinium" }, sf.ContrastAllergies);
			Assert.Empty(sf.MedicalAlerts);
			// a mild one is still a contrast allergy: the machine is told every recorded contrast allergy
			Assert.Equal(new[] { "صبغة اليود" }, HospitalDicomWorklistRules.Safety(new[] { A("DRUG-IODINE", severity: "Mild") }, null, null)!.ContrastAllergies);
		}

		[Fact]
		public void Only_severe_other_allergies_become_alerts_at_most_three_and_none_known_is_nothing()
		{
			var sf = HospitalDicomWorklistRules.Safety(new[]
			{
				A("DRUG-PEN", severity: "Severe"), A("FOOD-PEANUT", severity: "Moderate"), A("ENV-LATEX", severity: "Severe"),
				A(null, "Morphine", "Severe"), A("FOOD-EGG", severity: "Severe"), A(null, "Wasp", null),
			}, null, null)!;
			Assert.Equal(new[] { "بنسلين", "لاتكس", "Morphine" }, sf.MedicalAlerts);
			Assert.Empty(sf.ContrastAllergies);
			Assert.Null(HospitalDicomWorklistRules.Safety(new[] { A(HospitalAllergenCatalog.NoKnownAllergy) }, null, null));
			Assert.Null(HospitalDicomWorklistRules.Safety(new[] { A("FOOD-PEANUT", severity: "Moderate") }, null, null));
			Assert.Null(HospitalDicomWorklistRules.Safety(Array.Empty<HospitalAllergyItem>(), null, null));
		}

		[Fact]
		public void A_long_arabic_allergen_is_clipped_to_64_by_whole_letters_with_their_marks()
		{
			// 70 characters: every letter carries a mark (a base and a combining mark make one text element)
			var name = string.Concat(Enumerable.Repeat("بِ", 35));
			Assert.Equal(70, name.Length);
			var sf = HospitalDicomWorklistRules.Safety(new[] { A(null, name, "Severe") }, null, null)!;
			var v = Assert.Single(sf.MedicalAlerts);
			Assert.True(v.Length <= HospitalDicomWorklistRules.LoChars);
			Assert.Equal(64, v.Length);
			Assert.StartsWith(v, name);
			Assert.NotEqual('ب', v[^1]);   // never a letter without its mark

			// an odd edge: 63 characters, then a two-character element; it is left out whole, never split
			var odd = new string('x', 63) + "بِ" + "z";
			Assert.Equal(new string('x', 63), HospitalDicomWorklistRules.Lo(odd));
			// a surrogate pair at the edge is never cut in half
			var astral = new string('y', 63) + "\U0001F48A";
			var clipped = HospitalDicomWorklistRules.Lo(astral);
			Assert.Equal(new string('y', 63), clipped);
			Assert.DoesNotContain(clipped, char.IsSurrogate);
			// a backslash would split the value in DICOM; a control character is never sent
			Assert.Equal("Latex / rubber", HospitalDicomWorklistRules.Lo("Latex \\ rubber"));
			Assert.Equal("a b", HospitalDicomWorklistRules.Lo("a\nb"));
			Assert.Equal("", HospitalDicomWorklistRules.Lo("   "));
		}

		[Theory]
		[InlineData("0.29", null)]
		[InlineData("0.3", "0.3")]
		[InlineData("72.46", "72.5")]
		[InlineData("400", "400")]
		[InlineData("400.1", null)]
		[InlineData("0", null)]
		[InlineData("-5", null)]
		public void A_weight_outside_what_a_person_weighs_is_dropped(string kg, string? told)
		{
			var sf = HospitalDicomWorklistRules.Safety(Array.Empty<HospitalAllergyItem>(), decimal.Parse(kg, CultureInfo.InvariantCulture), null);
			if (told == null) { Assert.Null(sf); return; }
			var d = HospitalDicomWorklistRules.Answer(Item(sf), 1, "CT01");
			Assert.Equal(told, d.GetSingleValue<string>(DicomTag.PatientWeight));
			Assert.Equal(DicomVR.DS, d.GetDicomItem<DicomElement>(DicomTag.PatientWeight).ValueRepresentation);
		}

		[Theory]
		[InlineData("19.9", null)]
		[InlineData("20", "0.20")]
		[InlineData("170", "1.70")]
		[InlineData("172.4", "1.72")]
		[InlineData("250", "2.50")]
		[InlineData("250.1", null)]
		public void The_height_goes_from_cm_to_metres_and_one_no_person_has_is_dropped(string cm, string? metres)
		{
			var sf = HospitalDicomWorklistRules.Safety(Array.Empty<HospitalAllergyItem>(), null, decimal.Parse(cm, CultureInfo.InvariantCulture));
			if (metres == null) { Assert.Null(sf); return; }
			var d = HospitalDicomWorklistRules.Answer(Item(sf), 1, "CT01");
			Assert.Equal(metres, d.GetSingleValue<string>(DicomTag.PatientSize));
			Assert.False(d.Contains(DicomTag.PatientWeight));   // nothing recorded, no tag
		}

		[Fact]
		public void The_answer_carries_each_tag_only_when_something_is_recorded()
		{
			var none = HospitalDicomWorklistRules.Answer(Item(null), 1, "CT01");
			foreach (var t in new[] { HospitalDicomWorklistRules.AllergiesTag, DicomTag.MedicalAlerts, DicomTag.PatientWeight, DicomTag.PatientSize })
				Assert.False(none.Contains(t));
			var sf = new HospitalWorklistSafety(new[] { "صبغة اليود", "Gadolinium" }, new[] { "بنسلين" }, 72.5m, 1.7m);
			var d = HospitalDicomWorklistRules.Answer(Item(sf), 1, "CT01");
			Assert.Equal(new[] { "صبغة اليود", "Gadolinium" }, d.GetValues<string>(HospitalDicomWorklistRules.AllergiesTag));
			Assert.Equal("بنسلين", d.GetSingleValue<string>(DicomTag.MedicalAlerts));
			Assert.Equal(DicomVR.LO, d.GetDicomItem<DicomElement>(HospitalDicomWorklistRules.AllergiesTag).ValueRepresentation);
			Assert.Equal(DicomVR.LO, d.GetDicomItem<DicomElement>(DicomTag.MedicalAlerts).ValueRepresentation);
			Assert.Equal("72.5", d.GetSingleValue<string>(DicomTag.PatientWeight));
			Assert.Equal("1.70", d.GetSingleValue<string>(DicomTag.PatientSize));
			Assert.Equal("ISO_IR 192", d.GetSingleValue<string>(DicomTag.SpecificCharacterSet));   // Arabic travels as UTF-8
		}

		[Theory]
		[InlineData(null, 30)]
		[InlineData(0, 30)]
		[InlineData(1, 1)]
		[InlineData(7, 7)]
		[InlineData(365, 365)]
		[InlineData(366, 30)]
		[InlineData(-3, 30)]
		public void The_vitals_window_is_the_setting_or_thirty_days(int? setting, int days) =>
			Assert.Equal(days, HospitalDicomWorklistRules.VitalsDays(setting));

		[Fact]
		public void Another_company_never_reaches_the_machine_even_for_the_same_patient_number()
		{
			// two armed tenants: company 1 and company 2 both have a patient 40, and company 2's rows say contrast, severe
			// penicillin, 1.80 m. Company 1 must be told only its own; company 2's detector must see its own (else the
			// proof proves nothing).
			var since = Now.AddDays(-30);
			var patients = new[]
			{
				new HospitalPatient { ID = 40, CompanyId = 1, Allergies = null },
				new HospitalPatient { ID = 40, CompanyId = 2, Allergies = null },
			};
			var rows = new[]
			{
				new HospitalPatientAllergy { ID = 1, CompanyId = 2, PatientId = 40, AllergenCode = "DRUG-IODINE", Severity = "Mild" },
				new HospitalPatientAllergy { ID = 2, CompanyId = 2, PatientId = 40, AllergenCode = "DRUG-PEN", Severity = "Severe" },
				new HospitalPatientAllergy { ID = 3, CompanyId = 1, PatientId = 40, AllergenCode = "ENV-LATEX", Severity = "Severe" },
				new HospitalPatientAllergy { ID = 4, CompanyId = 1, PatientId = 40, AllergenCode = "DRUG-IODINE", Severity = "Severe", RemovedAt = Now.AddDays(-2) },
			};
			var heights = new[]
			{
				new HospitalEncounter { ID = 9, CompanyId = 2, PatientId = 40, HeightCm = 180m, CreatedAt = Now.AddDays(-1) },
				new HospitalEncounter { ID = 8, CompanyId = 1, PatientId = 40, HeightCm = 165m, CreatedAt = Now.AddDays(-40) },   // older than the window
			};
			var noWeights = new Dictionary<int, (decimal? Kg, DateTime? On)>();

			var a = HospitalDicomWorklistRules.SafetyOf(1, patients, rows, noWeights, heights, since);
			var sa = a[40]!;
			Assert.Empty(sa.ContrastAllergies);                 // company 2's contrast row, and its own removed one, never told
			Assert.Equal(new[] { "لاتكس" }, sa.MedicalAlerts);
			Assert.Null(sa.HeightM);                            // company 2's height never; its own is too old
			Assert.Single(a);

			var b = HospitalDicomWorklistRules.SafetyOf(2, patients, rows, noWeights, heights, since)[40]!;   // the detector is armed
			Assert.Equal(new[] { "صبغة اليود" }, b.ContrastAllergies);
			Assert.Equal(new[] { "بنسلين" }, b.MedicalAlerts);
			Assert.Equal(1.8m, b.HeightM);
		}

		[Fact]
		public void An_old_weight_is_not_told_and_a_recent_one_is()
		{
			var since = Now.AddDays(-30);
			var patients = new[] { new HospitalPatient { ID = 40, CompanyId = 1 }, new HospitalPatient { ID = 41, CompanyId = 1 } };
			var weights = new Dictionary<int, (decimal? Kg, DateTime? On)> { [40] = (70m, Now.AddDays(-31)), [41] = (64m, Now.AddDays(-29)) };
			var r = HospitalDicomWorklistRules.SafetyOf(1, patients, Array.Empty<HospitalPatientAllergy>(), weights, Array.Empty<HospitalEncounter>(), since);
			Assert.Null(r[40]);
			Assert.Equal(64m, r[41]!.WeightKg);
		}

		[Fact]
		public void The_list_reads_only_when_the_company_chose_it_and_only_its_own_rows()
		{
			var src = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Hospital", "HospitalInterfaceService.cs")).Replace("\r\n", "\n");
			Assert.Contains("if (settings?.WorklistSendsSafety == true && rows.Count > 0)", src);
			Assert.Contains(".Where(a => a.CompanyId == ctx.CompanyId && ids.Contains(a.PatientId) && a.RemovedAt == null)", src);
			Assert.Contains("HospitalFluidService.LatestWeightsAsync(_db, ctx.CompanyId, ids, ct)", src);
			Assert.Contains(".Where(e => e.CompanyId == ctx.CompanyId && ids.Contains(e.PatientId) && e.HeightCm != null && e.CreatedAt >= since)", src);
			Assert.Contains("HospitalDicomWorklistRules.SafetyOf(ctx.CompanyId,", src);
			// the file's list and the worklist's list are built by one method
			var cat = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Hospital", "HospitalAllergenCatalog.cs")).Replace("\r\n", "\n");
			Assert.Contains("return Items(rows, p.Allergies);", cat);
		}

		// p121 B2: the switch and the window on the imaging archive card, saved through the card's own save (Manage, the
		// themed confirm); an older page that sends neither keeps what is stored
		[Theory]
		[InlineData(null, null, null)]
		[InlineData("", null, null)]
		[InlineData("1", 1, null)]
		[InlineData("٣٠", 30, null)]
		[InlineData(" 365 ", 365, null)]
		[InlineData("0", null, HospitalPacsRules.VitalsDaysRange)]
		[InlineData("366", null, HospitalPacsRules.VitalsDaysRange)]
		[InlineData("-7", null, HospitalPacsRules.VitalsDaysRange)]
		[InlineData("7.5", null, HospitalPacsRules.VitalsDaysRange)]
		public void The_window_is_read_as_the_slice_allows_it(string? text, int? days, string? why) =>
			Assert.Equal((days, why), HospitalPacsRules.ReadVitalsDays(text));

		[Fact]
		public void The_switch_and_the_window_are_on_the_archive_card_and_an_older_page_keeps_what_is_stored()
		{
			string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");
			var v = Src("Views", "Hospital", "RadiologySetup.cshtml");
			Assert.Contains("data-k=\"worklistSendsSafety\" @(pacs.WorklistSendsSafety ? \"checked\" : \"\") @ro", v);
			Assert.Contains("data-k=\"worklistVitalsDays\" data-f=\"worklistVitalsDays\" maxlength=\"3\" value=\"@pacs.WorklistVitalsDays\" placeholder=\"30\"", v);
			Assert.True(v.IndexOf("data-k=\"worklistSendsSafety\"", StringComparison.Ordinal) > v.IndexOf("data-pacs", StringComparison.Ordinal));
			var c = Src("Controllers", "HospitalController.Pacs.cs");
			Assert.Contains("public bool? WorklistSendsSafety { get; set; } public string? WorklistVitalsDays { get; set; }", c);
			Assert.Contains("input.WorklistSendsSafety, input.WorklistVitalsDays));", c);
			Assert.Contains("[HttpPost(\"RadiologySetup/Pacs\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]", c);
			var s = Src("BL", "Hospital", "HospitalPacsService.cs");
			Assert.Contains("if (vitalsWhy != null) return HospitalResult.FailAt(\"worklistVitalsDays\", vitalsWhy);", s);
			Assert.Contains("if (worklistSendsSafety != null) s.WorklistSendsSafety = worklistSendsSafety;", s);
			Assert.Contains("if (worklistVitalsDays != null) s.WorklistVitalsDays = vitals;", s);
			Assert.Contains("s?.WorklistSendsSafety == true, s?.WorklistVitalsDays);", s);
			var off = new HospitalPacsView(null, null, true);
			Assert.False(off.WorklistSendsSafety);   // off unless chosen
			Assert.Null(off.WorklistVitalsDays);
		}

		[Fact]
		public void The_card_words_are_in_all_four_languages()
		{
			var keys = new[]
			{
				"Tell the machines a patient's allergies, weight and height",
				"The worklist tells an imaging machine the patient's recorded contrast allergies, other severe allergies, and the weight and height of the latest vitals, so the console starts from the patient's record. Off: none of them is sent.",
				"Vitals window (days)", "A weight or height older than this many days is not sent. Leave it empty for 30 days.", HospitalPacsRules.VitalsDaysRange,
			};
			foreach (var f in new[] { "HospitalResources.resx", "HospitalResources.ar.resx", "HospitalResources.en.resx", "HospitalResources.fr.resx" })
			{
				var x = System.Xml.Linq.XDocument.Parse(File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Resources", f)));
				var names = x.Root!.Elements("data").ToDictionary(e => (string)e.Attribute("name")!, e => (string?)e.Element("value"));
				foreach (var k in keys)
				{
					Assert.True(names.ContainsKey(k), f + ": " + k);
					Assert.False(string.IsNullOrWhiteSpace(names[k]), f + ": " + k);
					if (f.Contains(".ar.")) Assert.Matches("[\\u0600-\\u06FF]", names[k]!);   // Arabic words, not the English key
				}
			}
		}

		[Fact]
		public void The_slice_adds_two_nullable_columns_and_a_trusted_window_check()
		{
			var s = HospitalSliceParity.Slice("hospital_rad_worklist_safety.sql");
			Assert.Contains("ALTER TABLE dbo.HospitalPacsSettings ADD WorklistSendsSafety bit NULL;", s);
			Assert.Contains("ALTER TABLE dbo.HospitalPacsSettings ADD WorklistVitalsDays int NULL;", s);
			Assert.Contains("WITH CHECK ADD CONSTRAINT CK_HospitalPacsSettings_WorklistVitalsDays CHECK (WorklistVitalsDays IS NULL OR WorklistVitalsDays BETWEEN 1 AND 365)", s);
			Assert.Contains("is_not_trusted = 0", s);
			Assert.Contains("THROW 53609", s); Assert.Contains("THROW 53610", s);
			Assert.All(s, ch => Assert.True(ch < 128, "the slice is ASCII"));
		}
	}
}
