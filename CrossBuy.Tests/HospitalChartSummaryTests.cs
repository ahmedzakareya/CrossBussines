using CrossBuy.BL.Hospital;
using CrossBuy.BL.Reporting;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL 10a — the chart summary (no database): the rules that word a line, the flags that come only from what the
	// record stored, the Fusha text of an empty section, and the gate that the page and the paper both pass.
	// ==========================================================================================
	public class HospitalChartSummaryTests
	{
		// ---- the sections -------------------------------------------------------------------------

		[Fact]
		public void Every_section_has_a_title_and_an_empty_text_in_both_languages()
		{
			Assert.Equal(10, HospitalChartSection.All.Count);
			Assert.Equal(HospitalChartSection.All.Count, HospitalChartSection.All.Distinct().Count());
			foreach (var s in HospitalChartSection.All)
			{
				Assert.NotEqual(s, HospitalChartSummaryText.Section(s, true));   // a real Arabic title, not the code
				foreach (var ar in new[] { true, false })
				{
					Assert.False(string.IsNullOrWhiteSpace(HospitalChartSummaryText.Section(s, ar)));
					Assert.False(string.IsNullOrWhiteSpace(HospitalChartSummaryText.Empty(s, ar)));
				}
			}
			// the Arabic is Arabic (no Latin letters slipped into a Fusha sentence)
			Assert.All(HospitalChartSection.All, s => Assert.DoesNotMatch("[A-Za-z]", HospitalChartSummaryText.Empty(s, true)));
			Assert.All(HospitalChartSection.All, s => Assert.DoesNotMatch("[A-Za-z]", HospitalChartSummaryText.Section(s, true)));
		}

		[Fact]
		public void Lines_are_put_in_section_order_and_keep_their_own_order_within_a_section()
		{
			var lines = new[]
			{
				new HospitalChartLine(HospitalChartSection.Lab, "Hb"),
				new HospitalChartLine(HospitalChartSection.Problems, "P1"),
				new HospitalChartLine(HospitalChartSection.Lab, "K"),
				new HospitalChartLine(HospitalChartSection.Allergies, "A1"),
				new HospitalChartLine(HospitalChartSection.Operation, "O1"),
			};
			var ordered = HospitalChartSummaryRules.Ordered(lines).Select(l => l.Name).ToArray();
			Assert.Equal(new[] { "P1", "A1", "Hb", "K", "O1" }, ordered);
		}

		// ---- flags come from what was stored, never from a threshold of ours ----------------------

		[Theory]
		[InlineData(HospitalLabFlag.High, true, false)]
		[InlineData(HospitalLabFlag.Low, true, false)]
		[InlineData(HospitalLabFlag.CriticalHigh, true, true)]
		[InlineData(HospitalLabFlag.CriticalLow, true, true)]
		[InlineData(HospitalLabFlag.Normal, false, false)]
		[InlineData(null, false, false)]
		public void A_lab_line_is_abnormal_only_when_the_lab_flagged_it(string? flag, bool abnormal, bool critical)
		{
			Assert.Equal(abnormal, HospitalChartSummaryRules.Abnormal(flag));
			Assert.Equal(critical, HospitalChartSummaryRules.Critical(flag));
			var (_, value, words, marked) = HospitalChartSummaryText.Line(new HospitalChartLine(HospitalChartSection.Lab, "بوتاسيوم", "Potassium", "LAB-1", "6.8 mmol/L", Flag: flag), true);
			Assert.Equal(abnormal, marked);
			Assert.Equal(abnormal, words != null);
			Assert.Equal("6.8 mmol/L", value);   // the value as the lab wrote it, untouched
		}

		[Theory]
		[InlineData(HospitalNews2Risk.High, true)]
		[InlineData(HospitalNews2Risk.Medium, true)]
		[InlineData(HospitalNews2Risk.LowSingle, true)]
		[InlineData(HospitalNews2Risk.Low, false)]
		[InlineData(null, false)]
		public void Vital_signs_are_marked_by_the_stored_early_warning_risk(string? risk, bool alarming)
		{
			Assert.Equal(alarming, HospitalChartSummaryRules.Alarming(risk));
			var (item, _, _, marked) = HospitalChartSummaryText.Line(new HospitalChartLine(HospitalChartSection.Vitals, "NEWS2", Code: "5", Value: "RR 24", Flag: risk), false);
			Assert.Equal(alarming, marked);
			Assert.Equal("NEWS2 5", item);
		}

		[Fact]
		public void A_signed_report_is_marked_only_when_the_radiologist_marked_it_critical()
		{
			Assert.True(HospitalChartSummaryText.Line(new HospitalChartLine(HospitalChartSection.Radiology, "صدر", "Chest", Flag: "Critical"), true).Abnormal);
			Assert.False(HospitalChartSummaryText.Line(new HospitalChartLine(HospitalChartSection.Radiology, "صدر", "Chest"), true).Abnormal);
		}

		[Fact]
		public void An_allergy_is_always_marked_and_no_known_allergy_never_is()
		{
			var a = HospitalChartSummaryText.Line(new HospitalChartLine(HospitalChartSection.Allergies, "بنسلين", "Penicillin", Value: "طفح", ValueEn: "Rash", Flag: HospitalAllergenCatalog.Severe), false);
			Assert.Equal(("Penicillin", "Rash", "Severe", true), (a.Item, a.Value, a.Flag, a.Abnormal));
			var nka = HospitalChartSummaryText.Line(new HospitalChartLine(HospitalChartSection.Allergies, "", Kind: "NoKnown"), true);
			Assert.Equal(("لا حساسية معروفة", false), (nka.Item, nka.Abnormal));
		}

		// ---- values -------------------------------------------------------------------------------

		[Theory]
		[InlineData(5.1234, null, 1, "mmol/L", "5.1 mmol/L")]
		[InlineData(140.0, null, 0, "mmol/L", "140 mmol/L")]
		[InlineData(7.25, null, 2, null, "7.25")]
		[InlineData(null, "Positive", 0, "x", "Positive")]
		[InlineData(null, "  ", 0, null, null)]
		public void A_result_reads_at_its_own_decimals_with_its_unit(double? value, string? text, int decimals, string? unit, string? expected)
			=> Assert.Equal(expected, HospitalChartSummaryRules.ResultValue(value is double v ? (decimal)v : null, text, decimals, unit));

		[Fact]
		public void Vital_signs_read_in_a_fixed_order_and_skip_what_was_not_taken()
		{
			var o = new HospitalObservation { RespRate = 22, SpO2 = 93, OnOxygen = true, SystolicBp = 98, DiastolicBp = 60, HeartRate = 112, TempC = 38.4m, Consciousness = "A" };
			Assert.Equal("RR 22 · SpO2 93% O2 · BP 98/60 · HR 112 · T 38.4 · ACVPU A", HospitalChartSummaryRules.Vitals(o));
			Assert.Equal("HR 80", HospitalChartSummaryRules.Vitals(new HospitalObservation { HeartRate = 80 }));
		}

		[Fact]
		public void The_score_is_the_charts_own()
		{
			Assert.Equal("5", HospitalChartSummaryRules.Score(new HospitalObservation { Scale = HospitalEwsScale.News2, News2 = 5 }));
			Assert.Equal("1-2", HospitalChartSummaryRules.Score(new HospitalObservation { Scale = HospitalEwsScale.Meows, MeowsRed = 1, MeowsYellow = 2 }));
			Assert.Null(HospitalChartSummaryRules.Score(new HospitalObservation { Scale = HospitalEwsScale.Meows }));
		}

		// ---- the paper: in section order, a heading per section, red only for what the record marked ----

		[Fact]
		public void The_paper_bands_on_the_section_title_sorts_on_a_shown_line_number_and_reds_only_the_alert()
		{
			var layout = HospitalDeskLayouts.ChartSummary();
			Assert.Equal("SectionTitle", layout.Band(CrossBuy.BL.Reporting.ReportBandKind.GroupHeader)!.GroupFieldKey);
			var fields = HospitalDocumentDatasets.ChartSummary().Fields.ToDictionary(f => f.Key);
			Assert.True(fields["LineNo"].VisibleByDefault);        // the sort key is fetched
			Assert.True(fields["SectionTitle"].VisibleByDefault);  // and the band key
			var els = layout.Bands.SelectMany(b => b.Elements).Where(e => e.FieldKey != null).ToDictionary(e => e.FieldKey!);
			Assert.NotEqual(els["AlertText"].Style.Color, els["FlagText"].Style.Color);
			// a flag the record did not mark is a plain word; one it marked is the alert
			var plain = HospitalChartSummaryText.Line(new HospitalChartLine(HospitalChartSection.Medications, "x", Kind: "Outpatient"), true);
			Assert.False(plain.Abnormal);
			Assert.Contains("[\"AlertText\"] = abnormal ? flag : null", Src("CrossBuy/BL/Reporting/HospitalChartSummarySource.cs"));
		}

		// ---- the gate: the page and the paper open the file the way the file opens ---------------

		private static string Src(string p)
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			Assert.NotNull(d);
			return File.ReadAllText(Path.Combine(d!.FullName, p));
		}

		[Fact]
		public void The_page_needs_the_clinical_read_passes_the_restricted_file_gate_and_records_the_open()
		{
			var c = Src("CrossBuy/Controllers/HospitalController.ChartSummary.cs");
			Assert.Contains("HospitalPerm(HospitalActions.ClinicalRead)", c);
			int gate = c.IndexOf("RestrictedSvc.AccessAsync(", StringComparison.Ordinal), open = c.IndexOf("_patients.OpenAsync(", StringComparison.Ordinal),
				build = c.IndexOf(".BuildAsync(", StringComparison.Ordinal);
			Assert.True(gate > 0 && open > gate && build > open, "the gate, then the recorded open, then the summary");
			Assert.Contains("View(\"BreakGlassGate\"", c);
			Assert.Contains("PageAiKey", Src("CrossBuy/Views/Hospital/ChartSummary.cshtml"));
		}

		[Fact]
		public void The_paper_passes_the_same_gate_before_it_reads_anything_and_filters_by_company()
		{
			var s = Src("CrossBuy/BL/Reporting/HospitalChartSummarySource.cs");
			int gate = s.IndexOf("HospitalDocumentGate.RefusalAsync(", StringComparison.Ordinal), build = s.IndexOf(".BuildAsync(", StringComparison.Ordinal);
			Assert.True(gate > 0 && build > gate, "the gate comes before the summary is built");
			var svc = Src("CrossBuy/BL/Hospital/HospitalChartSummary.cs");
			Assert.DoesNotContain("IgnoreQueryFilters", svc);
			Assert.Contains("CompanyId == co", svc);
			Assert.Equal(HospitalDocumentDatasetCodes.ChartSummary, new HospitalChartSummarySource(null!, null!).Key);
		}
	}
}
