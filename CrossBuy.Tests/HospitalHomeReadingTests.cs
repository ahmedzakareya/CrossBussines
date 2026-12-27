using System.Reflection;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Controllers;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Xunit;

namespace CrossBuy.Tests
{
	/// p136 — home readings, stage 1. DATABASE-FREE: the rules, the settings, the ownership pins, the company filter's two
	/// sites, the merge list and the slice parity, read from the code and the slice text.
	public class HospitalHomeReadingTests
	{
		private static readonly DateTime Now = new(2026, 12, 26, 10, 0, 0);
		private static HospitalPortalSettings S() => new() { CompanyId = 1, HomeReadings = true };

		private static HospitalHomeReadingInput Bp(int? sys = 128, int? dia = 82, int? pulse = 70) => new()
		{ Kind = HospitalHomeReadingKind.BloodPressure, Systolic = sys, Diastolic = dia, Pulse = pulse, MeasuredAt = Now.AddHours(-1), Token = "t-1" };

		private static HospitalHomeReadingInput Glu(decimal? g = 110, string? meal = HospitalHomeMealTiming.Fasting) => new()
		{ Kind = HospitalHomeReadingKind.Glucose, Glucose = g, MealTiming = meal, MeasuredAt = Now.AddHours(-1), Token = "t-2" };

		private static string Src(string rel) => File.ReadAllText(Path.Combine(TestSourceRoot.Find(), "CrossBuy", rel));

		// ---------------- what may be entered ----------------

		[Fact]
		public void A_plausible_reading_of_either_kind_is_accepted()
		{
			Assert.Null(HospitalHomeReadingRules.Refusal(S(), Bp(), Now));
			Assert.Null(HospitalHomeReadingRules.Refusal(S(), Bp(pulse: null), Now));   // the pulse is optional
			Assert.Null(HospitalHomeReadingRules.Refusal(S(), Glu(), Now));
		}

		[Theory]
		[InlineData(null, 80, 70, "systolic", "Enter the upper (systolic) pressure")]
		[InlineData(261, 80, 70, "systolic", "The upper pressure is {0} to {1}")]
		[InlineData(59, 40, 70, "systolic", "The upper pressure is {0} to {1}")]
		[InlineData(120, null, 70, "diastolic", "Enter the lower (diastolic) pressure")]
		[InlineData(120, 161, 70, "diastolic", "The lower pressure is {0} to {1}")]
		[InlineData(120, 120, 70, "diastolic", "The lower pressure must be below the upper one")]
		[InlineData(120, 80, 221, "pulse", "The pulse is {0} to {1}")]
		[InlineData(120, 80, 29, "pulse", "The pulse is {0} to {1}")]
		public void A_blood_pressure_refusal_stands_under_its_own_field(int? sys, int? dia, int? pulse, string field, string error)
		{
			var r = HospitalHomeReadingRules.Refusal(S(), Bp(sys, dia, pulse), Now);
			Assert.NotNull(r);
			Assert.Equal((false, field, error), (r!.Ok, r.Field, r.Error));
		}

		[Fact]
		public void The_limits_are_the_hospitals_settings_not_constants()
		{
			var strict = S(); strict.HomeSysMax = 200; strict.HomePulseMin = 50;
			Assert.Null(HospitalHomeReadingRules.Refusal(S(), Bp(sys: 210), Now));   // within the defaults
			var r = HospitalHomeReadingRules.Refusal(strict, Bp(sys: 210), Now)!;
			Assert.Equal("systolic", r.Field);
			Assert.Equal(new object[] { 60, 200 }, r.Args);   // the message names the hospital's own limits
			Assert.Equal("pulse", HospitalHomeReadingRules.Refusal(strict, Bp(pulse: 45), Now)!.Field);
		}

		[Fact]
		public void Glucose_in_mmol_is_converted_and_its_limits_read_in_the_patients_unit()
		{
			var s = S(); s.HomeGlucoseUnit = HospitalGlucoseUnit.MmolL;
			Assert.Equal(101, HospitalHomeReadingRules.ToMgDl(5.6m, HospitalGlucoseUnit.MmolL));
			Assert.Equal(110, HospitalHomeReadingRules.ToMgDl(110m, HospitalGlucoseUnit.MgDl));
			Assert.Null(HospitalHomeReadingRules.Refusal(s, Glu(5.6m), Now));
			var r = HospitalHomeReadingRules.Refusal(s, Glu(110m), Now)!;   // 110 mmol/L = 1980 mg/dL: no device shows that
			Assert.Equal("glucose", r.Field);
			Assert.Equal(new object[] { "1.1", "33.3", "mmol/L" }, r.Args);   // Western digits and a full stop in every language
			Assert.Equal(101, HospitalHomeReadingRules.Row(s, Glu(5.6m), 1, 42, 9, Now).GlucoseMgDl);
		}

		[Fact]
		public void A_glucose_reading_needs_its_value_and_its_meal_timing()
		{
			Assert.Equal("glucose", HospitalHomeReadingRules.Refusal(S(), Glu(null), Now)!.Field);
			Assert.Equal("glucose", HospitalHomeReadingRules.Refusal(S(), Glu(19), Now)!.Field);
			Assert.Equal("glucose", HospitalHomeReadingRules.Refusal(S(), Glu(-5), Now)!.Field);
			Assert.Equal("mealTiming", HospitalHomeReadingRules.Refusal(S(), Glu(meal: null), Now)!.Field);
			Assert.Equal("mealTiming", HospitalHomeReadingRules.Refusal(S(), Glu(meal: "lunch"), Now)!.Field);
		}

		[Fact]
		public void The_time_is_neither_in_the_future_nor_older_than_the_hospital_allows()
		{
			var i = Bp(); i.MeasuredAt = Now.AddMinutes(4);
			Assert.Null(HospitalHomeReadingRules.Refusal(S(), i, Now));   // a phone a little ahead
			i.MeasuredAt = Now.AddMinutes(10);
			Assert.Equal(("measuredAt", "The measurement time is in the future"), (HospitalHomeReadingRules.Refusal(S(), i, Now)!.Field, HospitalHomeReadingRules.Refusal(S(), i, Now)!.Error));
			i.MeasuredAt = Now.AddDays(-31);
			Assert.Equal("measuredAt", HospitalHomeReadingRules.Refusal(S(), i, Now)!.Field);
			var s = S(); s.HomeMaxAgeDays = 60;
			Assert.Null(HospitalHomeReadingRules.Refusal(s, i, Now));
			i.MeasuredAt = null;
			Assert.Equal("measuredAt", HospitalHomeReadingRules.Refusal(S(), i, Now)!.Field);
		}

		[Fact]
		public void An_unknown_kind_or_a_missing_token_is_refused()
		{
			var i = Bp(); i.Kind = "weight";
			Assert.Equal("kind", HospitalHomeReadingRules.Refusal(S(), i, Now)!.Field);
			i = Bp(); i.Token = " ";
			Assert.NotNull(HospitalHomeReadingRules.Refusal(S(), i, Now));
			i.Token = new string('x', 37);
			Assert.NotNull(HospitalHomeReadingRules.Refusal(S(), i, Now));
		}

		// ---------------- whose reading it is ----------------

		[Fact]
		public void The_row_takes_its_patient_account_and_company_from_the_caller_and_keeps_only_its_own_kind()
		{
			var i = Bp(); i.Glucose = 300; i.MealTiming = HospitalHomeMealTiming.AfterMeal;   // a crafted body: glucose on a blood pressure
			var row = HospitalHomeReadingRules.Row(S(), i, 1, 42, 9, Now);
			Assert.Equal((1, 42, 9), (row.CompanyId, row.PatientId, row.AccountId));
			Assert.Equal((128, 82, 70), (row.Systolic!.Value, row.Diastolic!.Value, row.Pulse!.Value));
			Assert.Null(row.GlucoseMgDl); Assert.Null(row.MealTiming);
			Assert.Equal(HospitalHomeReadingSource.Portal, row.Source);
			Assert.Equal(HospitalNursingService.WardToUtc(i.MeasuredAt!.Value), row.MeasuredAt);   // stored in UTC
			var g = Glu(); g.Systolic = 150; g.Diastolic = 90; g.Pulse = 80;
			var grow = HospitalHomeReadingRules.Row(S(), g, 1, 42, 9, Now);
			Assert.Null(grow.Systolic); Assert.Null(grow.Diastolic); Assert.Null(grow.Pulse);
			Assert.Equal(110, grow.GlucoseMgDl);
		}

		[Fact]
		public void The_form_carries_no_patient_account_or_company_and_the_portal_reads_none_from_the_route()
		{
			var names = typeof(HospitalHomeReadingInput).GetProperties().Select(p => p.Name).ToList();
			Assert.DoesNotContain(names, n => n.Contains("Patient") || n.Contains("Account") || n.Contains("Company") || n.EndsWith("Id"));
			foreach (var name in new[] { "Readings", "SaveReading" })
			{
				var m = typeof(PatientPortalController).GetMethod(name, BindingFlags.Public | BindingFlags.Instance)!;
				Assert.All(m.GetParameters(), p => Assert.True(p.ParameterType == typeof(CancellationToken) || p.ParameterType == typeof(HospitalHomeReadingInput), name + "(" + p.Name + ")"));
			}
			var src = Src(Path.Combine("Controllers", "PatientPortalController.Readings.cs"));
			Assert.Contains("Home.SaveAsync(me.Ctx, me.Account,", src);
			Assert.Contains("Home.MineAsync(me.Ctx, me.Account,", src);
		}

		[Fact]
		public void Only_a_verified_account_with_its_own_file_sends_and_only_where_the_hospital_turned_it_on()
		{
			var acc = new HospitalPortalAccount { ID = 9, CompanyId = 1, PatientId = 42, Status = HospitalPortalAccountStatus.Verified };
			Assert.Null(HospitalHomeReadingService.AccountRefusal(S(), acc));
			Assert.Equal(HospitalHomeReadingRules.NotOn, HospitalHomeReadingService.AccountRefusal(new HospitalPortalSettings(), acc));   // off by default
			Assert.Equal(HospitalHomeReadingRules.NotVerified, HospitalHomeReadingService.AccountRefusal(S(), new HospitalPortalAccount { CompanyId = 1, PatientId = 42, Status = HospitalPortalAccountStatus.Unverified }));
			Assert.Equal(HospitalHomeReadingRules.NoFile, HospitalHomeReadingService.AccountRefusal(S(), new HospitalPortalAccount { CompanyId = 1, Status = HospitalPortalAccountStatus.Verified }));
		}

		[Fact]
		public async Task Another_companys_account_is_refused_before_anything_is_read()
		{
			var svc = new HospitalHomeReadingService(null!);   // never reached: the refusals come first
			var acc = new HospitalPortalAccount { ID = 9, CompanyId = 2, PatientId = 42, Status = HospitalPortalAccountStatus.Verified };
			var ctx = new BusinessContext { CompanyId = 1 };
			Assert.Equal("not_found", (await svc.SaveAsync(ctx, acc, S(), Bp(), Now, Now)).Error);
			Assert.Empty(await svc.MineAsync(ctx, acc));
			acc.CompanyId = 1; acc.Status = HospitalPortalAccountStatus.Unverified;
			Assert.Equal(HospitalHomeReadingRules.NotVerified, (await svc.SaveAsync(ctx, acc, S(), Bp(), Now, Now)).Error);
			acc.Status = HospitalPortalAccountStatus.Verified;
			Assert.Equal("systolic", (await svc.SaveAsync(ctx, acc, S(), Bp(sys: 400), Now, Now)).Field);
		}

		// ---------------- never NEWS2 ----------------

		[Fact]
		public void A_home_reading_is_never_written_as_an_observation_nor_scored()
		{
			var src = Src(Path.Combine("BL", "Hospital", "HospitalHomeReadings.cs"));
			foreach (var code in Regex.Split(src, "\n").Where(l => !l.TrimStart().StartsWith("//")))
			{
				Assert.DoesNotContain("HospitalObservation", code);
				Assert.DoesNotContain("News2", code);
			}
			// the trend keeps them in their own list, apart from the ward's observations
			var trend = new HospitalVitalTrend(Array.Empty<HospitalObservation>(), new Dictionary<int, string>(), new[]
			{
				new HospitalHomeReading { ID = 2, Kind = HospitalHomeReadingKind.BloodPressure, Systolic = 130, Diastolic = 85, MeasuredAt = Now.AddHours(-1) },
				new HospitalHomeReading { ID = 1, Kind = HospitalHomeReadingKind.Glucose, GlucoseMgDl = 101, MeasuredAt = Now.AddHours(-5) },
			});
			Assert.Empty(HospitalVitalTrendRules.Points(trend));
			Assert.Equal(new[] { 1, 2 }, HospitalVitalTrendRules.HomePoints(trend).Select(p => p.Id));   // oldest first
			Assert.Empty(HospitalVitalTrend.Empty.HomeReadings);
		}

		[Fact]
		public void The_doctor_reads_them_labelled_as_home_from_the_portal()
		{
			var partial = Src(Path.Combine("Views", "Shared", "_HospitalVitalTrend.cshtml"));
			Assert.Contains("@T[\"hr:source\"]", partial);
			Assert.Contains("never counted in NEWS2", partial);
			string Value(string suffix) => Regex.Match(Src(Path.Combine("Resources", $"HospitalResources{suffix}.resx")),
				@"<data name=""hr:source"" xml:space=""preserve"">\s*<value>([^<]*)</value>").Groups[1].Value;
			Assert.Equal("منزلية · من البوابة", Value(".ar"));
			Assert.Equal("Home · from the portal", Value(".en"));
			Assert.Equal("Home · from the portal", Value(""));
		}

		[Fact]
		public void The_meal_column_header_is_short_enough_not_to_be_clipped()
		{
			// p136c: the English header «When against a meal?» ran past the card's edge; the table says «Meal timing», the
			// Arabic keeps its words, and the portal's own question is unchanged
			var partial = Src(Path.Combine("Views", "Shared", "_HospitalVitalTrend.cshtml"));
			Assert.Contains("<th>@T[\"hr:meal timing\"]</th>", partial);
			Assert.DoesNotContain("When against a meal?", partial);
			string Value(string suffix) => Regex.Match(Src(Path.Combine("Resources", $"HospitalResources{suffix}.resx")),
				@"<data name=""hr:meal timing"" xml:space=""preserve"">\s*<value>([^<]*)</value>").Groups[1].Value;
			Assert.Equal("Meal timing", Value(".en"));
			Assert.Equal("Meal timing", Value(""));
			Assert.Equal("التوقيت بالنسبة إلى الوجبة", Value(".ar"));
			Assert.Equal("Repas", Value(".fr"));
			Assert.Contains("@T[\"When against a meal?\"]", Src(Path.Combine("Views", "PatientPortal", "Readings.cshtml")));
		}

		// ---------------- the hospital's settings ----------------

		[Fact]
		public void The_default_settings_are_accepted_and_each_bad_limit_names_its_field()
		{
			Assert.Null(HospitalHomeReadingRules.SettingsRefusal(new HospitalPortalSettings()));
			var s = new HospitalPortalSettings { HomeSysMin = 150, HomeSysMax = 140 };
			Assert.Equal(("homeSysMax", "The upper limit must be above the lower one"), (HospitalHomeReadingRules.SettingsRefusal(s)!.Field, HospitalHomeReadingRules.SettingsRefusal(s)!.Error));
			Assert.Equal("homeDiaMin", HospitalHomeReadingRules.SettingsRefusal(new HospitalPortalSettings { HomeDiaMin = 5 })!.Field);
			Assert.Equal("homePulseMax", HospitalHomeReadingRules.SettingsRefusal(new HospitalPortalSettings { HomePulseMax = 400 })!.Field);
			Assert.Equal("homeGlucoseMax", HospitalHomeReadingRules.SettingsRefusal(new HospitalPortalSettings { HomeGlucoseMax = 2000 })!.Field);
			Assert.Equal("homeMaxAgeDays", HospitalHomeReadingRules.SettingsRefusal(new HospitalPortalSettings { HomeMaxAgeDays = 0 })!.Field);
			Assert.Equal("homeGlucoseUnit", HospitalHomeReadingRules.SettingsRefusal(new HospitalPortalSettings { HomeGlucoseUnit = "g/L" })!.Field);
			// the settings screen saves them: the service copies every one
			var save = Src(Path.Combine("BL", "Hospital", "HospitalPortalRulesService.cs"));
			foreach (var p in typeof(HospitalPortalSettings).GetProperties().Where(p => p.Name.StartsWith("Home")))
				Assert.Contains($"row.{p.Name} = input.{p.Name};", save);
			Assert.Contains("HospitalHomeReadingRules.SettingsRefusal(input)", save);
		}

		[Fact]
		public void The_models_defaults_are_the_slices_defaults()
		{
			var sql = HospitalSliceParity.Slice("hospital_home_readings.sql");
			var d = new HospitalPortalSettings();
			// p137's alert columns (HomeAlert*) are SQL-193's: HospitalHomeAlertTests holds them to their own slice
			var homes = typeof(HospitalPortalSettings).GetProperties().Where(p => p.Name.StartsWith("Home") && !p.Name.StartsWith("HomeAlert")).ToList();
			Assert.Equal(11, homes.Count);
			foreach (var p in homes)
			{
				var m = Regex.Match(sql, $@"ADD {p.Name} \w+(?:\(\d+\))? NOT NULL CONSTRAINT DF_HospitalPortalSettings_{p.Name} DEFAULT '?([^';\s]+)'?;");
				Assert.True(m.Success, p.Name + " has no default in the slice");
				var model = p.GetValue(d) switch { bool b => b ? "1" : "0", var v => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) };
				Assert.Equal(model, m.Groups[1].Value);
			}
			Assert.False(d.HomeReadings);   // off: every company works as before
		}

		// ---------------- isolation, merge, parity ----------------

		[Fact]
		public void The_company_filter_is_declared_at_both_of_its_sites()
		{
			Assert.Contains(nameof(HospitalHomeReading), CompanyQueryFilters.PilotEntities);
			var filters = Src(Path.Combine("BL", "Platform", "CompanyQueryFilters.cs")).Replace("\r\n", "\n");
			Assert.Contains("builder.Entity<CrossBuy.Models.Context.Hospital.HospitalHomeReading>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany\n                || e.CompanyId == db.CompanyScope.FilterCompanyId);", filters);
			Assert.DoesNotContain("HasQueryFilter", Src(Path.Combine("Models", "Context", "Hospital", "HospitalHomeReading.cs")));   // declared once
			var ctx = Src(Path.Combine("Models", "Context", "CrossDbContext.cs"));
			var configure = ctx.IndexOf("Hospital.HospitalHomeReadingModel.Configure(builder);", StringComparison.Ordinal);
			Assert.True(configure > 0 && configure < ctx.IndexOf("CompanyQueryFilters.Apply(builder, this);", StringComparison.Ordinal));
		}

		[Fact]
		public void A_patient_merge_moves_the_home_readings() =>
			Assert.Contains(HospitalPatientMergeRules.PatientTables, t => t.Entity == typeof(HospitalHomeReading) && t.Table == "HospitalHomeReadings");

		private static string Slice() => HospitalSliceParity.Slice("hospital_home_readings.sql");
		private static Microsoft.EntityFrameworkCore.Metadata.IModel Model() => HospitalSliceParity.Model(HospitalHomeReadingModel.Configure);

		[Fact]
		public void The_model_names_the_table_its_slice_creates() => HospitalSliceParity.NamesItsTable(Model(), Slice(), typeof(HospitalHomeReading), "HospitalHomeReadings");

		[Fact]
		public void Every_column_is_read_in_the_type_its_slice_creates() => HospitalSliceParity.ColumnsMatch(Model(), Slice(), typeof(HospitalHomeReading), "HospitalHomeReadings");

		[Fact]
		public void The_slice_checks_its_prerequisites_and_reads_itself_back()
		{
			Assert.Equal(new[] { "HospitalPatients", "HospitalPortalAccounts" }, HospitalSliceParity.CheckedPrerequisites(Slice()).OrderBy(x => x));
			Assert.Contains("THROW 53872", Slice());
			Assert.Contains("CREATE UNIQUE INDEX IX_HospitalHomeReadings_PatientId_ClientToken", Slice());
			Assert.Contains("CHECK (Source IN ('portal'))", Slice());
		}
	}
}
