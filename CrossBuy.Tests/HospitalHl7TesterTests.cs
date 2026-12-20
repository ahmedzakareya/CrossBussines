using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// Device linking: the interface screen's message tester reads a pasted device message through the SAME per-line rule
	// the import files it with, so what the clinic sees on screen is what the import will do. Pure: no database.
	public class HospitalHl7TesterTests
	{
		private static HospitalHl7Oru Oru(params string[] obx)
		{
			var raw = "MSH|^~\\&|SUDOSCAN|CLINIC|CROSSBUSINESS|HOSPITAL|20261220101500||ORU^R01|MSG-1|P|2.5\r" +
					  "PID|1||MR-000010\r" +
					  "OBR|1|NF-000003||SUDO^Sudoscan\r" + string.Join("\r", obx);
			var (m, why) = HospitalHl7.ParseOru(raw);
			Assert.True(m != null, why);
			return m!;
		}

		[Fact]
		public void A_nerve_message_reads_each_line_as_the_import_would()
		{
			var m = Oru(
				"OBX|1|NM|LF^ESC Left Foot||78|uS|||||F",
				"OBX|2|NM|RF^ESC Right Foot||200|uS|||||F",
				"OBX|3|NM|CAN^CAN Risk Score||31|%|||||F",
				"OBX|4|ST|INTERP^Interpretation||No dysfunction||||||F",
				"OBX|5|NM|XYZ^Battery||98|%|||||F");
			var lines = HospitalHl7TesterRules.Lines(HospitalInterfaceKind.NerveResults, m.Results);
			Assert.Equal(5, lines.Count);
			Assert.Equal(("FootLeft", (string?)null), (lines[0].Field, lines[0].Problem));
			Assert.Equal(("FootRight", HospitalObxProblem.OutOfRange), (lines[1].Field, lines[1].Problem));   // 200 µS is beyond what the device gives
			Assert.Equal(("CAN", (string?)null), (lines[2].Field, lines[2].Problem));
			Assert.Equal(("TEXT", (string?)null), (lines[3].Field, lines[3].Problem));
			Assert.Equal(((string?)null, HospitalObxProblem.NotRecognised), (lines[4].Field, lines[4].Problem));
			Assert.Equal(new[] { 1, 2, 3, 4, 5 }, lines.Select(l => l.No));
		}

		[Theory]
		[InlineData("78", "FootLeft", 78, null)]
		[InlineData("0", "FootLeft", 0, null)]
		[InlineData("150", "FootLeft", 150, null)]
		[InlineData("150.1", "FootLeft", null, HospitalObxProblem.OutOfRange)]
		[InlineData("-1", "FootLeft", null, HospitalObxProblem.OutOfRange)]
		[InlineData("abc", "FootLeft", null, HospitalObxProblem.OutOfRange)]
		public void A_conductance_is_taken_only_inside_the_device_range(string value, string field, int? number, string? problem)
		{
			var r = HospitalNerveRules.Read(new HospitalHl7Obx("LF", "ESC Left Foot", value, "uS", "F"));
			Assert.Equal(field, r.Field);
			Assert.Equal(number is int n ? n : null, r.Number);
			Assert.Equal(problem, r.Problem);
		}

		[Theory]
		[InlineData("30.5", 31, null)]
		[InlineData("100", 100, null)]
		[InlineData("101", null, HospitalObxProblem.OutOfRange)]
		public void The_can_risk_is_a_rounded_percentage(string value, int? number, string? problem)
		{
			var r = HospitalNerveRules.Read(new HospitalHl7Obx("CAN", "CAN Risk", value, "%", "F"));
			Assert.Equal(number is int n ? n : null, r.Number);
			Assert.Equal(problem, r.Problem);
		}

		[Fact]
		public void An_ecg_value_outside_its_range_is_recognised_but_not_taken()
		{
			var hr = HospitalEcgImportRules.Read(new HospitalHl7Obx("8867-4", "Heart rate", "400", "/min", "F"));
			Assert.Equal(("HR", (decimal?)null, HospitalObxProblem.OutOfRange), (hr.Field, hr.Number, hr.Problem));
			var qt = HospitalEcgImportRules.Read(new HospitalHl7Obx("QT", "QT interval", "412", "ms", "F"));
			Assert.Equal(("QT", (decimal?)412, (string?)null), (qt.Field, qt.Number, qt.Problem));
			var qtc = HospitalEcgImportRules.Read(new HospitalHl7Obx("QTC", "QTc", "430", "ms", "F"));
			Assert.Equal(HospitalObxProblem.NotRecognised, qtc.Problem);   // QTc is never taken from a machine
		}

		[Fact]
		public void A_lab_line_is_judged_as_the_lab_import_judges_it()
		{
			var glu = new HospitalLabAnalyte { ID = 1, Code = "GLU", Unit = "mg/dL" };
			Assert.Null(HospitalHl7TesterRules.LabProblem(new HospitalHl7Obx("GLU", "", "95", "mg/dL", "F"), glu));
			Assert.Null(HospitalHl7TesterRules.LabProblem(new HospitalHl7Obx("GLU", "", "95", null, "C"), glu));
			Assert.Equal(HospitalObxProblem.NotFinal, HospitalHl7TesterRules.LabProblem(new HospitalHl7Obx("GLU", "", "95", "mg/dL", "P"), glu));
			Assert.Equal(HospitalObxProblem.NotRecognised, HospitalHl7TesterRules.LabProblem(new HospitalHl7Obx("XX", "", "95", "mg/dL", "F"), null));
			Assert.Equal(HospitalObxProblem.UnitDiffers, HospitalHl7TesterRules.LabProblem(new HospitalHl7Obx("GLU", "", "5.3", "mmol/L", "F"), glu));
		}

		[Theory]
		[InlineData(null, "Paste the device's message")]
		[InlineData("   ", "Paste the device's message")]
		[InlineData("MSH|x", null)]
		public void An_empty_paste_is_refused_under_the_box(string? raw, string? refusal) =>
			Assert.Equal(refusal, HospitalHl7TesterRules.RawRefusal(raw));

		[Fact]
		public void A_paste_longer_than_the_limit_is_refused() =>
			Assert.Equal("The message is too long", HospitalHl7TesterRules.RawRefusal(new string('x', HospitalHl7TesterRules.MaxLength + 1)));

		[Fact]
		public void Only_the_interfaces_that_receive_results_have_a_tester()
		{
			Assert.True(HospitalHl7TesterRules.Takes(HospitalInterfaceKind.NerveResults));
			Assert.True(HospitalHl7TesterRules.Takes(HospitalInterfaceKind.CardioResults));
			Assert.True(HospitalHl7TesterRules.Takes(HospitalInterfaceKind.LabResults));
			Assert.False(HospitalHl7TesterRules.Takes(HospitalInterfaceKind.ImagingWorklist));
			Assert.False(HospitalHl7TesterRules.Takes(HospitalInterfaceKind.ClinicalRead));
		}

		[Fact]
		public void A_pasted_file_with_a_bom_or_mllp_framing_still_reads()
		{
			var raw = "\uFEFF\u000BMSH|^~\\&|SUDOSCAN|C|||20261220||ORU^R01|M2|P|2.5\rOBR|1|NF-000003\rOBX|1|NM|LH^ESC Left Hand||66|uS|||||F\r\u001C\r";
			var (m, why) = HospitalHl7.ParseOru(raw);
			Assert.True(m != null, why);
			Assert.Equal("SUDOSCAN", m!.Device);
			Assert.Equal("HandLeft", HospitalNerveRules.Read(m.Results[0]).Field);
		}

		// The tester and the import must read through one rule: if an import stops calling it, the screen would lie.
		[Fact]
		public void The_imports_read_through_the_shared_line_rule()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			string Src(string p) => File.ReadAllText(Path.Combine(root, "CrossBuy", p));
			Assert.Contains("HospitalNerveRules.Read(o)", Src("BL/Hospital/HospitalNerveService.cs"));
			Assert.Contains("HospitalEcgImportRules.Read(o)", Src("BL/Hospital/HospitalCardiologyService.cs"));
			Assert.Contains("HospitalHl7TesterRules.LabProblem(o, a)", Src("BL/Hospital/HospitalLabDeviceService.cs"));
			var view = Src("Views/Hospital/Interfaces.cshtml");
			Assert.Contains("data-if-test", view);
			Assert.Contains("cbFieldError.show(tf, ['raw']", view);
			foreach (var lang in new[] { "", ".en", ".ar", ".fr" })
			{
				var resx = Src("Resources/HospitalResources" + lang + ".resx");
				foreach (var k in new[] { "Test a message", "Read as", "obx:FootLeft", "obx:HR", HospitalObxProblem.NotRecognised, HospitalObxProblem.OutOfRange, "No nerve function test has this number" })
					Assert.Contains("<data name=\"" + System.Security.SecurityElement.Escape(k).Replace("&apos;", "'") + "\"", resx);
			}
		}
	}
}
