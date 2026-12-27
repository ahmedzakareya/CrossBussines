using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL — the toast-to-red programme (Primary 2026-12-25): a refusal from the server is shown in red under the
	// field it is about (window.cbFieldError.refusal, crossbuy-field-errors.js - the system's one field-error helper, loaded by the hospital layout), or inside the
	// open dialog for a cbPrompt that saves (its save option) - never as a toast. The views that still toast a refusal
	// are listed below; the list only shrinks: a view that stops toasting must leave it, and no view may join it.
	// The eight views of the remote-exam tab are on it until that tab's own batch removes them.
	// ==========================================================================================
	public class HospitalFieldRefusalTests
	{
		private static readonly Regex Toasted = new(@"toastr\.error\(\s*\w+\.(?:error|message)\b|toast\(\s*['""]error['""]\s*,\s*\w+\.(?:error|message)\b", RegexOptions.Compiled);

		/// The views that still show a server refusal as a toast. Remove a name when its view is fixed; never add one.
		public static readonly string[] StillToasting =
		{
			// empty: every hospital view writes a refusal in red under its field or button; a new refusal toast fails the guard
		};

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root");
		}
		private static string Views => Path.Combine(Root(), "CrossBuy", "Views", "Hospital");

		[Fact]
		public void No_new_hospital_view_shows_a_refusal_as_a_toast_and_the_list_only_shrinks()
		{
			var toasting = Directory.GetFiles(Views, "*.cshtml").Where(f => Toasted.IsMatch(File.ReadAllText(f)))
				.Select(f => Path.GetFileNameWithoutExtension(f)).OrderBy(x => x, StringComparer.Ordinal).ToList();
			Assert.Empty(toasting.Except(StillToasting));                    // a new toast: show it under its field instead
			Assert.Empty(StillToasting.Except(toasting));                    // fixed: take it off the list
			Assert.Equal(StillToasting.Length, StillToasting.Distinct().Count());
		}

		[Fact]
		public void The_first_batch_shows_its_refusals_under_their_fields()
		{
			foreach (var v in new[] { "Quality", "Incidents" }) Assert.DoesNotContain(v, StillToasting);
			var inc = File.ReadAllText(Path.Combine(Views, "Incidents.cshtml"));
			Assert.Contains("cbFieldError.refusal(root, res, { fields: FIELDS", inc);
			foreach (var key in new[] { "'Choose the incident type': 'kind'", "'Write what happened (a sentence at least)': 'description'", "'Write the outcome before closing': 'outcome'" })
				Assert.Contains(key, inc);
			Assert.Contains("save: save", File.ReadAllText(Path.Combine(Views, "Quality.cshtml")));
		}

		[Fact]
		public void The_seventh_batch_closes_the_programme_with_one_helper_everywhere()
		{
			// batch 7, the last: settings, kitchen, staffing, catalogs, theatre blocks, work orders and the rest - the list is empty now
			Assert.Empty(StillToasting);
			foreach (var v in new[] { "Biomed", "Capacity", "CatalogEntry", "CheckinGaps", "ClinicDisruptions", "Clinics", "FhirExchange", "Kitchen", "KitchenSetting", "NoShowRisk", "Outbound", "Practitioner", "Practitioners", "Questionnaires", "Registries", "Room", "SpecialtyCatalog", "StaffRoles", "Staffing", "SupplyUnits", "SupportDesk", "SurveyTake", "Templates", "TheatreBlocks", "WorkOrders", "_SessionKitScript", "_UnitSettings" })
				Assert.Contains("cbFieldError.refusal(", File.ReadAllText(Path.Combine(Views, v + ".cshtml")));
			// RadOrder's own say() now draws through the helper; its item's element stays hidden
			var rad = File.ReadAllText(Path.Combine(Views, "RadOrder.cshtml"));
			Assert.Contains("if (m) cbFieldError.refusal(e.parentElement, { error: m }, { at: e });", rad);
			Assert.DoesNotContain("toast('error'", rad);
			// own checks: a role to grant
			Assert.Contains("refuse(b, { error: W.none })", File.ReadAllText(Path.Combine(Views, "StaffRoles.cshtml")));
			// the helper: a radio or checkbox of a named group anchors at the LAST box of its group (the name escaped);
			// a box with no name is its own group
			var js = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "wwwroot", "Backend-assets", "js", "crossbuy-field-errors.js"));
			Assert.Contains("at.matches('input[type=radio], input[type=checkbox]') && at.name", js);
			Assert.Contains("CSS.escape(at.name)", js);
			Assert.Contains("if (group.length) box = group[group.length - 1];", js);
			Assert.Contains("var base = (box.closest && box.closest('.form-check')) || box;", js);
			// the whole group is outlined in red, never only the box the screen named
			Assert.Contains("var boxes = group && group.length ? Array.prototype.slice.call(group) : [at];", js);
			// a change to any box clears this group only: its boxes' outline and its own line; another field's refusal stays
			Assert.Contains("boxes.forEach(function (b) { b.classList.remove('is-invalid'); b.removeEventListener('input', off); b.removeEventListener('change', off); if (window.jQuery) jQuery(b).off('change', off); });", js);
			Assert.Contains("l.remove();", js);
			Assert.DoesNotContain("var scope = root ||", js);   // never the whole form: that wiped other fields' refusals
		}

		[Fact]
		public void The_sixth_batch_puts_care_and_portal_refusals_under_the_button_or_the_field()
		{
			// batch 6, care and patient-facing: dental, rehabilitation, radiology follow-ups and peer review, recalls, downtime,
			// on-call, dietary, the patient portal's desks, privacy and the break-glass log
			foreach (var v in new[] { "Dental", "DentalImplants", "DentalLab", "DentalOrtho", "DentalOrthoPhotos", "DentalPlan", "DentalRecall", "Rehab", "RehabEpisode", "RadFollowUps", "RadPeerReview", "RadTemplates", "RadiologySetup", "_RadQuality", "Recall", "Recalls", "Downtime", "OnCall", "Dietary", "PortalMessages", "PortalRefills", "PortalRequests", "PortalWaitlist", "PortalSettings", "_HospitalPortalRelease", "Privacy", "BreakGlassLog" })
			{
				Assert.DoesNotContain(v, StillToasting);
				Assert.Contains("cbFieldError.refusal(", File.ReadAllText(Path.Combine(Views, v + ".cshtml")));
			}
			// the screens that drew their own red line now draw it through the one helper
			var dental = File.ReadAllText(Path.Combine(Views, "Dental.cshtml"));
			Assert.DoesNotContain("d.setAttribute('data-dn-err', '')", dental);
			Assert.Contains("typeof r === 'string' ? { error: r } : r", dental);
			var plan = File.ReadAllText(Path.Combine(Views, "DentalPlan.cshtml"));
			Assert.DoesNotContain("d.setAttribute('data-dp-err', '')", plan);
			Assert.Contains("[data-dp-err], [data-cb-field-error]", plan);
			// portal settings: told() puts the refusal under the control that saved
			var portal = File.ReadAllText(Path.Combine(Views, "PortalSettings.cshtml"));
			Assert.Contains("function told(res, at)", portal);
			Assert.Contains("function saveClinic(tr, undo, at)", portal);
			// own checks: a probing depth, a failed QC, a payment amount, an intact pack, a free time, a patient file, a score
			Assert.Contains("refuse(rv('probing'), { error: W.num })", File.ReadAllText(Path.Combine(Views, "DentalImplants.cshtml")));
			Assert.Contains("refuse(um.querySelector('[data-use-intact]'), { error: W.intact })", File.ReadAllText(Path.Combine(Views, "DentalRecall.cshtml")));
			Assert.Contains("refuse(m.querySelector('input[name=pr-score]'), { error: W.pick })", File.ReadAllText(Path.Combine(Views, "RadPeerReview.cshtml")));
		}

		[Fact]
		public void The_fifth_batch_puts_safety_and_money_refusals_under_the_button_or_the_field()
		{
			// batch 5, patient safety then money: appointments, consents, order sets, ER pathways, addenda, intake, rules,
			// surveillance, notifiable, vaccines, break-glass, duplicates, referrals, records, morgue, charity, denials, DRG,
			// billing settings, services, session charges, disposals
			foreach (var v in new[] { "Appointments", "ConsentForms", "OrderSet", "OrderSets", "_ErPathways", "_Addenda", "IntakeReview", "ClinicalRules", "Surveillance", "Notifiable", "PatientVaccines", "Vaccines", "BreakGlassGate", "Duplicates", "Referrals", "Records", "Morgue", "MorgueCase", "Charity", "Denials", "Drg", "BillingSettings", "Services", "_SessionCharge", "Disposals" })
			{
				Assert.DoesNotContain(v, StillToasting);
				Assert.Contains("cbFieldError.refusal(", File.ReadAllText(Path.Combine(Views, v + ".cshtml")));
			}
			// break-glass: a missing or short reason goes under the reason; the danger confirm (the warning itself) stays
			var glass = File.ReadAllText(Path.Combine(Views, "BreakGlassGate.cshtml"));
			Assert.Contains("'Write the emergency that needs this file (at least {0} characters)': 'reason'", glass);
			Assert.Contains("cbConfirm(b.getAttribute('data-ask'), { kind: 'danger' })", glass);
			// duplicates: the merge warning is the danger confirm, still there
			Assert.Contains("{ kind: 'danger' }", File.ReadAllText(Path.Combine(Views, "Duplicates.cshtml")));
			// billing settings: told() puts the refusal under the control that saved
			var billing = File.ReadAllText(Path.Combine(Views, "BillingSettings.cshtml"));
			Assert.Contains("function told(res, at)", billing);
			Assert.Contains("told(res, sel)", billing);
			// own checks: the patient and the time of a booking, the verify box, the surveillance answer, the ER pathway
			var appts = File.ReadAllText(Path.Combine(Views, "Appointments.cshtml"));
			Assert.Contains("refuse(picker, { error: W.choose })", appts);
			Assert.Contains("refuse(b, { error: W.pickTime })", appts);
			Assert.Contains("refuse(document.getElementById('vChecked'), { error: W.verify })", File.ReadAllText(Path.Combine(Views, "IntakeReview.cshtml")));
			// a radio or checkbox sits in its label (.form-check): the line goes under the group, never between a box and its text
			var js = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "wwwroot", "Backend-assets", "js", "crossbuy-field-errors.js"));
			Assert.Contains("var base = (box.closest && box.closest('.form-check')) || box;", js);   // stepped up from the group's last box (batch 7)
		}

		[Fact]
		public void The_fourth_batch_puts_the_clinical_refusals_under_the_button_or_the_field()
		{
			// batch 4, patient safety first: consults, controlled drugs, emergency, restraints, chemotherapy, dialysis, labour, NICU
			foreach (var v in new[] { "Consult", "ControlledRegister", "Emergency", "Restraints", "Results", "DischargeSummary", "ChemoCourse", "ChemoRegimens", "Compounding", "Oncology", "Stewardship", "FormularyRequests", "Dialysis", "DialysisPatient", "DialysisSession", "_DialysisPlanModal", "LabourWard", "Partograph", "Nicu", "Pregnancy", "Antenatal", "Endoscopy", "Pathology", "Cardiology" })
			{
				Assert.DoesNotContain(v, StillToasting);
				var s = File.ReadAllText(Path.Combine(Views, v + ".cshtml"));
				Assert.Contains("cbFieldError.refusal(", s);
				Assert.Contains("refuse(", s.Replace("function refuse(", ""));
			}
			// each script scope has its own refuse(): ChemoRegimens' stock link (WL), Compounding and Nicu (W in a comma declaration)
			Assert.Contains("failed: WL.failed", File.ReadAllText(Path.Combine(Views, "ChemoRegimens.cshtml")));
			Assert.Equal(2, Regex.Matches(File.ReadAllText(Path.Combine(Views, "ChemoRegimens.cshtml")), "function refuse\\(").Count);
			// the screens' own checks: a missing note, an unchosen labour, an unchosen antibiotic, a refused recording
			Assert.Contains("refuse(m.querySelector('[data-fr-note]'), { error: W.needNote })", File.ReadAllText(Path.Combine(Views, "FormularyRequests.cshtml")));
			Assert.Contains("refuse(document.getElementById('startPick'), { error: W.pick })", File.ReadAllText(Path.Combine(Views, "LabourWard.cshtml")));
			Assert.Contains("{ error: W.choose }", File.ReadAllText(Path.Combine(Views, "Stewardship.cshtml")));
			var consult = File.ReadAllText(Path.Combine(Views, "Consult.cshtml"));
			Assert.Contains("refuse(btn, { error: res.code === 'not_available' ? W.off", consult);
			// an allergy hit is a clinical alert, not a refusal. sg110b: it is the red note under the drug, never a pop-up that vanishes
			Assert.DoesNotContain("toast('error', W.allergyHit", consult);
			Assert.Contains("data-rx-allergy", consult);
		}

		[Fact]
		public void The_third_batch_writes_its_refusals_under_the_button_or_the_field()
		{
			// batch 3: the server's refusals and the screens' own checks go in red under the field or the button, never a toast
			foreach (var v in new[] { "Supply", "Patient", "Vital", "PortalAccounts", "SpecialtyVisit", "LabTests", "LabQc", "LabDevices", "DentalChart", "ClinicDisruption", "Catalog", "CanvasSheet", "BloodBank", "Worklist", "Unidentified", "Theatre", "PatientEdit" })
			{
				Assert.DoesNotContain(v, StillToasting);
				Assert.Contains("cbFieldError.refusal(", File.ReadAllText(Path.Combine(Views, v + ".cshtml")));
			}
			// the screens' own checks too: a missing condition, a second father, an empty join, an unchosen patient
			var canvas = File.ReadAllText(Path.Combine(Views, "CanvasSheet.cshtml"));
			Assert.Contains("refuse($('pd_cond'), { error: PT.cond })", canvas);
			Assert.Contains("refuse($('pd_rel'), { error: PT.hasFather })", canvas);
			Assert.Contains("refuse(js, { error: W2.choose })", File.ReadAllText(Path.Combine(Views, "Catalog.cshtml")));
			Assert.Contains("refuse(nm.querySelector('[data-pa-patient]')", File.ReadAllText(Path.Combine(Views, "PortalAccounts.cshtml")));
			// LabTests' ranges window has its own words (L), so its own refuse()
			Assert.Contains("failed: L.failed", File.ReadAllText(Path.Combine(Views, "LabTests.cshtml")));
			// a C# "var W" (the visit's widgets) must not get a JavaScript wrapper
			var visit = File.ReadAllText(Path.Combine(Views, "SpecialtyVisit.cshtml"));
			Assert.Single(Regex.Matches(visit, "function refuse\\("));
			Assert.True(visit.IndexOf("function refuse(") > visit.IndexOf("<script>"));
			// a photo that failed after the patient was saved is a warning, not a refusal
			Assert.Contains("toastr.warning(ph.error || words.failed)", File.ReadAllText(Path.Combine(Views, "PatientEdit.cshtml")));
			// Concepts: its refusal key -> its data-c field
			var concepts = File.ReadAllText(Path.Combine(Views, "Concepts.cshtml"));
			Assert.Contains("\"Write the concept's code\": 'code'", concepts);
			Assert.Contains("'The critical high must be at or above the normal range': 'criticalHigh'", concepts);
			Assert.Contains("{ fields: FIELDS, find: byC, at: s, failed: W.failed }", concepts);
		}

		[Fact]
		public void The_second_batch_writes_its_refusals_under_the_button_or_the_field()
		{
			// batch 2: each view has its own refuse() over cbFieldError.refusal, one per script scope, and no toast of a refusal
			foreach (var v in new[] { "FrontDesk", "Sms", "Interfaces", "ClaimBatch", "Cashier", "Insurance", "Payers", "PriceList", "PriceLists", "Estimate", "Estimates", "Fees", "Packages", "Surveys", "Concepts" })
			{
				Assert.DoesNotContain(v, StillToasting);
				var s = File.ReadAllText(Path.Combine(Views, v + ".cshtml"));
				// the helper opens refuse(btn, r, root) and reaches cbFieldError.refusal before its body closes (Interfaces first finds the row's menu toggle, p138c)
				Assert.Matches(@"function refuse\(btn, r, root\) \{[^}]*cbFieldError\.refusal\(", s);
				Assert.Contains("refuse(", s.Replace("function refuse(", ""));
			}
			Assert.Equal(2, Regex.Matches(File.ReadAllText(Path.Combine(Views, "ClaimBatch.cshtml")), "function refuse\\(").Count);   // two script scopes
			Assert.Contains("color: var(--bs-form-invalid-color, var(--bs-danger)) !important", File.ReadAllText(Path.Combine(Views, "_HospitalPrompt.cshtml")));
		}

		[Fact]
		public void The_helper_is_one_file_loaded_by_the_hospital_layout_and_the_patient_forms_build_on_it()
		{
			var js = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "wwwroot", "Backend-assets", "js", "crossbuy-field-errors.js"));
			Assert.Contains("return { show: show, clear: clear, firstEmpty: firstEmpty, error: error, refusal: refusal };", js);
			Assert.False(File.Exists(Path.Combine(Root(), "CrossBuy", "wwwroot", "js", "hospital", "hospital-field-refusal.js")));   // one helper, never a second
			Assert.DoesNotContain("toastr", js);
			// a select2 field named as "at" gets its line under the box, not between its label and the box, and its red outline
			Assert.Contains("var after = select2Of(at) || (", js);
			Assert.Contains("if (at.matches && at.matches('input, select, textarea')) mark(root || at.parentElement, at);", js);
			// every page that loads the helper versions it, so a change reaches the browser without a hard refresh
			foreach (var p in new[] { "PatientPortal/Login.cshtml", "PatientPortal/Register.cshtml" })
				Assert.Contains("<script src=\"~/Backend-assets/js/crossbuy-field-errors.js\" asp-append-version=\"true\"></script>", File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", p)));
			var layout = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Shared", "_LayoutHospital.cshtml"));
			Assert.True(layout.IndexOf("crossbuy-field-errors.js", StringComparison.Ordinal) < layout.IndexOf("RenderSectionAsync(\"Scripts\"", StringComparison.Ordinal));
			var pf = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "wwwroot", "js", "hospital", "hospital-patient-form.js"));
			Assert.Contains("window.cbFieldError.error(", pf);
			Assert.DoesNotContain("invalid-feedback", pf);                  // no second copy of the red line
			// the pages that build on the patient form find its red lines by the shared helper's own mark
			var edit = File.ReadAllText(Path.Combine(Views, "PatientEdit.cshtml"));
			Assert.DoesNotContain("'[data-fe]'", edit);
			Assert.Contains("form.querySelector('[data-cb-field-error]')", edit);
			var prompt = File.ReadAllText(Path.Combine(Views, "_HospitalPrompt.cshtml"));
			Assert.Contains("preConfirm: o.save ?", prompt);
			Assert.Contains("Swal.showValidationMessage(res.error", prompt);
		}

		[Fact]
		public void The_remote_exam_views_show_their_refusals_in_red_never_as_a_toast()
		{
			// the remote-exam tab's eight views: every refusal goes through cbFieldError.refusal (or a cbPrompt that saves);
			// no error toast is left, not even for a check the screen makes itself
			foreach (var v in new[] { "Nursing", "Consults", "MedRouting", "CartFill", "DeviceAlarms", "DeviceVitals", "CallSettings", "Handoffs" })
			{
				Assert.DoesNotContain(v, StillToasting);
				var html = File.ReadAllText(Path.Combine(Views, v + ".cshtml"));
				Assert.Contains("cbFieldError.refusal(", html);
				Assert.DoesNotContain("toastr.error(", html);
				Assert.DoesNotContain("toast('error'", html);
			}
			Assert.Contains("'Write the recommendations': 'recommendations'", File.ReadAllText(Path.Combine(Views, "Consults.cshtml")));
			Assert.Contains("'Enter how many units leave the store': 'n-qty'", File.ReadAllText(Path.Combine(Views, "MedRouting.cshtml")));
			Assert.Contains("'The ring time must be between 10 and 120 seconds': 'hcRing'", File.ReadAllText(Path.Combine(Views, "CallSettings.cshtml")));
			foreach (var v in new[] { "Consults", "MedRouting", "DeviceVitals", "Handoffs" }) Assert.Contains("save: function (", File.ReadAllText(Path.Combine(Views, v + ".cshtml")));
		}

		[Fact]
		public void A_refusal_can_name_its_field_and_the_answer_carries_it()
		{
			var r = HospitalResult.FailAt("description", "Write what happened (a sentence at least)");
			Assert.False(r.Ok); Assert.Equal("description", r.Field); Assert.Equal("Write what happened (a sentence at least)", r.Error);
			Assert.Null(HospitalResult.Fail("Choose the harm level").Field);
			var ctl = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Controllers", "HospitalController.cs"));
			Assert.Contains("key = r.Error, field = r.Field", ctl);
		}
	}
}
