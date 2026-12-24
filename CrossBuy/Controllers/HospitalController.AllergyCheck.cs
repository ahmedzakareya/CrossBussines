using CrossBuy.BL;
using CrossBuy.Models;
using CrossBuy.BL.Hospital;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// HOSPITAL H269: the allergy check while the doctor writes the prescription. The consultation showed the recorded
	// allergy only as a banner, and nothing looked at the drug as it was chosen — the owner prescribed amoxicillin to a
	// patient allergic to penicillin and saw no warning. Each drug picked on the visit is checked here against the
	// visit's own patient: its written name, the stocked item's names in both languages, and the drug record's generic
	// names and class, all matched by family (HospitalAllergyMatch). A warning, never a stop.
	// ==========================================================================================
	public partial class HospitalController
	{
		[HttpGet("Consult/{id:int}/AllergyCheck")]
		[HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.Encounter, "id")]
		public async Task<IActionResult> ConsultAllergyCheck(int id, string? drug, int? itemId, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var allergies = await VisitAllergiesAsync(ctx, id, ct);
			if (allergies == null) return NotFound(new { ok = false, code = "not_found" });
			return Json(new { ok = true, hits = await DrugHitsAsync(ctx, allergies.Value.Text, drug, itemId, ct) });
		}

		// H272: the visit's whole saved prescription against the patient's allergies. The eye form page signs the visit too,
		// and it signed a sulfa drop for a patient allergic to sulfa with no warning: only the consultation page asked.
		[HttpGet("Consult/{id:int}/AllergyCheck/Visit")]
		[HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.Encounter, "id")]
		public async Task<IActionResult> ConsultAllergyCheckVisit(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var allergies = await VisitAllergiesAsync(ctx, id, ct);
			if (allergies == null) return NotFound(new { ok = false, code = "not_found" });
			var lines = await _db.HospitalPrescriptionLines.AsNoTracking().Where(l => l.EncounterId == id && l.CompanyId == ctx.CompanyId)
				.OrderBy(l => l.SortOrder).Select(l => new { l.Drug, l.ItemId }).ToListAsync(ct);
			var hits = new List<object>();
			foreach (var l in lines)
			{
				var h = await DrugHitsAsync(ctx, allergies.Value.Text, l.Drug, l.ItemId, ct);
				if (h.Count > 0) hits.Add(new { drug = l.Drug, hits = h });
			}
			return Json(new { ok = true, hits });
		}

		private async Task<(string? Text, bool Found)?> VisitAllergiesAsync(CrossBuy.Models.Platform.BusinessContext ctx, int encounterId, CancellationToken ct)
		{
			var patientId = await _db.HospitalEncounters.AsNoTracking().Where(e => e.ID == encounterId && e.CompanyId == ctx.CompanyId).Select(e => (int?)e.PatientId).FirstOrDefaultAsync(ct);
			if (patientId == null) return null;
			return (await _db.HospitalPatients.AsNoTracking().Where(p => p.ID == patientId && p.CompanyId == ctx.CompanyId).Select(p => p.Allergies).FirstOrDefaultAsync(ct), true);
		}

		private async Task<List<string>> DrugHitsAsync(CrossBuy.Models.Platform.BusinessContext ctx, string? allergies, string? drug, int? itemId, CancellationToken ct)
		{
			var words = new List<string?> { drug };
			if (itemId is int item && (await _pharmacy.MedicineItemIdsAsync(ctx, ct)).Contains(item))
			{
				var names = await _db.Items.AsNoTracking().Where(i => i.ID == item).Select(i => new { i.Name, i.NameEn }).FirstOrDefaultAsync(ct);
				words.Add(names?.Name); words.Add(names?.NameEn);
				var master = (await HospitalDrugMasterService.LookupAsync(_db, ctx.CompanyId, new[] { item }, ct)).GetValueOrDefault(item);
				words.Add(HospitalDrugRules.MatchText("", master)); words.Add(master?.TherapeuticClass);
			}
			return HospitalAllergyMatch.Hits(string.Join(" ", words.Where(w => !string.IsNullOrWhiteSpace(w))), allergies).ToList();
		}
	}
}
