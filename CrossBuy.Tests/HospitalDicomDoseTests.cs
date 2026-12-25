using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using FellowOakDicom;
using Xunit;

namespace CrossBuy.Tests
{
	/// p117 (SQL-167): the machine's radiation dose report (DICOM X-Ray Radiation Dose SR) read into H243's dose, and what a
	/// second report does to it. DB-free: synthetic SR datasets built here.
	public class HospitalDicomDoseTests
	{
		// ---- building a report ----
		static DicomDataset Code(string v, string scheme = "DCM", string? meaning = null) =>
			new() { { DicomTag.CodeValue, v }, { DicomTag.CodingSchemeDesignator, scheme }, { DicomTag.CodeMeaning, meaning ?? v } };

		static DicomDataset Num(string code, string value, string unit, string scheme = "UCUM")
		{
			var mv = new DicomDataset { { DicomTag.NumericValue, value } };
			mv.Add(new DicomSequence(DicomTag.MeasurementUnitsCodeSequence, Code(unit, scheme)));
			var it = new DicomDataset { { DicomTag.ValueType, "NUM" } };
			it.Add(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code(code)));
			it.Add(new DicomSequence(DicomTag.MeasuredValueSequence, mv));
			return it;
		}

		static DicomDataset Container(string code, params DicomDataset[] children)
		{
			var it = new DicomDataset { { DicomTag.ValueType, "CONTAINER" } };
			it.Add(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code(code)));
			it.Add(new DicomSequence(DicomTag.ContentSequence, children));
			return it;
		}

		static DicomDataset Target(string code, string scheme, string meaning)
		{
			var it = new DicomDataset { { DicomTag.ValueType, "CODE" } };
			it.Add(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code("123014")));
			it.Add(new DicomSequence(DicomTag.ConceptCodeSequence, Code(code, scheme, meaning)));
			return it;
		}

		static DicomDataset Report(string template, params DicomDataset[] children)
		{
			var ds = new DicomDataset { { DicomTag.SOPClassUID, HospitalDicomDoseRules.SopClass }, { DicomTag.SOPInstanceUID, "1.2.826.0.1.117.1" } };
			ds.Add(new DicomSequence(DicomTag.ContentTemplateSequence, new DicomDataset { { DicomTag.MappingResource, "DCMR" }, { DicomTag.TemplateIdentifier, template } }));
			ds.Add(new DicomSequence(DicomTag.ContentSequence, children));
			return ds;
		}

		static DicomDataset CtEvent(string ctdi, string dlp, string unitDlp = "mGy.cm", DicomDataset? region = null)
		{
			var kids = new List<DicomDataset>();
			if (region != null) kids.Add(region);
			kids.Add(Container("113829", Num("113830", ctdi, "mGy"), Num("113838", dlp, unitDlp)));
			return Container("113819", kids.ToArray());
		}

		static DicomDataset Chest => Target("51185008", "SCT", "Chest");

		static DicomDataset Ct(string? total, params DicomDataset[] events) =>
			Report("10011", new[] { total == null ? Container("113811", Num("113812", events.Length.ToString(), "{events}")) : Container("113811", Num("113813", total, "mGy.cm")) }.Concat(events).ToArray());

		// ---- CT ----
		[Fact]
		public void A_ct_report_gives_its_dlp_total_the_highest_ctdivol_its_events_and_its_region()
		{
			var (r, why) = HospitalDicomDoseRules.Read(Ct("610", CtEvent("12.3", "300", region: Chest), CtEvent("8", "310", region: Chest)));
			Assert.Null(why);
			Assert.True(r!.Ct);
			Assert.Equal(610.0m, r.Dlp); Assert.Equal(12.30m, r.CtdiVol); Assert.False(r.DlpSummed); Assert.Equal(2, r.EventCount);
			Assert.Equal("Chest", r.Region); Assert.Null(r.MachineRegion); Assert.Null(r.Dap);
		}

		[Fact]
		public void Without_a_total_the_dlp_is_the_sum_of_the_events_and_says_so()
		{
			var (r, why) = HospitalDicomDoseRules.Read(Ct(null, CtEvent("12.3", "300.04"), CtEvent("8", "310")));
			Assert.Null(why);
			Assert.Equal(610.0m, r!.Dlp); Assert.True(r.DlpSummed);
		}

		[Fact]
		public void A_total_that_disagrees_with_its_events_is_refused()
		{
			Assert.Equal("The report's DLP total disagrees with the sum of its events", HospitalDicomDoseRules.Read(Ct("900", CtEvent("12", "300"), CtEvent("8", "310"))).Refusal);
			Assert.Null(HospitalDicomDoseRules.Read(Ct("620", CtEvent("12", "300"), CtEvent("8", "310"))).Refusal);   // within 2 %
		}

		[Theory]
		[InlineData("0.61", "Gy.cm", 610.0)]
		[InlineData("6100", "mGy.mm", 610.0)]
		[InlineData("610", "mGy.cm", 610.0)]
		public void Ucum_units_that_are_exact_powers_of_ten_are_read(string value, string unit, double expected)
		{
			var ds = Report("10011", Container("113811", Num("113813", value, unit)), CtEvent("10", "610"));
			Assert.Equal((decimal)expected, HospitalDicomDoseRules.Read(ds).Report!.Dlp);
		}

		[Fact]
		public void An_unknown_unit_a_missing_ucum_unit_a_negative_value_and_several_values_are_refused_never_guessed()
		{
			Assert.Equal("A dose value is in a unit that is not read (mrad.cm)", HospitalDicomDoseRules.Read(Ct(null, CtEvent("10", "610", "mrad.cm"))).Refusal);
			Assert.Equal(HospitalDicomDoseRules.NoUnit, HospitalDicomDoseRules.Read(Report("10011", Container("113811", Num("113813", "610", "mGy.cm", "99LOCAL")), CtEvent("10", "610"))).Refusal);
			Assert.Equal(HospitalDicomDoseRules.Negative, HospitalDicomDoseRules.Read(Ct("-1", CtEvent("10", "610"))).Refusal);
			Assert.Equal(HospitalDicomDoseRules.Unreadable, HospitalDicomDoseRules.Read(Ct("610\\611", CtEvent("10", "610"))).Refusal);
		}

		[Fact]
		public void A_ct_report_without_any_dlp_is_refused()
			=> Assert.Equal(HospitalDicomDoseRules.NoDlp, HospitalDicomDoseRules.Read(Report("10011", Container("113811"), Container("113819", Container("113829", Num("113830", "10", "mGy"))))).Refusal);

		[Fact]
		public void More_than_2000_events_are_refused()
		{
			var events = Enumerable.Range(0, 2001).Select(_ => CtEvent("1", "1")).ToArray();
			Assert.Equal(HospitalDicomDoseRules.TooMany, HospitalDicomDoseRules.Read(Ct(null, events)).Refusal);
		}

		[Fact]
		public void A_region_that_is_none_of_h243s_is_kept_as_the_machine_said_it_and_left_to_a_person()
		{
			var (r, _) = HospitalDicomDoseRules.Read(Ct("100", CtEvent("10", "100", region: Target("76752008", "SCT", "Breast"))));
			Assert.Equal("Other", r!.Region); Assert.Equal("Breast (76752008)", r.MachineRegion);
			Assert.Equal("Head", HospitalDicomDoseRules.Read(Ct("100", CtEvent("10", "100", region: Target("T-D1100", "SRT", "Head")))).Report!.Region);
			Assert.Equal("Other", HospitalDicomDoseRules.Read(Ct("100", CtEvent("10", "100"))).Report!.Region);
			foreach (var region in HospitalDicomDoseRules.RegionCodes.Values) Assert.Contains(region, HospitalRadQualityRules.Regions.Keys);
		}

		[Fact]
		public void A_report_of_another_kind_is_not_read_as_a_dose()
			=> Assert.Equal(HospitalDicomDoseRules.NotDose, HospitalDicomDoseRules.Read(Report("2000", Container("121070"))).Refusal);

		// ---- projection X-ray ----
		static DicomDataset Xr(string? dap, string dapUnit = "Gy.m2", string fluoroUnit = "s", params string[] eventDaps)
		{
			var acc = new List<DicomDataset>();
			if (dap != null) acc.Add(Num("113722", dap, dapUnit));
			acc.Add(Num("113725", "0.0456", "Gy"));
			acc.Add(Num("113730", "125.4", fluoroUnit));
			var kids = new List<DicomDataset> { Container("113702", acc.ToArray()) };
			kids.AddRange(eventDaps.Select(d => Container("113706", Chest, Num("122130", d, "Gy.m2"))));
			return Report("10001", kids.ToArray());
		}

		[Fact]
		public void A_projection_report_gives_its_dap_in_gy_cm2_its_reference_point_dose_and_its_fluoroscopy_time()
		{
			var (r, why) = HospitalDicomDoseRules.Read(Xr("0.00123", eventDaps: new[] { "0.0006", "0.00063" }));
			Assert.Null(why);
			Assert.False(r!.Ct);
			Assert.Equal(12.30m, r.Dap); Assert.Equal(45.60m, r.DoseRpMgy); Assert.Equal(125, r.FluoroSeconds); Assert.Equal(2, r.EventCount);
			Assert.Null(r.Dlp); Assert.Null(r.CtdiVol); Assert.Equal("Chest", r.Region);
		}

		[Fact]
		public void A_projection_report_without_a_dap_total_or_with_minutes_is_refused()
		{
			Assert.Equal(HospitalDicomDoseRules.NoDap, HospitalDicomDoseRules.Read(Xr(null)).Refusal);
			Assert.Equal("A dose value is in a unit that is not read (min)", HospitalDicomDoseRules.Read(Xr("0.001", fluoroUnit: "min")).Refusal);
			Assert.Equal("The report's DAP total disagrees with the sum of its events", HospitalDicomDoseRules.Read(Xr("0.01", eventDaps: new[] { "0.0006" })).Refusal);
		}

		// ---- a second report (rule a) and a person's entry (rule b) ----
		static HospitalRadDose Row(string source, string? sop, decimal? dlp) => new() { Source = source, SopInstanceUid = sop, Dlp = dlp, Region = "Chest" };

		[Fact]
		public void A_second_report_is_a_resend_an_amendment_or_kept_without_being_applied()
		{
			var none = Array.Empty<string>();
			Assert.Equal(HospitalDoseMove.Fill, HospitalDicomDoseRules.Decide(null, "A", none, true));
			Assert.Equal(HospitalDoseMove.Fill, HospitalDicomDoseRules.Decide(null, "A", none, false));   // a refused-only row keeps it
			var machine = Row(HospitalRadDoseSource.Machine, "A", 600m);
			Assert.Equal(HospitalDoseMove.Resend, HospitalDicomDoseRules.Decide(machine, "A", none, true));
			Assert.Equal(HospitalDoseMove.NotApplied, HospitalDicomDoseRules.Decide(machine, "B", none, true));   // never summed, never overwritten
			Assert.Equal(HospitalDoseMove.Amend, HospitalDicomDoseRules.Decide(machine, "B", new[] { "A" }, true));
			Assert.Equal(HospitalDoseMove.NotApplied, HospitalDicomDoseRules.Decide(machine, "B", new[] { "A" }, false));
			Assert.Equal(HospitalDoseMove.Fill, HospitalDicomDoseRules.Decide(Row(HospitalRadDoseSource.Machine, "A", null), "B", none, true));   // refused-only: filled
		}

		[Fact]
		public void A_machine_report_replaces_a_persons_entry_and_the_old_values_are_described_for_the_log()
		{
			var manual = new HospitalRadDose { Source = HospitalRadDoseSource.Manual, Region = "Chest", CtdiVol = 8m, Dlp = 300m, ByEmployeeId = 5 };
			Assert.Equal(HospitalDoseMove.ReplaceManual, HospitalDicomDoseRules.Decide(manual, "A", Array.Empty<string>(), true));
			Assert.Equal(HospitalDoseMove.NotApplied, HospitalDicomDoseRules.Decide(manual, "A", Array.Empty<string>(), false));   // a refused report leaves the person's values
			Assert.Equal("Chest, CTDIvol 8, DLP 300, DAP —", HospitalDicomDoseRules.Describe(manual));
			var src = Src("CrossBuy/BL/Hospital/HospitalDicomDose.cs");
			Assert.Contains("Replaced the manual dose by employee", src);
			// the log line is added to the same unit of work as the row: one SaveChanges after it
			int log = src.IndexOf("db.Add(HospitalInterfaceHealthRules.LogRow(", StringComparison.Ordinal), save = src.IndexOf("await db.SaveChangesAsync(ct);", StringComparison.Ordinal);
			Assert.True(log > 0 && save > log);
			Assert.Equal(1, Count(src, "SaveChangesAsync("));
		}

		[Fact]
		public void A_report_names_its_predecessors()
		{
			var sop = new DicomDataset { { DicomTag.ReferencedSOPClassUID, HospitalDicomDoseRules.SopClass }, { DicomTag.ReferencedSOPInstanceUID, "1.2.3.4" } };
			var series = new DicomDataset { { DicomTag.SeriesInstanceUID, "1.2.3" } }; series.Add(new DicomSequence(DicomTag.ReferencedSOPSequence, sop));
			var study = new DicomDataset { { DicomTag.StudyInstanceUID, "1.2" } }; study.Add(new DicomSequence(DicomTag.ReferencedSeriesSequence, series));
			var ds = Ct("100", CtEvent("10", "100")); ds.Add(new DicomSequence(DicomTag.PredecessorDocumentsSequence, study));
			Assert.Equal(new[] { "1.2.3.4" }, HospitalDicomDoseRules.Predecessors(ds));
			Assert.Empty(HospitalDicomDoseRules.Predecessors(Ct("100", CtEvent("10", "100"))));
		}

		[Fact]
		public void Totals_agree_within_two_percent_or_one_unit()
		{
			Assert.True(HospitalDicomDoseRules.Agree(100m, 101m)); Assert.True(HospitalDicomDoseRules.Agree(1000m, 1019m));
			Assert.False(HospitalDicomDoseRules.Agree(1000m, 1021m)); Assert.False(HospitalDicomDoseRules.Agree(10m, 11.5m));
		}

		// ---- one path to the order; the pictures' words unchanged (Primary's condition) ----
		[Fact]
		public void The_pictures_refusals_are_byte_identical_after_the_order_lookup_moved()
		{
			Assert.Equal("No open imaging order has this accession number", HospitalImagingInboundRules.NoOrder);
			Assert.Equal("This file is of another patient (file number {0})", HospitalImagingInboundRules.OtherPatient);
			Assert.Equal("This file names another accession number ({0})", HospitalImagingInboundRules.OtherOrder);
			// what FileAsync answered before p117: string.Format(why, why == OtherPatient ? filePatient : fileAccession)
			foreach (var (mrn, acc, fp, fa) in new[] { ("MRN-1", "RAD-1", "MRN-2", (string?)null), ("MRN-1", "RAD-1", null, "RAD-2"), ("MRN-1", "RAD-1", "MRN-2", "RAD-2"), ("MRN-1", "RAD-1", "mrn-1", "rad-1"), ("MRN-1", "RAD-1", null, null) })
			{
				var why = HospitalImagingInboundRules.Refusal(mrn, acc, fp, fa);
				var before = why == null ? null : string.Format(why, why == HospitalImagingInboundRules.OtherPatient ? fp : fa);
				Assert.Equal(before, HospitalImagingInboundRules.RefusalSaid(mrn, acc, fp, fa));
			}
			Assert.Equal("This file is of another patient (file number MRN-2)", HospitalImagingInboundRules.RefusalSaid("MRN-1", "RAD-1", "MRN-2", "RAD-2"));
			var inbound = Src("CrossBuy/BL/Hospital/HospitalImagingInbound.cs");
			Assert.Equal(1, Count(inbound, "HospitalImagingInboundRules.Open.Contains("));   // one query, in OrderForAsync
			Assert.Contains("var (order, refused) = await OrderForAsync(sp, ctx, acc, filePatient, fileAccession, ct);", inbound);
			Assert.Contains("if (order == null) return (false, acc, null, refused);", inbound);
			Assert.Contains("HospitalImagingInbound.OrderForAsync(", Src("CrossBuy/BL/Hospital/HospitalDicomDose.cs"));
		}

		[Fact]
		public void The_store_port_sends_a_dose_report_to_the_dose_and_not_to_the_pictures()
		{
			var store = Src("CrossBuy/BL/Hospital/HospitalDicomStore.cs");
			int route = store.IndexOf("HospitalDicomDoseRules.SopClass", StringComparison.Ordinal);
			int open = store.IndexOf("HospitalInterfaceInbound.OpenWhyAsync(sp, device.Interface", StringComparison.Ordinal);
			int picture = store.IndexOf("HospitalImagingInbound.FileAsync(sp, open.Value.Ctx", StringComparison.Ordinal);
			Assert.True(open > 0 && route > open && picture > route);
			Assert.Equal("1.2.840.10008.5.1.4.1.1.88.67", DicomUID.XRayRadiationDoseSRStorage.UID);
			Assert.Equal(HospitalRadDoseSource.Manual, new HospitalRadDose().Source);
		}

		static int Count(string s, string what) { int n = 0, i = 0; while ((i = s.IndexOf(what, i, StringComparison.Ordinal)) >= 0) { n++; i += what.Length; } return n; }

		static string Src(string rel) => System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), rel.Replace('/', System.IO.Path.DirectorySeparatorChar)));

		static string Root()
		{
			var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root");
		}

		// ---- p117 B2: a kept refusal reads in the reader's language ----
		[Fact]
		public void A_kept_refusal_is_shown_by_its_template_and_its_values()
		{
			Assert.Equal((HospitalDicomDoseRules.UnknownUnit, "mrad.cm"), Pair(HospitalDicomDoseRules.Shown("A dose value is in a unit that is not read (mrad.cm)")));
			Assert.Equal((HospitalDicomDoseRules.WrongKind, "CT|XR"), Pair(HospitalDicomDoseRules.Shown("A CT dose report does not fit a XR order")));
			Assert.Equal((HospitalDicomDoseRules.Another, ""), Pair(HospitalDicomDoseRules.Shown(HospitalDicomDoseRules.Another)));
			Assert.Equal(("something else", ""), Pair(HospitalDicomDoseRules.Shown("something else")));
			// every refusal the reader can keep comes back to its own template
			foreach (var k in HospitalDicomDoseRules.Templates)
			{
				var filled = string.Format(k, "A1", "B2");
				Assert.Equal(k, HospitalDicomDoseRules.Shown(filled).Key);
			}
		}

		static (string, string) Pair((string Key, string[] Args) s) => (s.Key, string.Join("|", s.Args));

		[Fact]
		public void Every_text_the_dose_shows_has_its_words_in_all_four_languages()
		{
			var keys = HospitalDicomDoseRules.Templates.Concat(new[]
			{
				HospitalRadQualityRules.MachineValues, HospitalPacsRules.DoseAlertRange, HospitalPacsRules.DoseWindowRange,
				"This patient, last {0} days:", "Above the hospital's dose alert ({0} mSv)", "From the machine {0}; irradiation events: {1}; its report is kept in the File Manager.",
				"The DLP is the sum of the events (the report gave no total).", "Choose the body region; the machine named: {0}", "A dose report from the machine was kept but not applied:",
				"From the machine's own report: only the body region can be changed.", "Save the radiation dose of {0}?", "Save the category and follow-up of {0}?",
				"Dose alert (mSv)", "Dose window (days)",
			}).ToList();
			foreach (var f in new[] { "HospitalResources.resx", "HospitalResources.ar.resx", "HospitalResources.en.resx", "HospitalResources.fr.resx" })
			{
				var x = System.Xml.Linq.XDocument.Parse(Src("CrossBuy/Resources/" + f));
				var names = x.Root!.Elements("data").ToDictionary(e => (string)e.Attribute("name")!, e => (string?)e.Element("value"));
				foreach (var k in keys)
				{
					Assert.True(names.ContainsKey(k), f + ": " + k);
					if (f.Contains(".ar.")) Assert.Matches("[\\u0600-\\u06FF]", names[k]!);   // Arabic words, not the English key
					Assert.Equal(System.Text.RegularExpressions.Regex.Matches(k, "\\{\\d\\}").Count, System.Text.RegularExpressions.Regex.Matches(names[k]!, "\\{\\d\\}").Count);
				}
			}
		}
	}
}
