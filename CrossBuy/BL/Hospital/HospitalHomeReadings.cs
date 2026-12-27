using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL p136 — HOME READINGS, stage 1: the patient enters a home blood pressure or glucose reading on the portal.
	//
	//   · WHO: the signed-in portal account's OWN file (Account.PatientId), on a verified account. The patient is never
	//     taken from the form or the route — the input below has no patient field at all.
	//   · WHAT MAY BE ENTERED: the company's limits (HospitalPortalSettings.Home*), refused field by field in red under
	//     the field. The limits are the hospital's policy, so they are settings with defaults, never constants.
	//   · WHERE IT GOES: HospitalHomeReadings only. A home reading is NEVER written as an observation and NEVER counted in
	//     a NEWS2 score: no nurse measured it, with no checked device. The doctor sees it on the vital-sign trend as its
	//     own series, labelled «منزلية · من البوابة» / "Home · from the portal".
	//   · Idempotent: the browser sends one token per submission, so a double click or a retry saves one reading.
	// ==========================================================================================

	/// What the portal form sends. There is deliberately no patient, account or company here: they come from the session.
	public sealed class HospitalHomeReadingInput
	{
		public string? Kind { get; set; }
		public int? Systolic { get; set; }
		public int? Diastolic { get; set; }
		public int? Pulse { get; set; }
		/// in the company's entry unit (HospitalPortalSettings.HomeGlucoseUnit): mg/dL, or mmol/L with one decimal
		public decimal? Glucose { get; set; }
		public string? MealTiming { get; set; }
		/// the patient's wall-clock time of the measurement (the clinic's local time, as the portal books)
		public DateTime? MeasuredAt { get; set; }
		public string? Token { get; set; }
	}

	/// One home reading as the doctor's trend and the patient's own list show it (local time).
	public sealed record HospitalHomePoint(int Id, DateTime LocalAt, string Kind, int? Systolic, int? Diastolic, int? Pulse, int? GlucoseMgDl, string? MealTiming);

	public static class HospitalHomeReadingRules
	{
		/// 1 mmol/L of glucose = 18.016 mg/dL; clinical practice and the meters round it to 18.
		public const decimal MgDlPerMmolL = 18m;
		/// a phone's clock may run a little ahead of the server's
		public static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);
		public const int ListTake = 30;

		// the hard bounds the hospital's own limits must sit within (a limit outside them is a typing slip)
		public const int SysFloor = 40, SysCeiling = 300, DiaFloor = 20, DiaCeiling = 200, PulseFloor = 20, PulseCeiling = 250;
		public const int GlucoseFloor = 10, GlucoseCeiling = 1000, MaxAgeFloor = 1, MaxAgeCeiling = 365;

		public const string NotOn = "Home readings are not turned on for this hospital";
		public const string NotVerified = "Home readings are sent from a verified account";
		public const string NoFile = "This account is not linked to a patient file";
		public const string NoTables = "Home readings are not set up yet";

		public static int ToMgDl(decimal value, string unit) =>
			(int)Math.Round(unit == HospitalGlucoseUnit.MmolL ? value * MgDlPerMmolL : value, MidpointRounding.AwayFromZero);

		/// A mg/dL value shown in the entry unit (mmol/L with one decimal).
		public static decimal InUnit(int mgDl, string unit) =>
			unit == HospitalGlucoseUnit.MmolL ? Math.Round(mgDl / MgDlPerMmolL, 1, MidpointRounding.AwayFromZero) : mgDl;

		/// A mg/dL value as the patient reads it in the entry unit: Western digits and a full stop in every language.
		public static string Shown(int mgDl, string unit) => InUnit(mgDl, unit).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

		/// Why the hospital's home-reading settings cannot be saved (the field it is about), or null.
		public static HospitalResult? SettingsRefusal(HospitalPortalSettings s)
		{
			if (!HospitalGlucoseUnit.All.Contains(s.HomeGlucoseUnit)) return HospitalResult.FailAt("homeGlucoseUnit", "Choose the glucose unit");
			return Pair("homeSysMin", "homeSysMax", s.HomeSysMin, s.HomeSysMax, SysFloor, SysCeiling)
				?? Pair("homeDiaMin", "homeDiaMax", s.HomeDiaMin, s.HomeDiaMax, DiaFloor, DiaCeiling)
				?? Pair("homePulseMin", "homePulseMax", s.HomePulseMin, s.HomePulseMax, PulseFloor, PulseCeiling)
				?? Pair("homeGlucoseMin", "homeGlucoseMax", s.HomeGlucoseMin, s.HomeGlucoseMax, GlucoseFloor, GlucoseCeiling)
				?? (s.HomeMaxAgeDays < MaxAgeFloor || s.HomeMaxAgeDays > MaxAgeCeiling
					? HospitalResult.FailAt("homeMaxAgeDays", "A home reading's age limit is {0} to {1} days", MaxAgeFloor, MaxAgeCeiling) : null);

			static HospitalResult? Pair(string minField, string maxField, int min, int max, int floor, int ceiling)
			{
				if (min < floor || min > ceiling) return HospitalResult.FailAt(minField, "A home reading limit is {0} to {1}", floor, ceiling);
				if (max < floor || max > ceiling) return HospitalResult.FailAt(maxField, "A home reading limit is {0} to {1}", floor, ceiling);
				if (min >= max) return HospitalResult.FailAt(maxField, "The upper limit must be above the lower one");
				return null;
			}
		}

		/// Why this reading cannot be saved (the field it is about), or null. `nowLocal` is the clinic's clock.
		public static HospitalResult? Refusal(HospitalPortalSettings s, HospitalHomeReadingInput i, DateTime nowLocal)
		{
			if (i.Kind == HospitalHomeReadingKind.BloodPressure)
			{
				if (i.Systolic == null) return HospitalResult.FailAt("systolic", "Enter the upper (systolic) pressure");
				if (i.Systolic < s.HomeSysMin || i.Systolic > s.HomeSysMax) return HospitalResult.FailAt("systolic", "The upper pressure is {0} to {1}", s.HomeSysMin, s.HomeSysMax);
				if (i.Diastolic == null) return HospitalResult.FailAt("diastolic", "Enter the lower (diastolic) pressure");
				if (i.Diastolic < s.HomeDiaMin || i.Diastolic > s.HomeDiaMax) return HospitalResult.FailAt("diastolic", "The lower pressure is {0} to {1}", s.HomeDiaMin, s.HomeDiaMax);
				if (i.Diastolic >= i.Systolic) return HospitalResult.FailAt("diastolic", "The lower pressure must be below the upper one");
				if (i.Pulse != null && (i.Pulse < s.HomePulseMin || i.Pulse > s.HomePulseMax)) return HospitalResult.FailAt("pulse", "The pulse is {0} to {1}", s.HomePulseMin, s.HomePulseMax);
			}
			else if (i.Kind == HospitalHomeReadingKind.Glucose)
			{
				if (i.Glucose == null) return HospitalResult.FailAt("glucose", "Enter the glucose reading");
				var mg = i.Glucose.Value <= 0 ? 0 : ToMgDl(i.Glucose.Value, s.HomeGlucoseUnit);
				if (mg < s.HomeGlucoseMin || mg > s.HomeGlucoseMax)
					return HospitalResult.FailAt("glucose", "The glucose reading is {0} to {1} {2}", Shown(s.HomeGlucoseMin, s.HomeGlucoseUnit), Shown(s.HomeGlucoseMax, s.HomeGlucoseUnit), s.HomeGlucoseUnit);
				if (i.MealTiming == null || !HospitalHomeMealTiming.All.Contains(i.MealTiming)) return HospitalResult.FailAt("mealTiming", "Choose when it was measured against a meal");
			}
			else return HospitalResult.FailAt("kind", "Choose what you measured");
			if (i.MeasuredAt == null) return HospitalResult.FailAt("measuredAt", "Enter when you measured it");
			if (i.MeasuredAt.Value > nowLocal + ClockSkew) return HospitalResult.FailAt("measuredAt", "The measurement time is in the future");
			if (i.MeasuredAt.Value < nowLocal.AddDays(-s.HomeMaxAgeDays)) return HospitalResult.FailAt("measuredAt", "A home reading is entered within {0} days of measuring it", s.HomeMaxAgeDays);
			if (string.IsNullOrWhiteSpace(i.Token) || i.Token.Length > 36) return HospitalResult.FailAt("kind", "The form expired: open the page again");
			return null;
		}

		/// The row a valid input becomes: the patient, the account and the company are the caller's (the session's), never
		/// the input's. Only the fields of its own kind are kept.
		public static HospitalHomeReading Row(HospitalPortalSettings s, HospitalHomeReadingInput i, int companyId, int patientId, int accountId, DateTime nowUtc)
		{
			var bp = i.Kind == HospitalHomeReadingKind.BloodPressure;
			return new HospitalHomeReading
			{
				CompanyId = companyId, PatientId = patientId, AccountId = accountId, Kind = i.Kind!,
				Systolic = bp ? i.Systolic : null, Diastolic = bp ? i.Diastolic : null, Pulse = bp ? i.Pulse : null,
				GlucoseMgDl = bp ? null : ToMgDl(i.Glucose!.Value, s.HomeGlucoseUnit), MealTiming = bp ? null : i.MealTiming,
				MeasuredAt = HospitalNursingService.WardToUtc(i.MeasuredAt!.Value), Source = HospitalHomeReadingSource.Portal,
				ClientToken = i.Token!.Trim(), CreatedAt = nowUtc,
			};
		}

		public static HospitalHomePoint Point(HospitalHomeReading r) =>
			new(r.ID, HospitalNursingService.UtcToWard(r.MeasuredAt), r.Kind, r.Systolic, r.Diastolic, r.Pulse, r.GlucoseMgDl, r.MealTiming);

		/// A patient's latest home readings, newest first. The caller has already decided the reader may see them: the
		/// patient themself (their own file, from the session) or a reader of the clinical record.
		public static async Task<IReadOnlyList<HospitalHomeReading>> LatestAsync(CrossDbContext db, int companyId, int patientId, int take, CancellationToken ct = default)
		{
			try
			{
				return await db.Set<HospitalHomeReading>().AsNoTracking().Where(r => r.CompanyId == companyId && r.PatientId == patientId)
					.OrderByDescending(r => r.MeasuredAt).ThenByDescending(r => r.ID).Take(take).ToListAsync(ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return Array.Empty<HospitalHomeReading>(); }   // the slice not applied
		}
	}

	/// The portal's side: the signed-in patient saves and lists their own home readings.
	public sealed class HospitalHomeReadingService
	{
		private readonly CrossDbContext _db;
		private readonly INotificationService? _notify;
		private readonly CrossBuy.BL.Platform.IPlatformRoleDirectory? _roles;   // p137c: for the alert's named person
		public HospitalHomeReadingService(CrossDbContext db, INotificationService? notify = null, CrossBuy.BL.Platform.IPlatformRoleDirectory? roles = null) { _db = db; _notify = notify; _roles = roles; }

		/// Why this account cannot send home readings at all (a whole-page refusal), or null.
		public static string? AccountRefusal(HospitalPortalSettings s, HospitalPortalAccount account)
		{
			if (!s.HomeReadings) return HospitalHomeReadingRules.NotOn;
			if (account.Status != HospitalPortalAccountStatus.Verified) return HospitalHomeReadingRules.NotVerified;
			if (account.PatientId == null) return HospitalHomeReadingRules.NoFile;
			return null;
		}

		public async Task<HospitalResult> SaveAsync(BusinessContext ctx, HospitalPortalAccount account, HospitalPortalSettings s, HospitalHomeReadingInput input,
			DateTime nowLocal, DateTime nowUtc, CancellationToken ct = default)
		{
			// the pinned scope: the account belongs to the context's company, and the patient is the account's own
			if (account.CompanyId != ctx.CompanyId) return HospitalResult.Fail("not_found");
			if (AccountRefusal(s, account) is string why) return HospitalResult.Fail(why);
			if (HospitalHomeReadingRules.Refusal(s, input, nowLocal) is { } refusal) return refusal;
			var patientId = account.PatientId!.Value;
			try
			{
				var token = input.Token!.Trim();
				var same = await _db.Set<HospitalHomeReading>().AsNoTracking()
					.Where(r => r.CompanyId == ctx.CompanyId && r.PatientId == patientId && r.ClientToken == token).Select(r => (int?)r.ID).FirstOrDefaultAsync(ct);
				if (same != null) return HospitalResult.Success(same);   // the same submission again: saved once
				var row = HospitalHomeReadingRules.Row(s, input, ctx.CompanyId, patientId, account.ID, nowUtc);
				_db.Add(row);
				await _db.SaveChangesAsync(ct);
				// p137: outside the patient's limits, the care team's one task of the day — and the patient is told so
				bool told = await new HospitalHomeAlertService(_db, _notify, _roles).RaiseAsync(ctx.CompanyId, s, row, nowUtc, ct);
				return HospitalResult.Success(row.ID) with { Notice = told ? HospitalHomeAlertRules.Told : null };
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalHomeReadingRules.NoTables); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalInsuranceService.ConcurrentChange); }
		}

		public async Task<IReadOnlyList<HospitalHomePoint>> MineAsync(BusinessContext ctx, HospitalPortalAccount account, CancellationToken ct = default)
		{
			if (account.CompanyId != ctx.CompanyId || account.PatientId is not int pid) return Array.Empty<HospitalHomePoint>();
			return (await HospitalHomeReadingRules.LatestAsync(_db, ctx.CompanyId, pid, HospitalHomeReadingRules.ListTake, ct)).Select(HospitalHomeReadingRules.Point).ToList();
		}
	}
}
