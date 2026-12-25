using CrossBuy.BL.Platform.Ai.Pages;
using Xunit;

namespace CrossBuy.Tests
{
	/// The radiology assistant's pictures answer is reached only by a sentence about the pictures —
	/// never by the worklist's «تحت التصوير» (scanning), which shares the root of «صور».
	public class RadiologyImagesAnswerTests
	{
		[Theory]
		[InlineData("كم صورة في RAD-000010؟", true)]
		[InlineData("كام سلسلة DICOM في الطلب ده", true)]
		[InlineData("how many images does RAD-000010 have", true)]
		[InlineData("which exams have no pictures", true)]
		[InlineData("ابحث بالصور المرفقة", true)]
		[InlineData("كام واحد تحت التصوير؟", false)]
		[InlineData("كام أشعة مقطعية مفتوحة؟", false)]
		[InlineData("مين النتائج الحرجة؟", false)]
		public void Only_a_question_about_the_pictures_is_answered_with_them(string text, bool images)
			=> Assert.Equal(images, RadiologyPage.AsksImages(text));

		// p110: the earlier studies are asked about by the archive or by «earlier» with a study word, and they are
		// answered before the pictures - «أرشيف الصور» says «الصور».
		[Theory]
		[InlineData("الفحوص السابقة في أرشيف الصور", true)]
		[InlineData("الفحوص السابقة لـ RAD-000011", true)]
		[InlineData("ايه اللي اتجاب من الارشيف؟", true)]
		[InlineData("earlier studies of RAD-000011", true)]
		[InlineData("what did PACS send", true)]
		[InlineData("كم صورة في RAD-000010؟", false)]
		[InlineData("مين المريض السابق؟", false)]
		[InlineData("كام واحد تحت التصوير؟", false)]
		[InlineData("مين النتائج الحرجة؟", false)]
		public void Only_a_question_about_earlier_studies_is_answered_with_them(string text, bool priors)
			=> Assert.Equal(priors, RadiologyPage.AsksPriors(text));

		[Fact]
		public void The_order_screen_has_the_radiology_assistant_under_the_screens_own_permission()
		{
			var get = typeof(CrossBuy.Controllers.HospitalController).GetMethods().Single(m => m.Name == "RadOrder" && m.GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.HttpGetAttribute), false).Length > 0);
			var perm = (CrossBuy.Models.HospitalPermAttribute)get.GetCustomAttributes(typeof(CrossBuy.Models.HospitalPermAttribute), false).Single();
			// whoever may open the order may ask its assistant: RadiologyPage asks the same hospital action
			var src = System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "CrossBuy", "BL", "Platform", "Ai", "Pages", "RadiologyPage.cs")).Replace("\r\n", "\n");
			Assert.Equal(CrossBuy.BL.HospitalActions.Read, perm.PermissionAction);
			Assert.Contains("public string Action => HospitalActions.Read;", src);
			var view = System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "CrossBuy", "Views", "Hospital", "RadOrder.cshtml")).Replace("\r\n", "\n");
			Assert.Contains("ViewData[\"PageAiKey\"] = CrossBuy.BL.Platform.Ai.Pages.RadiologyPage.PageKey;", view);
			// the assistant reads what was brought and never asks the archive
			int a = src.IndexOf("private async Task<PageAnswer> PriorsAsync(", StringComparison.Ordinal);
			Assert.True(a > 0);
			Assert.DoesNotContain("HospitalDicomQueryClient", src);
			Assert.DoesNotContain("RequestAsync(", src[a..]);
			// a per-order answer reads a patient's history: the access line comes before the read, marked as the assistant's
			var body = src[a..];
			int log = body.IndexOf("HospitalAccessTrail.ReadAsync(db, ctx.CompanyId, ctx.EmployeeId, HospitalAccessArea.Radiology, patientId, DateTime.UtcNow, ct, AssistantScreen)", StringComparison.Ordinal);
			int read = body.IndexOf("OfPatientAsync(ctx, patientId", StringComparison.Ordinal);
			Assert.True(log > 0 && read > log, "the assistant logs the patient read before it reads");
			Assert.Equal("ai:hospital.radiology", RadiologyPage.AssistantScreen);
			Assert.Contains("brought.OrderByDescending(b => b.Study.StudyDate).ThenByDescending(b => b.Study.ID)", body);   // p112: newest first, as the card
			// the company-wide list names no patient: accession, date, kind and state only
			int dept = body.IndexOf("// THE DEPARTMENT:", StringComparison.Ordinal);
			Assert.True(dept > 0);
			var deptBody = body[dept..body.IndexOf("\n\t\t}", dept, StringComparison.Ordinal)];
			foreach (var forbidden in new[] { "Patient", "Mrn", "Name" })
				Assert.DoesNotContain(forbidden, deptBody);
			Assert.DoesNotContain("PatientId", src[src.IndexOf("private string PriorLine(", StringComparison.Ordinal)..a]);
		}

		[Fact]
		public void The_archives_own_text_is_cleaned_and_capped_before_the_assistant_says_it()
		{
			Assert.Equal("", RadiologyPage.FromArchive(null, 60));
			Assert.Equal("CT chest with contrast", RadiologyPage.FromArchive("  CT chest\r\n\twith   contrast ", 60));
			Assert.Equal("evil", RadiologyPage.FromArchive("\u202Eev\u200Bil\u2066", 60));   // bidi override, zero-width, isolate: out
			var cut = RadiologyPage.FromArchive(new string('x', 100), 60);
			Assert.Equal(60, cut.Length);
			Assert.EndsWith("…", cut);
			Assert.Equal("<b>a&b</b>", RadiologyPage.FromArchive("<b>a&b</b>", 60));   // shown as text (textContent), never as markup
			var src = System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "CrossBuy", "BL", "Platform", "Ai", "Pages", "RadiologyPage.cs")).Replace("\r\n", "\n");
			Assert.Contains("FromArchive(s.Modalities, 20), FromArchive(s.Description, 60)", src);
			Assert.Contains("n.textContent = text;", System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "CrossBuy", "Views", "Shared", "_PageAi.cshtml")).Replace("\r\n", "\n"));
		}

		// p113: the access-log screen shows, and filters, the lines read through the assistant - by the writer's own prefix
		[Fact]
		public void The_access_log_shows_and_filters_the_reads_made_through_the_assistant()
		{
			Assert.Equal("ai:", CrossBuy.BL.Hospital.HospitalAccessTrailRules.AssistantPrefix);
			Assert.StartsWith(CrossBuy.BL.Hospital.HospitalAccessTrailRules.AssistantPrefix, RadiologyPage.AssistantScreen);
			Assert.True(CrossBuy.BL.Hospital.HospitalAccessTrailRules.ThroughAssistant(RadiologyPage.AssistantScreen));
			Assert.False(CrossBuy.BL.Hospital.HospitalAccessTrailRules.ThroughAssistant(null));
			Assert.False(CrossBuy.BL.Hospital.HospitalAccessTrailRules.ThroughAssistant("/Hospital/Radiology/11"));   // a refusal's screen path
			Assert.True(new CrossBuy.BL.Hospital.HospitalAccessRow(1, DateTime.UtcNow, "open", 3, "x", null, null, "MRN-1", null, 5, "radiology", RadiologyPage.AssistantScreen).ThroughAssistant);
			// the filter value is a value of the existing «area» parameter, never an area itself
			Assert.DoesNotContain(CrossBuy.BL.Hospital.HospitalAccessAuditRules.ThroughAssistant, CrossBuy.Models.Context.Hospital.HospitalAccessArea.All);
			var rad = System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "CrossBuy", "BL", "Platform", "Ai", "Pages", "RadiologyPage.cs")).Replace("\r\n", "\n");
			Assert.Contains("AssistantScreen = HospitalAccessTrailRules.AssistantPrefix + PageKey;", rad);   // one constant, not a second literal
			var svc = System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "CrossBuy", "BL", "Hospital", "HospitalAccessAuditService.cs")).Replace("\r\n", "\n");
			Assert.Contains("x.l.Screen.StartsWith(HospitalAccessTrailRules.AssistantPrefix)", svc);
			Assert.DoesNotContain("FromSql", svc);
			var view = System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "CrossBuy", "Views", "Hospital", "AccessLog.cshtml")).Replace("\r\n", "\n");
			Assert.Contains("@if (r.ThroughAssistant) {<span class=\"badge badge-light-primary fs-8 ms-1\" data-through-assistant>@T[\"pala:ai\"]</span>}", view);
			Assert.Contains("<option value=\"@HospitalAccessAuditRules.ThroughAssistant\"", view);
			foreach (var suffix in new[] { "", ".ar", ".en", ".fr" })
			{
				var doc = System.Xml.Linq.XDocument.Load(System.IO.Path.Combine(Root(), "CrossBuy", "Resources", "HospitalResources" + suffix + ".resx"));
				Assert.True(doc.Root!.Elements("data").Any(d => (string?)d.Attribute("name") == "pala:ai" && ((string?)d.Element("value") ?? "").Trim().Length > 0), suffix);
			}
		}

		// p116: what the imaging machine said - its reports (MPPS) and its question whether its pictures are kept
		[Theory]
		[InlineData("ماذا أبلغ الجهاز عن RAD-000011؟", true)]
		[InlineData("هل أكّد النظام حفظ صور الجهاز في RAD-000011؟", true)]
		[InlineData("بلاغات الجهاز اليوم", true)]
		[InlineData("what did the machine report for RAD-000011", true)]
		[InlineData("storage commitment answers not delivered", true)]
		[InlineData("MPPS of RAD-000016", true)]
		[InlineData("غرفة الجهاز فاضية؟", false)]
		[InlineData("كم صورة في RAD-000010؟", false)]
		[InlineData("الفحوص السابقة في أرشيف الصور", false)]
		[InlineData("كام واحد تحت التصوير؟", false)]
		[InlineData("مين النتائج الحرجة؟", false)]
		public void Only_a_question_about_what_the_machine_said_is_answered_with_it(string text, bool machine)
			=> Assert.Equal(machine, RadiologyPage.AsksMachine(text));

		[Fact]
		public void What_the_machine_said_is_read_under_the_radiology_permission_and_the_order_screens_record_gate()
		{
			var src = System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "CrossBuy", "BL", "Platform", "Ai", "Pages", "RadiologyPage.cs")).Replace("\r\n", "\n");
			// asked before the archive and the pictures: «حفظ صوره» says «صور»
			int ask = src.IndexOf("if (AsksMachine(question))", StringComparison.Ordinal);
			Assert.True(ask > 0 && ask < src.IndexOf("if (AsksPriors(question))", StringComparison.Ordinal) && ask < src.IndexOf("if (AsksImages(question))", StringComparison.Ordinal));
			int a = src.IndexOf("private async Task<PageAnswer> MachineAsync(", StringComparison.Ordinal);
			var body = src[a..src.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal)];
			int perm = body.IndexOf(".CanAsync(ctx, CrossBuy.BL.HospitalActions.Rad, null, ct)", StringComparison.Ordinal);
			int named = body.IndexOf("OrderNamedAsync(_sp, ctx, question, ct)", StringComparison.Ordinal);
			int gate = body.IndexOf("HospitalDocumentGate.OpensAsync(_sp, db, ctx, patientId, ct)", StringComparison.Ordinal);
			int refused = body.IndexOf("HospitalAccessTrail.RefusedAsync(db, co, ctx.EmployeeId, patientId, HospitalRecordKind.RadOrder, id, AssistantScreen, DateTime.UtcNow, ct)", StringComparison.Ordinal);
			int log = body.IndexOf("HospitalAccessTrail.ReadAsync(db, co, ctx.EmployeeId, HospitalAccessArea.Radiology, patientId, DateTime.UtcNow, ct, AssistantScreen)", StringComparison.Ordinal);
			int read = body.IndexOf("db.Set<HospitalRadPerformedStep>()", StringComparison.Ordinal);
			Assert.True(perm > 0 && named > perm && gate > named && refused > gate && log > refused && read > log, "permission, then the record gate (a refusal logged), then the read logged, then the read");
			// every read names the company and the order
			foreach (var set in new[] { "HospitalRadPerformedStep", "HospitalRadCommitRequest", "HospitalRadImage" })
				foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(body, @"db\.Set<" + set + @">\(\)[^;]*"))
					Assert.Contains("x.CompanyId == co", m.Value);
			Assert.DoesNotContain("SopInstanceUid", body.Replace("x.DicomSopInstanceUid != null", ""));   // counts, never the UIDs
			Assert.DoesNotContain("TransactionUid", body);
			// the department's list names no patient
			var dept = body[body.IndexOf("// THE DEPARTMENT:", StringComparison.Ordinal)..];
			foreach (var forbidden in new[] { "Patient", "Mrn", "Name" })
				Assert.DoesNotContain(forbidden, dept);
		}

		[Fact]
		public void The_machines_counts_read_in_fusha()
		{
			Assert.Equal("بلاغان", CrossBuy.BL.Platform.Ai.PageSay.Ar(2, RadiologyPage.Reports));
			Assert.Equal("3 أسئلة", CrossBuy.BL.Platform.Ai.PageSay.Ar(3, RadiologyPage.Questions));
			Assert.Equal("صورتين", CrossBuy.BL.Platform.Ai.PageSay.Ar(2, RadiologyPage.PicturesOf));   // after «عن» / «حفظ»: genitive
			Assert.Equal("11 صورةً", CrossBuy.BL.Platform.Ai.PageSay.Ar(11, RadiologyPage.PicturesOf));
			Assert.Equal("رد واحد", CrossBuy.BL.Platform.Ai.PageSay.Ar(1, RadiologyPage.Answers));
		}

		// p116b (live 2026-12-25): «هل حفظ الجهاز كل الصور في القسم؟» on /Hospital/Radiology went to the emergency board,
		// whose «في القسم» outweighed radiology's only claim «الجهاز»; the model then recited the board's patients.
		[Theory]
		[InlineData("هل حفظ الجهاز كل الصور في القسم؟")]
		[InlineData("did the machines confirm the pictures are kept in the department?")]
		[InlineData("ما بلاغات الاجهزة في القسم")]
		[InlineData("what did the machines report, mpps?")]
		public void A_question_about_what_the_machines_said_is_claimed_by_radiology_over_the_emergency_board(string text)
		{
			var said = CrossBuy.BL.ArabicLexicon.Said(text);
			int Claim(params string[] subjects) => subjects.SelectMany(CrossBuy.BL.Platform.Ai.AskVocabulary.Of)
				.Select(p => CrossBuy.BL.ArabicLexicon.Weigh(said, p)).DefaultIfEmpty(0).Max();
			var rad = Claim(CrossBuy.BL.Platform.Ai.AskVocabulary.LabCritical, CrossBuy.BL.Platform.Ai.AskVocabulary.RadQueue,
				CrossBuy.BL.Platform.Ai.AskVocabulary.RadRooms, CrossBuy.BL.Platform.Ai.AskVocabulary.RadMachine);
			Assert.True(rad > Claim(CrossBuy.BL.Platform.Ai.AskVocabulary.ErBoard), text);
			Assert.True(RadiologyPage.AsksMachine(text), text);
		}

		// the reverse (Primary's condition): the new subject must not take the emergency board's own questions
		[Theory]
		[InlineData("كم مريض في القسم؟")]
		[InlineData("how many patients in the department")]
		[InlineData("مين في القسم")]
		public void An_emergency_board_question_stays_with_the_board(string text)
		{
			var said = CrossBuy.BL.ArabicLexicon.Said(text);
			int Claim(params string[] subjects) => subjects.SelectMany(CrossBuy.BL.Platform.Ai.AskVocabulary.Of)
				.Select(p => CrossBuy.BL.ArabicLexicon.Weigh(said, p)).DefaultIfEmpty(0).Max();
			var rad = Claim(CrossBuy.BL.Platform.Ai.AskVocabulary.LabCritical, CrossBuy.BL.Platform.Ai.AskVocabulary.RadQueue,
				CrossBuy.BL.Platform.Ai.AskVocabulary.RadRooms, CrossBuy.BL.Platform.Ai.AskVocabulary.RadMachine);
			Assert.True(Claim(CrossBuy.BL.Platform.Ai.AskVocabulary.ErBoard) > rad, text);
			Assert.Equal(0, Claim(CrossBuy.BL.Platform.Ai.AskVocabulary.RadMachine));
			Assert.False(RadiologyPage.AsksMachine(text), text);
		}

		[Fact]
		public void The_radiology_screen_declares_the_machine_subject()
		{
			var src = System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "CrossBuy", "BL", "Platform", "Ai", "Pages", "RadiologyPage.cs")).Replace("\r\n", "\n");
			Assert.Contains("AskVocabulary.RadRooms, AskVocabulary.RadMachine };", src);
		}

		[Fact]
		public void The_orders_summary_says_each_answer_state_once_in_its_own_words()
		{
			var s = RadiologyPage.MachineSummary("RAD-000011", 0, 3, 3, 4, CrossBuy.Models.Context.Hospital.HospitalRadCommitState.Sent);
			Assert.Equal("الطلب ⁦RAD-000011⁩: لم يصل من الجهاز بلاغ عن الفحص، وورد منه 3 أسئلة عن حفظ الصور؛ وفي آخر سؤال أكّد النظام حفظ ⁦3⁩ من ⁦4⁩، ووصل الرد إلى الجهاز.", s.Ar);
			Assert.Equal("RAD-000011: the machine sent no report and asked 3 times whether its pictures are kept; in the latest question the system confirmed keeping 3 of 4, and the answer reached the machine.", s.En);
			var u = RadiologyPage.MachineSummary("RAD-000011", 2, 1, 0, 2, CrossBuy.Models.Context.Hospital.HospitalRadCommitState.Unreachable);
			Assert.Equal("الطلب ⁦RAD-000011⁩: ورد من الجهاز بلاغان عن الفحص، وورد منه سؤال واحد عن حفظ الصور؛ وفي آخر سؤال أكّد النظام حفظ ⁦0⁩ من ⁦2⁩، ولم يصل الرد إلى الجهاز.", u.Ar);
			Assert.Equal("RAD-000011: the machine sent 2 reports and asked once whether its pictures are kept; in the latest question the system confirmed keeping 0 of 2, and the answer did not reach the machine.", u.En);
			foreach (var st in new[] { "Queued", "Sent", "Unreachable", "Refused" })
			{
				var t = RadiologyPage.MachineSummary("X", 1, 1, 1, 1, st);
				Assert.DoesNotContain("الرد أُرسل الرد", t.Ar);
				Assert.DoesNotContain("answer answered", t.En);
			}
		}

		// ---- p119a: the ultrasound machine's measurements
		[Theory]
		[InlineData("ماذا قاس جهاز الموجات لـ RAD-000018؟", true)]
		[InlineData("قياسات الجنين في RAD-000018", true)]
		[InlineData("قياسات الجهاز للطلب RAD-000018", true)]
		[InlineData("تقارير القياسات التي لم تطبق", true)]
		[InlineData("what did the ultrasound machine measure for RAD-000018", true)]
		[InlineData("fetal measurements of RAD-000018", true)]
		[InlineData("BPD of RAD-000018", true)]
		[InlineData("measurement reports not applied", true)]
		// the reverse: what the machine said, the pictures, the archive, a dose and the department stay where they were
		[InlineData("ماذا أبلغ الجهاز عن RAD-000011؟", false)]
		[InlineData("هل حفظ الجهاز كل الصور في القسم؟", false)]
		[InlineData("كم صورة في RAD-000010؟", false)]
		[InlineData("الفحوص السابقة في أرشيف الصور", false)]
		[InlineData("قياس الجرعة في RAD-000011", false)]
		[InlineData("كم مريض في القسم؟", false)]
		[InlineData("كام واحد تحت التصوير؟", false)]
		public void Only_a_question_about_the_machines_measurements_is_answered_with_them(string text, bool measure)
			=> Assert.Equal(measure, RadiologyPage.AsksMeasure(text));

		[Theory]
		[InlineData("ماذا أبلغ الجهاز عن RAD-000011؟")]
		[InlineData("what did the machine report for RAD-000011")]
		[InlineData("MPPS of RAD-000016")]
		public void What_the_machine_said_is_still_answered_as_before(string text)
		{
			Assert.False(RadiologyPage.AsksMeasure(text), text);
			Assert.True(RadiologyPage.AsksMachine(text), text);
		}

		[Theory]
		[InlineData("تقارير القياسات التي لم تطبق في القسم")]
		[InlineData("قياسات الجنين في القسم")]
		[InlineData("machine measurements not applied in the department")]
		public void A_question_about_the_measurements_is_claimed_by_radiology_over_the_emergency_board(string text)
		{
			var said = CrossBuy.BL.ArabicLexicon.Said(text);
			int Claim(params string[] subjects) => subjects.SelectMany(CrossBuy.BL.Platform.Ai.AskVocabulary.Of)
				.Select(p => CrossBuy.BL.ArabicLexicon.Weigh(said, p)).DefaultIfEmpty(0).Max();
			var rad = Claim(CrossBuy.BL.Platform.Ai.AskVocabulary.LabCritical, CrossBuy.BL.Platform.Ai.AskVocabulary.RadQueue,
				CrossBuy.BL.Platform.Ai.AskVocabulary.RadRooms, CrossBuy.BL.Platform.Ai.AskVocabulary.RadMachine);
			Assert.True(rad > Claim(CrossBuy.BL.Platform.Ai.AskVocabulary.ErBoard), text);
			Assert.True(RadiologyPage.AsksMeasure(text), text);
		}

		[Fact]
		public void The_measurements_are_read_under_the_radiology_permission_and_the_order_screens_record_gate()
		{
			var src = System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "CrossBuy", "BL", "Platform", "Ai", "Pages", "RadiologyPage.cs")).Replace("\r\n", "\n");
			// asked before what the machine said: «قياسات الجهاز» says «الجهاز»
			int ask = src.IndexOf("if (AsksMeasure(question))", StringComparison.Ordinal);
			Assert.True(ask > 0 && ask < src.IndexOf("if (AsksMachine(question))", StringComparison.Ordinal));
			int a = src.IndexOf("private async Task<PageAnswer> MeasureAsync(", StringComparison.Ordinal);
			var body = src[a..src.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal)];
			int perm = body.IndexOf(".CanAsync(ctx, CrossBuy.BL.HospitalActions.Rad, null, ct)", StringComparison.Ordinal);
			int named = body.IndexOf("OrderNamedAsync(_sp, ctx, question, ct)", StringComparison.Ordinal);
			int gate = body.IndexOf("HospitalDocumentGate.OpensAsync(_sp, db, ctx, patientId, ct)", StringComparison.Ordinal);
			int refused = body.IndexOf("HospitalAccessTrail.RefusedAsync(db, co, ctx.EmployeeId, patientId, HospitalRecordKind.RadOrder, id, AssistantScreen, DateTime.UtcNow, ct)", StringComparison.Ordinal);
			int log = body.IndexOf("HospitalAccessTrail.ReadAsync(db, co, ctx.EmployeeId, HospitalAccessArea.Radiology, patientId, DateTime.UtcNow, ct, AssistantScreen)", StringComparison.Ordinal);
			int read = body.IndexOf(".PanelAsync(ctx, order, \"\", ct)", StringComparison.Ordinal);
			Assert.True(perm > 0 && named > perm && gate > named && refused > gate && log > refused && read > log, "permission, then the record gate (a refusal logged), then the read logged, then the card's own reader");
			foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(body, @"db\.Set<HospitalRadMeasureReport>\(\)[^;]*"))
				Assert.Contains("x.CompanyId == co", m.Value);
			Assert.DoesNotContain("SopInstanceUid", body);
			// the department's list names no patient
			var dept = body[body.IndexOf("// THE DEPARTMENT:", StringComparison.Ordinal)..];
			foreach (var forbidden in new[] { "Patient", "Mrn", "Name" })
				Assert.DoesNotContain(forbidden, dept);
		}

		[Fact]
		public void The_measurements_counts_read_in_fusha()
		{
			Assert.Equal("جنين واحد", CrossBuy.BL.Platform.Ai.PageSay.Ar(1, RadiologyPage.Fetuses));
			Assert.Equal("جنينان", CrossBuy.BL.Platform.Ai.PageSay.Ar(2, RadiologyPage.Fetuses));
			Assert.Equal("3 أجنة", CrossBuy.BL.Platform.Ai.PageSay.Ar(3, RadiologyPage.Fetuses));
			Assert.Equal("تقريران", CrossBuy.BL.Platform.Ai.PageSay.Ar(2, RadiologyPage.MeasureReports));
			Assert.Equal("3 تقارير", CrossBuy.BL.Platform.Ai.PageSay.Ar(3, RadiologyPage.MeasureReports));
			Assert.Equal("11 تقريرًا", CrossBuy.BL.Platform.Ai.PageSay.Ar(11, RadiologyPage.MeasureReports));
		}

		// p119a2 (live 2026-12-25): the fetus line and the machine's name were not isolated, so an Arabic answer wrapped
		// «BPD 92.4 mm، … GA 38+1» out of order. The answer isolates them; the report's own text stays plain.
		[Fact]
		public void A_fetus_line_and_a_machines_name_are_isolated_inside_an_answer()
		{
			Assert.Equal("الجنين \u20661\u2069: \u2066BPD 92.4 mm، GA 38+1\u2069", RadiologyPage.MeasureLine("الجنين 1: BPD 92.4 mm، GA 38+1"));
			Assert.Equal("Fetus \u2066A\u2069: \u2066BPD 90.0 mm\u2069", RadiologyPage.MeasureLine("Fetus A: BPD 90.0 mm"));
			Assert.Equal("Fetus \u2066Twin A\u2069: \u2066FL 70.0 mm\u2069", RadiologyPage.MeasureLine("Fetus Twin A: FL 70.0 mm"));
			Assert.Equal("no measures", RadiologyPage.MeasureLine("no measures"));
			Assert.Equal("\u2066CT-ROOM-1\u2069", RadiologyPage.Isolated("CT-ROOM-1"));
			var src = System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "CrossBuy", "BL", "Platform", "Ai", "Pages", "RadiologyPage.cs")).Replace("\r\n", "\n");
			int a = src.IndexOf("private async Task<PageAnswer> MeasureAsync(", StringComparison.Ordinal);
			var body = src[a..src.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal)];
			Assert.Contains("facts.Add(\"• \" + MeasureLine(line));", body);
			Assert.Contains("Isolated(k.CallingAe)", body);
			Assert.Contains("Isolated(x.CallingAe)", body);
			Assert.DoesNotContain("+ x.CallingAe +", body);
			Assert.DoesNotContain("\"• \" + k.CallingAe", body);
		}

		static string Root()
		{
			var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root");
		}
	}
}
