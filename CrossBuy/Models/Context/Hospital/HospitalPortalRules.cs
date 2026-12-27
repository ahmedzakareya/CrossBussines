using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// HOSPITAL — patient portal booking rules (unit H23; the owner approved the prototype on 2026-11-04 and left
	// the order of the build to me).
	//
	// The hospital decides how a patient books online:
	//   · one row of GENERAL rules per company: the booking window, the minimum notice, the online cancel cut-off,
	//     the open bookings one patient may hold, family booking, the earlier-slot waitlist, self-registration,
	//     showing the cost before confirming, the insurance check, online payment;
	//   · per CLINIC (an outpatient department, H4): the booking mode —
	//       Doctor  the patient chooses the doctor          (Epic MyChart direct scheduling, Doctolib)
	//       Next    the patient chooses a time; the clinic assigns the first free doctor
	//       Request the patient asks; the call centre confirms
	//       Off     phone only
	//     — follow-ups only with the patient's own doctor, a referral for a new visit, video visits, and which
	//     visit types (H4's HospitalVisitTypes) are offered online;
	//   · per DOCTOR: bookable online, and taking new patients.
	// A company or clinic with no row books by the defaults (HospitalPortalRules.Defaults), so nothing has to be
	// set up before the portal works. CrossBuy/deploy/sql/hospital_h23_portal_rules.sql builds the tables.
	// ==========================================================================================

	public static class HospitalPortalModes
	{
		public const string Doctor = "Doctor";
		public const string Next = "Next";
		public const string Request = "Request";
		public const string Off = "Off";
		public static readonly IReadOnlyList<string> All = new[] { Doctor, Next, Request, Off };
	}

	public static class HospitalPortalPayment
	{
		public const string None = "None";
		public const string Deposit = "Deposit";
		public const string Full = "Full";
		public static readonly IReadOnlyList<string> All = new[] { None, Deposit, Full };
	}

	/// p136: the unit a patient types a glucose reading in. Stored as mg/dL; 1 mmol/L = 18 mg/dL (glucose).
	/// sg109 (SQL-191): how the sign-in code reaches a portal account (HospitalPortalSettings.SignInCodeBy).
	public static class HospitalPortalSignInBy
	{
		public const string Email = "email";
		public const string App = "app";
		public static readonly IReadOnlyList<string> All = new[] { Email, App };
	}

	public static class HospitalGlucoseUnit
	{
		public const string MgDl = "mg/dL";
		public const string MmolL = "mmol/L";
		public static readonly IReadOnlyList<string> All = new[] { MgDl, MmolL };
	}

	public class HospitalPortalSettings
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int WindowDays { get; set; } = 60;
		public int LeadHours { get; set; } = 2;
		public int CancelHours { get; set; } = 24;
		public int MaxActive { get; set; } = 3;
		public bool FamilyBooking { get; set; } = true;
		public bool Waitlist { get; set; } = true;
		/// H48: how long one earlier-slot offer is held for one patient before it passes to the next (minutes).
		public int OfferMinutes { get; set; } = 30;
		public bool SelfRegistration { get; set; } = true;
		public bool ShowFees { get; set; } = true;
		public bool InsuranceCheck { get; set; } = true;
		public string Payment { get; set; } = HospitalPortalPayment.None;
		/// H251: the payment provider's checkout address, entered by the administrator when the facility has one:
		/// {ref}, {amount} and {currency} are filled per bill. Empty = bills are paid at the cashier.
		public string? PayLinkTemplate { get; set; }
		/// SQL-127: after the password the patient types a code emailed to the account (two-step sign-in). Off = as before.
		public bool SignInCode { get; set; }
		/// sg109 (SQL-191): how the sign-in code reaches the account — 'email' (as before) or 'app' (an authenticator app,
		/// for an account that has set one up; the others keep the email). HospitalPortalSignInBy.
		public string SignInCodeBy { get; set; } = HospitalPortalSignInBy.Email;
		/// p136: the patient enters home blood pressure and glucose readings on the portal. Off = as before.
		public bool HomeReadings { get; set; }
		/// p136: what a home reading may be — the plausibility limits are the hospital's policy, not code (the defaults
		/// refuse only what no home device shows). Blood pressure and pulse in their usual units, glucose in mg/dL.
		public int HomeSysMin { get; set; } = 60;
		public int HomeSysMax { get; set; } = 260;
		public int HomeDiaMin { get; set; } = 30;
		public int HomeDiaMax { get; set; } = 160;
		public int HomePulseMin { get; set; } = 30;
		public int HomePulseMax { get; set; } = 220;
		public int HomeGlucoseMin { get; set; } = 20;
		public int HomeGlucoseMax { get; set; } = 600;
		/// how many days after measuring a patient may still enter a reading
		public int HomeMaxAgeDays { get; set; } = 30;
		/// the unit the patient types glucose in: mg/dL or mmol/L (stored as mg/dL either way)
		public string HomeGlucoseUnit { get; set; } = HospitalGlucoseUnit.MgDl;
		/// p137 (SQL-193): a home reading outside the patient's alert limits makes one task a day for their care team. On by
		/// default, but it acts only where home readings are on.
		public bool HomeAlerts { get; set; } = true;
		/// p137: the default alert limits, for a patient whose doctor set none (glucose in mg/dL). Outside = an alert.
		public int HomeAlertSysLow { get; set; } = 90;
		public int HomeAlertSysHigh { get; set; } = 160;
		public int HomeAlertDiaLow { get; set; } = 50;
		public int HomeAlertDiaHigh { get; set; } = 100;
		public int HomeAlertPulseLow { get; set; } = 45;
		public int HomeAlertPulseHigh { get; set; } = 120;
		public int HomeAlertGlucoseLow { get; set; } = 70;
		public int HomeAlertGlucoseHigh { get; set; } = 300;
		/// p137b (SQL-194): who gets the alert when the patient has no attending doctor and no finished visit: a member of the
		/// clinical staff the hospital names. Empty: the task stays unassigned and the settings card says so in red.
		public int? HomeAlertEmployeeId { get; set; }
		public DateTime UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	/// SQL-127: one pending two-step sign-in — the password was right, the emailed code is awaited. Only hashes are kept.
	public class HospitalPortalSignInCode
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int AccountId { get; set; }
		/// the browser holds the ticket between the two steps; the code went to the account's email
		public string TicketHash { get; set; } = "";
		public string CodeHash { get; set; } = "";
		public DateTime CreatedAt { get; set; }
		public DateTime ExpiresAt { get; set; }
		public int Tries { get; set; }
		public DateTime? UsedAt { get; set; }
	}

	public class HospitalPortalClinicRule
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int DepartmentId { get; set; }
		public string Mode { get; set; } = HospitalPortalModes.Doctor;
		public bool FollowUpOwnDoctor { get; set; }
		public bool ReferralForNew { get; set; }
		public bool Video { get; set; }
		/// The visit types offered online (HospitalVisitTypes), comma-separated.
		public string VisitTypes { get; set; } = "";
	}

	public class HospitalPortalDoctorRule
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int PractitionerId { get; set; }
		public bool Online { get; set; } = true;
		public bool NewPatients { get; set; } = true;
	}

	public static class HospitalPortalRulesModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalPortalSettings>(e =>
			{
				e.ToTable("HospitalPortalSettings");   // no DbSet: each names its table
				e.Property(x => x.Payment).HasMaxLength(10);
				e.Property(x => x.PayLinkTemplate).HasMaxLength(300);
				e.Property(x => x.HomeGlucoseUnit).HasMaxLength(6).IsUnicode(false);   // p136
				e.Property(x => x.SignInCodeBy).HasMaxLength(5).IsUnicode(false);   // sg109
				e.HasIndex(x => x.CompanyId).IsUnique();
			});
			b.Entity<HospitalPortalClinicRule>(e =>
			{
				e.ToTable("HospitalPortalClinicRules");
				e.Property(x => x.Mode).HasMaxLength(10);
				e.Property(x => x.VisitTypes).HasMaxLength(100);
				e.HasIndex(x => new { x.CompanyId, x.DepartmentId }).IsUnique();
			});
			b.Entity<HospitalPortalSignInCode>(e =>
			{
				e.ToTable("HospitalPortalSignInCodes");   // SQL-127 (hospital_portal_signin_code.sql)
				e.Property(x => x.TicketHash).HasMaxLength(64).IsUnicode(false);
				e.Property(x => x.CodeHash).HasMaxLength(64).IsUnicode(false);
				e.HasIndex(x => x.TicketHash).IsUnique();
			});
			b.Entity<HospitalPortalDoctorRule>(e =>
			{
				e.ToTable("HospitalPortalDoctorRules");
				e.HasIndex(x => new { x.CompanyId, x.PractitionerId }).IsUnique();
			});
		}
	}
}
