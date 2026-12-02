using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// HOSPITAL H272at — everything a prior-approval request rests on, in one place. The owner: the approval was given
	// from a table row with no details - where is the rest of the data? The reviewer sees the patient, the policy and
	// its terms, the service, the visit that ordered it (doctor, complaint, examination, plan, vital signs, diagnoses),
	// who asked and when, the decision if one was made, and the patient's other requests - and decides there.
	public sealed record HospitalPreauthReviewVisit(int EncounterId, DateTime? SignedAt, string Doctor, string? Department,
		string? Complaint, string? History, string? Examination, string? Plan,
		int? BpSys, int? BpDia, int? Pulse, decimal? TempC, int? SpO2, IReadOnlyList<HospitalEncounterDiagnosis> Diagnoses);

	public sealed record HospitalPreauthReviewOther(string RequestNo, DateTime RequestedAt, string Service, string Status, decimal Amount);

	public sealed record HospitalPreauthReview(HospitalPreauth Request, HospitalPatient Patient, HospitalPayer Payer, HospitalPatientPolicy? Policy,
		HospitalService Service, string? RequestedBy, string? DecidedBy, HospitalPreauthReviewVisit? Visit, IReadOnlyList<HospitalPreauthReviewOther> Others)
	{
		public static async Task<HospitalPreauthReview?> BuildAsync(CrossDbContext db, BusinessContext ctx, int id, CancellationToken ct)
		{
			int c = ctx.CompanyId;
			var pa = await db.Set<HospitalPreauth>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == id && x.CompanyId == c, ct);
			if (pa == null) return null;
			var patient = await db.HospitalPatients.AsNoTracking().FirstOrDefaultAsync(x => x.ID == pa.PatientId && x.CompanyId == c, ct);
			var payer = await db.Set<HospitalPayer>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == pa.PayerId && x.CompanyId == c, ct);
			var service = await db.HospitalServices.AsNoTracking().FirstOrDefaultAsync(x => x.ID == pa.ServiceId && x.CompanyId == c, ct);
			if (patient == null || payer == null || service == null) return null;
			var policy = await db.Set<HospitalPatientPolicy>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == pa.PolicyId && x.CompanyId == c, ct);

			async Task<string?> Who(int? emp) => emp is int e
				? EmployeeNames.Of(await db.Employee.AsNoTracking().FirstOrDefaultAsync(x => x.ID == e, ct)) : null;

			// the visit that ordered the service: the patient's latest visit carrying it, written no later than the request
			var enc = await (from o in db.Set<HospitalEncounterOrder>().AsNoTracking()
							 join e in db.Set<HospitalEncounter>().AsNoTracking() on o.EncounterId equals e.ID
							 where o.CompanyId == c && e.CompanyId == c && e.PatientId == pa.PatientId && o.ServiceId == pa.ServiceId && e.CreatedAt <= pa.RequestedAt
							 orderby e.ID descending
							 select e).FirstOrDefaultAsync(ct);
			HospitalPreauthReviewVisit? visit = null;
			if (enc != null)
			{
				var doc = await db.Set<HospitalPractitioner>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == enc.PractitionerId && x.CompanyId == c, ct);
				var dept = doc?.DepartmentId is int dId ? await db.Set<HospitalDepartment>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == dId && x.CompanyId == c, ct) : null;
				var dx = await db.HospitalEncounterDiagnoses.AsNoTracking().Where(x => x.EncounterId == enc.ID && x.CompanyId == c)
					.OrderByDescending(x => x.IsPrimary).ThenBy(x => x.SortOrder).ToListAsync(ct);
				visit = new HospitalPreauthReviewVisit(enc.ID, enc.SignedAt, doc == null ? "" : DisplayName.Of(doc.Name, doc.NameEn),
					dept == null ? null : DisplayName.Of(dept.Name, dept.NameEn), enc.ChiefComplaint, enc.History, enc.Examination, enc.PlanNote,
					enc.BpSystolic, enc.BpDiastolic, enc.HeartRate, enc.TemperatureC, enc.SpO2, dx);
			}

			var others = await (from x in db.Set<HospitalPreauth>().AsNoTracking()
								join s in db.HospitalServices.AsNoTracking() on x.ServiceId equals s.ID
								where x.CompanyId == c && x.PatientId == pa.PatientId && x.ID != pa.ID
								orderby x.RequestedAt descending
								select new { x.RequestNo, x.RequestedAt, s.Name, s.NameEn, x.Status, x.Amount }).Take(5).ToListAsync(ct);

			return new HospitalPreauthReview(pa, patient, payer, policy, service, await Who(pa.RequestedByEmployeeId), await Who(pa.DecidedByEmployeeId), visit,
				others.Select(o => new HospitalPreauthReviewOther(o.RequestNo, o.RequestedAt, DisplayName.Of(o.Name, o.NameEn), o.Status, o.Amount)).ToList());
		}
	}
}
