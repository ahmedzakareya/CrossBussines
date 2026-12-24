using System.Reflection;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.Controllers;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL — the restricted-file guard on every screen (no database). Only the file screen asked whether a restricted
	// file may be opened; every other screen opened a patient's record by id freely. Every HospitalController action that
	// takes an id now names what the id is — [HospitalRecord(kind, parameter)] — or says it is not a patient's record —
	// [NotAPatientRecord(reason)] — and one filter guards them all. This class enumerates EVERY action, so a new screen
	// with an id that names neither fails here.
	// ==========================================================================================
	public class HospitalScreenGateTests
	{
		private static readonly Regex IdInRoute = new(@"\{(\w+):(?:int|long)\}");

		private static bool TakesId(MethodInfo m, IEnumerable<string> templates) =>
			templates.Any(t => IdInRoute.IsMatch(t))
			|| m.GetParameters().Any(p => (p.ParameterType == typeof(int) || p.ParameterType == typeof(long) || p.ParameterType == typeof(int?) || p.ParameterType == typeof(long?))
				&& (p.Name == "id" || p.Name!.EndsWith("Id", StringComparison.Ordinal)));

		private static IEnumerable<(MethodInfo Method, string[] Templates)> GetActions() => typeof(HospitalController)
			.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
			.Where(m => m.GetCustomAttribute<NonActionAttribute>() == null)
			.Select(m => (m, m.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>().Select(a => a.Template ?? "").ToArray()))
			.Where(x => x.Item2.Length > 0);

		private static string Src(string rel)
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			Assert.NotNull(d);
			return File.ReadAllText(Path.Combine(d!.FullName, rel));
		}

		[Fact]
		public void Every_action_that_takes_an_id_names_what_the_id_is()
		{
			// step 2b is complete: every save that takes an id is tagged, so nothing is pending any more
			var missing = new List<string>(); var both = new List<string>(); int guarded = 0;
			foreach (var (m, templates) in GetActions())
			{
				if (!TakesId(m, templates)) continue;
				bool rec = m.GetCustomAttribute<HospitalRecordAttribute>() != null, not = m.GetCustomAttribute<NotAPatientRecordAttribute>() != null;
				if (!rec && !not) missing.Add(m.Name + " " + string.Join(",", templates));
				if (rec && not) both.Add(m.Name);
				if (rec) guarded++;
			}
			Assert.True(missing.Count == 0, "no [HospitalRecord] or [NotAPatientRecord] on: " + string.Join(" | ", missing));
			Assert.Empty(both);
			Assert.True(guarded >= 340, $"only {guarded} actions guarded");
		}

		[Fact]
		public void Each_named_id_is_a_real_parameter_of_its_action()
		{
			foreach (var (m, templates) in GetActions())
			{
				var a = m.GetCustomAttribute<HospitalRecordAttribute>();
				if (a == null) continue;
				var names = m.GetParameters().Select(p => p.Name!).Concat(templates.SelectMany(t => IdInRoute.Matches(t).Select(x => x.Groups[1].Value))).ToHashSet();
				// "input.AdmissionId" names a public property of the bound body
				bool Named(string? n)
				{
					if (n == null) return false;
					int dot = n.IndexOf('.');
					if (dot < 0) return names.Contains(n);
					var body = m.GetParameters().FirstOrDefault(p => p.Name == n[..dot]);
					return body != null && body.ParameterType.GetProperty(n[(dot + 1)..], BindingFlags.Public | BindingFlags.Instance) != null;
				}
				Assert.True(Named(a.Parameter), $"{m.Name}: no parameter '{a.Parameter}'");
				if (a.Kind == HospitalRecordKind.FromParameter) Assert.True(Named(a.KindParameter), $"{m.Name}: no kind parameter");
				else Assert.Contains(a.Kind, HospitalRecordPatients.Kinds);
			}
		}

		[Fact]
		public void Every_kind_has_one_resolver_arm_and_every_parameter_kind_maps_to_one()
		{
			var kinds = typeof(HospitalRecordKind).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral)
				.Select(f => (string)f.GetRawConstantValue()!).Where(k => k != HospitalRecordKind.FromParameter).OrderBy(k => k).ToList();
			Assert.Equal(kinds, HospitalRecordPatients.Kinds.OrderBy(k => k).ToList());
			foreach (var v in new[] { CrossBuy.BL.Platform.EntityRegistry.HospitalPatient, CrossBuy.BL.Platform.EntityRegistry.HospitalEncounter, CrossBuy.BL.Platform.EntityRegistry.HospitalLabOrder,
				CrossBuy.BL.Platform.EntityRegistry.HospitalRadOrder, CrossBuy.BL.Platform.EntityRegistry.HospitalBill, HospitalSurveyKind.Visit, HospitalSurveyKind.Stay, HospitalSurveyKind.Emergency, HospitalSurveyKind.Dental,
				HospitalAddendumSubject.Encounter, HospitalAddendumSubject.Canvas, HospitalAddendumSubject.Labour, HospitalAddendumSubject.DentalSession,
				HospitalResultKind.Lab, HospitalResultKind.Rad, HospitalSessionKinds.Dialysis, HospitalSessionKinds.Chemo, HospitalSessionKinds.Physio,
				HospitalKitUnits.Dialysis, HospitalKitUnits.Chemo, HospitalKitUnits.Physio })
				Assert.Contains(HospitalRecordPatients.KindOf(v)!, HospitalRecordPatients.Kinds);
			Assert.Null(HospitalRecordPatients.KindOf(CrossBuy.BL.Platform.EntityRegistry.HospitalRoom));   // a room's conversation is not a patient's
		}

		[Fact]
		public void Every_resolver_arm_filters_by_the_company()
		{
			var s = Src("CrossBuy/BL/Hospital/HospitalRecordPatients.cs");
			var arms = Regex.Matches(s, @"\[HospitalRecordKind\.(\w+)\] = async \(db, co, id, ct\) =>(.*?)FirstOrDefaultAsync\(ct\)", RegexOptions.Singleline);
			Assert.Equal(HospitalRecordPatients.Kinds.Count, arms.Count);
			foreach (Match a in arms)
			{
				var body = a.Groups[2].Value;
				int joins = Regex.Matches(body, @"\bjoin\b").Count;
				Assert.True(Regex.Matches(body, @"CompanyId == co").Count >= 1 + joins, $"{a.Groups[1].Value}: every table it reads is filtered by the company");
			}
			Assert.DoesNotContain("IgnoreQueryFilters", s);
		}

		[Fact]
		public void The_guard_sits_on_the_controller_asks_the_one_gate_and_logs_before_it_refuses()
		{
			Assert.NotNull(typeof(HospitalController).GetCustomAttribute<HospitalRecordGuardAttribute>());
			var g = Src("CrossBuy/Models/HospitalRecordGuard.cs");
			int gate = g.IndexOf("HospitalDocumentGate.OpensAsync(", StringComparison.Ordinal),
				log = g.IndexOf("HospitalAccessTrail.RefusedAsync(", StringComparison.Ordinal),
				deny = g.IndexOf("await DenyAsync(context, pid)", StringComparison.Ordinal);
			Assert.True(gate > 0 && log > gate && deny > log, "gate, then the refusal logged, then the refusal");
			Assert.Contains("passes on to the action's own", g);   // a record not there leaks nothing
		}

		[Fact]
		public void Only_the_file_its_summary_and_the_glass_step_aside()
		{
			var inline = GetActions().Where(x => x.Method.GetCustomAttribute<HospitalRecordAttribute>()?.Inline == true).Select(x => x.Method.Name).OrderBy(n => n).ToList();
			// the file and its summary record the open themselves; breaking the glass and the restriction itself have
			// their own rules (a guard there would lock the door they open)
			Assert.Equal(new[] { "BreakGlass", "ChartSummary", "Patient", "RestrictFile", "UnrestrictFile" }, inline);
			Assert.Contains("RestrictedSvc.AccessAsync(", Src("CrossBuy/Controllers/HospitalController.Patients.cs"));
			Assert.Contains("RestrictedSvc.AccessAsync(", Src("CrossBuy/Controllers/HospitalController.ChartSummary.cs"));
		}

		[Fact]
		public void An_exception_says_why_and_reads_no_patients_id()
		{
			foreach (var (m, _) in GetActions())
			{
				var n = m.GetCustomAttribute<NotAPatientRecordAttribute>();
				if (n == null) continue;
				Assert.False(string.IsNullOrWhiteSpace(n.Reason), m.Name);
				Assert.DoesNotContain(m.GetParameters(), p => p.Name is "patientId" or "admissionId" or "encounterId");
			}
		}

		// ---- the saves that pick their record's kind from a parameter --------------------------------------------

		private static readonly string[] KindDriven = { "AddAddendum", "HandResult", "ReviewResult", "SessionCharge", "SessionKitIssue" };

		[Fact]
		public void A_kind_driven_save_is_guarded_on_the_value_the_action_itself_receives()
		{
			var marked = GetActions().Where(x => x.Method.GetCustomAttribute<HospitalRecordAttribute>()?.KnownKind == true).Select(x => x.Method.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
			Assert.Equal(KindDriven.OrderBy(n => n, StringComparer.Ordinal), marked);
			var src = string.Join("\n", new[] { "Addenda", "Results", "SessionCharges", "UnitSettings" }.Select(f => Src($"CrossBuy/Controllers/HospitalController.{f}.cs")));
			foreach (var name in KindDriven)
			{
				var (m, _) = GetActions().Single(x => x.Method.Name == name);
				var a = m.GetCustomAttribute<HospitalRecordAttribute>()!;
				// the kind is one of the action's own parameters (or a property of its bound body), so the guard reads it
				// from the action's arguments AFTER binding: whatever the route, a form field or the query string says,
				// the guard and the action see one value
				var root = a.KindParameter!.Split('.')[0];
				Assert.Contains(m.GetParameters(), p => p.Name == root);
				// and the action does not read the request again for another one
				var body = Regex.Match(src, @"public async Task<IActionResult> " + name + @"\((.*?)\n\t\t}", RegexOptions.Singleline);
				Assert.True(body.Success, name);
				foreach (var other in new[] { "Request.", "RouteData", "HttpContext", "Form[", "Query[" })
					Assert.DoesNotContain(other, body.Groups[1].Value);
			}
			var g = Src("CrossBuy/Models/HospitalRecordGuard.cs");
			int args = g.IndexOf("context.ActionArguments.TryGetValue(name, out var v)", StringComparison.Ordinal), route = g.IndexOf("context.RouteData.Values.TryGetValue(name", StringComparison.Ordinal);
			Assert.True(args > 0 && route > args, "the bound argument first; the route only for a name that is not a parameter");
		}

		[Fact]
		public void A_kind_is_known_whatever_its_case_and_an_unknown_kind_is_refused()
		{
			// the addendum matches its subject ignoring case: the guard must know every spelling the action accepts
			Assert.Equal(HospitalRecordKind.Encounter, HospitalRecordPatients.KindOf("encounter"));
			Assert.Equal(HospitalRecordKind.CanvasSheet, HospitalRecordPatients.KindOf("CANVAS"));
			Assert.Equal(HospitalRecordKind.RadOrder, HospitalRecordPatients.KindOf("rad"));
			Assert.Null(HospitalRecordPatients.KindOf("EyeOct"));   // a unit with settings but no session

			foreach (var (action, kindArg) in new (string, object?)[] { ("SessionCharge", "Unknown"), ("SessionKitIssue", "EyeOct"), ("AddAddendum", null) })
			{
				var (m, _) = GetActions().Single(x => x.Method.Name == action);
				var a = m.GetCustomAttribute<HospitalRecordAttribute>()!;
				var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
				http.Request.Method = "POST";
				var descriptor = new Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor { EndpointMetadata = new List<object> { a } };
				var actionContext = new Microsoft.AspNetCore.Mvc.ActionContext(http, new Microsoft.AspNetCore.Routing.RouteData(), descriptor);
				var args = new Dictionary<string, object?> { [a.KindParameter!] = kindArg, ["id"] = 7 };
				var exec = new Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext(actionContext, new List<Microsoft.AspNetCore.Mvc.Filters.IFilterMetadata>(), args, null!);
				bool ran = false;
				new HospitalRecordGuardAttribute().OnActionExecutionAsync(exec, () => { ran = true; return Task.FromResult<Microsoft.AspNetCore.Mvc.Filters.ActionExecutedContext>(null!); }).GetAwaiter().GetResult();
				Assert.False(ran, $"{action}: an unknown kind reached the action");
				var nf = Assert.IsType<NotFoundObjectResult>(exec.Result);
				Assert.Contains("not_found", System.Text.Json.JsonSerializer.Serialize(nf.Value));
			}
		}

		// ---- FHIR: another system reading a restricted file ------------------------------------------------------
		// A partner system has no person at the screen to break the glass, so a restricted file is simply not there for
		// it: a read by id answers 404 as for a patient who does not exist, a search leaves the file out without a word,
		// and a resource search on that patient returns an empty bundle. Every FHIR door asks one method, which closes the
		// file on Denied AND on BreakGlass (an emergency opening by a person is not an opening for a machine).

		private static string Body(string src, string signature)
		{
			int s = src.IndexOf(signature, StringComparison.Ordinal);
			Assert.True(s >= 0, signature);
			int e = src.IndexOf("\n\t\t}", s, StringComparison.Ordinal);
			return src[s..e];
		}

		[Fact]
		public void Fhir_leaves_a_restricted_file_out_a_read_answers_404_and_a_search_drops_it_silently()
		{
			var api = Src("CrossBuy/BL/Hospital/HospitalFhirApi.cs");
			var one = Body(api, "public async Task<HospitalPatient?> PatientAsync(");
			Assert.Contains("_restricted.AccessAsync(ctx, p.ID", one);
			Assert.Contains("access is HospitalFileAccess.Denied or HospitalFileAccess.BreakGlass ? null : p", one);
			// the identifier search hands every match to the same method and keeps only what it returns
			var find = Body(api, "public async Task<IReadOnlyList<HospitalPatient>> FindPatientsAsync(");
			Assert.Contains("if (await PatientAsync(ctx, id, ct) is HospitalPatient p) list.Add(p);", find);
			Assert.DoesNotContain("Outcome(", find);

			var c = Src("CrossBuy/Controllers/HospitalFhirApiController.cs");
			var read = Body(c, "public async Task<IActionResult> Patient(string code, int id");
			Assert.Contains("var p = await Api.PatientAsync(ctx, id, ct);", read);
			Assert.Contains("p == null ? Fhir(HospitalFhirResources.Outcome(\"not-found\", \"No such patient\"), 404)", read);   // the same words as a patient who does not exist
			var search = Body(c, "public async Task<IActionResult> PatientSearch(");
			Assert.Contains("Api.FindPatientsAsync(ctx, identifier, ct)", search);
			Assert.DoesNotContain("_db", search);
			var typed = Body(c, "public async Task<IActionResult> Search(");
			Assert.Contains("if (p == null) return Fhir(HospitalFhirResources.Bundle(Array.Empty<JsonObject>()", typed);   // an empty bundle, not a refusal that names the file
			// no other door: the controller still has only these actions, and none reads a patient without the method above
			var doors = typeof(HospitalFhirApiController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal);
			Assert.Equal(new[] { "Metadata", "Patient", "PatientSearch", "Search" }, doors);
			Assert.DoesNotContain("HospitalPatients", c);
		}

		// ---- STEP 3: a register names a restricted file only to those who may open it ---------------------------------
		// A list or a worklist showed a restricted patient's name to anyone with the screen. Every service that reads a
		// patient's name now asks HospitalNameMask.ForAsync and shows a file its caller may not open by its MRN only (name,
		// national id, phone and photo masked); a name search does not find it, its exact MRN or national id does.

		// the services still to mask, batch by batch. This list may only SHRINK.
		private static readonly string[] PendingRegisters =
		{
			"HospitalController",
			"HospitalController.AllergyCheck",
			"HospitalController.Consents",
			"HospitalController.Dashboard",
			"HospitalController.Dental",
			"HospitalController.FrontDesk",
			"HospitalController.Journey",
			"HospitalController.Labour",
			"HospitalController.Map",
			"HospitalController.Nursing",
			"HospitalController.Patients",
			"HospitalController.Pricing",
			"HospitalAccessAuditService",
			"HospitalAcuityService",
			"HospitalAnaesthesiaService",
			"HospitalAntenatalService",
			"HospitalBedsideScanService",
			"HospitalBirthService",
			"HospitalBloodBankService",
			"HospitalCallService",
			"HospitalCapacityService",
			"HospitalCardiologyService",
			"HospitalCarePlanService",
			"HospitalCartFillService",
			"HospitalCharityService",
			"HospitalChartReviewService",
			"HospitalCheckinGapService",
			"HospitalClinicDisruptionService",
			"HospitalClinicalFormService",
			"HospitalCompoundingService",
			"HospitalConsentService",
			"HospitalConsignmentService",
			"HospitalConsultSessionService",
			"HospitalControlledService",
			"HospitalCssdService",
			"HospitalDeathService",
			"HospitalDenialService",
			"HospitalDentalCasesService",
			"HospitalDentalCasesService.Ceph",
			"HospitalDentalPracticeService",
			"HospitalDentalService",
			"HospitalDeskCheckoutService",
			"HospitalDeskHandoffService",
			"HospitalDeskIdentityService",
			"HospitalDeviceAlarms",
			"HospitalDeviceSimulator",
			"HospitalDeviceVitalService",
			"HospitalDialysisService",
			"HospitalDietaryService",
			"HospitalDischargeService",
			"HospitalDrgService",
			"HospitalDrugSafetyService",
			"HospitalEClaimService",
			"HospitalEcgWaveform",
			"HospitalEndoscopyService",
			"HospitalErPathwayService",
			"HospitalEstimateService",
			"HospitalExternalConsultService",
			"HospitalFeeService",
			"HospitalFhirExchangeService",
			"HospitalFluidService",
			"HospitalFormularyGovernanceService",
			"HospitalFrontDeskService",
			"HospitalFrontDeskWork",
			"HospitalHl7Tester",
			"HospitalIcuService",
			"HospitalImmunizationService",
			"HospitalIncidentService",
			"HospitalInfectionService",
			"HospitalInpatientOrderService",
			"HospitalInsuranceService",
			"HospitalInterfaceService",
			"HospitalLabAlertService",
			"HospitalLabDeviceService",
			"HospitalLabourService",
			"HospitalLotRecallService",
			"HospitalMedReconService",
			"HospitalMedRoutingService",
			"HospitalMohGatewayService",
			"HospitalMorgueService",
			"HospitalNerveService",
			"HospitalNicuService",
			"HospitalNoShowService",
			"HospitalNotifiableService",
			"HospitalNursingService",
			"HospitalObservationService",
			"HospitalOncologyService",
			"HospitalOutboundService",
			"HospitalPacsService",
			"HospitalPathologyService",
			"HospitalPatientContactService",
			"HospitalPatientMergeService",
			"HospitalPoct",
			"HospitalPortalAccountsAdminService",
			"HospitalPortalBookingService",
			"HospitalPortalMessageService",
			"HospitalPortalRecordsService",
			"HospitalPortalWaitlistService",
			"HospitalPreauthReview",
			"HospitalPricingService",
			"HospitalPrivacyService",
			"HospitalPumpPrograms",
			"HospitalQuestionnaireService",
			"HospitalRadQualityService",
			"HospitalRehabService",
			"HospitalRestraintService",
			"HospitalRiskService",
			"HospitalSelfIntakeService",
			"HospitalSickLeaveService",
			"HospitalSmsService",
			"HospitalStaffRolesService",
			"HospitalStewardshipService",
			"HospitalSupportDeskService",
			"HospitalSurveillanceService",
			"HospitalTeleVisitService",
			"HospitalTheatreService",
			"HospitalTherapyDevices",
			"HospitalTransfusionMonitor",
			"HospitalUnidentifiedService",
			"HospitalVisitCoverageService",
		};

		// services that read a patient's name and are not a register of other people's files
		private static readonly Dictionary<string, string> NotARegister = new()
		{
			["HospitalFhirApi"] = "FHIR closes a restricted file itself (PatientAsync): a partner never sees it",
			["HospitalChartSummary"] = "the file's own summary, behind the file's gate",
			["HospitalQueueService"] = "names the doctors; the kiosk names the patient to the patient",
			["HospitalRestrictedAccessService"] = "the break-glass review, for those who manage the hospital (privileged: nothing hidden)",
		};

		[Fact]
		public void Every_service_that_reads_a_patients_name_masks_it_or_says_why()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			// the services, and the controller partials that read a patient's name themselves
			var files = Directory.GetFiles(Path.Combine(d!.FullName, "CrossBuy", "BL", "Hospital"), "*.cs")
				.Concat(Directory.GetFiles(Path.Combine(d.FullName, "CrossBuy", "Controllers"), "HospitalController*.cs"));
			var reads = new SortedSet<string>(StringComparer.Ordinal); var masked = new SortedSet<string>(StringComparer.Ordinal);
			foreach (var f in files)
			{
				var s = File.ReadAllText(f);
				if (!Regex.IsMatch(s, @"HospitalPatients\b|Set<HospitalPatient>") || !Regex.IsMatch(s, @"\.Name\b|\.NameEn\b")) continue;
				var name = Path.GetFileNameWithoutExtension(f);
				reads.Add(name);
				// a register masks the row; a population list (H267) leaves the file out - both by the one rule
				if (s.Contains("HospitalNameMask.ForAsync(", StringComparison.Ordinal) || s.Contains("HospitalRestrictedLists.HiddenAsync(", StringComparison.Ordinal)) masked.Add(name);
			}
			Assert.True(reads.Count >= 130, $"only {reads.Count} files found: the scan is broken");
			foreach (var n in NotARegister) Assert.False(string.IsNullOrWhiteSpace(n.Value), n.Key);
			var unmasked = reads.Except(masked).Except(NotARegister.Keys).ToList();
			// the pending list matches what is still unmasked, exactly: a new register fails here, and so does a name left
			// on the list after its service was masked
			Assert.Equal(PendingRegisters.OrderBy(x => x, StringComparer.Ordinal), unmasked);
			Assert.Empty(masked.Intersect(NotARegister.Keys));
			Assert.True(masked.Count >= 12, $"only {masked.Count} registers masked");
			// one rule: the population lists' helper is the mask, not a second decision
			Assert.Contains("=> (await HospitalNameMask.ForAsync(db, access, ctx, ct)).Hidden.ToHashSet();", Src("CrossBuy/BL/Hospital/HospitalRestrictedLists.cs"));
		}

		[Fact]
		public void A_hidden_file_keeps_its_number_and_loses_what_names_the_person()
		{
			var mask = new HospitalNameMask(new[] { 23 });
			Assert.True(mask.Hides(23)); Assert.False(mask.Hides(24)); Assert.False(mask.Hides(null));
			Assert.Equal(HospitalNameMask.Ar, mask.Name(23, "محمود"));
			Assert.Equal(HospitalNameMask.En, mask.NameEn(23, "Mahmoud"));
			Assert.Equal("محمود", mask.Name(24, "محمود"));
			Assert.Null(mask.Detail(23, "+965 5555 0000")); Assert.Equal("x", mask.Detail(24, "x"));
			Assert.False(HospitalNameMask.None.Any); Assert.Empty(HospitalNameMask.None.Hidden);
			Assert.Equal("ملف مقيد", HospitalNameMask.Ar);   // Fusha, the register's own words
			// the same rule as the file: who may open it is never hidden
			var r = Src("CrossBuy/BL/Hospital/HospitalRestrictedAccessService.cs");
			var body = r[r.IndexOf("public async Task<HospitalNameMask> NameMaskAsync(", StringComparison.Ordinal)..];
			body = body[..body.IndexOf("\n\t\t}", StringComparison.Ordinal)];
			Assert.Contains("if (privileged) return HospitalNameMask.None;", body);
			Assert.Contains("HospitalRestrictedRules.Decide(true, false, care.Contains(id), glass.Contains(id)) == HospitalFileAccess.Denied", body);
			Assert.DoesNotContain("HospitalAccessTrail", body);   // a register is not an opening
		}

		[Fact]
		public void A_name_search_does_not_find_a_hidden_file_its_exact_number_or_national_id_does()
		{
			var s = Src("CrossBuy/BL/Hospital/HospitalPatientService.cs");
			var list = s[s.IndexOf("public async Task<HospitalPatientPage> ListAsync(", StringComparison.Ordinal)..];
			list = list[..list.IndexOf("\n\t\t}", StringComparison.Ordinal)];
			Assert.Contains("(!hidden.Contains(p.ID) && (p.Mrn.Contains(term) || p.Name.Contains(term)", list);
			Assert.Contains("|| (hidden.Contains(p.ID) && (p.Mrn == term || p.NationalId == term))", list);
			Assert.Contains("NationalId = null, Phone = null, PhotoPath = null", list);
			// the duplicate check at registration: a hidden file only by the national id the registrar typed
			var similar = s[s.IndexOf("public async Task<IReadOnlyList<HospitalSimilarPatient>> SimilarAsync(", StringComparison.Ordinal)..];
			similar = similar[..similar.IndexOf("\n\t\t}", StringComparison.Ordinal)];
			Assert.Contains("(nid != null && p.NationalId == nid)\n", similar.Replace("\r", ""));
			Assert.Contains("|| (!hidden.Contains(p.ID) && ((tel != null && p.Phone == tel) || (ar != null && p.Name == ar) || (en != null && p.NameEn == en))", similar);
		}
	}
}
