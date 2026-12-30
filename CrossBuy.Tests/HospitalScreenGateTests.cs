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

		// DENY BY DEFAULT. Every whole-number parameter is a record's id unless its name is here, with what it is. The
		// first rule (id, or a name ending in Id) missed `patient`, `admission`, `rx`, `dispense`, `a`/`b`: screens that
		// opened a file with no gate. A new name now fails until someone says what it is.
		private static readonly Dictionary<string, string> NotARecordNumber = new(StringComparer.Ordinal)
		{
			["branch"] = "a branch of the clinic",
			["days"] = "a time window",
			["department"] = "a department",
			["dept"] = "a department",
			["doctor"] = "a doctor, not a patient",
			["exclude"] = "the file being edited, left out of its own duplicate check (the check itself masks)",
			["f"] = "a template's field",
			["floor"] = "a floor of the map",
			["gpage"] = "a page of a list",
			["item"] = "a drug or a check-in item",
			["month"] = "a time window",
			["mp"] = "a page of the analyser codes list",
			["page"] = "a page of a list",
			["pageSize"] = "a page of a list",
			["pp"] = "a page of a list",
			["practitioner"] = "a doctor, not a patient",
			["runNo"] = "a measuring run of the local model (AI plan phase 2): its visit is the record the route names",
			["shift"] = "a duty shift",
			["store"] = "a store of the controlled-drug register",
			["t"] = "a template",
			["unit"] = "a supply unit",
			["v"] = "a template's version",
			["ward"] = "a ward",
			["weeks"] = "a time window",
			["year"] = "a time window",
		};

		private static bool IsWhole(Type t) => t == typeof(int) || t == typeof(long) || t == typeof(int?) || t == typeof(long?);

		private static bool TakesId(MethodInfo m, IEnumerable<string> templates) =>
			templates.Any(t => IdInRoute.IsMatch(t))
			|| m.GetParameters().Any(p => IsWhole(p.ParameterType) && !NotARecordNumber.ContainsKey(p.Name!));

		// every text parameter of every action is either the kind its record names, or here with what it is: a
		// patient's number, a national id or a wristband never reaches a file through a text without a decision
		private static readonly Dictionary<string, string> NotARecordText = new(StringComparer.Ordinal)
		{
			["action"] = "the audit log: an action",
			["add"] = "a role to add",
			["after"] = "a photo stage",
			["approval"] = "a filter",
			["area"] = "the audit log: an area",
			["band"] = "a risk band",
			["batchNo"] = "a batch of a drug",
			["before"] = "a photo stage",
			["body"] = "the text of a message",
			["caption"] = "the caption of a picture",
			["category"] = "a filter",
			["cause"] = "a filter",
			["cell"] = "a cell of an indicator table",
			["code"] = "a specialty clinic",
			["cq"] = "a search of supplies",
			["destination"] = "a filter",
			["done"] = "a step of a journey",
			["drug"] = "a drug name checked against the allergies",
			["entity"] = "a conversation's entity code (its kind)",
			["filter"] = "a filter",
			["format"] = "an export format",
			["gap"] = "a registry gap",
			["gq"] = "a search of DRG codes",
			["grade"] = "a filter",
			["item"] = "a check-in item",
			["key"] = "a reaction, or a desk queue item's key (taking it shows no patient)",
			["kind"] = "a filter or a kind",
			["month"] = "a month",
			["mq"] = "a search of the analyser codes: an analyser, a device code or an analyte, never a patient",
			["name"] = "the duplicate check at registration: it masks and does not match a hidden file by name (step 3)",
			["nameEn"] = "the duplicate check at registration (step 3)",
			["nationalId"] = "the duplicate check at registration: a hidden file only by this exact id (step 3)",
			["open"] = "a filter",
			["outcome"] = "a filter",
			["pack"] = "a medicine pack scanned at the bedside",
			["page"] = "the page assistant: which screen it reads (the AI readers are step 4)",
			["patient"] = "the audit log: a patient, for the privileged (Manage)",
			["period"] = "a fee period",
			["phone"] = "the duplicate check at registration: does not match a hidden file (step 3)",
			["pq"] = "a search of pumps",
			["priority"] = "a filter",
			["ps"] = "a filter of pumps",
			["c"] = "the page assistant: the conversation so far, the user's own words",
			["q"] = "a search: a register masks and does not match a hidden file by name (step 3)",
			["recipe"] = "a kitchen recipe",
			["registry"] = "a registry",
			["round"] = "a meal round",
			["scope"] = "a filter",
			["severity"] = "a filter",
			["shift"] = "a duty shift",
			["source"] = "where a snapshot came from",
			["stage"] = "a stage of a board",
			["state"] = "a filter",
			["status"] = "a filter",
			["step"] = "a step of a workflow",
			["subject"] = "an addendum's subject (its kind)",
			["tab"] = "a tab of a screen",
			["unit"] = "a unit of the hospital",
			["view"] = "a view of a screen",
			["week"] = "a week of the rota",
			["who"] = "the audit log: a person, for the privileged (Manage)",
			["whose"] = "a filter (mine / everyone)",
			["window"] = "a time window",
			["wristband"] = "a wristband scanned against the order's own patient: another file answers by its number only (step 3)",
		};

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
					return body != null && Fields(body.Name!, body.ParameterType, 0).Any(f => f.Path == n);
				}
				Assert.True(Named(a.Parameter), $"{m.Name}: no parameter '{a.Parameter}'");
				if (a.AndParameter != null) Assert.True(Named(a.AndParameter), $"{m.Name}: no parameter '{a.AndParameter}'");
				foreach (var also in a.Also ?? Array.Empty<string>())
				{
					int c = also.IndexOf(':');
					Assert.True(c > 0 && HospitalRecordPatients.Kinds.Contains(also[..c]), $"{m.Name}: '{also}' names no kind");
					Assert.True(Named(also[(c + 1)..]), $"{m.Name}: no parameter '{also}'");
				}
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

		// ---- the records a bound model carries ------------------------------------------------------------------
		// A save that takes its record inside the body (input.AdmissionId) opens that record as surely as one that takes
		// it in the route. Every whole number of every bound model (one level deep, and the elements of its lists) is
		// the record its tag names, or a number named here: a catalogue entry, a measure, a time. A record's own number
		// is never named here by its name; a second record the service matches to the first says so per action, and a
		// link not yet matched is listed as such, to be closed. Text that identifies a person or a record says what it is.

		private const string F0 = "a catalogue entry (a vendor, a payer, a price list, a package, a currency, a DRG, a nationality)";
		private const string F1 = "a catalogue entry (an analyte, a template, a form, an instrument set, an asset, a schedule)";
		private const string F2 = "a measurement, a count or a score";
		private const string F3 = "a member of staff";
		private const string F4 = "a place (a ward, a room, a bed, a chair)";
		private const string F5 = "a practitioner";
		private const string F6 = "a service of the price list";
		private const string F7 = "a store";
		private const string F8 = "a time, a duration or a period";
		private const string F9 = "a unit of the organisation";
		private const string F10 = "an account of the chart of accounts";
		private const string F11 = "an inventory item";

		private static readonly Dictionary<string, string> NotARecordField = new(StringComparer.Ordinal)
		{
			["AaGradient"] = F2,
			["Abortions"] = F2,
			["AccountId"] = F10,
			["AfBurdenPct"] = F2,
			["Age"] = F2,
			["AgeDays"] = F8,
			["AgeFrom"] = F2,
			["AgeTo"] = F2,
			["AlertTemplateId"] = F1,
			["AlignerStage"] = F2,
			["AlternativeItemId"] = F11,
			["AnaesthetistId"] = F5,
			["AnalyteId"] = F1,
			["AntibioticId"] = F1,
			["Apgar1"] = F2,
			["Apgar5"] = F2,
			["Asa"] = F2,
			["AssetId"] = F1,
			["AssigneeEmployeeId"] = F3,
			["Axis"] = F2,
			["Bags"] = F2,
			["BankAccountId"] = F10,
			["BaselinePain"] = F2,
			["BayId"] = F4,
			["BeatsTotal"] = F2,
			["BedCount"] = F2,
			["BedId"] = F4,
			["Bilirubin"] = F2,
			["Biopsies"] = F2,
			["BirthOrder"] = F2,
			["BirthYear"] = F8,
			["Blocks"] = F2,
			["BloodFlow"] = F2,
			["BloodLossMl"] = F2,
			["BowelPrepScore"] = F2,
			["BpDiastolic"] = F2,
			["BpSystolic"] = F2,
			["BranchId"] = F9,
			["Breakages"] = F2,
			["BudHours"] = F8,
			["CafeteriaCogsAccountId"] = F10,
			["CanRisk"] = F2,
			["CancelHours"] = F8,
			["Caput"] = F2,
			["CareGapDays"] = F8,
			["CardioEcgServiceId"] = F6,      // sg103: the service an ECG is charged as (billing settings)
			["CardioEchoServiceId"] = F6,     // sg103
			["CardioHolterServiceId"] = F6,   // sg103
			["CashAccountId"] = F10,
			["CashOverShortAccountId"] = F10,
			["CashRoundingAccountId"] = F10,   // sg99
			["CategoryId"] = F1,
			["ChairId"] = F4,
			["ClaimAdjustmentAccountId"] = F10,
			["ClaimRejectionAccountId"] = F10,
			["ClinicRoomId"] = F4,
			["Column"] = F2,
			["ColumnSpan"] = F2,
			["CompanyId"] = F9,
			["CompartmentId"] = F1,
			["ConceptId"] = F1,
			["ConsignmentId"] = F1,
			["ConsultantId"] = F5,
			["ConsultationServiceId"] = F6,
			["Containers"] = F2,
			["ContractionSeconds"] = F8,
			["ContractionsPer10"] = F2,
			["CostCenterId"] = F9,
			["CurrencyId"] = F0,
			["CycleDays"] = F8,
			["DayOfWeek"] = F8,
			["Days"] = F8,
			["DaysMask"] = F8,
			["Dbp"] = F2,
			["Decimals"] = F2,
			["DelayMinutes"] = F8,
			["DentalLabExpenseAccountId"] = F10,
			["DepartmentId"] = F9,
			["DescentFifths"] = F2,
			["DestinationId"] = F4,
			["DialysateFlow"] = F2,
			["DiastolicBp"] = F2,
			["DoseNo"] = F2,
			["DoseReductionPct"] = F2,
			["DrgId"] = F0,
			["DueInHours"] = F8,
			["DurationMin"] = F8,
			["DurationMinutes"] = F8,
			["EfPercent"] = F2,
			["EmployeeId"] = F3,
			["EndMinute"] = F8,
			["Esi"] = F2,
			["EsiEstimate"] = F2,
			["EstimatedAge"] = F2,
			["EtCo2"] = F2,
			["EveryHours"] = F8,
			["ExpectedNights"] = F2,
			["ExpenseAccountId"] = F10,
			["ExposureMinutes"] = F8,
			["Eye"] = F2,
			["FacilityRoomId"] = F4,
			["FedMl"] = F2,            // sg115: the millilitres of a milk bag fed
			["FeedsMl"] = F2,
			["FetalHeartRate"] = F2,
			["FieldId"] = F1,
			["FileSize"] = F2,
			["FloorId"] = F4,
			["FollowUpDays"] = F8,
			["FormId"] = F1,
			["FreezerDays"] = F8,       // sg115: the days a frozen milk bag keeps
			["FrequencyMonths"] = F8,
			["FridgeHours"] = F8,       // sg115: the hours a fresh milk bag keeps in the fridge
			["FromMinute"] = F8,
			["FundId"] = F9,
			["Furcation"] = F2,
			["FxDifferenceAccountId"] = F10,
			["Gcs"] = F2,
			["GestationWeeks"] = F8,
			["Gravida"] = F2,
			["GroupMax"] = F2,
			["HandoverTo"] = F3,       // SQL-205: who takes a counted drawer
			["HeartRate"] = F2,
			["HolterHours"] = F8,
			["BagHangHours"] = F8,
			["DataLossMinutes"] = F8,   // sg108: the work a restore drill's backup would have lost
			["HomeAlertSysLow"] = F2,   // p137: a default home-reading alert limit (portal settings)
			["HomeAlertSysHigh"] = F2,   // p137: a default home-reading alert limit (portal settings)
			["HomeAlertDiaLow"] = F2,   // p137: a default home-reading alert limit (portal settings)
			["HomeAlertDiaHigh"] = F2,   // p137: a default home-reading alert limit (portal settings)
			["HomeAlertPulseLow"] = F2,   // p137: a default home-reading alert limit (portal settings)
			["HomeAlertPulseHigh"] = F2,   // p137: a default home-reading alert limit (portal settings)
			["HomeAlertGlucoseLow"] = F2,   // p137: a default home-reading alert limit (portal settings)
			["HomeAlertGlucoseHigh"] = F2,   // p137: a default home-reading alert limit (portal settings)
			["HomeAlertEmployeeId"] = F3,   // p137b: who gets a home-reading alert with no doctor known (portal settings; checked to be clinical staff)
			["SysLow"] = F2,   // p137: a patient's home-reading alert limit (the doctor's form on the trend)
			["SysHigh"] = F2,   // p137: a patient's home-reading alert limit (the doctor's form on the trend)
			["DiaLow"] = F2,   // p137: a patient's home-reading alert limit (the doctor's form on the trend)
			["DiaHigh"] = F2,   // p137: a patient's home-reading alert limit (the doctor's form on the trend)
			["PulseLow"] = F2,   // p137: a patient's home-reading alert limit (the doctor's form on the trend)
			["PulseHigh"] = F2,   // p137: a patient's home-reading alert limit (the doctor's form on the trend)
			["GlucoseLow"] = F2,   // p137: a patient's home-reading alert limit (the doctor's form on the trend)
			["GlucoseHigh"] = F2,   // p137: a patient's home-reading alert limit (the doctor's form on the trend)
			["HomeDiaMax"] = F2,   // p136: a home-reading limit (portal settings)
			["HomeDiaMin"] = F2,   // p136: a home-reading limit (portal settings)
			["HomeGlucoseMax"] = F2,   // p136: a home-reading limit (portal settings)
			["HomeGlucoseMin"] = F2,   // p136: a home-reading limit (portal settings)
			["HomeMaxAgeDays"] = F8,   // p136: a home-reading limit (portal settings)
			["HomePulseMax"] = F2,   // p136: a home-reading limit (portal settings)
			["HomePulseMin"] = F2,   // p136: a home-reading limit (portal settings)
			["HomeSysMax"] = F2,   // p136: a home-reading limit (portal settings)
			["HomeSysMin"] = F2,   // p136: a home-reading limit (portal settings)
			["Hours"] = F8,
			["HrMax"] = F2,
			["HrMin"] = F8,
			["IncludedNights"] = F2,
			["Instalments"] = F2,
			["Iotn"] = F2,
			["Isq"] = F2,
			["ItemId"] = F11,
			["ItemIds"] = F11,
			["Items"] = F2,
			["KitItemId"] = F11,
			["KitchenWarehouseId"] = F7,
			["LabId"] = F1,
			["LateReasonMinutes"] = F8,
			["LeadHours"] = F8,
			["Level"] = F2,
			["LongestPauseMs"] = F8,
			["LookbackDays"] = F8,
			["Mallampati"] = F2,
			["Map"] = F2,
			["MaxActive"] = F2,
			["MaxAge"] = F2,
			["MaxCycles"] = F2,
			["MaxDays"] = F8,
			["IdleMinutes"] = F8,   // SQL-182: the remote exam's idle limit
			["IntervalDays"] = F8,      // sg108: the days allowed between restore drills
			["MaxVideoHeight"] = F2,
			["Meals"] = F2,
			["MinAge"] = F2,
			["MinIsqConventional"] = F2,
			["MinIsqEarly"] = F2,
			["MinIsqImmediate"] = F2,
			["MinTorqueImmediate"] = F2,
			["Minutes"] = F8,
			["MinutesHigh"] = F8, ["MinutesMedium"] = F8, ["MinutesLow"] = F8, ["MinutesTrend"] = F8, ["OnCallAfterMinutes"] = F8,   // sg32: the early-warning answer times
			["TrendRise"] = F2, ["TrendHours"] = F8,   // sg32: a rising score's points and window
			["Mobility"] = F2,
			["Motor"] = F2,
			["Moulding"] = F2,
			["NationalityId"] = F0,
			["NearExpiryDays"] = F8,
			["FreeRevisitDays"] = F8,   // sg112: the free-revisit window in days (billing settings, a consultation service)
			["NodesExamined"] = F2,
			["NodesPositive"] = F2,
			["Nurses"] = F2,
			["OfferMinutes"] = F8,
			["OrderServiceIds"] = F6,
			["OrganismId"] = F1,
			["OwnerEmployeeId"] = F3,
			["PaO2"] = F2,
			["PackageId"] = F0,
			["PainAfter"] = F2,
			["PainBefore"] = F2,
			["PainScore"] = F2,
			["Para"] = F2,
			["Parity"] = F2,
			["PatientDepositAccountId"] = F10,
			["PatientMealsAccountId"] = F10,
			["PayFromAccountId"] = F10,
			["PayableAccountId"] = F10,
			["PayerId"] = F0,
			["PayerReceivableAccountId"] = F10,
			["PerWeek"] = F2,
			["PerYear"] = F8,
			["PlannedMonths"] = F8,
			["PlannedSessions"] = F2,
			["Platelets"] = F2,
			["PoolAccountId"] = F10,
			["Port"] = F2,
			["PosBranchId"] = F9,
			["PostDbp"] = F2,
			["PostSbp"] = F2,
			["PrMs"] = F8,
			["PractitionerId"] = F5,
			["PreDbp"] = F2,
			["PrePulse"] = F2,
			["PreSbp"] = F2,
			["PrescriberEmployeeId"] = F3,
			["PriceListId"] = F0,
			["ProviderId"] = F5,
			["Pulse"] = F2,
			["QrsMs"] = F8,
			["QtMs"] = F8,
			["Quantity"] = F2,
			["QuarantineWarehouseId"] = F7,
			["ReceivableAccountId"] = F10,
			["RecipeItemId"] = F11,
			["Recommend"] = F2,
			["RecordingDays"] = F8,
			["RecordingReviewers"] = F3,
			["ReferToDepartmentId"] = F9,
			["RegimenId"] = F1,
			["RespRate"] = F2,
			["RestoreMinutes"] = F8,    // sg108: how long a restore drill took
			["ReviewDays"] = F8,        // D1: the days after which a code-status decision is due for review
			["RevenueAccountId"] = F10,
			["RingSeconds"] = F8,
			["RoomId"] = F4,
			["RoomTypeId"] = F4,
			["Row"] = F2,
			["RowSpan"] = F2,
			["Sbp"] = F2,
			["ScheduleId"] = F1,
			["ScheduleItemId"] = F1,
			["ScopeId"] = F1,
			["Score"] = F2,
			["Seconds"] = F8,
			["ServiceId"] = F6,
			["ServiceIds"] = F6,
			["SessionEndMinute"] = F8,
			["SessionStartMinute"] = F8,
			["SetId"] = F1,
			["SetIds"] = F1,
			["ShelfLifeDays"] = F8,
			["Shift"] = F8,
			["ShowWhenFieldId"] = F1,
			["SlotMinutes"] = F8,
			["Sodium"] = F2,
			["Sofa"] = F2,
			["SortOrder"] = F2,
			["SourceWarehouseId"] = F7,
			["SpO2"] = F2,
			["StaffMealsAccountId"] = F10,
			["Stages"] = F2,
			["StartMinute"] = F8,
			["StoreId"] = F7,
			["StoreWarehouseId"] = F7,
			["Surfaces"] = F2,
			["SurgeonId"] = F5,
			["SveBeats"] = F2,
			["SystolicBp"] = F2,
			["TakeFrom"] = "a cashier's shift",   // SQL-205: the drawer taken over
			["Taper"] = F2,
			["TechnicianEmployeeId"] = F3,
			["TemplateId"] = F1,
			["ThawedHours"] = F8,       // sg115: the hours a thawed milk bag keeps
			["To"] = F3,
			["ToDepartmentId"] = F9,
			["ToEmployeeId"] = F3,
			["ToMinute"] = F8,
			["ToPractitionerId"] = F5,
			["Tooth"] = F2,
			["TorqueNcm"] = F2,
			["ToxicityGrade"] = F2,
			["UfGoalMl"] = F2,
			["UfMl"] = F2,
			["UnitId"] = F1,
			["Units"] = F2,
			["UpdatedByEmployeeId"] = F3,
			["UrineAcetone"] = F2,
			["UrineMl"] = F2,
			["UrineProtein"] = F2,
			["VatAccountId"] = F10,
			["VeBeats"] = F2,
			["VendorId"] = F0,
			["VenousPressure"] = F2,
			["Verbal"] = F2,
			["VerbalSignHours"] = F8,
			["VolumeMl"] = F2,
			["WaitingMonthsMajor"] = F2,
			["WardId"] = F4,
			["WarehouseId"] = F7,
			["Weekday"] = F8,
			["WeightGrams"] = F2,
			["WhealMm"] = F2,
			["WindowDays"] = F8,
			["WithdrawalMinutes"] = F8,
			["WitnessEmployeeId"] = F3,
			["WitnessId"] = F3,
			["WorkDays"] = F8,
		};

		private static readonly Dictionary<string, string> CheckedByTheService = new(StringComparer.Ordinal)
		{
			["OrderSetSuggestionSettings.input.HistoryMinVisits"] = F2,
			["OrderSetSuggestionSettings.input.HistorySharePct"] = F2,
			["OrderSetSuggestionSettings.input.MaxOpen"] = F2,
			["OrderSetSuggestionSettings.input.ReviewRejectPct"] = F2,
			["OrderSetSuggestionSettings.input.ClinicsOff"] = "AI plan phase 3: clinics of the hospital - the service refuses one the company does not have",
			["ConsultSuggestionAccept.input.RefId"] = "AI plan phase 1: an order set or a catalogue test - the service accepts only one of the open suggestions it computes for the route's visit; phase 2: a catalogue code the service checks against the route's visit and its saved note",
			["ConsultSuggestionReject.input.RefId"] = "AI plan phase 1: an order set or a catalogue test - the service rejects only one of the open suggestions it computes for the route's visit; phase 2: a catalogue code the service checks against the route's visit and its saved note",
			["ErObservations.input.AdmissionId"] = "sg91: an emergency set has no admission - the visit is the route's, and the service refuses any admission number",
			["ErMedication.input.AdmissionId"] = "sg93: an emergency order has no admission - the visit is the route's, and the service refuses any admission number",
			["ErMedicationGive.input.OrderId"] = "sg93: replaced by the route's order, which the record guard opens and the service matches to the visit",
			["MedRoutingChartLink.input.MarEntryId"] = "sg101: a dose the nursing chart holds: the routing service refuses any entry not of the delivery's own order and patient",
			["DecideMedRec.input.LineId"] = "a line of the routed stay's reconciliation: the service reads it within that stay",
			["DentalBook.input.LabCaseId"] = "a lab case of the same patient: the practice service refuses another's",
			["DentalCreateCase.input.FitAppointmentId"] = "an appointment of the same patient: the practice service refuses another's",
			["DentalSignSession.input.LineIds"] = "lines of this patient's own plan: the session service refuses any other",
			["FrontDeskSendHandoff.input.LinkId"] = "the request they came for: the handoff service matches it to the same patient",
			["FrontDeskVerifyCoverage.input.PolicyId"] = "a policy of the appointment's own patient: the cover service refuses another's",
			["KioskCheckIn.input.AppointmentId"] = "the patient's own appointment: the queue service matches it to the file their MRN and birth year found",
			["PathologyRequest.input.SourceRefId"] = "kept only from a trusted caller (an endoscopy's own biopsies): a request from a screen stores none",
			["PharmacyIntervention.input.LineId"] = "a line of the routed dispense: the review service refuses a line of another prescription",
			["SignConsent.input.DentalPhaseId"] = "a phase of one of the consent's own patient's plans: the consent service refuses another's",
			["SignConsent.input.SurgeryId"] = "a case of the consent's own patient: the consent service refuses another's",
		};

		// links stored without being matched to the patient: a known gap, each to be closed (and removed from here)
		private static readonly Dictionary<string, string> NotYetMatched = new(StringComparer.Ordinal)
		{
		};

		private static readonly Regex Identifying = new(@"^(Mrn|NationalId|IdNumber|IdNo|Wristband|AccessionNo|Barcode|Token|Phone|EmergencyPhone|Email|Emails|UserName|PolicyNo|SerialNo|TagNo|PoliceRef|Pack)$");

		private static readonly Dictionary<string, string> IdentifyingText = new(StringComparer.Ordinal)
		{
			["BiomedDeviceSave.input.SerialNo"] = "a medical device's serial number",
			["ComposeSms.input.Phone"] = "the number a message is written to, on a save guarded on the patient",
			["DentalSaveLab.input.Phone"] = "a dental laboratory's (a supplier's) number",
			["DowntimeSchedule.input.Emails"] = "the staff the downtime schedule is mailed to",
			["ExternalConsultant.input.Email"] = "an external consultant's own details",
			["ExternalConsultant.input.Phone"] = "an external consultant's own details",
			["ExternalConsultant.input.UserName"] = "an external consultant's own sign-in",
			["FrontDeskAddRepresentative.input.NationalId"] = "the representative's own details",
			["FrontDeskAddRepresentative.input.Phone"] = "the representative's own details",
			["IdentifyUnidentified.input.NationalId"] = "what is learnt about an unidentified patient, on a save guarded on both files",
			["IdentifyUnidentified.input.Phone"] = "what is learnt about an unidentified patient, on a save guarded on both files",
			["KioskCheckIn.input.Mrn"] = "the patient at the kiosk: their own MRN with their birth year",
			["KioskFind.input.Mrn"] = "the patient at the kiosk: their own MRN with their birth year shows them their own visits",
			["LabCollect.input.Wristband"] = "scanned at the bedside and compared with the order's own patient",
			["NicuMilkFeed.input.Wristband"] = "sg115: the baby's band scanned at the cot and compared with the bag's own baby",
			["MedRoutingStep.input.Pack"] = "a medicine pack scanned at the bedside",
			["MedRoutingStep.input.Wristband"] = "scanned at the bedside and compared with the order's own patient",
			["MorgueStep.input.PoliceRef"] = "a police report's number",
			["NursingRecord.input.Pack"] = "a medicine pack scanned at the bedside",
			["NursingEndInfusion.input.Wristband"] = "scanned at the bedside and compared with the order's own patient",
			["NursingResumeInfusion.input.Wristband"] = "scanned at the bedside and compared with the order's own patient",
			["NursingRecord.input.Wristband"] = "scanned at the bedside and compared with the order's own patient",
			["ErMedicationGive.input.Pack"] = "sg93: a medicine pack scanned at the bedside",
			["ErMedicationGive.input.Wristband"] = "sg93: scanned at the bedside and compared with the order's own patient",
			["PortalAccountEmail.input.Email"] = "the portal account's sign-in, on a save guarded on that account",
			["PortalAccountInvite.input.UserName"] = "the portal account's sign-in, on a save guarded on that account",
			["PortalAccountOpen.input.Email"] = "the portal account's sign-in, on a save guarded on its patient",
			["PortalAccountOpen.input.UserName"] = "the portal account's sign-in, on a save guarded on its patient",
			["PortalAccountSignIn.input.UserName"] = "the portal account's sign-in, on a save guarded on that account",
			["RadFollowUpClose.input.AccessionNo"] = "the follow-up exam's accession, recorded on the routed follow-up",
			["ReceiveMorgue.input.PoliceRef"] = "a police report's number",
			["ReceiveMorgue.input.TagNo"] = "the body's tag",
			["RegisterUnidentified.input.PoliceRef"] = "a police report's number",
			["ReleaseMorgue.input.IdNo"] = "the person the body is released to",
			["ReleaseMorgue.input.Phone"] = "the person the body is released to",
			["SavePatient.input.EmergencyPhone"] = "the file's own details, on a save guarded on that file",
			["SavePatient.input.NationalId"] = "the file's own details, on a save guarded on that file",
			["SavePatient.input.Phone"] = "the file's own details, on a save guarded on that file",
			["SavePolicy.input.PolicyNo"] = "the policy's member number, on a save guarded on the policy and its patient",
			["SubmitIntake.input.EmergencyPhone"] = "the person's own details on their self-intake form",
			["SubmitIntake.input.IdNumber"] = "the person's own details on their self-intake form",
			["SubmitIntake.input.Phone"] = "the person's own details on their self-intake form",
		};

		private static bool IsSimple(Type t)
		{
			t = Nullable.GetUnderlyingType(t) ?? t;
			return t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(DateTime) || t == typeof(DateOnly)
				|| t == typeof(TimeOnly) || t == typeof(Guid) || t == typeof(CancellationToken);
		}

		private static Type Elem(Type t) => t.IsArray ? t.GetElementType()!
			: t.IsGenericType && t.GetGenericArguments().Length == 1 && typeof(System.Collections.IEnumerable).IsAssignableFrom(t) ? t.GetGenericArguments()[0] : t;

		private static IEnumerable<(string Path, Type Type)> Fields(string prefix, Type t, int depth)
		{
			t = Elem(t);
			if (IsSimple(t) || t.Namespace?.StartsWith("CrossBuy", StringComparison.Ordinal) != true) yield break;
			foreach (var q in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
			{
				var e = Elem(q.PropertyType);
				if (IsSimple(e)) yield return (prefix + "." + q.Name, Nullable.GetUnderlyingType(e) ?? e);
				else if (depth < 1) foreach (var x in Fields(prefix + "." + q.Name + (e != q.PropertyType ? "[]" : ""), e, depth + 1)) yield return x;
			}
		}

		private static IEnumerable<(MethodInfo Method, string Path, Type Type)> BoundFields() =>
			from x in GetActions()
			from p in x.Method.GetParameters()
			where !IsSimple(p.ParameterType) && p.GetCustomAttribute<FromServicesAttribute>() == null
			from f in Fields(p.Name!, p.ParameterType, 0)
			select (x.Method, f.Path, f.Type);

		private static IEnumerable<string> NamedPaths(HospitalRecordAttribute a) =>
			new[] { a.Parameter, a.AndParameter, a.KindParameter }.Where(x => x != null).Select(x => x!)
				.Concat((a.Also ?? Array.Empty<string>()).Select(x => x[(x.IndexOf(':') + 1)..]));

		[Fact]
		public void Every_number_a_bound_model_carries_is_its_record_or_says_what_it_is()
		{
			var missing = new List<string>(); int seen = 0;
			foreach (var (m, path, type) in BoundFields())
			{
				if (type != typeof(int) && type != typeof(long)) continue;
				seen++;
				var name = path[(path.LastIndexOf('.') + 1)..];
				var a = m.GetCustomAttribute<HospitalRecordAttribute>();
				if (a != null && NamedPaths(a).Contains(path)) continue;
				if (NotARecordField.ContainsKey(name)) continue;
				if (m.GetCustomAttribute<NotAPatientRecordAttribute>() != null && name is "Id" or "ID" or "Ids") continue;   // the record its reason names
				if (CheckedByTheService.ContainsKey(m.Name + "." + path) || NotYetMatched.ContainsKey(m.Name + "." + path)) continue;
				missing.Add(m.Name + "(" + path + ")");
			}
			Assert.True(missing.Count == 0, "a number in a bound model nobody has named: " + string.Join(", ", missing));
			Assert.True(seen >= 600, $"only {seen} numbers seen: the walk lost the bound models");
			// a record's own number is never waved through by its name
			var kinds = HospitalRecordPatients.Kinds.ToHashSet();
			Assert.DoesNotContain(NotARecordField.Keys, k => k is "Id" or "ID" or "Ids" || (k.EndsWith("Id", StringComparison.Ordinal) && kinds.Contains(k[..^2])));
			Assert.All(NotARecordField.Values.Concat(CheckedByTheService.Values).Concat(NotYetMatched.Values).Concat(IdentifyingText.Values),
				r => Assert.False(string.IsNullOrWhiteSpace(r)));
			// every exception names a field that is there, so a renamed field cannot leave a stale pass behind
			var all = BoundFields().Select(x => x.Method.Name + "." + x.Path).ToHashSet();
			Assert.All(CheckedByTheService.Keys.Concat(NotYetMatched.Keys).Concat(IdentifyingText.Keys), k => Assert.Contains(k, all));
		}

		[Fact]
		public void The_desk_search_finds_a_hidden_file_by_its_exact_number_only()
		{
			var s = Src("CrossBuy/BL/Hospital/HospitalFrontDeskService.cs");
			var search = Body(s, "public async Task<IReadOnlyList<HospitalDeskCandidate>> SearchAsync(");
			// exact MRN and national id are kept first; anything after them (a part of a number, a phone) skips a hidden file
			int exact = search.IndexOf("Keep(h.ID, 100, \"id\")", StringComparison.Ordinal), skip = search.IndexOf("else if (mask.Hides(h.ID)) continue;", StringComparison.Ordinal),
				partial = search.IndexOf("Keep(h.ID, 60,", StringComparison.Ordinal);
			Assert.True(exact > 0 && skip > exact && partial > skip, "the hidden file's skip sits between the exact numbers and the partial ones");
			Assert.Contains("if (mask.Hides(n.ID)) continue;", search);   // never by its name
			Assert.Contains("mask.Name(p.ID, p.Name), mask.NameEn(p.ID, p.NameEn!), p.Mrn, mask.Detail(p.ID, p.PhotoPath)", search);
			Assert.Contains("mask.Detail(p.ID, p.Phone), mask.Detail(p.ID, p.NationalId)", search);
		}

		[Fact]
		public void A_pathology_request_from_a_screen_keeps_no_source_record()
		{
			// the one link the walk found stored unmatched: only the endoscopy, which names its own procedure, keeps it
			Assert.Contains("SourceRefId = trusted ? input.SourceRefId : null", Src("CrossBuy/BL/Hospital/HospitalPathologyService.cs"));
			Assert.Empty(NotYetMatched);
		}

		[Fact]
		public void Every_identifying_text_a_bound_model_carries_says_what_it_is()
		{
			var unknown = BoundFields().Where(x => x.Type == typeof(string))
				.Where(x => Identifying.IsMatch(x.Path[(x.Path.LastIndexOf('.') + 1)..]) && !IdentifyingText.ContainsKey(x.Method.Name + "." + x.Path))
				.Select(x => x.Method.Name + "(" + x.Path + ")").ToList();
			Assert.True(unknown.Count == 0, "an identifying text nobody has named: " + string.Join(", ", unknown));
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
			// empty: every service that reads a patient's name now masks it or says why below. A new one fails the test below.
		};

		// services that read a patient's name and are not a register of other people's files
		private static readonly Dictionary<string, string> NotARegister = new()
		{
			["HospitalAccessAuditService"] = "the access audit, for those who manage the hospital (privileged: nothing hidden)",
			["HospitalDentalCasesService.Ceph"] = "one ortho case's cephalometric page, behind the case's tag",
			["HospitalInpatientOrderService"] = "reads one admission's allergies for its order checks; its cancel confirm (sg94c) names that one order's patient, behind the order's tag",
			["HospitalOrderCancelService"] = "one test's or scan's cancel confirm (sg94c), behind the order's or the visit's tag ([HospitalRecord(LabOrder|RadOrder|Encounter)]): names that one patient",
			["HospitalMohGatewayService"] = "the report sent to the ministry carries the patient, as the law requires",
			["HospitalPatientContactService"] = "one patient's contact page, behind the file's tag",
			["HospitalPrivacyService"] = "the privacy officer's alerts, for those who manage the hospital (privileged: nothing hidden)",
			["HospitalStaffRolesService"] = "counts who registered patients; names no patient",
			["HospitalFhirApi"] = "FHIR closes a restricted file itself (PatientAsync): a partner never sees it",
			["HospitalChartSummary"] = "the file's own summary, behind the file's gate",
			["HospitalCodeStatusService"] = "D1: the code status lists no patient: it reads statuses by the ids its screen already holds and names only the doctor who set each one",
			["HospitalQueueService"] = "names the doctors; the kiosk names the patient to the patient",
			["HospitalController"] = "the break-glass gate: it names the file by its number only (pinned below)",
			["HospitalController.AllergyCheck"] = "one visit's allergies, behind that visit's tag",
			["HospitalController.Consents"] = "one patient's consents, behind the file's tag",
			["HospitalController.Journey"] = "one patient's journey, behind the file's tag",
			["HospitalController.Radiology"] = "one imaging order's page (RadOrder), behind the order's tag ([HospitalRecord(RadOrder)]): the ultrasound measurements panel is told that one patient's name (p118 B2)",
			["HospitalController.Patients"] = "one file (the file asks the gate itself) and its edit, behind the file's tag; the register is HospitalPatientService",
			["HospitalAnaesthesiaService"] = "one surgery's anaesthetic record, behind the surgery's tag",
			["HospitalDischargeService"] = "one admission's discharge, behind the admission's tag",
			["HospitalClinicalFormService"] = "one form's patient, inside its specialty visit",
			["HospitalConsentService"] = "one patient's consent, behind the file's tag",
			["HospitalCarePlanService"] = "one admission's care plan, behind the admission's tag",
			["HospitalEClaimService"] = "the claim file to the payer carries the insured patient, as the claim itself requires",
			["HospitalHl7Tester"] = "the interface tester: it sends what the device itself would send",
			["HospitalInterfaceService"] = "the modality worklist: each item is the ORM^O01 message the imaging device must receive whole",
			["HospitalLabAlertService"] = "a critical result addressed to one clinician: the alert itself is the permission, like a consultant's grant",
			["HospitalMedReconService"] = "one admission's medication reconciliation, behind the admission's tag",
			["HospitalPreauthReview"] = "one preauthorisation's review, behind the preauth's tag",
			["HospitalCallService"] = "the viewer's own calls: the call itself named the patient to them, like a consultant's grant",
			["HospitalConsultSessionService"] = "one consult session's room: the grant is the permission",
			["HospitalDeviceSimulator"] = "a device test feed: it sends what the device itself would send",
			["HospitalEcgWaveform"] = "one ECG study's file, behind the study's tag",
			["HospitalFluidService"] = "one admission's fluid chart, behind the admission's tag",
			["HospitalPoct"] = "matches a bedside test to its patient by MRN; names no one",
			["HospitalPacsService"] = "one imaging order's message to the imaging system, behind the order's tag (the device must name the patient)",
			["HospitalPricingService"] = "counts a price list's patients and reads one patient's list; names no one",
			["HospitalSickLeaveService"] = "the public QR check names a leave by its holder's initials only, from its code",
			["HospitalTransfusionMonitor"] = "a reaction alert sent to the patient's own blood bank and doctor",
			["HospitalTeleVisitService"] = "one remote visit's room, behind the visit's tag",
			["HospitalVisitCoverageService"] = "one appointment's coverage sheet, behind the appointment's tag",
			["HospitalRestrictedAccessService"] = "the break-glass review, for those who manage the hospital (privileged: nothing hidden)",
			["HospitalClaimSheets"] = "the claim sent to the payer names the insured patient, as the payer requires (outbound)",
			["HospitalController.Compounding"] = "opens one dispense's compounding record, behind the dispense's tag",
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
				if (!PatientRead.IsMatch(s) || !Regex.IsMatch(s, @"\.Name\b|\.NameEn\b|\.FullName\b")) continue;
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

		// Step 4: what the assistant reads, and the shared record picker, outside the hospital's own folder.
		private static readonly Dictionary<string, string> AiNotARegister = new()
		{
			["PatientRegisterAction"] = "registers a patient: reads only the next file number; its duplicate check is the masked SimilarAsync",
		};

		/// A read of a patient's row, however it is written: the DbSet, Set<>, a navigation that reaches the name, an Include,
		/// a projection carrying the patient, or SQL naming the table. A table name quoted alone (a page's Sources) is not a read.
		internal static readonly Regex PatientRead = new(
			@"\.HospitalPatients\b|Set<(?:[\w.]+\.)?HospitalPatient>|\.Patient\.(?:Name|NameEn|FullName)\b|Include\(\w+ => \w+\.Patient\)|new \{[^}]*\.Patient\b[^}]*\}|(?i:\b(?:from|join)\s+\[?(?:dbo\]?\.\[?)?HospitalPatients\b)");

		[Fact]
		public void Every_ai_reader_and_the_record_picker_mask_a_patients_name_or_say_why()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			var plat = Path.Combine(d!.FullName, "CrossBuy", "BL", "Platform");
			var files = Directory.GetFiles(Path.Combine(plat, "Ai"), "*.cs", SearchOption.AllDirectories)
				.Append(Path.Combine(plat, "EntityRegistry.cs")).Append(Path.Combine(plat, "GlobalSearchService.cs"));
			var reads = new SortedSet<string>(StringComparer.Ordinal); var masked = new SortedSet<string>(StringComparer.Ordinal);
			foreach (var f in files)
			{
				var s = File.ReadAllText(f);
				if (!PatientRead.IsMatch(s) || !Regex.IsMatch(s, @"\.Name\b|\.NameEn\b|\.FullName\b")) continue;
				var name = Path.GetFileNameWithoutExtension(f);
				reads.Add(name);
				if (s.Contains("HospitalNameMask.ForAsync(", StringComparison.Ordinal) || s.Contains("HospitalRestrictedLists.HiddenAsync(", StringComparison.Ordinal)) masked.Add(name);
			}
			Assert.True(reads.Count >= 10, $"only {reads.Count} files found: the scan is broken");
			Assert.Contains("EntityRegistry", reads);
			foreach (var n in AiNotARegister) Assert.False(string.IsNullOrWhiteSpace(n.Value), n.Key);
			Assert.Empty(reads.Except(masked).Except(AiNotARegister.Keys));
			Assert.Empty(masked.Intersect(AiNotARegister.Keys));
			// the global search box still leaves the hospital's patients out
			Assert.Contains("NotInTheGlobalBox(string code) => code == EntityRegistry.HospitalPatient;", Src("CrossBuy/BL/Platform/GlobalSearchService.cs"));
		}

		// Step 4b: per METHOD, not per file. A service can mask one list and leave another; what an assistant page calls is
		// what reaches the model, so each called method (with the helpers of its own class it calls) is held to the rule.
		private static readonly Dictionary<string, string> AiCallNotARegister = new()
		{
			["HospitalPatientService.SaveAsync"] = "a save: registers a patient the reader is typing in",
			["HospitalLabAlertService.NotifyAbnormalAsync"] = "one result's alert to its own doctor; lists no one",
			["HospitalMilkService.BoardAsync"] = "sg115: the milk bags of the babies its neonatal screen already holds (named there, masked); it names only the nurses who fed without a scan",
		};

		private static readonly Regex MaskSource = new(@"HospitalNameMask\.ForAsync\(|HospitalRestrictedLists\.HiddenAsync\(|NameMaskAsync\(");
		private static readonly Regex MemberHeader = new(@"^(?:\t\t|        )(?:public|internal|private|protected)\b[^=;{]*?\b(\w+)\s*(?:<[^>()]*>)?\(", RegexOptions.Multiline);

		/// A class's methods by name (overloads joined): from one member header to the next.
		internal static Dictionary<string, string> Methods(string src)
		{
			var map = new Dictionary<string, string>(StringComparer.Ordinal);
			var hs = MemberHeader.Matches(src);
			for (int i = 0; i < hs.Count; i++)
			{
				int end = i + 1 < hs.Count ? hs[i + 1].Index : src.Length;
				var n = hs[i].Groups[1].Value;
				map[n] = (map.TryGetValue(n, out var had) ? had : "") + src[hs[i].Index..end];
			}
			return map;
		}

		/// The method and every method of the same class it reaches.
		internal static string Reach(Dictionary<string, string> methods, string start)
		{
			var seen = new HashSet<string>(StringComparer.Ordinal) { start }; var todo = new Stack<string>(); todo.Push(start);
			var text = new System.Text.StringBuilder();
			while (todo.Count > 0)
			{
				var body = methods[todo.Pop()]; text.Append(body);
				foreach (Match c in Regex.Matches(body, @"\b(\w+)\s*\("))
					if (methods.ContainsKey(c.Groups[1].Value) && seen.Add(c.Groups[1].Value)) todo.Push(c.Groups[1].Value);
			}
			return text.ToString();
		}

		[Fact]
		public void Every_service_method_an_assistant_page_calls_masks_or_says_why()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			var services = Directory.GetFiles(Path.Combine(d!.FullName, "CrossBuy", "BL", "Hospital"), "*.cs")
				.ToDictionary(f => Path.GetFileNameWithoutExtension(f), f => Methods(File.ReadAllText(f)), StringComparer.Ordinal);
			int edges = 0; var unmasked = new SortedSet<string>(StringComparer.Ordinal); var masked = new HashSet<string>(StringComparer.Ordinal);
			foreach (var page in Directory.GetFiles(Path.Combine(d.FullName, "CrossBuy", "BL", "Platform", "Ai", "Pages"), "*.cs"))
			{
				var s = File.ReadAllText(page);
				var types = Regex.Matches(s, @"\b(Hospital\w*Service)\b").Select(m => m.Groups[1].Value).Where(services.ContainsKey).ToHashSet();
				var calls = Regex.Matches(s, @"\.(\w+Async)\(").Select(m => m.Groups[1].Value).ToHashSet();
				foreach (var t in types)
					foreach (var m in calls.Where(services[t].ContainsKey))
					{
						edges++;
						var text = Reach(services[t], m);
						if (!PatientRead.IsMatch(text) || !Regex.IsMatch(text, @"\.Name\b|\.NameEn\b|\.FullName\b")) continue;
						if (MaskSource.IsMatch(text)) masked.Add(Path.GetFileNameWithoutExtension(page) + " -> " + t + "." + m);
						else if (!AiCallNotARegister.ContainsKey(t + "." + m)) unmasked.Add(Path.GetFileNameWithoutExtension(page) + " -> " + t + "." + m);
					}
			}
			Assert.True(edges >= 70, $"only {edges} page-to-method calls found: the scan is broken");
			// a known path, masked one call away (BoardAsync -> DayAsync -> MaskedAsync), is seen as masked
			Assert.Contains("FrontDeskPage -> HospitalOutpatientService.BoardAsync", masked);
			foreach (var n in AiCallNotARegister) Assert.False(string.IsNullOrWhiteSpace(n.Value), n.Key);
			Assert.True(unmasked.Count == 0, "an assistant page calls a method that names patients unmasked: " + string.Join("; ", unmasked));
		}

		[Fact]
		public void The_read_pattern_catches_every_way_of_reaching_a_patient()
		{
			foreach (var s in new[] { "db.HospitalPatients.AsNoTracking()", "_db.Set<HospitalPatient>()", "db.Set<CrossBuy.Models.Context.Hospital.HospitalPatient>()",
				"d.Patient.Name", "x.Patient.NameEn", "q.Include(x => x.Patient)", "select new { a.ID, a.Patient }", "FROM dbo.HospitalPatients p", "JOIN [dbo].[HospitalPatients] p" })
				Assert.True(PatientRead.IsMatch(s), s);
			foreach (var s in new[] { "Sources = new[] { \"HospitalLabOrders\", \"HospitalPatients\" }", "EntityRegistry.HospitalPatient", "HospitalPatientService" })
				Assert.False(PatientRead.IsMatch(s), s);
		}

		[Fact]
		public void The_second_registers_batch_searches_a_hidden_file_by_its_number_only()
		{
			// a case list and the vaccine due list: a hidden file is found by its exact MRN, never by its name or phone
			Assert.Contains("|| (hidden.Contains(x.c.PatientId) ? x.Mrn == s", Src("CrossBuy/BL/Hospital/HospitalInfectionService.cs"));
			Assert.Contains("pq.Where(x => hidden.Contains(x.ID) ? x.Mrn == s", Src("CrossBuy/BL/Hospital/HospitalImmunizationService.cs"));
			// the consultant's own grants are the permission itself: not masked
			var ec = Src("CrossBuy/BL/Hospital/HospitalExternalConsultService.cs");
			var mine = ec[ec.IndexOf("MyGrantsAsync(", StringComparison.Ordinal)..];
			mine = mine[..mine.IndexOf("\n\t\t}", StringComparison.Ordinal)];
			Assert.DoesNotContain("HospitalNameMask", mine);
			// the staff waitlist board has no board without its mask
			Assert.Contains("_access ?? throw new InvalidOperationException(\"the waitlist board needs the access service\")", Src("CrossBuy/BL/Hospital/HospitalPortalWaitlistService.cs"));
			Assert.Contains("SmtpHospitalPortalMailer>(HttpContext.RequestServices), _access);", Src("CrossBuy/Controllers/HospitalController.Waitlist.cs"));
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

		[Fact]
		public void Every_text_parameter_is_a_kind_or_says_what_it_is()
		{
			var unknown = new List<string>();
			foreach (var (m, _) in GetActions())
			{
				var a = m.GetCustomAttribute<HospitalRecordAttribute>();
				foreach (var p in m.GetParameters().Where(p => p.ParameterType == typeof(string)))
				{
					if (p.GetCustomAttribute<FromBodyAttribute>() != null) continue;
					if (a?.KindParameter == p.Name) continue;
					if (!NotARecordText.ContainsKey(p.Name!)) unknown.Add(m.Name + "(" + p.Name + ")");
				}
			}
			Assert.True(unknown.Count == 0, "a text parameter nobody has named: " + string.Join(", ", unknown));
			Assert.All(NotARecordText.Values.Concat(NotARecordNumber.Values), r => Assert.False(string.IsNullOrWhiteSpace(r)));
		}

		[Fact]
		public void The_gate_names_the_file_by_its_number_only()
		{
			var v = Src("CrossBuy/Views/Hospital/BreakGlassGate.cshtml");
			Assert.DoesNotContain("Model.Name", v);   // Model.NameEn included
			Assert.Contains("HospitalNameMask.Ar, CrossBuy.BL.Hospital.HospitalNameMask.En", v);
			Assert.Contains("@Model.Mrn", v);
			// and the wristband scan answers another restricted file by its number
			var n = Src("CrossBuy/Controllers/HospitalController.Nursing.cs");
			Assert.Contains("DisplayName.Of(mask.Name(p.ID, p.Name), mask.NameEn(p.ID, p.NameEn))", n);
		}
	}
}
