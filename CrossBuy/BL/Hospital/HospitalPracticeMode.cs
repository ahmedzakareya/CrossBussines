using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Menu;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// DENTAL PHASE 3j — THE STANDALONE DENTAL CLINIC. Most buyers are single dental clinics and chains, not hospitals.
	// The facility says what it is (HospitalBillingSettings.PracticeMode): a hospital (the default) or a dental clinic.
	// A dental clinic runs the SAME tables and screens; what changes is what it is shown:
	//   · the menu: Dentistry first, then only what a dental clinic uses - the front desk and appointments, imaging
	//     (dental X-rays), prescribing, sterile supply, its staff and fees, billing, insurance and the portal;
	//   · the hospital's landing pages (the hospital overview, beds and rooms) open the chair schedule instead.
	// The menu is FILTERED from the hospital's (one source: a screen added there is not lost here), never copied. A menu
	// is navigation, not authorization: every screen keeps its own permission checks.
	// CrossBuy/deploy/sql/hospital_dental_p3j_practice_mode.sql adds the column.
	// ==========================================================================================
	public static class HospitalPracticeMode
	{
		public const string Hospital = "Hospital";
		public const string DentalClinic = "DentalClinic";
		public static readonly IReadOnlyList<string> All = new[] { Hospital, DentalClinic };
		public static bool IsDentalClinic(string? mode) => mode == DentalClinic;
	}

	public static class HospitalPracticeModeRules
	{
		public const string UnknownMode = "Choose whether this is a hospital or a dental clinic";

		/// The screens a dental clinic keeps, beyond every Dentistry screen.
		public static readonly IReadOnlySet<string> DentalClinicActions = new HashSet<string>(StringComparer.Ordinal)
		{
			"Reports",
			"FrontDesk", "Patients", "RegisterPatient", "Intake", "Duplicates", "ConsentForms", "Appointments", "PortalRequests", "PortalWaitlist", "Sms",
			"QueueDisplay", "QueueKiosk", "Referrals", "ExternalConsult",
			"Radiology", "RadiologySetup",
			"Formulary", "DrugSafety",
			"Cssd", "WorkOrders",
			"Supply", "SupplyUnits", "Incidents", "Surveys",
			"Practitioners", "Fees", "StaffRoles",
			"Calls", "CallSettings",
			"Bills", "Cashier", "Catalog", "PriceLists", "Estimates", "Insurance", "Payers", "BillingSettings", "PortalSettings", "PortalAccounts",
		};

		/// The hospital's landing pages, which a dental clinic opens on its chair schedule instead.
		public static readonly IReadOnlySet<string> HospitalLandings = new HashSet<string>(StringComparer.Ordinal) { "Index", "Dashboard" };

		private static bool IsDentistry(MenuCategory c) => c.Items.Count > 0 && c.Items.All(i => i.Action.StartsWith("Dental", StringComparison.Ordinal));

		/// The menu for the mode: the hospital's as it is, or the dental clinic's filtered from it (Dentistry first).
		public static List<MenuCategory> Menu(string? mode, List<MenuCategory> hospital)
		{
			if (!HospitalPracticeMode.IsDentalClinic(mode)) return hospital;
			var kept = hospital
				.Select(c => IsDentistry(c) ? c : new MenuCategory { LabelAr = c.LabelAr, LabelEn = c.LabelEn, Icon = c.Icon, Items = c.Items.Where(i => DentalClinicActions.Contains(i.Action)).ToList() })
				.Where(c => c.Items.Count > 0).ToList();
			return kept.Where(IsDentistry).Concat(kept.Where(c => !IsDentistry(c))).ToList();
		}

		/// The facility's mode (null = a hospital): one indexed read of its settings row.
		public static async Task<string?> ModeAsync(CrossDbContext db, int companyId, CancellationToken ct = default) =>
			await db.Set<HospitalBillingSettings>().AsNoTracking().Where(s => s.CompanyId == companyId).Select(s => s.PracticeMode).FirstOrDefaultAsync(ct);

		/// Says what the facility is. A manager's act; the settings row is made when there is none yet.
		public static async Task<HospitalResult> SetAsync(CrossDbContext db, IHospitalAccessService access, BusinessContext ctx, string? mode, int? employeeId, CancellationToken ct = default)
		{
			if (!await access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			if (mode is null || !HospitalPracticeMode.All.Contains(mode)) return HospitalResult.Fail(UnknownMode);
			var row = await db.Set<HospitalBillingSettings>().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId, ct);
			if (row == null) { row = new HospitalBillingSettings { CompanyId = ctx.CompanyId }; db.Add(row); }
			row.PracticeMode = mode == HospitalPracticeMode.Hospital ? null : mode;
			row.UpdatedAt = DateTime.UtcNow; row.UpdatedByEmployeeId = employeeId;
			try { await db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalInsuranceService.ConcurrentChange); }
			return HospitalResult.Success(row.ID);
		}
	}
}
