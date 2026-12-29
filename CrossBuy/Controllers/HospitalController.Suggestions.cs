using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// HOSPITAL - local-AI plan, phase 1: suggestions in the visit. The visit's panel reads its suggestions, the doctor
	// accepts (through the consultation's own save) or rejects one with a reason; a manager turns them on from the
	// order-sets screen.
	// ==========================================================================================
	public partial class HospitalController
	{
		private HospitalSuggestionService? _suggestSvc;
		private HospitalSuggestionService SuggestSvc => _suggestSvc ??= ActivatorUtilities.CreateInstance<HospitalSuggestionService>(HttpContext.RequestServices);

		public sealed class HospitalSuggestionPick { public string? Source { get; set; } public int RefId { get; set; } public string? Reason { get; set; } public string? Note { get; set; } public string? Evidence { get; set; } }

		[HttpGet("Consult/{id:int}/Suggestions")]
		[HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Encounter, "id")]
		public async Task<IActionResult> ConsultSuggestions(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var visit = await _consult.GetAsync(ctx, id, ct);
			if (visit == null) return NotFound(new { ok = false, code = "not_found" });
			var list = await SuggestSvc.ListAsync(ctx, visit, DateTime.UtcNow, ct);
			if (ctx.EmployeeId is int emp) await SuggestSvc.RecordShownAsync(ctx, visit, list.Open, emp, DateTime.UtcNow, ct);
			bool en = UiEnglish;
			return Json(new
			{
				ok = true, on = list.On, notReady = list.NotReady, model = list.ModelOn, modelOrders = list.ModelOrdersOn, more = list.More, max = list.MaxOpen,
				open = list.Open.Select(s => new
				{
					source = s.Source, refId = s.RefId, label = en ? s.LabelEn : s.Label,
					kind = _t["suggest:" + s.Source].Value,
					reason = _t[s.ReasonKey, en ? s.ReasonArgsEn : s.ReasonArgs].Value,
					lines = en ? s.LinesEn : s.Lines,
				}),
				decided = list.Decided.Select(d => new
				{
					label = en ? d.LabelEn : d.Label, kind = _t["suggest:" + d.Row.Source].Value,
					accepted = d.Row.Decision == "Accepted",
					reason = d.Row.RejectReason == null ? null : _t["reject:" + d.Row.RejectReason].Value, note = d.Row.RejectNote,
				}),
			});
		}

		[HttpPost("Consult/{id:int}/Suggestions/Accept"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Encounter, "id")]
		public async Task<IActionResult> ConsultSuggestionAccept(int id, [FromBody] HospitalSuggestionPick input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null || ctx.EmployeeId is not int emp) return NotFound(new { ok = false, code = "not_found" });
			return Result(await SuggestSvc.AcceptAsync(ctx, _consult, id, input.Source ?? "", input.RefId, emp, DateTime.UtcNow, ct, input.Evidence));
		}

		[HttpPost("Consult/{id:int}/Suggestions/Reject"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Encounter, "id")]
		public async Task<IActionResult> ConsultSuggestionReject(int id, [FromBody] HospitalSuggestionPick input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null || ctx.EmployeeId is not int emp) return NotFound(new { ok = false, code = "not_found" });
			return Result(await SuggestSvc.RejectAsync(ctx, _consult, id, input.Source ?? "", input.RefId, input.Reason, input.Note, emp, DateTime.UtcNow, ct, input.Evidence));
		}

		[HttpPost("OrderSets/Suggestions"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> OrderSetSuggestionSettings([FromBody] HospitalSuggestionSettingsInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await SuggestSvc.SaveSettingsAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// Phase 2: the diagnosis codes the local model picks from the visit's saved note. Separate from the rules' list
		/// because it takes seconds: the panel shows the rules at once and asks this after.
		[HttpGet("Consult/{id:int}/Suggestions/Model")]
		[HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Encounter, "id")]
		public async Task<IActionResult> ConsultSuggestionsModel(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var visit = await _consult.GetAsync(ctx, id, ct);
			if (visit == null) return NotFound(new { ok = false, code = "not_found" });
			var (state, open) = await SuggestSvc.ModelAsync(ctx, visit, DateTime.UtcNow, ct);
			if (ctx.EmployeeId is int emp) await SuggestSvc.RecordShownAsync(ctx, visit, open, emp, DateTime.UtcNow, ct);
			bool en = UiEnglish;
			return Json(new
			{
				ok = true, state = state.ToString(),
				open = open.Select(s => new { source = s.Source, refId = s.RefId, label = en ? s.LabelEn : s.Label, kind = _t["suggest:" + s.Source].Value,
					reason = _t[s.ReasonKey, s.ReasonArgs].Value, evidence = s.Evidence, lines = Array.Empty<string>() }),
			});
		}

		/// Phase 4: the tests and imaging the local model picks from the visit's saved note - asked after the codes, one
		/// question at a time, because the engine answers one at a time.
		[HttpGet("Consult/{id:int}/Suggestions/ModelOrders")]
		[HospitalPerm(HospitalActions.Consult)]
		[HospitalRecord(HospitalRecordKind.Encounter, "id")]
		public async Task<IActionResult> ConsultSuggestionsModelOrders(int id, int taken = 0, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var visit = await _consult.GetAsync(ctx, id, ct);
			if (visit == null) return NotFound(new { ok = false, code = "not_found" });
			var (state, open) = await SuggestSvc.ModelOrdersAsync(ctx, visit, taken, DateTime.UtcNow, ct);
			if (ctx.EmployeeId is int emp) await SuggestSvc.RecordShownAsync(ctx, visit, open, emp, DateTime.UtcNow, ct);
			bool en = UiEnglish;
			return Json(new
			{
				ok = true, state = state.ToString(),
				open = open.Select(s => new { source = s.Source, refId = s.RefId, label = en ? s.LabelEn : s.Label, kind = _t["suggest:" + s.Source].Value,
					reason = _t[s.ReasonKey, s.ReasonArgs].Value, evidence = s.Evidence, lines = Array.Empty<string>() }),
			});
		}

		private static string MeasureKind(string? kind) => kind == HospitalMeasureKind.Order ? HospitalMeasureKind.Order : HospitalMeasureKind.Diagnosis;

		/// Phase 2: a measuring run starts - its number and the signed visits it reads (ids only).
		[HttpPost("OrderSets/Suggestions/Measure"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> OrderSetSuggestionMeasure(string? kind = null, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var (r, runNo, visits) = await SuggestSvc.StartRunAsync(ctx, ct, MeasureKind(kind));
			if (!r.Ok) return Result(r);
			return Json(new { ok = true, runNo, visits });
		}

		/// Phase 2: one signed visit measured in a run; the answer carries only the counts.
		[HttpPost("OrderSets/Suggestions/Measure/{runNo:int}/{encounterId:int}"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[HospitalRecord(HospitalRecordKind.Encounter, "encounterId")]
		public async Task<IActionResult> OrderSetSuggestionMeasureVisit(int runNo, int encounterId, string? kind = null, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || ctx.EmployeeId is not int emp) return NotFound(new { ok = false, code = "not_found" });
			var (r, row) = await SuggestSvc.EvaluateAsync(ctx, _consult, runNo, encounterId, emp, DateTime.UtcNow, ct, MeasureKind(kind));
			if (!r.Ok) return Result(r);
			return Json(new { ok = true, picks = row!.Picks, exact = row.ExactHit, category = row.CategoryHit, off = row.OffPicks });
		}

		public sealed record HospitalSuggestionMeasuresPage(DateTime From, DateTime ToExclusive, int? Clinic, HospitalSuggestionMeasures? Data, IReadOnlyList<HospitalDepartment> Clinics, int ReviewRejectPct);

		/// Phase 3: how the suggestions fare over a period - offered, accepted, rejected and left, per source, rule and
		/// clinic. Counts only, never a patient or a doctor.
		[HttpGet("Quality/Suggestions")]
		[HospitalPerm(HospitalActions.Read)]
		[NotAPatientRecord("a clinic, to narrow the counts")]
		public async Task<IActionResult> SuggestionMeasures(DateTime? from, DateTime? to, int? clinic, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			// the screen's dates are inclusive days; the period is [from, to + 1 day), at most a year, the last 90 days at first
			var today = HospitalNursingService.UtcToWard(DateTime.UtcNow).Date;
			DateTime t = (to is DateTime b && b.Date <= today ? b.Date : today).AddDays(1), f = from is DateTime a && a.Date < t ? a.Date : t.AddDays(-90);
			if (f < t.AddMonths(-12)) f = t.AddMonths(-12);
			var clinics = await _db.HospitalDepartments.AsNoTracking().Where(d => d.CompanyId == ctx.CompanyId).OrderBy(d => d.SortOrder).ToListAsync(ct);
			int? c = clinic is int x && clinics.Any(d => d.ID == x) ? x : null;
			var settings = await SuggestSvc.SettingsAsync(ctx, ct);
			var data = settings == null ? null : await ActivatorUtilities.CreateInstance<HospitalSuggestionMeasureService>(HttpContext.RequestServices)
				.ReadAsync(ctx, HospitalNursingService.WardToUtc(f), HospitalNursingService.WardToUtc(t), c, settings.ReviewRejectPct, ct);
			return View(new HospitalSuggestionMeasuresPage(f, t, c, data, clinics, settings?.ReviewRejectPct ?? 0));
		}
	}
}
