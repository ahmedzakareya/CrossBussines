using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// HR — COUNTRY RULE PACK screen, in the owner-approved prototype design (design-output/hr-prototype, #/rules).
	// Reading needs the HR read right; saving needs organization-manage, and a save is always the COMPANY's copy
	// (created from the country template the first time), never the template every company shares.
	// ==========================================================================================
	public partial class AdminController
	{
		public sealed record HrRulesPageModel(CrossBuy.Models.Context.Admin.HrRulePack Pack, CrossBuy.BL.Hr.HrRules Rules, bool IsCompanyCopy,
			IReadOnlyList<CrossBuy.Models.Context.Admin.HrRulePack> Templates, bool CanEdit, string? MissingCountry = null);

		private CrossBuy.BL.Hr.HrRulePackService RulePacks => new(Db);

		[HttpGet]
		public async Task<IActionResult> HrRules(CancellationToken ct = default)
		{
			var gate = await HrGateAsync(CrossBuy.BL.HrActions.Read);
			if (!gate.Ok) return HrDenied(nameof(Index));
			var eff = await RulePacks.EffectiveAsync(gate.CompanyId, ct);
			var templates = await RulePacks.TemplatesAsync(ct);
			var ctx = await BusinessContexts.TryGetCurrentAsync();
			bool canEdit = ctx != null && await HrAccess.CanAsync(ctx, CrossBuy.BL.HrActions.OrganizationManage, null);
			if (eff is { } e) return View("HrRules", new HrRulesPageModel(e.Pack, e.Rules, e.IsCompanyCopy, templates, canEdit));
			if (templates.Count == 0) { TempData["HrErr"] = L["No country rule pack is installed. Apply hr_rule_packs.sql."].Value; return RedirectToAction(nameof(Index)); }
			// §8 P0-2: no template for the company's own country. The screen opens so a template can be chosen; until one is
			// applied nothing can be saved, and payroll refuses. The first template's values are shown read-only for reference.
			var country = await RulePacks.CompanyCountryNameAsync(gate.CompanyId, ct) ?? "—";
			var first = templates[0];
			return View("HrRules", new HrRulesPageModel(first, CrossBuy.BL.Hr.HrRulePackService.Parse(first.RulesJson), false, templates, canEdit, country));
		}

		[HttpPost]
		[ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveHrRules([FromForm] CrossBuy.BL.Hr.HrRules rules, [FromForm] string countryCode, CancellationToken ct = default)
		{
			var gate = await HrGateAsync(CrossBuy.BL.HrActions.OrganizationManage);
			if (!gate.Ok) return HrDenied(nameof(HrRules));
			// §8 P0-2: the country is the user's choice, never Kuwait by default
			if (string.IsNullOrWhiteSpace(countryCode)) { TempData["HrErr"] = L["Choose the country whose labour law this company follows."].Value; return RedirectToAction(nameof(HrRules)); }
			rules.Weekend = (rules.Weekend ?? new()).Where(d => Enum.TryParse<DayOfWeek>(d, out _)).Distinct().ToList();
			var (ok, err) = await RulePacks.SaveAsync(gate.CompanyId, countryCode, rules, gate.EmployeeId, ct);
			TempData[ok ? "HrMsg" : "HrErr"] = ok ? L["Rules saved"].Value : L[err ?? "The rules could not be saved"].Value;
			return RedirectToAction(nameof(HrRules));
		}

		// START FROM A COUNTRY TEMPLATE: the company's copy is replaced by the chosen template's rules (a new version,
		// so the change is visible and the previous figures are not silently kept). The template itself never changes.
		[HttpPost]
		[ValidateAntiForgeryToken]
		public async Task<IActionResult> ApplyHrTemplate([FromForm] string countryCode, CancellationToken ct = default)
		{
			var gate = await HrGateAsync(CrossBuy.BL.HrActions.OrganizationManage);
			if (!gate.Ok) return HrDenied(nameof(HrRules));
			var template = (await RulePacks.TemplatesAsync(ct)).FirstOrDefault(t => t.CountryCode == countryCode);
			if (template == null) { TempData["HrErr"] = L["Unknown country template"].Value; return RedirectToAction(nameof(HrRules)); }
			var (ok, err) = await RulePacks.ApplyTemplateAsync(gate.CompanyId, template, gate.EmployeeId, ct);
			TempData[ok ? "HrMsg" : "HrErr"] = ok ? L["Rules saved"].Value : L[err ?? "The rules could not be saved"].Value;
			return RedirectToAction(nameof(HrRules));
		}
	}
}
