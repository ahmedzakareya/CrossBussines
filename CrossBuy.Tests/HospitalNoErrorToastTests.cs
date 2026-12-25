using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
	// sg67 — a hospital screen says a refusal, or a send that failed, in red on the page (under its field, under the
	// button, or in the dialog it came from), never in a toast - error or warning - nor a native alert(). A few toasts
	// are NOT refusals and stay; each one is listed below with its reason, and the list may only shrink.
	public class HospitalNoErrorToastTests
	{
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d!.FullName;
		}

		// the kept notices: an outcome or a clinical alert, never a refusal of what was typed
		private static readonly (string File, string Line, string Why)[] Kept =
		{
			("PatientEdit.cshtml", "toastr.warning(ph.error || words.failed)", "the patient is saved; only the photo is missing (HospitalFieldRefusalTests pins it)"),
			("FrontDesk.cshtml", "if (photoOk === false) toastr.warning(W3.photoFail)", "the patient is saved; only the photo is missing"),
			("ControlledRegister.cshtml", "toastr.error(W.gap)", "a count discrepancy was recorded; the page moves to the open counts"),
			("LabQc.cshtml", "(res.status === 'Rejected' ? toastr.error", "the result of a QC run (Westgard), not a refusal"),
			("SpecialtyVisit.cshtml", "toastr.error(@Json.Serialize(T[\"Nobody is on call", "a sticky operational alert: nobody is on call, tell a doctor yourself"),
			("Consult.cshtml", "toast('error', W.allergyHit", "a clinical alert: the patient is allergic to what was entered"),
		};

		[Fact]
		public void No_hospital_screen_raises_a_refusal_toast()
		{
			var rx = new Regex(@"CB\.toast\.(error|warning)|toastr\.(error|warning)|toast\('(error|warning)'|(?<![\w.])alert\(|window\.alert\(");
			var hits = new List<string>();
			foreach (var f in Directory.EnumerateFiles(Path.Combine(Root(), "CrossBuy", "Views", "Hospital"), "*.cshtml", SearchOption.AllDirectories))
			{
				var name = Path.GetFileName(f);
				var n = 0;
				foreach (var line in File.ReadAllLines(f))
					if (rx.IsMatch(line) && !Kept.Any(k => k.File == name && line.Contains(k.Line, StringComparison.Ordinal))) n++;
				if (n > 0) hits.Add($"Hospital/{name}: {n}");
			}
			Assert.True(hits.Count == 0, "A hospital screen raises a refusal toast or a native alert; say it in red on the page instead:\n" + string.Join("\n", hits));
		}

		[Fact]
		public void Every_kept_notice_still_exists_so_the_list_only_shrinks()
		{
			foreach (var k in Kept)
				Assert.True(File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Hospital", k.File)).Contains(k.Line, StringComparison.Ordinal),
					$"{k.File}: the kept notice is gone; remove it from Kept ({k.Why})");
		}

		[Fact]
		public void A_registered_patient_whose_emergency_visit_failed_is_linked_by_his_own_id()
		{
			var v = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Hospital", "Unidentified.cshtml"));
			Assert.Contains("var rec = @Json.Serialize(Url.Content(\"~/Hospital/Patient/\")) + res.id;", v);
			Assert.Contains("rs.disabled = true;", v);
			Assert.Contains("a.href = rec;", v);
		}

		[Fact]
		public void A_root_canal_record_that_cannot_load_is_said_in_its_dialog()
		{
			// sg68: the general line exists only after a successful draw, so a failed first load reset the body to it; a network
			// failure was never caught at all
			var v = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Hospital", "DentalChart.cshtml"));
			Assert.Contains(".then(function (d) { if (!d.ok) { rcFailed(d); return; } rcDraw(d); rcRestore(kept); })", v);
			Assert.Contains(".catch(function () { rcFailed(); });", v);
			// sg70: in load words of its own (the server's refusal when it gave one), never "the change could not be saved"
			Assert.Contains("function rcFailed(d) { rcM.querySelector('[data-rc-body]').innerHTML = '<div class=\"text-danger fs-7 mb-4 d-none\" data-rc-err=\"general\"></div>'; rcShow('general', (d && d.error) || W.loadFailed); }", v);
			Assert.Contains("loadFailed: @Json.Serialize(T[\"The root canal record could not be loaded\"].Value)", v);
			foreach (var l in new[] { "", ".en", ".ar", ".fr" })
				Assert.Contains("<data name=\"The root canal record could not be loaded\"", File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Resources", "HospitalResources" + l + ".resx")));
		}

		[Fact]
		public void The_file_manager_name_refusal_is_red_and_the_hold_reason_has_its_own_words()
		{
			var fm = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "FileManager", "Index.cshtml"));
			Assert.Contains("validationMessage: 'bg-light-danger text-danger fw-semibold'", fm);
			var chat = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Chat", "Settings.cshtml"));
			Assert.Contains("why = Localizer[\"Write the reason for the hold\"].Value", chat);
			Assert.Contains("{ error: G.why }, { at: $('holdWhy') }", chat);
			var ar = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Resources", "Views", "Chat", "Settings.ar.resx"));
			Assert.Contains("<data name=\"Write the reason for the hold\" xml:space=\"preserve\">", ar);
		}
	}
}
