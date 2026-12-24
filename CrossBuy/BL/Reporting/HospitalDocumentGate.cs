using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Globalization;
using System.Resources;

namespace CrossBuy.BL.Reporting
{
	// ============================================================================================
	// THE HOSPITAL DOCUMENT GATE — a restricted file opens only for its care team, the privileged, or inside a break-glass
	// window (HospitalRestrictedAccessService, H64). A paper printed from a patient's file is that file: every hospital
	// document source asks this gate for its patient before it builds the header, and a closed file is an empty set —
	// so /Reports/Viewer can no longer print a restricted patient's paper by id. HospitalDocumentGateTests enumerates every
	// hospital source and pins that each one calls it (or is a named exception: the ward downtime census and the
	// management registers, which are not one patient's paper).
	//
	// The access service is resolved on use, not injected: the reporting pack must build from its four platform services
	// alone (ReportingDiWiringTests). Without it nobody can say who may read a restricted file, so only an unrestricted
	// file opens — the gate fails closed.
	// ============================================================================================
	public static class HospitalDocumentGate
	{
		public static async Task<bool> OpensAsync(IServiceProvider? services, CrossDbContext db, BusinessContext ctx, int patientId, CancellationToken ct)
		{
			if (ctx.CompanyId <= 0 || patientId <= 0) return false;
			var access = services?.GetService<CrossBuy.BL.IHospitalAccessService>();
			if (access == null) return !await RestrictedAsync(db, ctx.CompanyId, patientId, ct);
			var (open, _) = await new HospitalRestrictedAccessService(db, access).AccessAsync(ctx, patientId, ctx.EmployeeId, DateTime.UtcNow, ct);
			return HospitalFileAccess.Allows(open);
		}

		/// The paper's own question (sg24): null when the file opens; otherwise the refusal is written to the patient's access
		/// trail - the same "refused" line the screens' guard writes, its screen the report's code - and the reader's words
		/// come back for the paper to carry as its notice («لا يمكنك فتح هذا الملف»), so a refused paper says why it is empty.
		public static async Task<string?> RefusalAsync(IServiceProvider? services, CrossDbContext db, ReportDataQuery query, int patientId, CancellationToken ct)
		{
			var ctx = query.Context;
			if (await OpensAsync(services, db, ctx, patientId, ct)) return null;
			await HospitalAccessTrail.RefusedAsync(db, ctx.CompanyId, ctx.EmployeeId, patientId, PaperKind, patientId, query.Definition?.Code, DateTime.UtcNow, ct);
			return Notice(query.Culture);
		}

		public const string PaperKind = "Paper";
		public const string NoticeKey = "paper:refused";
		private static readonly ResourceManager Strings = new("CrossBuy.Resources.HospitalResources", typeof(CrossBuy.HospitalResources).Assembly);

		/// The refusal in the reader's language, from the hospital's own resources.
		public static string Notice(CultureInfo culture) => Strings.GetString(NoticeKey, culture) ?? NoticeKey;

		/// Step 3 for printed lists (the management registers, the ward's downtime sheet): the files this reader may not
		/// open, named on paper by their number only - the screens' own mask. Without the access service nobody can say who
		/// may read a restricted file, so every file under a live restriction is hidden: it fails closed, as the gate does.
		public static async Task<IReadOnlySet<int>> HiddenAsync(IServiceProvider? services, CrossDbContext db, BusinessContext ctx, CancellationToken ct)
		{
			if (ctx.CompanyId <= 0) return new HashSet<int>();
			var access = services?.GetService<CrossBuy.BL.IHospitalAccessService>();
			if (access != null) return (await HospitalNameMask.ForAsync(db, access, ctx, ct)).Hidden.ToHashSet();
			try { return (await db.Set<HospitalRestrictedFile>().Where(r => r.CompanyId == ctx.CompanyId && r.LiftedAt == null).Select(r => r.PatientId).ToListAsync(ct)).ToHashSet(); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return new HashSet<int>(); }
		}

		/// Is the file under a live restriction (the tables not installed = no restriction, as the service reads it).
		private static async Task<bool> RestrictedAsync(CrossDbContext db, int companyId, int patientId, CancellationToken ct)
		{
			try { return await db.Set<HospitalRestrictedFile>().AnyAsync(r => r.CompanyId == companyId && r.PatientId == patientId && r.LiftedAt == null, ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return false; }
		}
	}
}
