using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	/// One perio exam of a patient, as the compare lists it.
	public sealed record HospitalPerioExamRow(int Id, DateTime Date, int Teeth, HospitalDentist? By);

	/// Two perio exams compared, or why not; and the periodontitis stage the later exam suggests (specialty records),
	/// shown even when the patient has one exam only.
	public sealed record HospitalPerioCompareView(IReadOnlyList<HospitalPerioExamRow> Exams, int? BeforeId, int? AfterId, HospitalPerioComparison? Result, string? Error,
		HospitalPerioStage? Staging = null, DateTime? StagingDate = null);

	/// Dental phase 1 — perio compare: a read of two saved exams (nothing written). Every rule is HospitalPerioCompareRules'.
	public sealed partial class HospitalDentalCasesService
	{
		/// The patient's perio exams, the latest first; with no exams chosen, the latest against the one before it.
		public async Task<HospitalPerioCompareView> ComparePerioAsync(BusinessContext ctx, int patientId, int? beforeId, int? afterId, CancellationToken ct = default)
		{
			var none = new HospitalPerioCompareView(Array.Empty<HospitalPerioExamRow>(), null, null, null, null);
			if (!await Can(ctx, HospitalActions.Read, ct)) return none with { Error = "forbidden" };
			var exams = await _db.Set<HospitalPerioExam>().AsNoTracking().Where(e => e.CompanyId == ctx.CompanyId && e.PatientId == patientId)
				.OrderByDescending(e => e.ExamDate).ThenByDescending(e => e.ID).ToListAsync(ct);
			if (exams.Count == 0) return none;
			var ids = exams.Select(e => e.ID).ToList();
			var teeth = await _db.Set<HospitalPerioTooth>().AsNoTracking().Where(t => t.CompanyId == ctx.CompanyId && ids.Contains(t.ExamId)).ToListAsync(ct);
			var dentists = (await _dental.DentistsAsync(ctx, ct)).ToDictionary(d => d.Id);
			var rows = exams.Select(e => new HospitalPerioExamRow(e.ID, e.ExamDate, teeth.Count(t => t.ExamId == e.ID),
				e.PractitionerId is int p && dentists.TryGetValue(p, out var d) ? d : null)).ToList();
			if (beforeId == null && afterId == null)
			{
				if (exams.Count < 2) return none with { Exams = rows, AfterId = exams[0].ID, Staging = HospitalPerioStaging.Suggest(teeth.Where(t => t.ExamId == exams[0].ID)), StagingDate = exams[0].ExamDate };
				afterId = exams[0].ID; beforeId = exams[1].ID;
			}
			// the stage is the later exam's (the latest when that id is not this patient's)
			var staged = exams.FirstOrDefault(e => e.ID == afterId) ?? exams[0];
			var stage = HospitalPerioStaging.Suggest(teeth.Where(t => t.ExamId == staged.ID));
			// an exam id of another patient or company is simply not in the list: refused as "choose two exams"
			var eb = exams.FirstOrDefault(e => e.ID == beforeId); var ea = exams.FirstOrDefault(e => e.ID == afterId);
			var why = HospitalPerioCompareRules.Refusal(eb?.ExamDate, ea?.ExamDate, eb != null && eb.ID == ea?.ID);
			if (why != null) return new HospitalPerioCompareView(rows, beforeId, afterId, null, why, stage, staged.ExamDate);
			var result = HospitalPerioCompareRules.Compare(teeth.Where(t => t.ExamId == eb!.ID), teeth.Where(t => t.ExamId == ea!.ID));
			return new HospitalPerioCompareView(rows, beforeId, afterId, result, null, stage, staged.ExamDate);
		}
	}
}
