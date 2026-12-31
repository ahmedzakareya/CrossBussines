using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// HOSPITAL — H73: the drug-safety knowledge base the pharmacy keeps — interacting pairs, dose limits — and the record
	// of the alerts doctors went past. One screen, three tabs; each list is searched and paged on the server.
	// ==========================================================================================
	public partial class HospitalController
	{
		private HospitalDrugSafetyService? _drugSafetySvc;
		private HospitalDrugSafetyService DrugSafetySvc => _drugSafetySvc ??= ActivatorUtilities.CreateInstance<HospitalDrugSafetyService>(HttpContext.RequestServices);

		private HospitalReferenceListService? _referenceListSvc;
		private HospitalReferenceListService ReferenceListSvc => _referenceListSvc ??= ActivatorUtilities.CreateInstance<HospitalReferenceListService>(HttpContext.RequestServices);

		private static readonly string[] DrugSafetyTabs = { "interactions", "limits", "overrides" };

		[HttpGet("DrugSafety")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> DrugSafety(string? tab, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return RedirectToAction("Index", "Home");
			Chrome();
			var (_, pairs, ready) = await DrugSafetySvc.InteractionsAsync(ctx, null, null, 1, 1, ct);
			var (_, limits) = await DrugSafetySvc.LimitsAsync(ctx, null, 1, 1, ct);
			var (_, overrides) = await DrugSafetySvc.OverridesAsync(ctx, null, 1, 1, ct);
			ViewBag.Ready = ready;
			ViewBag.Counts = (pairs, limits, overrides);
			ViewBag.Tab = DrugSafetyTabs.Contains(tab) ? tab : "interactions";
			ViewBag.CanKeep = await _access.CanAsync(ctx, HospitalActions.Manage, null, ct);
			ViewBag.StarterMissing = ready && ViewBag.CanKeep == true ? await DrugSafetySvc.StarterMissingAsync(ctx, ct) : 0;   // SQL-143
			ViewBag.Outside = ready && (string)ViewBag.Tab == "interactions" ? await ReferenceListSvc.PairsStateAsync(ctx, ct) : null;   // SQL-207
			if ((string)ViewBag.Tab == "overrides") ViewBag.OverrideStats = await DrugSafetySvc.OverrideStatsAsync(ctx, 90, DateTime.UtcNow, ct);   // H236
			return View();
		}

		[HttpGet("DrugSafety/Data")]
		[HospitalPerm(HospitalActions.Read)]
		public async Task<IActionResult> DrugSafetyData(string? tab, string? q, string? severity, int page = 1, int pageSize = 25, string? approval = null, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound();
			if (pageSize is < 1 or > 200) pageSize = 25;
			if (page < 1) page = 1;
			int total; IActionResult view;
			ViewBag.CanKeep = await _access.CanAsync(ctx, HospitalActions.Manage, null, ct);
			ViewBag.CanApprove = await _access.CanAsync(ctx, HospitalActions.Pharmacy, null, ct);   // SQL-143: the pharmacist approves a pair
			if (tab == "limits") { var (rows, t) = await DrugSafetySvc.LimitsAsync(ctx, q, page, pageSize, ct); total = t; view = PartialView("_DoseLimitRows", rows); }
			else if (tab == "overrides") { var (rows, t) = await DrugSafetySvc.OverridesAsync(ctx, q, page, pageSize, ct); total = t; view = PartialView("_AlertOverrideRows", rows); }
			else { var (rows, t, _) = await DrugSafetySvc.InteractionsAsync(ctx, q, string.IsNullOrEmpty(severity) ? null : severity, page, pageSize, ct, approval); total = t; view = PartialView("_InteractionRows", rows); }
			Response.Headers["X-Total"] = total.ToString();
			Response.Headers["X-Page"] = page.ToString();
			Response.Headers["X-Pages"] = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)).ToString();
			return view;
		}

		[HttpPost("DrugSafety/Interactions"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("a drug interaction rule")]
		public async Task<IActionResult> SaveInteraction([FromBody] HospitalInteractionInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await DrugSafetySvc.SaveInteractionAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// SQL-143: the starter list of well-known serious pairs, each awaiting a pharmacist's approval.
		[HttpPost("DrugSafety/Interactions/Starter"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> AddStarterInteractions(CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await DrugSafetySvc.AddStarterAsync(ctx, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// SQL-207: the DDInter files the hospital downloaded, loaded beside its own table; a second load replaces the first.
		[HttpPost("DrugSafety/Outside"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[RequestSizeLimit(22_000_000)]
		[NotAPatientRecord("an outside list of drug interactions")]
		public async Task<IActionResult> LoadOutsidePairs(List<IFormFile>? files, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			var open = (files ?? new()).Where(f => f.Length > 0).Select(f => (f.Length, Content: f.OpenReadStream())).ToList();
			try { return Result(await ReferenceListSvc.LoadPairsAsync(ctx, open, DateTime.UtcNow, ct)); }
			finally { foreach (var f in open) await f.Content.DisposeAsync(); }
		}

		[HttpPost("DrugSafety/Outside/Remove"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		public async Task<IActionResult> RemoveOutsidePairs(CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await ReferenceListSvc.RemovePairsAsync(ctx, ct));
		}

		/// SQL-143: a pharmacist approves a pair.
		[HttpPost("DrugSafety/Interactions/{id:int}/Approve"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Pharmacy)]
		[NotAPatientRecord("a drug interaction of the catalogue")]
		public async Task<IActionResult> ApproveInteraction(int id, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await DrugSafetySvc.ApproveInteractionAsync(ctx, id, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		[HttpPost("DrugSafety/Limits"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]
		[NotAPatientRecord("a dose limit of the formulary")]
		public async Task<IActionResult> SaveDoseLimit([FromBody] HospitalDoseLimitInput input, CancellationToken ct = default)
		{
			var ctx = await ContextAsync(ct);
			if (ctx == null || input == null) return NotFound(new { ok = false, code = "not_found" });
			return Result(await DrugSafetySvc.SaveLimitAsync(ctx, input, ctx.EmployeeId, DateTime.UtcNow, ct));
		}

		/// batch 2a: a route code inside an alert's sentence is said in the reader's language («بالفم», not «PO»).
		private string RouteWord(string arg) => CrossBuy.Models.Context.Hospital.HospitalDrugRoute.All.Contains(arg) ? _t["route:" + arg].Value : arg;

		/// An alert as the reader sees it: its sentence in their language, the interaction's effect in theirs.
		private object AlertJson(HospitalDrugAlert a)
		{
			bool ar = System.Globalization.CultureInfo.CurrentUICulture.Name.StartsWith("ar");
			return new
			{
				kind = a.Kind, severity = a.Severity, blocks = a.Blocks, acknowledge = a.Acknowledge, severityText = _t["sev:" + a.Severity].Value, unapproved = a.Unapproved,
				// sg110c: one digit system on screen - a drug named with Arabic-Indic digits («سيفترياكسون ١ جم») reads with Latin ones
				text = HospitalUi.LatinDigits(string.Format(_t[a.Key].Value, HospitalDrugAlertText.Shown(a, System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, RouteWord).Cast<object>().ToArray()) + (a.EffectEn != null ? " — " + (ar ? a.EffectAr : a.EffectEn) : "") + (a.Unapproved ? " (" + _t["Awaiting pharmacist approval"].Value + ")" : "")),   // SQL-143
			};
		}
	}
}
