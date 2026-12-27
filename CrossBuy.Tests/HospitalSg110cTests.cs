using System;
using System.IO;
using System.Linq;
using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg110c — four things the eighth case met on screen. A drug named with Arabic-Indic digits («سيفترياكسون ١ جم») read
	// with them in the allergy notes and the order's alerts, while every other number is Latin. A visiting consultant set up
	// with a Latin-only name showed in English on the Arabic cardiology list. An ECG machine's rhythm never reached the
	// report, so the cardiologist was refused «write the rhythm» on a reading that said it; and that refusal came under the
	// button, not under the rhythm. DATABASE-FREE.
	// ==========================================================================================
	public class HospitalSg110cTests
	{
		static string Root => TestSourceRoot.Find();
		static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root, "CrossBuy" }.Concat(p).ToArray()));

		[Fact]
		public void A_drug_name_reads_with_Latin_digits_in_the_allergy_notes_and_the_alerts()
		{
			Assert.Equal("سيفترياكسون 1 جم", HospitalUi.LatinDigits("سيفترياكسون ١ جم"));
			Assert.Contains("return (hits.Select(HospitalUi.LatinDigits).ToList(), cross.Select(HospitalUi.LatinDigits).ToList());", Src("Controllers", "HospitalController.AllergyCheck.cs"));
			Assert.Contains("text = HospitalUi.LatinDigits(string.Format(_t[a.Key].Value,", Src("Controllers", "HospitalController.DrugSafety.cs"));
		}

		[Fact]
		public void A_latin_only_staff_name_takes_the_arabic_name_of_their_practitioner_record()
		{
			Assert.False(HospitalFaces.HasArabic("Ahmed Mansour"));
			Assert.False(HospitalFaces.HasArabic("١٢٣"));   // digits alone are not a name
			Assert.False(HospitalFaces.HasArabic(null));
			Assert.True(HospitalFaces.HasArabic("أحمد منصور"));
			var f = Src("BL", "Hospital", "HospitalFaces.cs");
			Assert.Contains("var latinOnly = emps.Where(e => !HasArabic(e.FullName))", f);
			Assert.Contains("db.HospitalPractitioners.AsNoTracking().Where(p => p.CompanyId == companyId && latinOnly.Contains(p.EmployeeId))", f);
			// linked by the practitioner's EmployeeId only - never by a name - and keyed by that employee
			Assert.Contains(".Select(p => new { p.EmployeeId, p.Name })", f);
			Assert.Contains("GroupBy(p => p.EmployeeId!.Value)", f);
			Assert.Contains("FaceOf(e.FullName, e.FullNameEn, CrossBuy.BL.Platform.EmployeePhotos.Web(e.ProfileImage), arabic.GetValueOrDefault(e.ID))", f);
			// a Latin-only name with a linked practitioner: the Arabic name, the English name stays the employee's own
			Assert.Equal(new HospitalFace("أحمد منصور", "Ahmed Mansour", "p.jpg"), HospitalFaces.FaceOf("Ahmed Mansour", "Ahmed Mansour", "p.jpg", "أحمد منصور"));
			Assert.Equal(new HospitalFace("أحمد منصور", "Ahmed Mansour", null), HospitalFaces.FaceOf("Ahmed Mansour", null, null, "أحمد منصور"));
			// no practitioner: the employee keeps their own name, exactly as before
			Assert.Equal(new HospitalFace("Ahmed Mansour", null, null), HospitalFaces.FaceOf("Ahmed Mansour", null, null, null));
			Assert.Equal(new HospitalFace("John Smith", "John Smith", "j.jpg"), HospitalFaces.FaceOf("John Smith", "John Smith", "j.jpg", null));
			// an employee already named in Arabic keeps it, whatever the practitioner record says
			Assert.Equal(new HospitalFace("ليلى كمال", "Laila Kamal", null), HospitalFaces.FaceOf("ليلى كمال", "Laila Kamal", null, "د. ليلى"));
			// a practitioner name with no Arabic letter changes nothing
			Assert.Equal(new HospitalFace("Ahmed Mansour", "Ahmed Mansour", null), HospitalFaces.FaceOf("Ahmed Mansour", "Ahmed Mansour", null, "Dr Mansour"));
		}

		[Fact]
		public void The_lab_order_names_its_people_through_the_faces_and_a_correction_says_why_not_refusal()
		{
			// the order's trail, corrections and doctors' notes: the same Arabic-name rule as every face
			Assert.Contains("var people = (await HospitalFaces.OfEmployeesAsync(_db, ctx.CompanyId, empIds.Select(i => (int?)i), ct))", Src("BL", "Hospital", "HospitalLabService.cs"));
			// «سبب التصحيح», never the refusal's «سبب الرفض» ("Reason"), wherever a correction's reason is shown
			foreach (var v in new[] { Src("Views", "Hospital", "LabOrder.cshtml"), Src("Views", "Shared", "_LabCriticalAlerts.cshtml") })
			{
				Assert.Contains("[\"Reason for the correction\"]", v);
				Assert.DoesNotContain("[\"Reason\"]", v);
			}
			// sg111b: the portal says whose words the reason is (the laboratory's, kept as written)
			var portal = Src("Views", "PatientPortal", "Results.cshtml");
			Assert.Contains("[\"Reason for the correction, as the laboratory wrote it\"]", portal);
			Assert.DoesNotContain("[\"Reason\"]", portal);
		}

		[Fact]
		public void The_lab_pages_question_about_the_analyser_reaches_the_ports_answer()
		{
			// p138b: «هل جهاز التحاليل متصل؟» names the lab («التحاليل»), so the lab page claimed it and answered with its orders
			Assert.True(CrossBuy.BL.Platform.Ai.Pages.HospitalListenerAnswers.AsksConnected("هل جهاز التحاليل متصل؟"));
			Assert.False(CrossBuy.BL.Platform.Ai.Pages.HospitalListenerAnswers.AsksConnected("كم تحليل ينتظر التحقق؟"));   // a lab question stays the lab page's
			var lab = Src("BL", "Platform", "Ai", "Pages", "LabPage.cs");
			int body = lab.IndexOf("public async Task<PageAnswer?> AnswerAsync(", StringComparison.Ordinal);
			int ports = lab.IndexOf("if (await HospitalListenerAnswers.AnswerAsync(_sp, ctx, question, ct) is PageAnswer ports) return ports;", body, StringComparison.Ordinal);
			int critical = lab.IndexOf("if (Asked(AskVocabulary.LabCritical))", body, StringComparison.Ordinal);
			int ctxNull = lab.IndexOf("if (ctx == null) return null;", body, StringComparison.Ordinal);
			Assert.True(body > 0 && ctxNull > body && ports > ctxNull && critical > ports, "the ports answer is not tried first on the lab page");
		}

		[Fact]
		public void The_listener_health_says_one_fact_per_line_and_each_date_stays_whole()
		{
			var v = Src("Views", "Hospital", "Interfaces.cshtml");
			Assert.Contains("new Microsoft.AspNetCore.Html.HtmlString(\"<bdi dir=\\\"ltr\\\" class=\\\"hp-num\\\" style=\\\"white-space:nowrap\\\">\"", v);
			foreach (var x in new[] { "T[\"listening since {0}\", When(ln.SinceUtc ?? DateTime.UtcNow)]", "T[\"Last message {0} ({1})\", When(la), ln.LastAck ?? \"\"]",
				"T[\"No message since {0}\", When(ln.LastAt ?? ln.SinceUtc ?? DateTime.UtcNow)]" })
				Assert.Contains(x, v);
			// no date is formatted straight into a sentence any more
			Assert.DoesNotContain("T[\"listening since {0}\", HospitalNursingService.UtcToWard(", v);
			Assert.DoesNotContain(" · @T[\"Key\"]", v);   // the key is its own line, not after a middle dot
		}

		[Theory]
		[InlineData("8884-9", "", "RHYTHM")]
		[InlineData("RHYTHM", "", "RHYTHM")]
		[InlineData("", "Dominant rhythm", "RHYTHM")]
		[InlineData("18844-1", "Interpretation", "TEXT")]
		public void An_ECG_machines_rhythm_line_is_recognised(string code, string text, string field)
		{
			Assert.Equal(field, HospitalEcgImportRules.FieldOf(code, text));
			var r = HospitalEcgImportRules.Read(new HospitalHl7Obx(code, text, "Sinus rhythm", "", "F"));
			Assert.Equal((field, (string?)null), (r.Field, r.Problem));
		}

		[Theory]
		[InlineData("Sinus rhythm. Normal ECG. (simulated device)", "Sinus rhythm")]
		[InlineData("Atrial fibrillation with rapid ventricular response; abnormal ECG", "Atrial fibrillation with rapid ventricular response")]
		[InlineData("Sinus bradycardia", "Sinus bradycardia")]
		[InlineData("Normal ECG. Sinus rhythm.", null)]   // only the first sentence: a later mention is the machine's commentary
		[InlineData("", null)]
		[InlineData(null, null)]
		public void The_rhythm_is_taken_from_the_statements_first_sentence(string? statement, string? rhythm) =>
			Assert.Equal(rhythm, HospitalEcgImportRules.RhythmOf(statement));

		[Fact]
		public void The_import_fills_the_rhythm_and_its_refusal_goes_under_the_rhythm()
		{
			var s = Src("BL", "Hospital", "HospitalCardiologyService.cs");
			Assert.Contains("case \"RHYTHM\": if (!string.IsNullOrWhiteSpace(o.Value)) s.Rhythm = Clip(o.Value, 100); break;   // sg110c", s);
			Assert.Contains("if (string.IsNullOrWhiteSpace(s.Rhythm) && HospitalEcgImportRules.RhythmOf(text.FirstOrDefault()) is string said) s.Rhythm = Clip(said, 100);", s);
			Assert.Contains("HospitalCardioRules.ReportField(why) is string field ? HospitalResult.FailAt(field, why) : HospitalResult.Fail(why)", s);
			Assert.Equal("rhythm", HospitalCardioRules.ReportField("Write the rhythm"));
			Assert.Equal("heartRate", HospitalCardioRules.ReportField("Write the heart rate"));
			Assert.Equal("interpretation", HospitalCardioRules.ReportField("Write the interpretation"));
			Assert.Equal("efPercent", HospitalCardioRules.ReportField("Write the ejection fraction (5 to 90%)"));
			Assert.Null(HospitalCardioRules.ReportField("This study is already reported"));
			// every field the refusal names is on the form, where the red line finds it
			var v = Src("Views", "Hospital", "Cardiology.cshtml");
			foreach (var f in new[] { "rhythm", "heartRate", "interpretation", "efPercent" })
				Assert.Contains($"data-cr=\"{f}\" data-field=\"{f}\"", v);
			// the tester names the rhythm line in the three languages
			foreach (var lang in new[] { "ar", "en", "fr" })
				Assert.Contains("<data name=\"obx:RHYTHM\"", Src("Resources", $"HospitalResources.{lang}.resx"));
		}
	}
}
