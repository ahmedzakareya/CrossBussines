using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using FellowOakDicom;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	/// p118 (SQL-168): an ultrasound machine's OB-GYN report (DICOM PS3.16 TID 5000) read into the order's measurements per
	/// fetus, and what a second report does. DB-free: synthetic SR datasets built here.
	public class HospitalDicomMeasureTests
	{
		// ---- building a report ----
		static DicomDataset Code(string v, string scheme = "LN", string? meaning = null) =>
			new() { { DicomTag.CodeValue, v }, { DicomTag.CodingSchemeDesignator, scheme }, { DicomTag.CodeMeaning, meaning ?? v } };

		static DicomDataset Num(string code, string value, string unit, string unitScheme = "UCUM", params DicomDataset[] children)
		{
			// not validated: a machine's file is parsed as sent, so a value that is no decimal string reaches the reader
			var mv = new DicomDataset().NotValidated();
			mv.Add(DicomTag.NumericValue, value);
			mv.Add(new DicomSequence(DicomTag.MeasurementUnitsCodeSequence, Code(unit, unitScheme)));
			var it = new DicomDataset { { DicomTag.ValueType, "NUM" } };
			it.Add(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code(code)));
			it.Add(new DicomSequence(DicomTag.MeasuredValueSequence, mv));
			if (children.Length > 0) it.Add(new DicomSequence(DicomTag.ContentSequence, children));
			return it;
		}

		static DicomDataset Text(string code, string scheme, string value)
		{
			var it = new DicomDataset { { DicomTag.ValueType, "TEXT" }, { DicomTag.TextValue, value } };
			it.Add(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code(code, scheme)));
			return it;
		}

		static DicomDataset Container(string code, string scheme, params DicomDataset[] children)
		{
			var it = new DicomDataset { { DicomTag.ValueType, "CONTAINER" } };
			it.Add(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code(code, scheme)));
			it.Add(new DicomSequence(DicomTag.ContentSequence, children));
			return it;
		}

		static DicomDataset FetusId(string id) => Text("11951-1", "LN", id);
		static DicomDataset Derived => new DicomDataset { { DicomTag.ValueType, "CODE" } }.Add(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code("121401", "DCM")));

		/// TID 5005 Fetal Biometry (125002) of one fetus: each measure in its own TID 5008 Biometry Group (125005), with the
		/// group's own derived age (18185-9), which is not read.
		static DicomDataset Biometry(string? fetus, params DicomDataset[] measures)
		{
			var kids = new List<DicomDataset>();
			if (fetus != null) kids.Add(FetusId(fetus));
			foreach (var m in measures) kids.Add(Container("125005", "DCM", m, Num("18185-9", "150", "d")));
			return Container("125002", "DCM", kids.ToArray());
		}

		/// TID 5003 Fetus Summary (125008): the estimated weight and the composite age.
		static DicomDataset Summary(string? fetus, params DicomDataset[] items)
		{
			var kids = new List<DicomDataset>();
			if (fetus != null) kids.Add(FetusId(fetus));
			kids.AddRange(items);
			return Container("125008", "DCM", kids.ToArray());
		}

		static DicomDataset Report(params DicomDataset[] children) => ReportOf("5000", "1.2.840.10008.5.1.4.1.1.88.33", children);

		static DicomDataset ReportOf(string template, string sopClass, params DicomDataset[] children)
		{
			var ds = new DicomDataset { { DicomTag.SOPClassUID, sopClass }, { DicomTag.SOPInstanceUID, "1.2.826.0.1.118.1" } };
			ds.Add(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code("125000", "DCM")));
			ds.Add(new DicomSequence(DicomTag.ContentTemplateSequence, new DicomDataset { { DicomTag.MappingResource, "DCMR" }, { DicomTag.TemplateIdentifier, template } }));
			ds.Add(new DicomSequence(DicomTag.ContentSequence, children));
			return ds;
		}

		static string Joined(HospitalUsReport r) => string.Join(" ", r.Measures.Select(m => $"{m.Fetus}:{m.Measure}={m.Value}"));

		// ---- one fetus ----
		[Fact]
		public void One_fetus_gives_its_biometry_weight_and_composite_age_in_mm_g_and_days()
		{
			var (r, why) = HospitalDicomMeasureRules.Read(Report(
				Biometry(null, Num("11820-8", "75.3", "mm"), Num("11984-2", "27.84", "cm"), Num("11979-2", "251", "mm"), Num("11963-6", "5.62", "cm")),
				Summary(null, Num("11727-5", "1.635", "kg"), Num("11888-5", "30.43", "wk"))));
			Assert.Null(why);
			Assert.Equal("1:BPD=75.3 1:HC=278.4 1:AC=251.0 1:FL=56.2 1:EFW=1635 1:GA=213", Joined(r!));
			Assert.Equal(1, r!.FetusCount);
		}

		[Fact]
		public void The_age_each_biometry_group_derives_is_not_read_only_the_composite()
		{
			var (r, _) = HospitalDicomMeasureRules.Read(Report(Biometry(null, Num("11820-8", "75", "mm"))));
			Assert.Equal("1:BPD=75.0", Joined(r!));
		}

		[Fact]
		public void An_early_scan_gives_its_crown_rump_length()
		{
			var (r, why) = HospitalDicomMeasureRules.Read(Report(Container("125003", "DCM", Container("125005", "DCM", Num("11957-8", "4.51", "cm")))));
			Assert.Null(why);
			Assert.Equal("1:CRL=45.1", Joined(r!));
		}

		[Fact]
		public void A_single_named_fetus_keeps_its_name_for_its_unnamed_items()
		{
			var (r, why) = HospitalDicomMeasureRules.Read(Report(Biometry("A", Num("11820-8", "75", "mm")), Summary(null, Num("11727-5", "1600", "g"))));
			Assert.Null(why);
			Assert.Equal("A:BPD=75.0 A:EFW=1600", Joined(r!));
		}

		// ---- twins ----
		[Fact]
		public void Twins_stay_apart_by_their_fetus_id()
		{
			var (r, why) = HospitalDicomMeasureRules.Read(Report(
				Biometry("A", Num("11820-8", "75", "mm")), Biometry("B", Num("11820-8", "71", "mm")),
				Summary("A", Num("11727-5", "1600", "g")), Summary("B", Num("11727-5", "1450", "g"))));
			Assert.Null(why);
			Assert.Equal("A:BPD=75.0 A:EFW=1600 B:BPD=71.0 B:EFW=1450", Joined(r!));
			Assert.Equal(2, r!.FetusCount);
		}

		[Fact]
		public void With_two_fetuses_a_measurement_that_names_none_is_refused()
		{
			var (_, why) = HospitalDicomMeasureRules.Read(Report(Biometry("A", Num("11820-8", "75", "mm")), Biometry(null, Num("11820-8", "71", "mm"))));
			Assert.Equal(HospitalDicomMeasureRules.NoFetusId, why);
			// one fetus named, and the same measure again with no name: whose it is cannot be told
			var (_, why1) = HospitalDicomMeasureRules.Read(Report(Biometry("A", Num("11820-8", "75", "mm")), Biometry(null, Num("11820-8", "75", "mm"))));
			Assert.Equal(HospitalDicomMeasureRules.NoFetusId, why1);
			// the report says two fetuses and names neither
			var count = Num("55281-0", "2", "1");
			var (_, why2) = HospitalDicomMeasureRules.Read(Report(count, Biometry(null, Num("11820-8", "75", "mm"))));
			Assert.Equal(HospitalDicomMeasureRules.NoFetusId, why2);
		}

		[Fact]
		public void A_long_fetus_id_or_more_than_eight_fetuses_is_refused()
		{
			Assert.Equal(HospitalDicomMeasureRules.LongFetusId, HospitalDicomMeasureRules.Read(Report(Biometry("FETUS-12345678901", Num("11820-8", "75", "mm")))).Refusal);
			var nine = Enumerable.Range(1, 9).Select(k => Biometry("F" + k, Num("11820-8", "75", "mm"))).ToArray();
			Assert.Equal(HospitalDicomMeasureRules.TooManyFetuses, HospitalDicomMeasureRules.Read(Report(nine)).Refusal);
		}

		// ---- the ranges: refused, never clipped ----
		[Fact]
		public void The_ranges_are_pinned()
		{
			var r = HospitalDicomMeasureRules.Ranges;
			Assert.Equal("BPD 5-140 HC 20-500 AC 15-500 FL 2-100 CRL 1-100 EFW 5-8000 GA 28-315",
				string.Join(" ", HospitalRadMeasure.All.Select(m => $"{m} {r[m].Min}-{r[m].Max}")));
			Assert.Equal("mm mm mm mm mm g d", string.Join(" ", HospitalRadMeasure.All.Select(HospitalDicomMeasureRules.UnitOf)));
		}

		[Theory]
		[InlineData("11820-8", "2", "mm", "The BPD of 1 is outside what a fetus can measure (5 to 140 mm)")]
		[InlineData("11820-8", "75", "cm", "The BPD of 1 is outside what a fetus can measure (5 to 140 mm)")]   // a unit error: 750 mm
		[InlineData("11727-5", "9", "kg", "The EFW of 1 is outside what a fetus can measure (5 to 8000 g)")]
		[InlineData("11888-5", "46", "wk", "The GA of 1 is outside what a fetus can measure (28 to 315 d)")]
		[InlineData("11957-8", "0", "mm", "The CRL of 1 is outside what a fetus can measure (1 to 100 mm)")]
		[InlineData("11963-6", "-5", "mm", "The FL of 1 is outside what a fetus can measure (2 to 100 mm)")]
		public void A_value_outside_what_a_fetus_can_measure_is_refused(string code, string value, string unit, string said)
		{
			Assert.Equal(said, HospitalDicomMeasureRules.Read(Report(Biometry(null, Num(code, value, unit)))).Refusal);
		}

		[Fact]
		public void The_edges_of_a_range_are_read()
		{
			var (r, why) = HospitalDicomMeasureRules.Read(Report(Biometry(null, Num("11820-8", "140", "mm"), Num("11963-6", "2", "mm")), Summary(null, Num("11888-5", "45", "wk"))));
			Assert.Null(why);
			Assert.Equal("1:BPD=140.0 1:FL=2.0 1:GA=315", Joined(r!));
		}

		// ---- units ----
		[Fact]
		public void Only_ucum_units_that_convert_exactly_are_read()
		{
			Assert.Equal("A measurement is in a unit that is not read ([in_i])", HospitalDicomMeasureRules.Read(Report(Biometry(null, Num("11820-8", "3", "[in_i]")))).Refusal);
			Assert.Equal("A measurement is in a unit that is not read (mo)", HospitalDicomMeasureRules.Read(Report(Summary(null, Num("11888-5", "7", "mo")))).Refusal);
			Assert.Equal(HospitalDicomMeasureRules.NoUnit, HospitalDicomMeasureRules.Read(Report(Biometry(null, Num("11820-8", "75", "mm", "99LOCAL")))).Refusal);
			// a value that is no number: the report is built sound, then its value changed where the machine's parser would leave it
			var bad = Num("11820-8", "75", "mm");
			var whole = Report(Biometry(null, bad));
			bad.GetSequence(DicomTag.MeasuredValueSequence).Items[0].AddOrUpdate(DicomTag.NumericValue, "7x");
			Assert.Equal(HospitalDicomMeasureRules.Unreadable, HospitalDicomMeasureRules.Read(whole).Refusal);
			Assert.Equal(HospitalDicomMeasureRules.Unreadable, HospitalDicomMeasureRules.Read(Report(Biometry(null, Num("11820-8", "75\\76", "mm")))).Refusal);
		}

		// ---- several values of one measure ----
		[Fact]
		public void Of_several_values_the_one_the_machine_chose_is_read()
		{
			var (r, why) = HospitalDicomMeasureRules.Read(Report(Biometry(null, Num("11820-8", "74", "mm"), Num("11820-8", "75.5", "mm", "UCUM", Derived), Num("11820-8", "77", "mm"))));
			Assert.Null(why);
			Assert.Equal("1:BPD=75.5", Joined(r!));
		}

		[Fact]
		public void Several_equal_values_are_one_and_differing_ones_without_a_choice_are_refused()
		{
			Assert.Equal("1:BPD=75.0", Joined(HospitalDicomMeasureRules.Read(Report(Biometry(null, Num("11820-8", "75", "mm"), Num("11820-8", "7.5", "cm")))).Report!));
			Assert.Equal("The report gives several BPD values for fetus 1 and does not say which one it chose",
				HospitalDicomMeasureRules.Read(Report(Biometry(null, Num("11820-8", "74", "mm"), Num("11820-8", "77", "mm")))).Refusal);
		}

		// ---- what is an OB-GYN report ----
		[Fact]
		public void Only_an_ob_gyn_report_in_an_sr_class_is_routed_here()
		{
			Assert.True(HospitalDicomMeasureRules.IsOb(Report()));
			Assert.True(HospitalDicomMeasureRules.IsOb(ReportOf("5000", "1.2.840.10008.5.1.4.1.1.88.22")));
			Assert.False(HospitalDicomMeasureRules.IsOb(ReportOf("5000", HospitalDicomDoseRules.SopClass)));   // the dose report's class goes to p117
			var echo = ReportOf("5200", "1.2.840.10008.5.1.4.1.1.88.33");
			echo.AddOrUpdate(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code("125200", "DCM")));
			Assert.False(HospitalDicomMeasureRules.IsOb(echo));   // an echocardiography report is filed as before
			Assert.Equal(HospitalDicomMeasureRules.NotOb, HospitalDicomMeasureRules.Read(echo).Refusal);
		}

		[Fact]
		public void A_report_with_nothing_read_is_refused()
		{
			Assert.Equal(HospitalDicomMeasureRules.NoMeasures, HospitalDicomMeasureRules.Read(Report(Biometry(null, Num("11851-3", "90", "mm")))).Refusal);
		}

		[Fact]
		public void A_report_nested_too_deep_is_refused()
		{
			var d = Biometry(null, Num("11820-8", "75", "mm"));
			for (int k = 0; k < 30; k++) d = Container("125002", "DCM", d);
			Assert.Equal(HospitalDicomMeasureRules.TooBig, HospitalDicomMeasureRules.Read(Report(d)).Refusal);
		}

		// ---- a second report ----
		[Fact]
		public void A_second_report_is_a_resend_an_amendment_or_kept_and_not_applied()
		{
			var none = Array.Empty<string>();
			Assert.Equal(HospitalDoseMove.Resend, HospitalDicomMeasureRules.Decide("S1", "S1", true, none, true));
			Assert.Equal(HospitalDoseMove.Fill, HospitalDicomMeasureRules.Decide(null, "S1", false, none, true));
			Assert.Equal(HospitalDoseMove.NotApplied, HospitalDicomMeasureRules.Decide(null, "S1", false, none, false));
			Assert.Equal(HospitalDoseMove.Amend, HospitalDicomMeasureRules.Decide("S1", "S2", false, new[] { "S1" }, true));
			Assert.Equal(HospitalDoseMove.NotApplied, HospitalDicomMeasureRules.Decide("S1", "S2", false, none, true));
			Assert.Equal(HospitalDoseMove.NotApplied, HospitalDicomMeasureRules.Decide("S1", "S2", false, new[] { "S1" }, false));
		}

		[Fact]
		public void The_log_line_names_every_fetus_and_unit()
		{
			var ms = new[] { new HospitalUsMeasureRead("A", "BPD", 75.0m), new HospitalUsMeasureRead("A", "EFW", 1600m), new HospitalUsMeasureRead("B", "GA", 213m) };
			Assert.Equal("fetus A: BPD 75.0 mm, EFW 1600 g; fetus B: GA 213 d", HospitalDicomMeasureRules.Describe(ms));
		}

		// ---- the tables ----
		[Fact]
		public void The_tables_match_their_slice()
		{
			var model = HospitalSliceParity.Model(HospitalPacsModel.Configure);
			var s = HospitalSliceParity.Slice("hospital_rad_us_measure.sql");
			HospitalSliceParity.NamesItsTable(model, s, typeof(HospitalRadMeasureReport), "HospitalRadMeasureReports");
			HospitalSliceParity.ColumnsMatch(model, s, typeof(HospitalRadMeasureReport), "HospitalRadMeasureReports");
			HospitalSliceParity.NamesItsTable(model, s, typeof(HospitalRadMeasurement), "HospitalRadMeasurements");
			HospitalSliceParity.ColumnsMatch(model, s, typeof(HospitalRadMeasurement), "HospitalRadMeasurements");
			Assert.Equal(new[] { "HospitalRadOrders" }, HospitalSliceParity.CheckedPrerequisites(s));
			Assert.Contains("COL_LENGTH('dbo.HospitalRadImages','DicomSopInstanceUid') IS NULL", s);   // SQL-146 first
			foreach (var m in HospitalRadMeasure.All) Assert.Contains($"N'{m}'", s);
			// the measurement's key to its report is the report's (id, order, SOP), and removing a report removes its rows
			var fk = model.FindEntityType(typeof(HospitalRadMeasurement))!.GetForeignKeys().Single(f => f.GetConstraintName() == "FK_HospitalRadMeasurements_Report");
			Assert.Equal(new[] { "ReportId", "RadOrderId", "SopInstanceUid" }, fk.Properties.Select(p => p.Name));
			Assert.Equal(new[] { "ID", "RadOrderId", "SopInstanceUid" }, fk.PrincipalKey.Properties.Select(p => p.Name));
			Assert.Equal(Microsoft.EntityFrameworkCore.DeleteBehavior.Cascade, fk.DeleteBehavior);
			Assert.Contains("FOREIGN KEY (ReportId, RadOrderId, SopInstanceUid) REFERENCES dbo.HospitalRadMeasureReports(ID, RadOrderId, SopInstanceUid) ON DELETE CASCADE", s);
			Assert.Contains("CONSTRAINT AK_HospitalRadMeasureReports_Id_Order_Sop UNIQUE (ID, RadOrderId, SopInstanceUid)", s);
			var order = model.FindEntityType(typeof(HospitalRadMeasureReport))!.GetForeignKeys().Single(f => f.GetConstraintName() == "FK_HospitalRadMeasureReports_Order");
			Assert.Equal(Microsoft.EntityFrameworkCore.DeleteBehavior.Restrict, order.DeleteBehavior);
			// the unique keys: one row per (order, SOP, fetus, measure); one report per SOP; one applied report per order
			var ix = model.GetEntityTypes().SelectMany(e => e.GetIndexes()).ToDictionary(i => i.GetDatabaseName()!);
			Assert.Equal(new[] { "RadOrderId", "SopInstanceUid", "Fetus", "Measure" }, ix["UX_HospitalRadMeasurements_Order_Sop_Fetus_Measure"].Properties.Select(p => p.Name));
			foreach (var u in new[] { "UX_HospitalRadMeasurements_Order_Sop_Fetus_Measure", "UX_HospitalRadMeasureReports_Company_Sop", "UX_HospitalRadMeasureReports_Order_Applied" })
			{
				Assert.Contains($"CREATE UNIQUE INDEX {u} ", s);
				Assert.True(ix[u].IsUnique, u);
			}
			Assert.Equal("[Applied] = 1", ix["UX_HospitalRadMeasureReports_Order_Applied"].GetFilter());
			Assert.Contains("ON dbo.HospitalRadMeasureReports (CompanyId, RadOrderId) WHERE Applied = 1;", s);
		}

		// ---- B2: the card and the report's draft ----
		[Theory]
		[InlineData(0, "لا فرق")]
		[InlineData(1, "يوم واحد")]
		[InlineData(2, "يومان")]
		[InlineData(-2, "يومان")]
		[InlineData(3, "3 أيام")]
		[InlineData(10, "10 أيام")]
		[InlineData(11, "11 يومًا")]
		[InlineData(99, "99 يومًا")]
		[InlineData(100, "100 يوم")]
		[InlineData(101, "101 يوم")]
		[InlineData(102, "102 يوم")]
		[InlineData(103, "103 أيام")]
		[InlineData(111, "111 يومًا")]
		[InlineData(267, "267 يومًا")]
		public void Days_are_counted_in_fusha(int n, string said) => Assert.Equal(said, HospitalRadMeasureText.DaysAr(n));

		[Fact]
		public void Days_in_english_and_french_and_by_the_screens_language()
		{
			Assert.Equal("no difference|1 day|2 days", string.Join("|", new[] { 0, 1, -2 }.Select(HospitalRadMeasureText.DaysEn)));
			Assert.Equal("aucune différence|1 jour|2 jours", string.Join("|", new[] { 0, 1, -2 }.Select(HospitalRadMeasureText.DaysFr)));
			Assert.Equal("يومان|2 jours|2 days", string.Join("|", new[] { "ar", "fr", "en" }.Select(l => HospitalRadMeasureText.Days(2, l))));
		}

		static readonly HospitalUsMeasureRead[] One =
		{
			new("1", "BPD", 92.4m), new("1", "HC", 335.2m), new("1", "AC", 338.0m), new("1", "FL", 72.1m), new("1", "EFW", 3215m), new("1", "GA", 267m),
		};

		[Fact]
		public void The_block_names_the_machines_report_and_writes_one_line_per_fetus()
		{
			var day = new DateTime(2026, 12, 25, 15, 49, 0);
			Assert.Equal("قياسات جهاز الموجات فوق الصوتية — تقرير الجهاز رقم 1 (CT-ROOM-1، 25/12/2026):\nالجنين 1: BPD 92.4 mm، HC 335.2 mm، AC 338.0 mm، FL 72.1 mm، EFW 3215 g، GA 38+1",
				HospitalRadMeasureText.Block(1, "CT-ROOM-1", day, One, true));
			var twins = new[] { new HospitalUsMeasureRead("A", "BPD", 92.4m), new HospitalUsMeasureRead("B", "BPD", 90m) };
			Assert.Equal("Ultrasound machine measurements — machine report 7 (US-2, 25/12/2026):\nFetus A: BPD 92.4 mm\nFetus B: BPD 90.0 mm",
				HospitalRadMeasureText.Block(7, "US-2", day, twins, false));
		}

		[Fact]
		public void The_block_is_added_after_what_the_doctor_wrote_never_in_its_place_and_never_twice()
		{
			var h = HospitalRadMeasureText.Header(1, true);
			var block = h + " (CT-ROOM-1، 25/12/2026):\nالجنين 1: BPD 92.4 mm";
			Assert.Equal((block, (string?)null), HospitalRadMeasureText.Appended(null, block, h));
			Assert.Equal((block, (string?)null), HospitalRadMeasureText.Appended("  ", block, h));
			var (t, why) = HospitalRadMeasureText.Appended("رأس الجنين لأسفل.  \n", block, h);
			Assert.Null(why);
			Assert.Equal("رأس الجنين لأسفل.\n\n" + block, t);
			Assert.Equal((null, HospitalRadMeasureText.Already), HospitalRadMeasureText.Appended(t, block, h));
			// another report of the machine (an amendment) is added beside the first, which the doctor may remove
			Assert.Null(HospitalRadMeasureText.Appended(t, HospitalRadMeasureText.Header(2, true) + ":", HospitalRadMeasureText.Header(2, true)).Refusal);
			var full = new string('x', HospitalRadMeasureText.FindingsMax - block.Length - 1);
			Assert.Equal((null, HospitalRadMeasureText.NoRoom), HospitalRadMeasureText.Appended(full, block, h));
			Assert.Equal(4000, HospitalRadMeasureText.FindingsMax);
		}

		[Fact]
		public void A_measure_is_written_at_its_own_precision()
		{
			Assert.Equal("92.4 mm|338.0 mm|3215 g|38+1", string.Join("|", new[] { One[0], One[2], One[4], One[5] }.Select(HospitalRadMeasureText.Value)));
		}

		[Fact]
		public void A_kept_reports_refusal_is_shown_from_its_template_with_its_numbers()
		{
			var said = string.Format(HospitalDicomMeasureRules.OutOfRange, "BPD", "1", "5", "140", "mm");
			var (k, a) = HospitalRadMeasureText.Shown(said);
			Assert.Equal(HospitalDicomMeasureRules.OutOfRange, k);
			Assert.Equal(new[] { "BPD", "1", "5", "140", "mm" }, a);
			Assert.Equal((HospitalDicomMeasureRules.Another, 0), (HospitalRadMeasureText.Shown(HospitalDicomMeasureRules.Another).Key, HospitalRadMeasureText.Shown(HospitalDicomMeasureRules.Another).Args.Length));
			Assert.Equal(new[] { "[in_i]" }, HospitalRadMeasureText.Shown(string.Format(HospitalDicomMeasureRules.UnknownUnit, "[in_i]")).Args);
			Assert.Equal("something else", HospitalRadMeasureText.Shown("something else").Key);
			Assert.Equal(HospitalRadMeasureText.Templates.Count, HospitalRadMeasureText.Templates.Distinct().Count());
		}

		static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy", "sql"))) return d.FullName;
			throw new InvalidOperationException("the repository root was not found");
		}

		static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel)).Replace("\r\n", "\n");

		[Fact]
		public void The_insert_carries_the_reports_right_and_the_button_shows_only_to_who_holds_it()
		{
			// the POST: the report's own right (RadReport), as Report and Sign carry it
			Assert.Contains("[HttpPost(\"Radiology/{id:int}/Measurements/Insert\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.RadReport)]\n\t\t[HospitalRecord(HospitalRecordKind.RadOrder, \"id\")]\n\t\tpublic async Task<IActionResult> RadMeasureInsert(int id, CancellationToken ct = default)",
				Src("CrossBuy/Controllers/HospitalController.RadMeasure.cs"));
			Assert.Contains("ViewBag.CanReport = await _access.CanAsync(ctx, HospitalActions.RadReport, null, ct);", Src("CrossBuy/Controllers/HospitalController.Radiology.cs"));
			// the button and its script: only with that right, while the report is written, and once
			var v = Src("CrossBuy/Views/Hospital/_RadMeasure.cshtml");
			Assert.Contains("bool canInsert = canReport && o.Status == HospitalRadStatus.Reporting && a != null && !Model.Inserted;", v);
			Assert.Contains("@if (canInsert) {<div class=\"card-toolbar\"><button type=\"button\" class=\"btn btn-sm btn-light-primary\" data-rm-insert>", v);
			Assert.Contains("@if (canInsert)\n{\n    <script>", v);
			Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(v, "data-rm-insert>").Count);
			Assert.Contains("<partial name=\"_RadMeasure\" model=\"rm\" />", Src("CrossBuy/Views/Hospital/RadOrder.cshtml"));
			// a judgement colour never marks the difference of the ages: numbers only
			var diff = v.Split('\n').Single(l => l.Contains("By the pregnancy's dates", StringComparison.Ordinal));
			Assert.DoesNotContain("danger", diff); Assert.DoesNotContain("success", diff); Assert.DoesNotContain("warning", diff);
		}
	}
}
