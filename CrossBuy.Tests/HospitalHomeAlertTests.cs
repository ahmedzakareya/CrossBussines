using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai.Pages;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// p137 — home readings, stage 3: alert limits and the care team's task. DATABASE-FREE: the rules (limits, what is
	/// outside, the day's key, who gets the task, the task's words), the refusals, the company filter's two sites, the merge
	/// list, the slice parity and the assistant's reading of the question, read from the code and the slice text.
	public class HospitalHomeAlertTests
	{
		private static HospitalPortalSettings S() => new() { CompanyId = 1, HomeReadings = true };

		private static HospitalHomeReading Bp(int sys, int dia, int? pulse = null) =>
			new() { CompanyId = 1, PatientId = 42, Kind = HospitalHomeReadingKind.BloodPressure, Systolic = sys, Diastolic = dia, Pulse = pulse, MeasuredAt = new DateTime(2026, 12, 27, 7, 0, 0) };

		private static HospitalHomeReading Glu(int mg) =>
			new() { CompanyId = 1, PatientId = 42, Kind = HospitalHomeReadingKind.Glucose, GlucoseMgDl = mg, MealTiming = HospitalHomeMealTiming.Fasting, MeasuredAt = new DateTime(2026, 12, 27, 7, 0, 0) };

		private static string Src(string rel) => File.ReadAllText(Path.Combine(TestSourceRoot.Find(), "CrossBuy", rel));

		// ---------------- the limits ----------------

		[Fact]
		public void Without_the_doctors_limits_the_hospitals_defaults_apply()
		{
			var l = HospitalHomeAlertRules.Effective(S(), null);
			Assert.False(l.Own);
			Assert.Equal((90, 160, 50, 100, 45, 120, 70, 300), (l.SysLow, l.SysHigh, l.DiaLow, l.DiaHigh, l.PulseLow, l.PulseHigh, l.GlucoseLow, l.GlucoseHigh));
		}

		[Fact]
		public void The_doctors_limits_replace_the_defaults_for_that_patient()
		{
			var own = new HospitalHomeReadingLimit { PatientId = 42, SysLow = 100, SysHigh = 140, DiaLow = 60, DiaHigh = 90, PulseLow = 50, PulseHigh = 100, GlucoseLow = 80, GlucoseHigh = 200, SetAt = new DateTime(2026, 12, 27) };
			var l = HospitalHomeAlertRules.Effective(S(), own);
			Assert.True(l.Own);
			Assert.Equal(140, l.SysHigh);
			Assert.Equal(new[] { "sys" }, HospitalHomeAlertRules.Outside(l, Bp(150, 85)));   // within the defaults, outside the patient's own
		}

		[Fact]
		public void Only_a_value_strictly_outside_a_limit_is_out_of_range()
		{
			var l = HospitalHomeAlertRules.Effective(S(), null);
			Assert.Empty(HospitalHomeAlertRules.Outside(l, Bp(160, 100, 120)));   // on the limits: within
			Assert.Empty(HospitalHomeAlertRules.Outside(l, Bp(120, 80)));
			Assert.Equal(new[] { "sys", "dia", "pulse" }, HospitalHomeAlertRules.Outside(l, Bp(161, 101, 121)));
			Assert.Equal(new[] { "sys" }, HospitalHomeAlertRules.Outside(l, Bp(89, 60)));
			Assert.Equal(new[] { "glucose" }, HospitalHomeAlertRules.Outside(l, Glu(69)));
			Assert.Equal(new[] { "glucose" }, HospitalHomeAlertRules.Outside(l, Glu(301)));
			Assert.Empty(HospitalHomeAlertRules.Outside(l, Glu(110)));
		}

		[Theory]
		[InlineData(90, 90, "sysHigh", "The upper limit must be above the lower one")]
		[InlineData(30, 160, "sysLow", "An alert limit is {0} to {1}")]
		[InlineData(90, 400, "sysHigh", "An alert limit is {0} to {1}")]
		public void A_limit_out_of_its_bounds_or_crossed_is_refused_under_its_field(int low, int high, string field, string error)
		{
			var r = HospitalHomeAlertRules.Refusal(new HospitalHomeLimitsInput { SysLow = low, SysHigh = high, DiaLow = 50, DiaHigh = 100, PulseLow = 45, PulseHigh = 120, GlucoseLow = 70, GlucoseHigh = 300 });
			Assert.NotNull(r);
			Assert.Equal(field, r!.Field);
			Assert.Equal(error, r.Error);
		}

		[Fact]
		public void The_settings_defaults_are_refused_under_the_settings_own_fields()
		{
			Assert.Null(HospitalHomeAlertRules.SettingsRefusal(S()));
			var s = S(); s.HomeAlertGlucoseLow = 300;
			Assert.Equal("homeAlertGlucoseHigh", HospitalHomeAlertRules.SettingsRefusal(s)!.Field);
			Assert.Contains("HospitalHomeAlertRules.SettingsRefusal(input)", Src(Path.Combine("BL", "Hospital", "HospitalPortalRulesService.cs")));
		}

		// ---------------- one task a day, and who gets it ----------------

		[Fact]
		public void The_days_key_is_per_patient_per_ward_day_and_fits_the_log()
		{
			var k = HospitalHomeAlertRules.Key(42, new DateTime(2026, 12, 27, 23, 59, 0));
			Assert.Equal("HospHome:42:20261227", k);
			Assert.NotEqual(k, HospitalHomeAlertRules.Key(42, new DateTime(2026, 12, 28)));
			Assert.NotEqual(k, HospitalHomeAlertRules.Key(43, new DateTime(2026, 12, 27)));
			Assert.True(HospitalHomeAlertRules.Key(int.MaxValue, new DateTime(2026, 12, 27)).Length <= 80);   // TaskAutoLogs.RuleKey nvarchar(80)
			var raise = Body(Src(Path.Combine("BL", "Hospital", "HospitalHomeAlerts.cs")), "public async Task<bool> RaiseAsync(");
			Assert.Contains("HospitalNursingService.UtcToWard(nowUtc).Date", raise);   // the ward's day the reading arrived on
			Assert.Contains("_db.TaskAutoLogs.AsNoTracking().AnyAsync(l => l.CompanyId == companyId && l.RuleKey == key", raise);   // made once
			Assert.Contains("catch (DbUpdateException)", raise);   // a second reading at the same moment meets the unique key
		}

		[Theory]
		[InlineData(7, null, 9, 11, 7, HospitalHomeAlertAssign.Attending)]
		[InlineData(null, 8, 9, 11, 8, HospitalHomeAlertAssign.PrimaryDoctor)]
		[InlineData(null, null, 9, 11, 9, HospitalHomeAlertAssign.LastVisit)]
		[InlineData(null, null, null, 11, 11, HospitalHomeAlertAssign.Settings)]   // p137b: the person the settings name
		[InlineData(0, 0, 0, 11, 11, HospitalHomeAlertAssign.Settings)]
		[InlineData(null, null, null, null, 0, HospitalHomeAlertAssign.Desk)]
		[InlineData(0, 0, 0, 0, 0, HospitalHomeAlertAssign.Desk)]
		public void The_task_goes_to_the_first_step_that_applies(int? attending, int? primary, int? lastVisit, int? named, int emp, string why)
		{
			Assert.Equal((emp, why), HospitalHomeAlertRules.Assignee(attending, primary, lastVisit, named));
			var (_, _, d) = HospitalHomeAlertRules.TaskText("MRN-100042", 42, why);
			// the step is on the task, so a wrong pick shows; an unassigned task says it is unassigned
			string ar = why == HospitalHomeAlertAssign.Desk ? "لم تُسند لأحد لأن: " : "أُسندت لأن: ", en = why == HospitalHomeAlertAssign.Desk ? "Not assigned to anyone, because: " : "Assigned because: ";
			Assert.Contains(ar + HospitalHomeAlertRules.Why(why).Ar, d);
			Assert.Contains(en + HospitalHomeAlertRules.Why(why).En, d);
		}

		[Fact]
		public void The_settings_step_and_the_unassigned_task_say_what_Primary_wrote()
		{
			var (_, _, named) = HospitalHomeAlertRules.TaskText("MRN-100042", 42, HospitalHomeAlertAssign.Settings);
			Assert.Contains("أُسندت لأن: لا طبيب معالج ولا زيارة؛ المسؤول المحدد في الإعدادات.", named);
			var (_, _, none) = HospitalHomeAlertRules.TaskText("MRN-100042", 42, HospitalHomeAlertAssign.Desk);
			Assert.StartsWith("لم تُسند لأحد لأن:", none);
			Assert.Contains("Not assigned to anyone", none);
			Assert.DoesNotContain("أُسندت لأن", none);
			Assert.Contains("/Hospital/Patient/42#pfVitals", none);
		}

		[Fact]
		public void Only_clinical_staff_may_be_named_and_the_one_named_is_checked_again_when_a_reading_arrives()
		{
			// reception and the cashier read the administrative file only: an alert about values never goes to them
			Assert.DoesNotContain(HospitalRoles.HospitalReception, HospitalHomeAlertRules.ClinicalRoles);
			Assert.DoesNotContain(HospitalRoles.HospitalCashier, HospitalHomeAlertRules.ClinicalRoles);
			Assert.DoesNotContain(HospitalRoles.HospitalCashSupervisor, HospitalHomeAlertRules.ClinicalRoles);   // SQL-205
			foreach (var r in new[] { HospitalRoles.HospitalDoctor, HospitalRoles.HospitalNurse, HospitalRoles.HospitalAdministrator, HospitalRoles.HospitalStaff })
				Assert.Contains(r, HospitalHomeAlertRules.ClinicalRoles);
			Assert.Equal(HospitalRoles.All.Count - 3, HospitalHomeAlertRules.ClinicalRoles.Count);
			var src = Src(Path.Combine("BL", "Hospital", "HospitalHomeAlerts.cs"));
			var raise = Body(src, "public async Task<bool> RaiseAsync(");
			Assert.Contains("s.HomeAlertEmployeeId is int named && await QualifiesAsync(_db, _roles, companyId, named, nowUtc, ct) ? named : null", raise);   // a role taken away since: unassigned
			var staff = Body(src, "public static IQueryable<int> ClinicalStaff(");
			foreach (var v in new[] { "e.EmpCompanyID == companyId", "e.IsActive", "a.CompanyID == companyId", "a.Scope == EntityRegistry.ScopeHospital", "a.IsActive", "a.ValidTo == null || a.ValidTo > nowUtc", "roles.Contains(a.Role)" })
				Assert.Contains(v, staff);
			var save = Body(Src(Path.Combine("BL", "Hospital", "HospitalPortalRulesService.cs")), "public async Task<HospitalResult> SaveSettingsAsync(");
			Assert.Contains("HospitalHomeAlertService.QualifiesAsync(_db, _roles, ctx.CompanyId, named, nowUtc, ct)", save);   // the save checks, not only the picker
			Assert.Contains("HospitalResult.FailAt(HospitalHomeAlertRules.OwnerField, HospitalHomeAlertRules.OwnerRefused)", save);   // in red under the picker
			Assert.Contains("row.HomeAlertEmployeeId = input.HomeAlertEmployeeId;", save);
		}

		// ---------------- p137c: who may be named while the hospital has no roles configured ----------------

		[Theory]
		[InlineData(true, true, false, false, true)]    // a current clinical hospital role
		[InlineData(true, true, true, false, true)]
		[InlineData(true, false, true, true, true)]     // bootstrap-open, an active practitioner linked to the employee (cairo.staff, practitioner 4)
		[InlineData(true, false, true, false, false)]   // bootstrap-open, a hypermarket cashier: active, no hospital role, no practitioner record
		[InlineData(true, false, false, true, false)]   // roles configured: a practitioner record alone no longer qualifies
		[InlineData(false, true, true, true, false)]    // an employee who left
		public void A_practitioner_qualifies_only_while_the_hospital_is_open_and_a_cashier_never(bool active, bool clinical, bool open, bool practitioner, bool expected)
			=> Assert.Equal(expected, HospitalHomeAlertRules.Qualifies(active, clinical, open, practitioner));

		private sealed class FakeRoles : IPlatformRoleDirectory
		{
			private readonly bool _configured, _enforced;
			public readonly List<string> Asked = new();
			public FakeRoles(bool configured, bool enforced) { _configured = configured; _enforced = enforced; }
			public Task<IReadOnlyList<RoleGrant>> RolesAsync(CrossBuy.Models.Platform.BusinessContext context, string scope, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<RoleGrant>>(Array.Empty<RoleGrant>());
			public Task<IReadOnlyList<int>> EmployeeIdsForRoleAsync(int companyId, string scope, string role, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<int>>(Array.Empty<int>());
			public Task<bool> AnyConfiguredAsync(int companyId, string scope, CancellationToken cancellationToken = default) { Asked.Add("configured:" + scope); return Task.FromResult(_configured); }
			public Task<bool> EnforcedAsync(int companyId, string scope, CancellationToken cancellationToken = default) { Asked.Add("enforced:" + scope); return Task.FromResult(_enforced); }
		}

		[Theory]
		[InlineData(false, false, true)]   // nothing configured, nothing required: the module lets everyone in
		[InlineData(true, false, false)]
		[InlineData(false, true, false)]   // the administrator made roles required
		[InlineData(true, true, false)]
		public async Task Open_is_the_role_directorys_own_answer_for_the_hospital_scope(bool configured, bool enforced, bool open)
		{
			var d = new FakeRoles(configured, enforced);
			Assert.Equal(open, await HospitalHomeAlertService.HospitalOpenAsync(d, 1));
			Assert.Contains("configured:" + EntityRegistry.ScopeHospital, d.Asked);
			Assert.False(await HospitalHomeAlertService.HospitalOpenAsync(null, 1));   // no directory: closed, so nobody qualifies by a practitioner record
		}

		[Fact]
		public void The_practitioner_branch_is_the_sg104_link_and_the_directory_reaches_every_door()
		{
			var src = Src(Path.Combine("BL", "Hospital", "HospitalHomeAlerts.cs"));
			var q = Body(src, "public static async Task<bool> QualifiesAsync(");
			Assert.Contains("OfEmployee(companyId, employeeId, activeOnly: true)", q);
			Assert.Contains("e.ID == employeeId && e.EmpCompanyID == companyId && e.IsActive", q);
			Assert.Contains("HospitalHomeAlertRules.Qualifies(active, clinical, open, practitioner)", q);
			var n = Body(src, "public static async Task<IReadOnlyList<int>> NamableAsync(");
			Assert.Contains("if (await HospitalOpenAsync(roles, companyId, ct))", n);
			foreach (var v in new[] { "from p in db.HospitalPractitioners", "p.CompanyId == companyId && p.IsActive", "e.EmpCompanyID == companyId && e.IsActive" }) Assert.Contains(v, n);   // never every employee
			// the role directory reaches the save, the picker and the reading's alert
			Assert.Contains("CrossBuy.BL.Platform.IPlatformRoleDirectory? roles = null) { _db = db; _access = access; _roles = roles; }", Src(Path.Combine("BL", "Hospital", "HospitalPortalRulesService.cs")));
			Assert.Contains("HospitalHomeAlertService.NamableAsync(_db, _roles, ctx.CompanyId, nowUtc, ct)", Src(Path.Combine("BL", "Hospital", "HospitalPortalRulesService.cs")));
			Assert.Contains("new HospitalHomeAlertService(_db, _notify, _roles).RaiseAsync(", Src(Path.Combine("BL", "Hospital", "HospitalHomeReadings.cs")));
			Assert.Contains("GetService(typeof(CrossBuy.BL.Platform.IPlatformRoleDirectory))", Src(Path.Combine("Controllers", "PatientPortalController.Readings.cs")));
			Assert.Contains("ActivatorUtilities.CreateInstance<HospitalPortalRulesService>(HttpContext.RequestServices)", Src(Path.Combine("Controllers", "HospitalController.PortalRules.cs")));   // the settings screen gets it from DI
		}

		[Fact]
		public void The_settings_card_says_in_red_when_no_one_is_named()
		{
			var v = Src(Path.Combine("Views", "Hospital", "PortalSettings.cshtml"));
			Assert.Contains("name=\"homeAlertEmployeeId\"", v);
			Assert.Contains("<div class=\"text-danger fw-semibold fs-7 mt-2\" data-alert-owner-missing>", v);
			Assert.Contains("T[\"No one is named for home-reading alerts\"]", v);
			Assert.Contains("body.homeAlertEmployeeId = parseInt(", v);
		}

		[Fact]
		public void The_named_persons_column_is_SQL_194s_nullable_key_to_Employee()
		{
			var sql = HospitalSliceParity.Slice("hospital_home_alert_owner.sql");
			Assert.Contains("ALTER TABLE dbo.HospitalPortalSettings ADD HomeAlertEmployeeId int NULL CONSTRAINT FK_HospitalPortalSettings_HomeAlertEmployee REFERENCES dbo.Employee(ID);", sql);
			Assert.Contains("THROW 53912", sql);
			Assert.Contains("THROW 53913", sql);
			Assert.Contains("COL_LENGTH('dbo.HospitalPortalSettings', 'HomeAlerts') IS NULL", sql);   // SQL-193 first
			Assert.Equal(new[] { "Employee" }, HospitalSliceParity.CheckedPrerequisites(sql));
			Assert.Equal(typeof(int?), typeof(HospitalPortalSettings).GetProperty(nameof(HospitalPortalSettings.HomeAlertEmployeeId))!.PropertyType);
			Assert.Null(new HospitalPortalSettings().HomeAlertEmployeeId);   // no default: nobody is named until the hospital names someone
		}

		[Fact]
		public void The_task_carries_the_file_number_the_line_and_the_link_and_never_a_value()
		{
			var (ar, en, d) = HospitalHomeAlertRules.TaskText("MRN-100042", 42, HospitalHomeAlertAssign.Attending);
			Assert.Equal("MRN-100042 · قراءة منزلية خارج الحدود", ar);
			Assert.Equal("MRN-100042 · Home reading out of range", en);
			Assert.Contains("/Hospital/Patient/42#pfVitals", d);
			foreach (var word in new[] { "mmHg", "mg/dL", "NEWS2", "ضغط", "سكر", "pressure", "sugar", "glucose", "pulse" })
				Assert.DoesNotContain(word, ar + en + d, StringComparison.OrdinalIgnoreCase);
			// the task and its notice are made from the file number, the patient and the step only: no reading's value reaches them
			var raise = Body(Src(Path.Combine("BL", "Hospital", "HospitalHomeAlerts.cs")), "public async Task<bool> RaiseAsync(");
			var made = raise[raise.IndexOf("var task = new TaskItem", StringComparison.Ordinal)..];
			foreach (var v in new[] { "Systolic", "Diastolic", "Pulse", "GlucoseMgDl", "Diagnosis", ".Name" }) Assert.DoesNotContain(v, made);
			Assert.Contains("EntityType = EntityRegistry.HospitalPatient", made);   // its Open goes through the file's own gate
			Assert.Contains("Origin = TaskOrigins.Rule", made);
		}

		[Fact]
		public void The_reading_is_saved_first_and_the_patient_is_told_only_when_the_team_was()
		{
			var save = Body(Src(Path.Combine("BL", "Hospital", "HospitalHomeReadings.cs")), "public async Task<HospitalResult> SaveAsync(");
			int saved = save.IndexOf("await _db.SaveChangesAsync(ct);", StringComparison.Ordinal), raised = save.IndexOf("RaiseAsync(", StringComparison.Ordinal);
			Assert.True(saved > 0 && raised > saved);
			Assert.Contains("Notice = told ? HospitalHomeAlertRules.Told : null", save);
			Assert.False(new HospitalHomeAlertService(null!).RaiseAsync(1, new HospitalPortalSettings { HomeReadings = false }, Bp(200, 120), DateTime.UtcNow).Result);   // off: nothing
			Assert.False(new HospitalHomeAlertService(null!).RaiseAsync(1, new HospitalPortalSettings { HomeReadings = true, HomeAlerts = false }, Bp(200, 120), DateTime.UtcNow).Result);
			var view = File.ReadAllText(Path.Combine(TestSourceRoot.Find(), "CrossBuy", "Views", "PatientPortal", "Readings.cshtml"));
			Assert.Contains("data-hr-told", view);
			Assert.Contains("told = r.Notice == null ? null : _t[r.Notice].Value", Src(Path.Combine("Controllers", "PatientPortalController.Readings.cs")));
		}

		[Fact]
		public void The_doctors_form_is_behind_consult_and_the_records_gate()
		{
			var c = Src(Path.Combine("Controllers", "HospitalController.HomeLimits.cs"));
			Assert.Contains("[HttpPost(\"Patient/{id:int}/HomeLimits\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]", c);
			Assert.Contains("[HospitalRecord(HospitalRecordKind.Patient, \"id\")]", c);
			Assert.DoesNotContain("HospitalReceptionAllowed", c);
			Assert.Contains("ViewBag.CanHomeLimits = ViewBag.CanClinical == true && ViewBag.CanConsult == true;", Src(Path.Combine("Controllers", "HospitalController.Patients.cs")));
		}

		// ---------------- isolation, merge, parity ----------------

		[Fact]
		public void The_company_filter_is_declared_at_both_of_its_sites()
		{
			Assert.Contains(nameof(HospitalHomeReadingLimit), CompanyQueryFilters.PilotEntities);
			var filters = Src(Path.Combine("BL", "Platform", "CompanyQueryFilters.cs")).Replace("\r\n", "\n");
			Assert.Contains("builder.Entity<CrossBuy.Models.Context.Hospital.HospitalHomeReadingLimit>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany\n                || e.CompanyId == db.CompanyScope.FilterCompanyId);", filters);
			Assert.DoesNotContain("HasQueryFilter", Src(Path.Combine("Models", "Context", "Hospital", "HospitalHomeReading.cs")));
		}

		[Fact]
		public void A_patient_merge_moves_the_limits_and_keeps_the_survivors()
		{
			Assert.Contains(HospitalPatientMergeRules.PatientTables, t => t.Entity == typeof(HospitalHomeReadingLimit) && t.Table == "HospitalHomeReadingLimits");
			var merge = Src(Path.Combine("BL", "Hospital", "HospitalPatientMergeService.cs"));
			int del = merge.IndexOf("x.PatientId == d.ID).ExecuteDeleteAsync(ct);", StringComparison.Ordinal);
			Assert.True(del > 0 && del < merge.IndexOf("foreach (var (_, table) in HospitalPatientMergeRules.PatientTables)", StringComparison.Ordinal));
		}

		private static string Slice() => HospitalSliceParity.Slice("hospital_home_alerts.sql");
		private static Microsoft.EntityFrameworkCore.Metadata.IModel Model() => HospitalSliceParity.Model(HospitalHomeReadingModel.Configure);

		[Fact]
		public void The_model_names_the_table_its_slice_creates() => HospitalSliceParity.NamesItsTable(Model(), Slice(), typeof(HospitalHomeReadingLimit), "HospitalHomeReadingLimits");

		[Fact]
		public void Every_column_is_read_in_the_type_its_slice_creates() => HospitalSliceParity.ColumnsMatch(Model(), Slice(), typeof(HospitalHomeReadingLimit), "HospitalHomeReadingLimits");

		[Fact]
		public void The_slice_checks_its_prerequisites_and_reads_itself_back()
		{
			Assert.Contains("THROW 53910", Slice());
			Assert.Contains("THROW 53911", Slice());
			Assert.Contains("CREATE UNIQUE INDEX IX_HospitalHomeReadingLimits_CompanyId_PatientId ON dbo.HospitalHomeReadingLimits (CompanyId, PatientId);", Slice());
			Assert.Contains("CHECK (SysLow < SysHigh AND DiaLow < DiaHigh AND PulseLow < PulseHigh AND GlucoseLow < GlucoseHigh)", Slice());
			Assert.Contains("COL_LENGTH('dbo.HospitalPortalSettings', 'HomeReadings') IS NULL", Slice());   // SQL-189 first
		}

		[Fact]
		public void The_models_alert_defaults_are_the_slices_defaults()
		{
			var d = new HospitalPortalSettings();
			// p137b's HomeAlertEmployeeId is a nullable key with no default: its own test below holds it to SQL-194
			var alerts = typeof(HospitalPortalSettings).GetProperties().Where(p => p.Name.StartsWith("HomeAlert") && p.Name != nameof(HospitalPortalSettings.HomeAlertEmployeeId)).ToList();
			Assert.Equal(9, alerts.Count);
			foreach (var p in alerts)
			{
				var m = Regex.Match(Slice(), $@"ADD {p.Name} \w+ NOT NULL CONSTRAINT DF_HospitalPortalSettings_{p.Name} DEFAULT (\d+);");
				Assert.True(m.Success, p.Name + " has no default in the slice");
				var model = p.GetValue(d) switch { bool b => b ? "1" : "0", var v => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) };
				Assert.Equal(model, m.Groups[1].Value);
			}
			Assert.Null(HospitalHomeAlertRules.SettingsRefusal(d));   // the defaults pass their own rule
		}

		// ---------------- the assistant ----------------

		[Theory]
		[InlineData("آخر قراءات المريض المنزلية MRN-100042", true)]
		[InlineData("قراءات منزلية للملف MRN-100042", true)]
		[InlineData("latest home readings MRN-100042", true)]
		[InlineData("آخر قراءات المريض", false)]
		[InlineData("مين في البيت", false)]
		public void The_assistant_hears_a_question_about_home_readings(string q, bool asks) => Assert.Equal(asks, HospitalHomeReadingAnswers.AsksHome(q));

		[Fact]
		public void The_assistant_marks_a_reading_outside_the_limits_and_reads_no_name()
		{
			var l = HospitalHomeAlertRules.Effective(S(), null);
			var r = Bp(172, 96, 88);
			var line = HospitalHomeReadingAnswers.Line(r, HospitalHomeAlertRules.Outside(l, r));
			Assert.Contains("172/96", line.Ar);
			Assert.Contains("خارج حدود التنبيه", line.Ar);
			Assert.Contains("outside the alert limits", line.En);
			Assert.DoesNotContain("خارج", HospitalHomeReadingAnswers.Line(Bp(120, 80), Array.Empty<string>()).Ar);
			var src = Src(Path.Combine("BL", "Platform", "Ai", "Pages", "HospitalHomeReadingAnswers.cs"));
			Assert.DoesNotMatch(@"\.Name\b|\.NameEn\b|\.FullName\b", src);   // by the file number only
			Assert.Contains("HospitalActions.ClinicalRead", src);
			Assert.Contains("HospitalDocumentGate.OpensAsync(", src);
			Assert.Contains("HospitalAccessTrail.RefusedAsync(", src);
			Assert.Contains("HospitalHomeReadingAnswers.AnswerAsync(_sp, ctx, question, ct)", Src(Path.Combine("BL", "Platform", "Ai", "Pages", "FrontDeskPage.cs")));
		}

		private static string Body(string src, string signature)
		{
			int i = src.IndexOf(signature, StringComparison.Ordinal);
			Assert.True(i >= 0, signature + " not found");
			int j = src.IndexOf("\n\t\t}", i, StringComparison.Ordinal);
			return src[i..j];
		}
	}
}
