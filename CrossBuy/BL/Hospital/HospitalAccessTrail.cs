using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL SQL-123 — who READ a patient's results, not only who opened the file (assessment report, Phase A: the
	// access log covered three screens). A laboratory order, a radiology order, a prescription at the pharmacy and every
	// FHIR read by another system now leave a line in the same access log, with the area it was read in:
	//   · the same person reading the same patient in the same area within 10 minutes is one line (a page that
	//     refreshes, a FHIR client paging through a bundle);
	//   · the line never decides the read: if it cannot be written (its slice not applied, the database busy) the
	//     screen still opens and the failure goes nowhere — the read is not refused because the log failed;
	//   · the privacy monitor still counts file openings only (Area empty), so its baseline is as before.
	// ==========================================================================================
	public static class HospitalAccessTrailRules
	{
		public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(10);

		/// p110/p113: a read made through an assistant carries a Screen that starts with this ("ai:" + the page's key);
		/// the writer (RadiologyPage.AssistantScreen) and the audit viewer's filter and badge share it.
		public const string AssistantPrefix = "ai:";

		public static bool ThroughAssistant(string? screen) => screen != null && screen.StartsWith(AssistantPrefix, StringComparison.Ordinal);

		/// The patients still to log: each once, and not one this person read in this area within the quiet time.
		public static IReadOnlyList<int> ToLog(IEnumerable<int> patients, IEnumerable<int> readLately) =>
			patients.Where(p => p > 0).Distinct().Except(readLately).ToList();

		/// p108: the line was refused by the area check - the database does not know this area yet (its slice is behind the
		/// code). The read goes on, but the gap must be visible: the trail warns once per process.
		public static bool AreaRefused(Exception ex)
		{
			for (var e = ex; e != null; e = e.InnerException)
				if (e.Message.Contains("CK_HospitalPatientAccessLogs_Area", StringComparison.Ordinal)) return true;
			return false;
		}
	}

	public static class HospitalAccessTrail
	{
		private static int _warnedAreaRefused;

		/// One line per patient read in an area (lab, radiology, pharmacy, fhir), unless the same person read them there
		/// in the last 10 minutes. Never throws: the read goes on whatever the log does.
		/// p110: screen names where the read happened when it is not the area's own screen (the assistant: "ai:hospital.radiology").
		public static async Task ReadAsync(CrossDbContext db, int companyId, int? employeeId, string area, IEnumerable<int> patientIds, DateTime nowUtc, CancellationToken ct = default, string? screen = null)
		{
			if (!HospitalAccessArea.All.Contains(area)) return;
			var ids = patientIds.Where(p => p > 0).Distinct().Take(200).ToList();
			if (ids.Count == 0) return;
			var rows = new List<HospitalPatientAccessLog>();
			try
			{
				var since = nowUtc - HospitalAccessTrailRules.Quiet;
				var lately = await db.HospitalPatientAccessLogs.AsNoTracking()
					.Where(l => l.CompanyId == companyId && l.EmployeeId == employeeId && l.Area == area && l.At >= since && ids.Contains(l.PatientId))
					.Select(l => l.PatientId).Distinct().ToListAsync(ct);
				foreach (var p in HospitalAccessTrailRules.ToLog(ids, lately))
					rows.Add(new HospitalPatientAccessLog { CompanyId = companyId, PatientId = p, EmployeeId = employeeId, Action = HospitalPatientAccessActions.Open, Area = area, At = nowUtc,
						Screen = string.IsNullOrEmpty(screen) ? null : screen.Length > 200 ? screen[..200] : screen });
				if (rows.Count == 0) return;
				db.HospitalPatientAccessLogs.AddRange(rows);
				await db.SaveChangesAsync(ct);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				foreach (var r in rows) db.Entry(r).State = EntityState.Detached;
				if (HospitalAccessTrailRules.AreaRefused(ex) && Interlocked.Exchange(ref _warnedAreaRefused, 1) == 0)
				{
					try
					{
						db.GetService<ILoggerFactory>()?.CreateLogger("CrossBuy.BL.Hospital.HospitalAccessTrail").LogWarning(ex,
							"Hospital access trail: a line in area {Area} was refused by CK_HospitalPatientAccessLogs_Area - apply the slice that allows it (hospital_pacs_trail.sql for pacs/pacs-bring). Reads of this area leave NO audit line until then. Warned once per process.", area);
					}
					catch (Exception) { }   // the warning never breaks the read either
				}
			}
		}

		public static Task ReadAsync(CrossDbContext db, int companyId, int? employeeId, string area, int patientId, DateTime nowUtc, CancellationToken ct = default, string? screen = null) =>
			ReadAsync(db, companyId, employeeId, area, new[] { patientId }, nowUtc, ct, screen);

		/// One line per refusal of the restricted-file guard: who, on which patient, the kind and id of the record the
		/// screen was asked for, the screen, when (SQL-147). Every attempt is kept — no quiet window. Never throws: the
		/// refusal stands whatever the log does.
		public static async Task RefusedAsync(CrossDbContext db, int companyId, int? employeeId, int patientId, string kind, long recordId, string? screen, DateTime nowUtc, CancellationToken ct = default)
		{
			if (companyId <= 0 || patientId <= 0) return;
			var row = new HospitalPatientAccessLog
			{
				CompanyId = companyId, PatientId = patientId, EmployeeId = employeeId, Action = HospitalPatientAccessActions.Refused, At = nowUtc,
				RecordKind = kind.Length > 24 ? kind[..24] : kind, RecordId = recordId,
				Screen = string.IsNullOrEmpty(screen) ? null : screen.Length > 200 ? screen[..200] : screen,
			};
			try { db.HospitalPatientAccessLogs.Add(row); await db.SaveChangesAsync(ct); }
			catch (Exception ex) when (ex is not OperationCanceledException) { db.Entry(row).State = EntityState.Detached; }
		}
	}
}
