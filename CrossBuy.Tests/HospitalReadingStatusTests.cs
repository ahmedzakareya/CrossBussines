using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// p141: an ECG cart, a Holter station or a nerve function device that sends a preliminary reading (OBX-11 P, or any
	// status but final / corrected) no longer has it filed as the study's reading. Final (F), corrected (C) and no status at
	// all (many carts leave OBX-11 empty) are read as before. The import and the message tester share the same rule. Pure.
	public class HospitalReadingStatusTests
	{
		private static HospitalHl7Obx Obx(string code, string value, string status, string? units = null, string text = "") => new(code, text, value, units, status);

		[Theory]
		[InlineData("", true)]
		[InlineData("F", true)]
		[InlineData("C", true)]
		[InlineData("P", false)]
		[InlineData("R", false)]
		[InlineData("I", false)]
		[InlineData("X", false)]
		[InlineData("D", false)]
		[InlineData("W", false)]
		public void Final_corrected_or_unsaid_is_filed(string status, bool files) =>
			Assert.Equal(files, HospitalHl7.FilesReading(Obx("HR", "80", status)));

		[Fact]
		public void The_laboratory_keeps_its_own_stricter_rule() =>
			Assert.False(HospitalHl7.Files(Obx("GLU", "95", "")));   // an analyser must say final: unchanged

		[Theory]
		[InlineData("", 80)]
		[InlineData("F", 80)]
		[InlineData("C", 80)]
		public void An_ECG_measurement_that_is_final_is_read(string status, int hr)
		{
			var r = HospitalEcgImportRules.Read(Obx("8867-4", "80", status));
			Assert.Equal(("HR", (decimal?)hr, (string?)null), (r.Field, r.Number, r.Problem));
		}

		[Fact]
		public void A_preliminary_ECG_line_is_not_read_and_says_why()
		{
			var hr = HospitalEcgImportRules.Read(Obx("8867-4", "80", "P"));
			Assert.Equal(("HR", (decimal?)null, HospitalObxProblem.NotFinal), (hr.Field, hr.Number, hr.Problem));
			Assert.Equal(HospitalObxProblem.NotFinal, HospitalEcgImportRules.Read(Obx("INTERP", "Sinus rhythm", "P", text: "Interpretation")).Problem);
			// an unknown code stays unknown, whatever its status
			Assert.Equal(HospitalObxProblem.NotRecognised, HospitalEcgImportRules.Read(Obx("ZZZ", "1", "P")).Problem);
		}

		[Fact]
		public void A_preliminary_Holter_or_nerve_line_is_not_read()
		{
			Assert.Equal(HospitalObxProblem.NotFinal, HospitalHolterRules.Read(Obx("HR_MEAN", "74", "P", "/min")).Problem);
			Assert.Null(HospitalHolterRules.Read(Obx("HR_MEAN", "74", "F", "/min")).Problem);
			Assert.Equal(HospitalObxProblem.NotFinal, HospitalNerveRules.Read(Obx("CAN", "20", "P")).Problem);
			Assert.Null(HospitalNerveRules.Read(Obx("CAN", "20", "")).Problem);
		}

		[Fact]
		public void The_imports_skip_it_and_name_it_not_final()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			var cardio = File.ReadAllText(Path.Combine(root, "CrossBuy", "BL", "Hospital", "HospitalCardiologyService.cs")).Replace("\r\n", "\n");
			var nerve = File.ReadAllText(Path.Combine(root, "CrossBuy", "BL", "Hospital", "HospitalNerveService.cs")).Replace("\r\n", "\n");
			const string say = "(r.Problem == HospitalObxProblem.NotFinal ? \" (not final)\" : \"\")";
			Assert.Contains("if (r.Field == null || r.Problem == HospitalObxProblem.NotFinal) { unknown.Add((string.IsNullOrEmpty(o.Code) ? o.Text : o.Code) + " + say + "); continue; }", cardio);   // ECG
			Assert.Contains("if (r.Field == null || r.Problem != null) { unknown.Add((string.IsNullOrEmpty(o.Code) ? o.Text : o.Code) + " + say + "); continue; }", cardio);        // Holter
			Assert.Contains("if (r.Problem != null) { unknown.Add((string.IsNullOrEmpty(o.Code) ? o.Text : o.Code) + " + say + "); continue; }", nerve);
		}
	}
}
