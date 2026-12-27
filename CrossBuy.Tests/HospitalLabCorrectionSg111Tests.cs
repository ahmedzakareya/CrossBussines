using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// sg111 — the corrected lab report. A verified result was locked for good: LAB-000057's troponin went in as 6 (meant in
	// another unit), was verified critical, and the only way to say so was a comment that contradicted it. A lab verifier now
	// corrects a verified value with a reason; the old value, its flag and its verifier stay beside the new one; the record,
	// the patient file, the consultation and the portal say «corrected»; the ordering doctor is told again. The doctor's
	// acknowledgement takes an optional note, and its refusal is red under its field, never a toast. DATABASE-FREE.
	// ==========================================================================================
	public class HospitalLabCorrectionSg111Tests
	{
		static string Root => TestSourceRoot.Find();
		static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root, "CrossBuy" }.Concat(p).ToArray()));
		static string Slice => HospitalSliceParity.Slice("hospital_lab_corrected_report.sql");
		static string Service => Src("BL", "Hospital", "HospitalLabService.cs");
		static string Alerts => Src("BL", "Hospital", "HospitalLabAlertService.cs");
		static string Controller => Src("Controllers", "HospitalController.Lab.cs");
		static string Order => Src("Views", "Hospital", "LabOrder.cshtml");
		static string Overlay => Src("Views", "Shared", "_LabCriticalAlerts.cshtml");

		static string Body(string text, string head)
		{
			int a = text.IndexOf(head, StringComparison.Ordinal);
			Assert.True(a >= 0, head + " not found");
			int b = text.IndexOf("\n\t\t}", a, StringComparison.Ordinal);
			return text[a..b];
		}

		[Fact]
		public void The_corrections_table_matches_its_slice()
		{
			var model = HospitalSliceParity.Model(HospitalLabModel.Configure);
			var s = Slice;
			HospitalSliceParity.NamesItsTable(model, s, typeof(HospitalLabCorrection), "HospitalLabCorrections");
			HospitalSliceParity.ColumnsMatch(model, s, typeof(HospitalLabCorrection), "HospitalLabCorrections");
			Assert.Equal(new[] { "HospitalLabOrders" }, HospitalSliceParity.CheckedPrerequisites(s));
			// the columns the order and the alert gain, as the model reads them
			Assert.Contains("ALTER TABLE dbo.HospitalLabOrders ADD CorrectedAt datetime2 NULL;", s);
			Assert.Contains("ALTER TABLE dbo.HospitalLabOrders ADD CorrectedByEmployeeId int NULL;", s);
			Assert.Contains("ALTER TABLE dbo.HospitalLabCriticalAlerts ADD AckNote nvarchar(400) NULL;", s);
			var o = model.FindEntityType(typeof(HospitalLabOrder))!;
			Assert.Equal(typeof(DateTime?), o.FindProperty(nameof(HospitalLabOrder.CorrectedAt))!.ClrType);
			Assert.Equal(typeof(int?), o.FindProperty(nameof(HospitalLabOrder.CorrectedByEmployeeId))!.ClrType);
			Assert.Equal(HospitalLabAlertService.AckNoteMax, model.FindEntityType(typeof(HospitalLabCriticalAlert))!.FindProperty(nameof(HospitalLabCriticalAlert.AckNote))!.GetMaxLength());
			Assert.Equal(HospitalLabService.CorrectionReasonMax, model.FindEntityType(typeof(HospitalLabCorrection))!.FindProperty(nameof(HospitalLabCorrection.Reason))!.GetMaxLength());
			Assert.Contains("Reason                  nvarchar(400)  NOT NULL,", s);
		}

		[Fact]
		public void The_alert_reason_check_gains_Corrected_and_keeps_the_others()
		{
			Assert.Equal("Corrected", HospitalLabAlertReason.Corrected);
			Assert.True(HospitalLabAlertReason.Corrected.Length <= 12);   // Reason is nvarchar(12)
			Assert.Contains("CHECK (Reason IN ('Ordering','Chosen','Escalation','Corrected'))", Slice);
			Assert.Contains("ALTER TABLE dbo.HospitalLabCriticalAlerts WITH CHECK ADD CONSTRAINT CK_HospitalLabCriticalAlerts_Reason", Slice);
			// the flags the corrections keep are the result's own five
			foreach (var f in new[] { HospitalLabFlag.Normal, HospitalLabFlag.Low, HospitalLabFlag.High, HospitalLabFlag.CriticalLow, HospitalLabFlag.CriticalHigh })
				Assert.Contains("'" + f + "'", Slice);
			Assert.Contains("CHECK (LEN(LTRIM(Reason)) > 0)", Slice);
		}

		[Fact]
		public void Correcting_is_a_lab_verify_right_on_a_verified_result_with_a_reason()
		{
			var c = Body(Service, "public async Task<HospitalResult> CorrectAsync(");
			Assert.Contains("LoadAsync(ctx, id, HospitalActions.LabVerify, ct)", c);
			Assert.Contains("if (o!.Status != HospitalLabStatus.Verified) return HospitalResult.Fail(", c);
			Assert.Contains("return HospitalResult.FailAt(\"reason\", \"Write why the result is corrected\");", c);
			Assert.Contains("HospitalResult.FailAt(\"reason\", \"The reason is at most {0} characters\", CorrectionReasonMax)", c);
			Assert.Contains("\"Change at least one value to correct the result\"", c);
			Assert.Contains("IsCultureAsync", c);
			// the old value, its flag and who verified it are kept; the corrector is stamped
			foreach (var x in new[] { "OldValue = c.Row.Value", "OldTextValue = c.Row.TextValue", "OldFlag = c.Row.Flag", "OldVerifiedAt = oldAt", "OldVerifiedByEmployeeId = oldBy",
				"CorrectedAt = nowUtc, CorrectedByEmployeeId = employeeId", "o.CorrectedAt = nowUtc; o.CorrectedByEmployeeId = employeeId;" })
				Assert.Contains(x, c);
			// the flag is computed as at entry (the patient's own range, the critical limits), and the critical flag follows it
			Assert.Contains("HospitalLabAutoRules.Limits(a, ranges.Where(r => r.AnalyteId == a.ID), pat?.Sex, ageDays)", c);
			Assert.Contains("Flag(num, lim.RefLow, lim.RefHigh, lim.CriticalLow, lim.CriticalHigh)", c);
			Assert.Contains("o.IsCritical = true; o.CriticalAcknowledgedAt = null;", c);
			Assert.Contains("else if (!critical) o.IsCritical = false;", c);
			Assert.Equal("cv-12", HospitalLabService.CorrectionField(12));
		}

		[Fact]
		public void The_endpoint_needs_lab_verify_and_tells_the_ordering_doctor()
		{
			var c = Controller;
			var m = Regex.Match(c, @"\[HttpPost\(""Lab/\{id:int\}/Correct""\), ValidateAntiForgeryToken, HospitalPerm\(HospitalActions\.LabVerify\)\]\s*\[HospitalRecord\(HospitalRecordKind\.LabOrder, ""id""\)\]\s*public async Task<IActionResult> LabCorrect\(");
			Assert.True(m.Success, "LabCorrect is not guarded as a lab-verify step on a lab order");
			var b = Body(c, "public async Task<IActionResult> LabCorrect(");
			Assert.Contains("_lab.CorrectAsync(ctx, id, values, input?.Reason, ctx.EmployeeId, now, ct)", b);
			Assert.Contains("_labAlerts.NotifyCorrectedAsync(ctx, id, ctx.EmployeeId, now, ct)", b);
			var n = Body(Alerts, "public async Task<bool> NotifyCorrectedAsync(");
			Assert.Contains("Reason = HospitalLabAlertReason.Corrected", n);
			Assert.Contains("Level = s.IsCritical ? HospitalLabAlertLevel.Critical : HospitalLabAlertLevel.Abnormal", n);
			Assert.Contains("OrderingDoctorAsync(ctx, s.EncounterId, ct)", n);
		}

		[Fact]
		public void The_acknowledgement_keeps_an_optional_note_and_refuses_under_the_field()
		{
			var a = Body(Alerts, "public async Task<HospitalResult> AcknowledgeAsync(BusinessContext ctx, int id, string? readBack, string? note,");
			Assert.Contains("HospitalResult.FailAt(\"value\", \"The value you typed is not the value sent. Read it again\")", a);
			Assert.Contains("HospitalResult.FailAt(\"note\", \"The note is at most {0} characters\", AckNoteMax)", a);
			Assert.Contains("x.AckNote = ackNote;", a);
			Assert.Contains("public string? Note { get; set; }", Controller);
			Assert.Contains("_labAlerts.AcknowledgeAsync(ctx, id, input?.Value, input?.Note, DateTime.UtcNow, ct)", Controller);
			// the overlay: the note box, the read-back named for its refusal, no toast on a refusal
			var v = Overlay;
			Assert.Contains("name=\"value\" data-cbla-read", v);
			Assert.Contains("name=\"note\" data-cbla-note", v);
			Assert.Contains("note: note ? note.value : null", v);
			Assert.Contains("if (!r.ok) { ack.disabled = false; refused(r); return; }", v);
			Assert.DoesNotContain("toastr.error", v);
			// a corrected result is read on screen like a critical one, never as a toast notice
			Assert.Contains("a.level === 'Critical' || a.reason === 'Corrected'", v);
			Assert.Contains("a.level === 'Abnormal' && a.reason !== 'Corrected'", v);
			Assert.Contains("corrections = (a.Corrections ?? Array.Empty<HospitalLabAlertCorrection>())", Controller);
		}

		[Fact]
		public void The_order_page_corrects_with_a_reason_a_confirm_and_red_refusals()
		{
			var v = Order;
			Assert.Contains("bool canCorrect = locked && canVerify", v);
			Assert.Contains("data-correct-panel", v);
			Assert.Contains("name=\"reason\" data-correct-reason", v);
			Assert.Contains("data-f=\"@HospitalLabService.CorrectionField(l.Analyte.ID)\"", v);
			Assert.Contains("cbConfirm(CW.ask.replace('{0}', RS.test)", v);
			Assert.Contains("post('Correct', { values: values, reason: why })", v);
			Assert.Contains("cbFieldError.refusal(panel, res, { at: save, failed: W.failed })", v);
			// the record: every correction with the old value struck, why, who corrected and who had verified
			Assert.Contains("data-corrections", v);
			Assert.Contains("text-decoration-line-through", v);
			Assert.Contains("T[\"Corrected by {0}\", Who(first.CorrectedByEmployeeId)]", v);
			Assert.Contains("T[\"The earlier value was verified by {0}\", Who(first.OldVerifiedByEmployeeId)]", v);
			Assert.Contains("data-ack-notes", v);
			// the doctor's file and the portal say «corrected» with the old value and the reason
			var h = Src("Views", "Hospital", "_HospitalLabResults.cshtml");
			Assert.Contains("Model.Corrections.GetValueOrDefault(o.ID)", h);
			Assert.Contains("T[\"Before the correction\"]", h);
			var p = Src("Views", "PatientPortal", "Results.cshtml");
			Assert.Contains("r.Corrections.LastOrDefault(c => c.AnalyteId == v.AnalyteId)", p);
			Assert.Contains("@r.Corrections[^1].Reason", p);
			Assert.Contains("Corrections = rel == null ? Array.Empty<HospitalLabCorrection>()", Src("BL", "Hospital", "HospitalPortalRecordsService.cs"));
		}

		[Fact]
		public void Every_new_word_is_in_the_three_languages()
		{
			var keys = new[] { "Only a verified result is corrected; before verifying, change it in the result entry", "Write why the result is corrected",
				"The reason is at most {0} characters", "Change at least one value to correct the result",
				"Corrected. The visit names no doctor with a user to tell: tell the doctor yourself", "Correct the result", "Corrected result", "Corrected (lab)",
				"Corrected by {0}", "The earlier value was verified by {0}", "The doctor's notes on the alert", "Current value", "New value", "Reason for the correction",
				"Save the correction", "Before the correction", "Corrected result — read the new value", "The laboratory corrected a result it had verified",
				"Your note (optional)", "What you did or will do; it is kept on the order.", "The note is at most {0} characters" };
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var x = System.Xml.Linq.XDocument.Parse(Src("Resources", $"HospitalResources.{lang}.resx"));
				var map = x.Root!.Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
				foreach (var k in keys)
				{
					Assert.True(map.ContainsKey(k), $"{lang}: {k}");
					Assert.Equal(Regex.Matches(k, @"\{\d\}").Count, Regex.Matches(map[k], @"\{\d\}").Count);
					if (lang == "ar") Assert.Matches(@"\p{IsArabic}", map[k]);
				}
			}
		}
	}
}
