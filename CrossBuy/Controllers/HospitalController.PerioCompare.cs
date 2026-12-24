using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// HOSPITAL — dental phase 1: perio compare. Two saved perio exams of a patient side by side, read from the dental
	// chart's periodontal tab. A read only; every rule is HospitalPerioCompareRules'.
	// ==========================================================================================
	public partial class HospitalController
	{
		[HttpGet("Dental/PerioCompare")]
		[HospitalPerm(HospitalActions.Read)]
		[HospitalRecord(HospitalRecordKind.Patient, "patientId")]
		public async Task<IActionResult> DentalPerioCompare(int patientId, int? before, int? after, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var v = await CasesSvc.ComparePerioAsync(ctx, patientId, before, after, ct);
			if (v.Error == "forbidden") return StatusCode(StatusCodes.Status403Forbidden, new { ok = false, error = _sr["You do not have permission to perform this action"].Value });
			static object Stats(HospitalPerioStats s, decimal depth, decimal loss) => new
			{
				sites = s.Sites, bleeding = s.Sites == 0 ? 0 : (int)Math.Round(s.Bleeding * 100m / s.Sites, MidpointRounding.AwayFromZero),
				deep = s.Deep, mobile = s.Mobile, depth, loss,
			};
			static object Site(HospitalPerioSiteChange c) => new
			{
				tooth = c.Tooth, site = HospitalPerioCompareRules.SiteNames[c.Site], d0 = c.DepthBefore, d1 = c.DepthAfter, l0 = c.LossBefore, l1 = c.LossAfter,
				dd = c.DepthChange, dl = c.LossChange, b0 = c.BleedBefore, b1 = c.BleedAfter,
			};
			var r = v.Result; var st = v.Staging;
			return Json(new
			{
				ok = v.Error == null,
				error = v.Error == null ? null : _t[v.Error].Value,
				threshold = HospitalPerioCompareRules.Threshold,
				exams = v.Exams.Select(e => new { id = e.Id, date = e.Date.ToString("yyyy-MM-dd"), teeth = e.Teeth, by = e.By == null ? null : DisplayName.Of(e.By.Name, e.By.NameEn) }),
				before = v.BeforeId, after = v.AfterId,
				// specialty records: the stage the later exam suggests; the dentist confirms it in the periodontal diagnosis note
				staging = st == null ? null : new
				{
					date = v.StagingDate?.ToString("yyyy-MM-dd"), stage = st.Stage, roman = st.Stage is int n ? HospitalPerioStaging.Roman(n) : null, extent = st.Extent,
					loss = st.MaxInterdentalLoss, depth = st.MaxDepth, furcation = st.MaxFurcation, mobility = st.MaxMobility, probed = st.TeethProbed, involved = st.TeethInvolved,
					reasons = st.Reasons,
				},
				result = r == null ? null : new
				{
					before = Stats(r.Before, r.MeanDepthBefore, r.MeanLossBefore), after = Stats(r.After, r.MeanDepthAfter, r.MeanLossAfter),
					compared = r.SitesCompared, worse = r.Worse.Select(Site), better = r.Better.Select(Site), onlyBefore = r.OnlyBefore, onlyAfter = r.OnlyAfter,
				},
			});
		}
	}
}
