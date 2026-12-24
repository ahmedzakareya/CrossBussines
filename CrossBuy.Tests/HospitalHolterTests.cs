using System.Reflection;
using System.Text;
using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Controllers;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace CrossBuy.Tests
{
	// SQL-139 — the Holter recording (the device-linking study). What must never happen: a Holter reported without how long
	// it ran or its rates, a slowest rate above the mean, a 3-second pause or a rate under 30 not flagged, a station's
	// value read in the wrong unit, something that is not a PDF kept as the report, or the simulated station's message
	// failing the path a real station's takes. DATABASE-FREE.
	public sealed class HospitalHolterTests
	{
		private static readonly DateTime Now = new(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
		private static string Src(string p)
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return File.ReadAllText(Path.Combine(d?.FullName ?? throw new InvalidOperationException("repo root not found"), p));
		}
		private static HospitalHl7Obx Obx(string code, string text, string value, string? units = null) => new(code, text, value, units, "F");
		private static HospitalCardioReportInput Full() => new() { Interpretation = "Sinus rhythm", Rhythm = "Sinus", HolterHours = 24, HrMin = 48, HeartRate = 71, HrMax = 132 };

		[Fact]
		public void A_Holter_is_a_third_kind_of_cardiac_study()
		{
			Assert.Equal(new[] { "ECG", "Echo", "Holter" }, HospitalCardioKind.All);
			Assert.True(HospitalCardioKind.Holter.Length <= 10);   // the slice widens the column to nvarchar(10)
		}

		[Fact]
		public void A_report_has_the_recordings_length_its_rates_in_order_and_its_rhythm()
		{
			var s = new HospitalCardioStudy { Kind = HospitalCardioKind.Holter, Status = HospitalCardioStatus.Requested };
			Assert.Null(HospitalCardioRules.ReportRefusal(s, Full()));
			var i = Full(); i.HolterHours = null; Assert.Equal(HospitalHolterRules.NoHours, HospitalCardioRules.ReportRefusal(s, i));
			i = Full(); i.HolterHours = 400; Assert.Equal(HospitalHolterRules.NoHours, HospitalCardioRules.ReportRefusal(s, i));
			i = Full(); i.HrMax = null; Assert.Equal(HospitalHolterRules.NoRates, HospitalCardioRules.ReportRefusal(s, i));
			i = Full(); i.HrMin = 80; Assert.Equal(HospitalHolterRules.RatesOrder, HospitalCardioRules.ReportRefusal(s, i));
			i = Full(); i.HrMax = 60; Assert.Equal(HospitalHolterRules.RatesOrder, HospitalCardioRules.ReportRefusal(s, i));
			i = Full(); i.Rhythm = " "; Assert.Equal("Write the rhythm", HospitalCardioRules.ReportRefusal(s, i));
			i = Full(); i.AfBurdenPct = 120; Assert.Equal(HospitalHolterRules.OutOfRange, HospitalCardioRules.ReportRefusal(s, i));
			i = Full(); i.LongestPauseMs = -1; Assert.Equal(HospitalHolterRules.OutOfRange, HospitalCardioRules.ReportRefusal(s, i));
			i = Full(); i.Interpretation = null; Assert.Equal("Write the interpretation", HospitalCardioRules.ReportRefusal(s, i));
			s.Status = HospitalCardioStatus.Reported;
			Assert.Equal("This study is already reported", HospitalCardioRules.ReportRefusal(s, Full()));
		}

		[Fact]
		public void A_long_pause_or_a_very_slow_rate_is_critical()
		{
			Assert.Equal("", HospitalHolterRules.Critical(1800, 48));
			Assert.Equal("Pause>=3s", HospitalHolterRules.Critical(3000, 48));
			Assert.Equal("HR<30", HospitalHolterRules.Critical(null, 28));
			Assert.Equal("Pause>=3s;HR<30", HospitalHolterRules.Critical(4200, 25));
		}

		[Theory]
		[InlineData("HOURS", "Recording duration", "HOURS")]
		[InlineData("", "Analysed duration", "HOURS")]
		[InlineData("HR_MEAN", "", "HR")]
		[InlineData("", "Average HR", "HR")]
		[InlineData("", "Minimum heart rate", "HRMIN")]
		[InlineData("HR_MAX", "Max HR", "HRMAX")]
		[InlineData("", "PVCs", "VE")]
		[InlineData("SVE", "SVE beats", "SVE")]
		[InlineData("", "Longest pause", "PAUSE")]
		[InlineData("AF", "AF burden", "AF")]
		[InlineData("RHYTHM", "", "RHYTHM")]
		[InlineData("REPORT", "Holter report", "REPORT")]
		[InlineData("INTERP", "Conclusion", "TEXT")]
		[InlineData("8867-4", "Heart rate", null)]   // a 12-lead code is not a Holter summary value
		public void A_stations_value_is_recognised_by_its_code_or_name(string code, string text, string? field) =>
			Assert.Equal(field, HospitalHolterRules.FieldOf(code, text));

		[Fact]
		public void Each_value_is_read_in_the_studys_own_unit()
		{
			Assert.Equal(24m, HospitalHolterRules.Read(Obx("HOURS", "", "1440", "min")).Number);
			Assert.Equal(48m, HospitalHolterRules.Read(Obx("HOURS", "", "2", "d")).Number);
			Assert.Equal(2400m, HospitalHolterRules.Read(Obx("PAUSE", "", "2.4", "s")).Number);
			Assert.Equal(1900m, HospitalHolterRules.Read(Obx("PAUSE", "", "1900", "ms")).Number);
			Assert.Equal(HospitalObxProblem.OutOfRange, HospitalHolterRules.Read(Obx("AF", "", "140", "%")).Problem);
			Assert.Equal(HospitalObxProblem.OutOfRange, HospitalHolterRules.Read(Obx("HR_MIN", "", "abc")).Problem);
			Assert.Equal(HospitalObxProblem.NotRecognised, HospitalHolterRules.Read(Obx("ZZ", "Unknown", "1")).Problem);
		}

		[Fact]
		public void Only_a_PDF_is_taken_as_the_report()
		{
			var pdf = HospitalHolterRules.SimulatedPdf("CARD-000099", "MRN-100003", new[] { "Line" }, Now);
			Assert.True(HospitalHolterRules.IsPdf(pdf));
			Assert.Equal(pdf, HospitalHolterRules.EmbeddedPdf("ST^AP^PDF^Base64^" + Convert.ToBase64String(pdf)));
			Assert.Null(HospitalHolterRules.EmbeddedPdf("ST^AP^PDF^Base64^" + Convert.ToBase64String(Encoding.ASCII.GetBytes("<html>not a pdf</html>"))));
			Assert.Null(HospitalHolterRules.EmbeddedPdf("ST^AP^PDF^Base64^not base64 !!"));
			Assert.Null(HospitalHolterRules.EmbeddedPdf("ST^AP^PDF^Hex^" + Convert.ToBase64String(pdf)));
			Assert.Null(HospitalHolterRules.EmbeddedPdf("Sinus rhythm"));
			Assert.False(HospitalHolterRules.IsPdf(Encoding.ASCII.GetBytes("%PD")));
			Assert.Equal(20 * 1024 * 1024, HospitalHolterRules.MaxBytes);
		}

		[Fact]
		public void The_simulated_report_is_a_whole_PDF_marked_as_a_demonstration()
		{
			var pdf = Encoding.ASCII.GetString(HospitalHolterRules.SimulatedPdf("CARD-000099", "MRN-100003", new[] { "Heart rate (min) 48", "Pause 1.9 s" }, Now));
			Assert.StartsWith("%PDF-1.4", pdf);
			Assert.EndsWith("%%EOF\n", pdf);
			Assert.Contains("(" + HospitalHolterRules.SimulatedTitle + ")", pdf);
			Assert.Contains("Heart rate \\(min\\) 48", pdf);   // a parenthesis in a line cannot close the text early
			// the cross-reference points at each object where it starts
			int xref = int.Parse(pdf[(pdf.LastIndexOf("startxref\n", StringComparison.Ordinal) + 10)..].Split('\n')[0]);
			Assert.StartsWith("xref", pdf[xref..]);
			var offsets = pdf[xref..].Split('\n').Skip(3).Take(5).Select(l => int.Parse(l[..10])).ToList();
			for (int i = 0; i < offsets.Count; i++) Assert.StartsWith((i + 1) + " 0 obj", pdf[offsets[i]..]);
		}

		[Fact]
		public void A_long_line_is_cut_at_a_word_and_stays_on_the_page()
		{
			var interp = "Sinus rhythm throughout. Occasional isolated ventricular and supraventricular ectopic beats. No pause of 2 seconds or more. No atrial fibrillation. (simulated device)";
			var parts = HospitalHolterRules.Wrap(interp, HospitalHolterRules.WrapAt).ToList();
			Assert.True(parts.Count > 1);
			Assert.All(parts, x => Assert.True(x.Length <= HospitalHolterRules.WrapAt, x));
			Assert.Equal(interp, string.Join(" ", parts));   // nothing lost, nothing added
			Assert.Equal(new[] { "abcd", "efgh", "ij" }, HospitalHolterRules.Wrap("abcdefghij", 4));   // a word wider than the line is split
			Assert.Equal(new[] { "short" }, HospitalHolterRules.Wrap("short", 84));
			var pdf = Encoding.ASCII.GetString(HospitalHolterRules.SimulatedPdf("CARD-000099", "MRN-100003", new[] { interp }, Now));
			Assert.DoesNotContain("(" + interp.Replace("(", "\\(").Replace(")", "\\)") + ")", pdf);
			Assert.Contains("(Sinus rhythm throughout.", pdf);
		}

		[Fact]
		public void The_simulated_station_speaks_as_a_real_one()
		{
			var raw = HospitalDeviceSimulatorRules.Holter("SIM-1", "MRN-100003", "CARD-000099", Now, new Random(7));
			var (m, why) = HospitalHl7.ParseOru(raw);
			Assert.Null(why);
			Assert.Equal("SIMULATED-HOLTER", m!.Device);
			Assert.Equal("CARD-000099", m.Placer);
			var read = m.Results.Select(HospitalHolterRules.Read).ToList();
			Assert.All(read, r => Assert.Null(r.Problem));
			Assert.Equal(new[] { "HOURS", "BEATS", "HRMIN", "HR", "HRMAX", "VE", "SVE", "PAUSE", "AF", "RHYTHM", "TEXT", "REPORT" }, read.Select(r => r.Field));
			int lo = (int)read[2].Number!, mean = (int)read[3].Number!, hi = (int)read[4].Number!;
			Assert.True(lo < mean && mean < hi);
			Assert.Equal("", HospitalHolterRules.Critical((int)read[7].Number!, lo));   // the demonstration is a normal recording
			var pdf = HospitalHolterRules.EmbeddedPdf(m.Results.Last().Value);
			Assert.NotNull(pdf);
			Assert.Contains(HospitalHolterRules.SimulatedTitle, Encoding.ASCII.GetString(pdf!));
			Assert.True(HospitalDeviceSimulatorRules.IsSimulated(m.Device));
			Assert.Equal(HospitalInterfaceKind.CardioResults, HospitalSimulatedKind.InterfaceKind(HospitalSimulatedKind.Holter));
		}

		[Fact]
		public void The_summary_reads_in_one_line_and_on_the_printed_report()
		{
			var s = new HospitalCardioStudy { Kind = HospitalCardioKind.Holter, HolterHours = 24, HrMin = 48, HeartRate = 71, HrMax = 132, BeatsTotal = 98412, VeBeats = 214, SveBeats = 37, LongestPauseMs = 1900, AfBurdenPct = 0, Rhythm = "Sinus" };
			Assert.Equal("24 h · HR 48–71–132 · 98,412 beats · VE 214 · SVE 37 · pause 1.9 s · AF 0%", HospitalHolterRules.Line(s));
			var en = HospitalHolterRules.ReportText(s, false);
			Assert.Contains("Recorded 24 h · rhythm Sinus", en);
			Assert.Contains("slowest 48 · mean 71 · fastest 132", en);
			Assert.Contains("Longest pause 1.9 s", en);
			Assert.Contains("أطول توقف 1.9 ث", HospitalHolterRules.ReportText(s, true));
		}

		[Fact]
		public void The_report_is_tagged_with_its_study()
		{
			Assert.Equal(42, HospitalHolterRules.StudyOf(HospitalHolterRules.Metadata(42)));
			Assert.Null(HospitalHolterRules.StudyOf("{\"hospital\":\"ecg-waveform\",\"study\":42}"));   // an ECG tracing is not a Holter report
			Assert.Null(HospitalHolterRules.StudyOf(null));
		}

		[Fact]
		public void The_report_is_read_by_clinical_staff_attached_by_consult_and_read_in_the_room_only()
		{
			var get = typeof(HospitalController).GetMethod(nameof(HospitalController.CardiologyHolterReport))!;
			Assert.Equal(HospitalActions.ClinicalRead, (string)get.GetCustomAttributesData().Single(a => a.AttributeType == typeof(HospitalPermAttribute)).ConstructorArguments[0].Value!);
			var post = typeof(HospitalController).GetMethod(nameof(HospitalController.CardiologyAttachHolterReport))!;
			Assert.Equal(HospitalActions.Consult, (string)post.GetCustomAttributesData().Single(a => a.AttributeType == typeof(HospitalPermAttribute)).ConstructorArguments[0].Value!);
			Assert.NotNull(post.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
			Assert.NotNull(typeof(HospitalController).GetMethod(nameof(HospitalController.ConsultExamHolter))!.GetCustomAttribute<HttpGetAttribute>());
			Assert.NotNull(typeof(ConsultPortalController).GetMethod(nameof(ConsultPortalController.ExamHolter))!.GetCustomAttribute<HttpGetAttribute>());
			// the consultant opens it only while the access is live, as the ECG tracing
			var portal = Src("CrossBuy/Controllers/ConsultPortalController.cs");
			int a = portal.IndexOf("public async Task<IActionResult> ExamHolter", StringComparison.Ordinal);
			Assert.Contains("HospitalConsultRules.Live(room.Grant, DateTime.UtcNow)", portal[a..portal.IndexOf("Phase 4c", a, StringComparison.Ordinal)]);
			// the station's PDF rides the ECG path and is kept with the rights of the interface's employee
			var mllp = Src("CrossBuy/BL/Hospital/HospitalMllpListener.cs");
			Assert.Contains("CreateInstance<HospitalHolterReportService>(sp).FileAsync(ctx, sid, r.Report, ct)", mllp);
		}
	}
}
