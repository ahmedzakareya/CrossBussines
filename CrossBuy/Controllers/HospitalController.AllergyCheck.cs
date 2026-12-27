using CrossBuy.BL;
using CrossBuy.Models;
using CrossBuy.BL.Hospital;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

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
		/// SNOMED step 3: a consult hit found by code only reads "Penicillin (matched by SNOMED CT code)".
		public const string MatchedByCode = "{0} (matched by SNOMED CT code)";

		[HttpGet("Consult/{id:int}/AllergyCheck")]
		[HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.Encounter, "id")]
		public async Task<IActionResult> ConsultAllergyCheck(int id, string? drug, int? itemId, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var allergies = await VisitAllergiesAsync(ctx, id, ct);
			if (allergies == null) return NotFound(new { ok = false, code = "not_found" });
			var (hits, cross) = await DrugHitsAsync(ctx, allergies.Value.Text, allergies.Value.PatientId, drug, itemId, ct);
			return Json(new { ok = true, hits, cross });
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
			var hits = new List<object>(); var cross = new List<string>();
			foreach (var l in lines)
			{
				var (h, c) = await DrugHitsAsync(ctx, allergies.Value.Text, allergies.Value.PatientId, l.Drug, l.ItemId, ct);
				if (h.Count > 0) hits.Add(new { drug = l.Drug, hits = h });
				cross.AddRange(c);
			}
			return Json(new { ok = true, hits, cross });
		}

		private async Task<(string? Text, bool Found, int PatientId)?> VisitAllergiesAsync(CrossBuy.Models.Platform.BusinessContext ctx, int encounterId, CancellationToken ct)
		{
			var patientId = await _db.HospitalEncounters.AsNoTracking().Where(e => e.ID == encounterId && e.CompanyId == ctx.CompanyId).Select(e => (int?)e.PatientId).FirstOrDefaultAsync(ct);
			if (patientId == null) return null;
			return (await _db.HospitalPatients.AsNoTracking().Where(p => p.ID == patientId && p.CompanyId == ctx.CompanyId).Select(p => p.Allergies).FirstOrDefaultAsync(ct), true, patientId.Value);
		}

		// SNOMED step 3: the allergies the drug record's substance meets BY CODE that the words did not find are added, each
		// marked "matched by SNOMED CT code" so the doctor sees why a name that shares nothing with the allergy is flagged.
		// sg110b: a cephalosporin for a penicillin allergy is found apart (HospitalAllergyMatch.CrossHits) and comes back as
		// the caution's own sentence. The consultation page said nothing about it, while the order form stops it or asks
		// for the tick; the doctor now reads it at the prescription line, before any order.
		private async Task<(List<string> Hits, List<string> Cross)> DrugHitsAsync(CrossBuy.Models.Platform.BusinessContext ctx, string? allergies, int patientId, string? drug, int? itemId, CancellationToken ct)
		{
			var words = new List<string?> { drug };
			string? substance = null; string? shown = drug;
			if (itemId is int item && (await _pharmacy.MedicineItemIdsAsync(ctx, ct)).Contains(item))
			{
				var names = await _db.Items.AsNoTracking().Where(i => i.ID == item).Select(i => new { i.Name, i.NameEn }).FirstOrDefaultAsync(ct);
				words.Add(names?.Name); words.Add(names?.NameEn);
				if (names != null) shown = DisplayName.IsArabic ? names.Name : (names.NameEn ?? names.Name);
				var master = (await HospitalDrugMasterService.LookupAsync(_db, ctx.CompanyId, new[] { item }, ct)).GetValueOrDefault(item);
				words.Add(HospitalDrugRules.MatchText("", master)); words.Add(master?.TherapeuticClass);
				substance = master?.SnomedSubstance;
			}
			var text = string.Join(" ", words.Where(w => !string.IsNullOrWhiteSpace(w)));
			var hits = HospitalAllergyMatch.Hits(text, allergies).ToList();
			foreach (var byCode in await HospitalSnomedAllergyReader.CodeOnlyHitsAsync(_db, ctx.CompanyId, patientId, substance, hits, ct))
				hits.Add(_t.GetString(MatchedByCode, byCode).Value);   // GetString(key, args): the indexer's .Value would show «{0}»
			var cross = hits.Count > 0 ? new List<string>()
				: HospitalAllergyMatch.CrossHits(text, allergies).Select(a => _t.GetString(HospitalAllergyMatch.CrossCaution, shown ?? "", a).Value).ToList();
			return (hits.Select(HospitalUi.LatinDigits).ToList(), cross.Select(HospitalUi.LatinDigits).ToList());   // sg110c: Latin digits, as every number on screen
		}
	}
}
