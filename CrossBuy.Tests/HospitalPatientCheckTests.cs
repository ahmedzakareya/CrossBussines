using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// p124c: a device result naming a patient (PID-3) other than the order's patient files nothing, whichever way it
	// came (ORU^R01 on HTTPS, MLLP or pasted; a specimen of an OUL^R22), and the refusal is a row the laboratory sees
	// on the analyser screen, never applied again. And the specimen trail shows the tests an analyser refused in red,
	// «did not accept» when it refused every test it was sent.
	// ==========================================================================================
	public class HospitalPatientCheckTests
	{
		private static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy", "sql"))) return d.FullName;
			throw new InvalidOperationException("the repository root was not found");
		}
		private static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");

		[Fact]
		public void An_ORU_carries_the_patient_it_names_in_every_repetition()
		{
			var (m, why) = HospitalHl7.ParseOru("MSH|^~\\&|XN-SIM||||||ORU^R01|C1|P|2.5\rPID|1||X-1^^^OTHER^PI~MRN-100027^^^H^MR||Name^A\rOBR|1|LAB-000019\rOBX|1|NM|A1C-X||5.4|%|||||F\r");
			Assert.Null(why);
			Assert.Equal(new[] { "X-1", "MRN-100027" }, m!.PatientIds);
			Assert.False(HospitalHl7.PatientDiffers(m.PatientIds, "MRN-100027"));
			Assert.True(HospitalHl7.PatientDiffers(m.PatientIds, "MRN-100031"));
			// no PID (an ASTM or POCT result turned into HL7 has none): judged by the accession alone, as before
			var (n, _) = HospitalHl7.ParseOru("MSH|^~\\&|XN-SIM||||||ORU^R01|C1|P|2.5\rOBR|1|LAB-000019\rOBX|1|NM|A1C-X||5.4|%|||||F\r");
			Assert.Empty(n!.PatientIds!);
			Assert.False(HospitalHl7.PatientDiffers(n.PatientIds, "MRN-100031"));
			foreach (var f in new[] { "HospitalAstm.cs", "HospitalPoct.cs" })
				Assert.DoesNotContain("PID|", Src("BL", "Hospital", f), StringComparison.Ordinal);
		}

		[Fact]
		public void The_receive_path_refuses_another_patient_before_anything_is_filed()
		{
			var svc = Src("BL", "Hospital", "HospitalLabDeviceService.cs");
			int a = svc.IndexOf("public async Task<HospitalResult> ReceiveAsync(", StringComparison.Ordinal);
			var body = svc[a..svc.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal)];
			Assert.Contains("var ids = patientIds ?? msg.PatientIds;", body, StringComparison.Ordinal);
			Assert.Contains("_db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && p.ID == order.PatientId)", body, StringComparison.Ordinal);
			int none = body.IndexOf("string? refuse = order == null ? \"No order has this accession number\"", StringComparison.Ordinal);
			int who = body.IndexOf(": HospitalHl7.PatientDiffers(ids, mrn, former) ? HospitalHl7.PatientMismatch", StringComparison.Ordinal);
			int saved = body.IndexOf("if (refuse != null) { Done(HospitalDeviceMessageStatus.Refused, 0, refuse); await _db.SaveChangesAsync(ct); return HospitalResult.Success(row.ID); }", StringComparison.Ordinal);
			int filed = body.IndexOf("values[a!.ID] = o.Value; applied++;", StringComparison.Ordinal);
			Assert.True(none > 0 && who > none && saved > who && filed > saved, "the patient is checked with the order, the refusal saved as its row, before any result is read");
			// the refusal's code in the OUL answer: 204, as an unknown order
			Assert.StartsWith("204^", HospitalHl7.ErrCode(HospitalHl7.PatientMismatch), StringComparison.Ordinal);
			Assert.Equal("AR", HospitalInterfaceRules.AckCode(CrossBuy.Models.Context.Hospital.HospitalDeviceMessageStatus.Refused));
		}

		[Fact]
		public void No_patient_named_means_no_check_and_one_matching_number_is_enough()
		{
			// (a) PID-3 empty, or its first component empty, or no PID at all: the message files as it did before p124c
			foreach (var pid in new[] { "PID|1||\r", "PID|1||^^^H^MR\r", "PID|1\r", "" })
			{
				var (m, why) = HospitalHl7.ParseOru("MSH|^~\\&|XN-SIM||||||ORU^R01|C1|P|2.5\r" + pid + "OBR|1|LAB-000019\rOBX|1|NM|A1C-X||5.4|%|||||F\r");
				Assert.Null(why);
				Assert.Empty(m!.PatientIds!);
				Assert.False(HospitalHl7.PatientDiffers(m.PatientIds, "MRN-100027"), "no patient named: no check (" + pid + ")");
			}
			Assert.False(HospitalHl7.PatientDiffers(null, "MRN-100027"));
			// (c) any one repetition naming the order's patient is enough, in any case
			Assert.False(HospitalHl7.PatientDiffers(new[] { "X-1", "Y-2", "mrn-100027" }, "MRN-100027"));
			Assert.True(HospitalHl7.PatientDiffers(new[] { "X-1", "Y-2" }, "MRN-100027"));
		}

		[Fact]
		public void A_number_merged_into_the_orders_patient_is_the_same_person()
		{
			// (b) a message with the merged-away file's number, its order now on the survivor: accepted through the merge
			// record (HospitalPatientMerge.MergedMrn), through merges of merges; another patient's number still refused
			Assert.False(HospitalHl7.PatientDiffers(new[] { "MRN-100040" }, "MRN-100027", new[] { "MRN-100040" }));
			Assert.False(HospitalHl7.PatientDiffers(new[] { "MRN-100041" }, "MRN-100027", new[] { "MRN-100040", "mrn-100041" }));
			Assert.True(HospitalHl7.PatientDiffers(new[] { "MRN-100031" }, "MRN-100027", new[] { "MRN-100040" }));
			var svc = Src("BL", "Hospital", "HospitalLabDeviceService.cs");
			int a = svc.IndexOf("private async Task<IReadOnlyList<string>> FormerMrnsAsync(", StringComparison.Ordinal);
			var body = svc[a..svc.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal)];
			Assert.Contains("m.CompanyId == companyId && frontier.Contains(m.SurvivorPatientId)", body, StringComparison.Ordinal);   // this company's merges only
			Assert.Contains("for (int step = 0; step < 5 && frontier.Count > 0; step++)", body, StringComparison.Ordinal);
			Assert.Contains("frontier = rows.Select(x => x.MergedPatientId).Where(seen.Add).ToList();", body, StringComparison.Ordinal);   // a loop in the records ends
			// looked up only when the numbers differ: a matching message costs no extra read
			Assert.Contains("var former = order != null && HospitalHl7.PatientDiffers(ids, mrn) ? await FormerMrnsAsync(ctx.CompanyId, order.PatientId, ct) : null;", svc, StringComparison.Ordinal);
		}

		[Fact]
		public void A_mismatch_is_written_once_by_the_one_receive_path()
		{
			// (c) the OUL path writes no device message of its own: one ReceiveAsync per specimen, which saves one row
			var l = Src("BL", "Hospital", "HospitalMllpListener.cs");
			int a = l.IndexOf("public static async Task<string> OulAsync(", StringComparison.Ordinal);
			var oul = l[a..l.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal)];
			Assert.Single(Regex.Matches(oul, @"\.ReceiveAsync\("));
			Assert.DoesNotContain("new HospitalDeviceMessage", oul, StringComparison.Ordinal);
			Assert.DoesNotContain("SaveChanges", oul, StringComparison.Ordinal);
			// and the receive path's refusal: one Done, saved, returned at once
			var svc = Src("BL", "Hospital", "HospitalLabDeviceService.cs");
			Assert.Single(Regex.Matches(svc, Regex.Escape("if (refuse != null) { Done(HospitalDeviceMessageStatus.Refused, 0, refuse); await _db.SaveChangesAsync(ct); return HospitalResult.Success(row.ID); }")));
		}

		[Fact]
		public void A_patient_mismatch_is_never_applied_again()
		{
			var svc = Src("BL", "Hospital", "HospitalLabDeviceService.cs");
			int a = svc.IndexOf("public async Task<HospitalResult> ApplyAgainAsync(", StringComparison.Ordinal);
			var body = svc[a..svc.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal)];
			int guard = body.IndexOf("if (m.Detail == HospitalHl7.PatientMismatch) return HospitalResult.Fail(HospitalHl7.PatientMismatch);", StringComparison.Ordinal);
			int again = body.IndexOf("return await ReceiveAsync(ctx, m.Raw, employeeId, nowUtc, ct, again: true);", StringComparison.Ordinal);
			Assert.True(guard > 0 && again > guard, "an OUL specimen's stored message has no PID: applied again it would file on whatever order the accession names");
			Assert.Contains("@if (m.Status is HospitalDeviceMessageStatus.Partial or HospitalDeviceMessageStatus.Refused && m.Detail != HospitalHl7.PatientMismatch) {<button", Src("Views", "Hospital", "LabDevices.cshtml"), StringComparison.Ordinal);
		}

		[Fact]
		public void The_trail_names_the_tests_an_analyser_refused()
		{
			Assert.Equal(new[] { "EAG^X", "A1C-X" }, HospitalHl7.RefusedCodes("Refused by the analyser: EAG^X (test not on this analyser); A1C-X (unable to accept)"));
			Assert.Empty(HospitalHl7.RefusedCodes("The analyser took the order"));
			Assert.Empty(HospitalHl7.RefusedCodes(null));
			// the line the listener writes is the one read back
			var orl = new HospitalHl7.HospitalOrl("AE", "D-3", new[] { ("A1C-X", "test not on this analyser (x)") });
			Assert.Equal(new[] { "A1C-X" }, HospitalHl7.RefusedCodes(HospitalHl7.OrlLine(orl)));
			// every test sent refused: not accepted; some: accepted, the refused ones named
			var all = new HospitalAstmAsk(DateTime.UtcNow, "TEST", new[] { "A1C-X" }, Array.Empty<string>(), null, false, true, new[] { "a1c-x" });
			var some = all with { Sent = new[] { "A1C-X", "EAG" } };
			Assert.True(all.NotAccepted); Assert.False(some.NotAccepted);
			Assert.False((all with { Refused = null }).NotAccepted);
			var v = Src("Views", "Hospital", "LabOrder.cshtml");
			Assert.Contains("a.NotAccepted ? T[\"The analyser {0} did not accept the order\", a.Interface]", v, StringComparison.Ordinal);
			Assert.Contains("!a.Lost && !a.NotAccepted ? \"bg-light-primary\" : \"bg-light-danger\"", v, StringComparison.Ordinal);
			Assert.Contains("<span class=\"text-danger fw-semibold fs-7 d-block\" data-analyser-refused>@T[\"Refused by the analyser\"]: <bdi class=\"hp-num\" dir=\"ltr\">@string.Join(\", \", a.Refused)</bdi></span>", v, StringComparison.Ordinal);
		}

		[Fact]
		public void The_new_words_are_in_every_language_in_Fusha_with_Latin_digits()
		{
			var keys = new[] { "The patient does not match the order", "The analyser {0} did not accept the order", "Refused by the analyser" };
			foreach (var lang in new[] { "", ".ar", ".en", ".fr" })
			{
				var x = Src("Resources", "HospitalResources" + lang + ".resx");
				foreach (var k in keys)
					Assert.Single(Regex.Matches(x, "<data name=\"" + Regex.Escape(k) + "\"", RegexOptions.IgnoreCase));
			}
			var ar = Src("Resources", "HospitalResources.ar.resx");
			Assert.Contains("<data name=\"The analyser {0} did not accept the order\" xml:space=\"preserve\"><value>لم يقبله المحلل \u2068{0}\u2069</value></data>", ar, StringComparison.Ordinal);
			Assert.Contains("<data name=\"The patient does not match the order\" xml:space=\"preserve\"><value>المريض لا يطابق صاحب الطلب</value></data>", ar, StringComparison.Ordinal);
			Assert.Equal(HospitalHl7.PatientMismatch, keys[0]);   // the analyser screen translates the stored reason by this key
		}

		[Fact]
		public void The_analyser_screen_asks_before_it_files_a_message()
		{
			// p124d: «Receive» and «Apply again» both file results, so each asks first in the themed confirm; an empty box is refused under it
			var ld = Src("Views", "Hospital", "LabDevices.cshtml");
			int send = ld.IndexOf("if (t.hasAttribute('data-dv-send'))", StringComparison.Ordinal), again = ld.IndexOf("if (t.hasAttribute('data-dv-again'))", StringComparison.Ordinal);
			Assert.True(send > 0 && again > send);
			var s = ld[send..again]; var a = ld[again..ld.IndexOf("if (t.hasAttribute('data-dv-map'))", again, StringComparison.Ordinal)];
			Assert.True(s.IndexOf("cbFieldError.firstEmpty(body)", StringComparison.Ordinal) is var e and > 0 && s.IndexOf("cbConfirm(W.recvAsk)", StringComparison.Ordinal) is var c and > 0 && e < c && c < s.IndexOf("post(", StringComparison.Ordinal));
			Assert.True(a.IndexOf("cbConfirm(W.againAsk", StringComparison.Ordinal) is var c2 and > 0 && c2 < a.IndexOf("post(", StringComparison.Ordinal));
			Assert.Contains("name=\"raw\" data-dv-raw data-cb-need=", ld, StringComparison.Ordinal);
		}

		[Fact]
		public void Every_visible_file_input_is_the_one_shared_picker()
		{
			// p124f/f2, shared in p127: no screen shows the browser's own «Choose File / No file chosen» (it ignores the
			// screen's language); each uses Views/Shared/_FilePick: a themed button, the file's name, the native input hidden.
			// Emptying the input goes through cbFilePick.clear, or the old file name would stay on screen. A required picker
			// refuses the submit itself, in red under it (a hidden input cannot use the browser's required).
			var input = new Regex("<input[^>]*type=\"file\"[^>]*>");
			foreach (var v in new[] { "Hospital/LabDevices", "Hospital/DeviceVitals", "Hospital/ClaimBatch", "Hospital/DentalOrthoPhotos", "Hospital/_SnomedImport",
				"Admin/ApplicationDetail", "Admin/AttendanceImport", "Admin/BankDetails", "Admin/HrDocuments", "Admin/_HrDocGallery", "Crm/PortalUsers", "People/Leaves", "Project/DailySiteReports" })
			{
				var s = Src(new[] { "Views" }.Concat((v + ".cshtml").Split('/')).ToArray());
				Assert.Empty(input.Matches(s).Where(m => !m.Value.Contains("class=\"d-none\"", StringComparison.Ordinal)).Select(m => v + ": " + m.Value));
				Assert.Contains("<partial name=\"_FilePick\" model=\"@(new FilePick(", s, StringComparison.Ordinal);
				Assert.DoesNotMatch(new Regex("-file\\]'\\)\\.value = ''|\\[name=file\\]'\\)\\.value = ''"), s);
			}
			Assert.Equal(2, Regex.Matches(Src("Views", "Hospital", "ClaimBatch.cshtml"), "<partial name=\"_FilePick\"").Count);
			Assert.Equal(2, Regex.Matches(Src("Views", "Admin", "HrDocuments.cshtml"), "<partial name=\"_FilePick\"").Count);
			// one picker: the hospital's own copy is gone, and nothing points at it or at its old name
			Assert.False(File.Exists(Path.Combine(Root(), "CrossBuy", "Views", "Hospital", "_FilePick.cshtml")));
			Assert.False(File.Exists(Path.Combine(Root(), "CrossBuy", "wwwroot", "js", "hospital", "hospital-file-pick.js")));
			var stale = Directory.EnumerateFiles(Path.Combine(Root(), "CrossBuy", "Views"), "*.cshtml", SearchOption.AllDirectories)
				.Concat(Directory.EnumerateFiles(Path.Combine(Root(), "CrossBuy", "wwwroot", "js"), "*.js", SearchOption.AllDirectories))
				.Where(f => { var t = File.ReadAllText(f); return t.Contains("hospital-file-pick", StringComparison.Ordinal) || t.Contains("hpFilePick", StringComparison.Ordinal); })
				.Select(f => Path.GetRelativePath(Root(), f)).ToList();
			Assert.Empty(stale);
			var pick = Src("Views", "Shared", "_FilePick.cshtml");
			Assert.Contains("@model CrossBuy.Models.FilePick", pick, StringComparison.Ordinal);
			Assert.Contains("class=\"d-none\" accept=\"@Model.Accept\"", pick, StringComparison.Ordinal);
			Assert.Contains("@T[\"Choose a file\"]", pick, StringComparison.Ordinal);
			Assert.Contains("data-none=\"@T[\"No file chosen\"]\"", pick, StringComparison.Ordinal);
			Assert.Contains("data-need=\"@T[\"Choose a file first\"]\"", pick, StringComparison.Ordinal);
			// a template with {0} is taken as plain text, never through the html indexer (it formats {0} with no argument and
			// throws while the page is written: 43224736 broke every picker screen this way)
			Assert.Contains("data-many=\"@T.GetString(\"{0} files chosen\").Value\"", pick, StringComparison.Ordinal);
			// and no view anywhere writes a {0} key through a localizer indexer with no argument (T, Localizer, SR, ...):
			// it goes through GetString(...), a formatted call T["…", arg], or .Value (the plain template)
			var unformatted = new Regex(@"@\(?[A-Za-z]+\[""[^""]*\{\d+\}[^""]*""\](?!\.Value)");
			var views = Path.Combine(Root(), "CrossBuy", "Views");
			Assert.Empty(Directory.EnumerateFiles(views, "*.cshtml", SearchOption.AllDirectories)
				.SelectMany(f => File.ReadAllLines(f).Select((l, i) => (f, l, i)))
				.Where(x => unformatted.IsMatch(x.l))
				.Select(x => Path.GetRelativePath(views, x.f) + ":" + (x.i + 1) + " " + unformatted.Match(x.l).Value));
			Assert.Contains("<script src=\"~/js/file-pick.js\" asp-append-version=\"true\"", pick, StringComparison.Ordinal);
			Assert.True(pick.IndexOf("@if (!Context.Items.ContainsKey(\"cb-file-pick\"))", StringComparison.Ordinal) is var once and > 0 && once < pick.IndexOf("<script src=", StringComparison.Ordinal));   // one tag per page
			Assert.Contains("@inject Microsoft.AspNetCore.Mvc.Localization.IHtmlLocalizer<CrossBuy.SharedResources> T", pick, StringComparison.Ordinal);   // not IViewLocalizer
			var js = Src("wwwroot", "js", "file-pick.js");
			Assert.Contains("if (window.cbFilePick) return;", js, StringComparison.Ordinal);
			Assert.Contains("clear: function (input) { if (!input) return; input.value = ''; sync(input); }", js, StringComparison.Ordinal);
			Assert.Contains("e.preventDefault(); e.stopImmediatePropagation();", js, StringComparison.Ordinal);   // a required picker with no file stops the submit
			Assert.Contains("cbFilePick.clear(iEl.querySelector('[name=file]'))", Src("wwwroot", "js", "hospital", "snomed-import.js"), StringComparison.Ordinal);
			Assert.Contains("certPick.toggleAttribute('data-file-pick-required', need)", Src("Views", "People", "Leaves.cshtml"), StringComparison.Ordinal);
			foreach (var (f, none, need) in new[] { ("SharedResources.resx", "No file chosen", "Choose a file first"), ("SharedResources.en.resx", "No file chosen", "Choose a file first"),
				("SharedResources.ar.resx", "لم يُختر ملف", "اختر ملفًا أولًا"), ("SharedResources.fr.resx", "Aucun fichier choisi", "Choisissez d'abord un fichier") })
			{
				var r = Src("Resources", f);
				Assert.Contains("<data name=\"Choose a file\" xml:space=\"preserve\">", r, StringComparison.Ordinal);
				Assert.Contains("<data name=\"No file chosen\" xml:space=\"preserve\">\n    <value>" + none + "</value>", r, StringComparison.Ordinal);
				Assert.Contains("<data name=\"Choose a file first\" xml:space=\"preserve\">\n    <value>" + need + "</value>", r, StringComparison.Ordinal);
				Assert.Contains("<data name=\"{0} files chosen\" xml:space=\"preserve\">", r, StringComparison.Ordinal);
			}
		}

		[Fact]
		public void A_code_search_that_finds_nothing_says_so_with_the_words_encoded()
		{
			// p124f: «Linked codes» searched with no match says «No linked code matches …», not «No code linked yet.». The
			// words searched are an argument of the HTML localizer, which encodes them; never Html.Raw.
			var ld = Src("Views", "Hospital", "LabDevices.cshtml");
			Assert.Contains("@inject Microsoft.AspNetCore.Mvc.Localization.IHtmlLocalizer<CrossBuy.HospitalResources> T", ld, StringComparison.Ordinal);
			Assert.Contains("@if (maps.Count == 0 && !string.IsNullOrWhiteSpace(mq))", ld, StringComparison.Ordinal);
			Assert.Contains("@T[\"No linked code matches {0}.\", mq.Trim()]", ld, StringComparison.Ordinal);
			Assert.DoesNotMatch(new Regex("Html\\.Raw\\([^)]*\\bmq\\b"), ld);
			Assert.True(ld.IndexOf("No linked code matches", StringComparison.Ordinal) < ld.IndexOf("else if (maps.Count == 0)", StringComparison.Ordinal));
			Assert.Contains("<data name=\"No linked code matches {0}.\" xml:space=\"preserve\"><value>لا رمز مربوط يطابق \u2068{0}\u2069.</value></data>", Src("Resources", "HospitalResources.ar.resx"), StringComparison.Ordinal);
			foreach (var f in new[] { "HospitalResources.resx", "HospitalResources.en.resx", "HospitalResources.fr.resx" })
				Assert.Contains("<data name=\"No linked code matches {0}.\" xml:space=\"preserve\">", Src("Resources", f), StringComparison.Ordinal);
		}
	}
}
