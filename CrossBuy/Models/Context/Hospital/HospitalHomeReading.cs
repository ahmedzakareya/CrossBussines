using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// HOSPITAL p136 — HOME READINGS, stage 1 (device linking beyond the bedside; design note 2026-12-20).
	//
	// The patient measures their blood pressure or glucose at home and enters it on the patient portal. The reading is
	// the PATIENT'S, not the ward's: it lives here, apart from HospitalObservations, so it can never enter a NEWS2 score
	// (no nurse measured it), and the doctor's vital-sign trend shows it as its own series, labelled as home.
	//
	//   · Who it belongs to comes from the portal session (the signed-in account's own patient), never from the form.
	//   · Append-only: a reading is a record of what the patient said; it is not edited or deleted.
	//   · Glucose is kept in mg/dL as a whole number; the portal may take it in mmol/L (a company setting) and convert.
	//   · Company isolation is BOTH an explicit CompanyId predicate in every read AND the global company filter, at
	//     its two declaration sites in CompanyQueryFilters (PilotEntities and Apply, which runs after every model's
	//     Configure). Both portals pin the company scope (IBusinessContextFactory.ForExternalPortal) and the doctor's
	//     screens run in the employee's scope.
	// ==========================================================================================

	public static class HospitalHomeReadingKind
	{
		public const string BloodPressure = "bp";
		public const string Glucose = "glucose";
		public static readonly IReadOnlyList<string> All = new[] { BloodPressure, Glucose };
	}

	/// When a glucose reading was taken relative to a meal.
	public static class HospitalHomeMealTiming
	{
		public const string Fasting = "fasting";
		public const string BeforeMeal = "before";
		public const string AfterMeal = "after";
		public const string Random = "random";
		public static readonly IReadOnlyList<string> All = new[] { Fasting, BeforeMeal, AfterMeal, Random };
	}

	public static class HospitalHomeReadingSource
	{
		/// typed by the patient on the portal (stage 2 adds the device read through the mobile app)
		public const string Portal = "portal";
	}

	public class HospitalHomeReading
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int PatientId { get; set; }
		/// the portal account that sent it (the patient's own)
		public int AccountId { get; set; }
		public string Kind { get; set; } = HospitalHomeReadingKind.BloodPressure;
		public int? Systolic { get; set; }
		public int? Diastolic { get; set; }
		public int? Pulse { get; set; }
		public int? GlucoseMgDl { get; set; }
		public string? MealTiming { get; set; }
		/// when the patient measured it (UTC)
		public DateTime MeasuredAt { get; set; }
		public string Source { get; set; } = HospitalHomeReadingSource.Portal;
		/// the browser's token for one submission, so a double click or a retry saves one reading
		public string ClientToken { get; set; } = "";
		public DateTime CreatedAt { get; set; }
	}

	/// p137 (SQL-193): one patient's home-reading alert limits, set by a doctor on the patient's vital-sign trend. Without a
	/// row the company's defaults (HospitalPortalSettings.HomeAlert*) apply. A home reading outside them makes one task a
	/// day for the patient's care team. Blood sugar is in mg/dL, as the readings are kept.
	public class HospitalHomeReadingLimit
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int PatientId { get; set; }
		public int SysLow { get; set; }
		public int SysHigh { get; set; }
		public int DiaLow { get; set; }
		public int DiaHigh { get; set; }
		public int PulseLow { get; set; }
		public int PulseHigh { get; set; }
		public int GlucoseLow { get; set; }
		public int GlucoseHigh { get; set; }
		public int? SetByEmployeeId { get; set; }
		public DateTime SetAt { get; set; }
	}

	public static class HospitalHomeReadingModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalHomeReading>(e =>
			{
				e.ToTable("HospitalHomeReadings");   // p136 (hospital_home_readings.sql)
				e.Property(x => x.Kind).HasMaxLength(10).IsUnicode(false);
				e.Property(x => x.MealTiming).HasMaxLength(10).IsUnicode(false);
				e.Property(x => x.Source).HasMaxLength(10).IsUnicode(false);
				e.Property(x => x.ClientToken).HasMaxLength(36).IsUnicode(false);
				e.HasIndex(x => new { x.PatientId, x.ClientToken }).IsUnique();
				e.HasIndex(x => new { x.CompanyId, x.PatientId, x.MeasuredAt });
				e.HasIndex(x => x.AccountId);
			});
			b.Entity<HospitalHomeReadingLimit>(e =>
			{
				e.ToTable("HospitalHomeReadingLimits");   // p137 (hospital_home_alerts.sql)
				e.HasIndex(x => new { x.CompanyId, x.PatientId }).IsUnique();
				e.HasIndex(x => x.PatientId);
			});
		}
	}
}
