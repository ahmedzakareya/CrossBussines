using CrossBuy.BL;
using CrossBuy.Models;
using CrossBuy.Models.Context.Accounting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ACCOUNTING PHASE 1 (item 2): Zakat, NLST and KFAS.
	// Reading is accounting `read`. Saving the levy settings needs `manage`; computing (posting the accrual) and
	// reversing a computation need `post`, what the journal screen needs. The preview writes nothing and is open to
	// `read`. A refusal is shown in red under its field: the form posts back to the same view with what was typed.
	public partial class AccountingController
	{
		public sealed record KwLevySettingsView(KwLevySettingsPage Page, KwLevySettingsInput? Typed, IReadOnlyList<KwLevyRefusal> Refusals,
			List<AccountNode> Accounts, bool CanManage);

		public sealed record KwLevyFormState(string? LevyCode, int? FiscalYearId, KwLevyInputs Inputs);

		public sealed record KwLevyPageView(KwLevySettingsPage Settings, List<FiscalYear> Years, List<KwLevyListRow> Rows, int Total, int Page, int PageSize,
			int? FilterYearId, string? FilterLevy, KwLevyFormState Form, KwLevyPreview? Preview, KwLevyRefusal? Refusal, IReadOnlyList<KwLevyRefusal> InputRefusals,
			int? ErrRowId, string? ErrRowText, bool CanPost);

		private static KwLevyInputs KwInputs(decimal? dividends, decimal? associateProfits, decimal? foreignShare, decimal? otherDeductions,
			decimal? lossesBroughtForward, decimal? reserveOverride, decimal? subsidiaryCredits, string? note) => new()
		{
			Dividends = dividends ?? 0m, AssociateProfits = associateProfits ?? 0m, ForeignShare = foreignShare ?? 0m, OtherDeductions = otherDeductions ?? 0m,
			LossesBroughtForward = lossesBroughtForward ?? 0m, ReserveOverride = reserveOverride, SubsidiaryCredits = subsidiaryCredits ?? 0m,
			Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
		};

		private async Task<IActionResult> KwLevyViewAsync(int co, IKwLevyService kw, int? yearId, string? levy, int page, KwLevyFormState form,
			KwLevyPreview? preview, KwLevyRefusal? refusal, IReadOnlyList<KwLevyRefusal>? inputRefusals, CancellationToken ct)
		{
			const int size = 20;
			var filterLevy = levy != null && KwLevyCodes.All.Contains(levy) ? levy : null;
			var (total, rows) = await kw.ListAsync(co, yearId, filterLevy, page, size, ct);
			var years = await _context.FiscalYears.AsNoTracking().Where(y => y.CompanyID == co).OrderByDescending(y => y.StartDate).ToListAsync(ct);
			int? errRow = null; string? errText = null;
			if (TempData["KwErr"] is string e && e.Split('|', 2) is { Length: 2 } parts && int.TryParse(parts[0], out var rid)) { errRow = rid; errText = parts[1]; }
			return View("KwLevies", new KwLevyPageView(await kw.GetSettingsAsync(co, ct), years, rows, total, Math.Max(1, page), size, yearId, filterLevy,
				form, preview, refusal, inputRefusals ?? Array.Empty<KwLevyRefusal>(), errRow, errText, await _access.CanAsync("post")));
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> KwLevies(int? fiscalYearId, string? levy, int page = 1, [FromServices] IKwLevyService kw = null!, CancellationToken ct = default)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			return await KwLevyViewAsync(co, kw, fiscalYearId, levy, page, new KwLevyFormState(null, null, new KwLevyInputs()), null, null, null, ct);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("read")]
		public async Task<IActionResult> KwLevyPreview(string? levyCode, int? computeYearId, decimal? dividends, decimal? associateProfits, decimal? foreignShare,
			decimal? otherDeductions, decimal? lossesBroughtForward, decimal? reserveOverride, decimal? subsidiaryCredits, string? note,
			[FromServices] IKwLevyService kw, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var inputs = KwInputs(dividends, associateProfits, foreignShare, otherDeductions, lossesBroughtForward, reserveOverride, subsidiaryCredits, note);
			var p = await kw.PreviewAsync(co, levyCode, computeYearId, inputs, ct);
			return await KwLevyViewAsync(co, kw, null, null, 1, new KwLevyFormState(levyCode, computeYearId, inputs), p.Working == null ? null : p, p.Refusal, p.InputRefusals, ct);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("read")]
		public async Task<IActionResult> KwLevyPost(string? levyCode, int? computeYearId, decimal? dividends, decimal? associateProfits, decimal? foreignShare,
			decimal? otherDeductions, decimal? lossesBroughtForward, decimal? reserveOverride, decimal? subsidiaryCredits, string? note,
			[FromServices] IKwLevyService kw, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var inputs = KwInputs(dividends, associateProfits, foreignShare, otherDeductions, lossesBroughtForward, reserveOverride, subsidiaryCredits, note);
			var form = new KwLevyFormState(levyCode, computeYearId, inputs);
			if (!await _access.CanAsync("post"))
				return await KwLevyViewAsync(co, kw, null, null, 1, form, null, new(null, "You do not have permission to perform this action"), null, ct);
			var r = await kw.PostAsync(co, levyCode, computeYearId, inputs, _access.CurrentEmployeeId(), ct);
			if (r.Refusal != null || r.InputRefusals.Count > 0)
				return await KwLevyViewAsync(co, kw, null, null, 1, form, null, r.Refusal, r.InputRefusals, ct);
			TempData["AccMsg"] = r.EntryId == null ? L["The levy was computed: the amount is zero, so no journal was needed"].Value
				: r.Posted ? L["The levy was computed and its accrual journal posted"].Value
				: L["The levy was computed; its journal was saved as a draft because it exceeds the approval threshold"].Value;
			return RedirectToAction(nameof(KwLevies));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("read")]
		public async Task<IActionResult> KwLevyReverse(int id, [FromServices] IKwLevyService kw, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (!await _access.CanAsync("post")) { TempData["KwErr"] = id + "|" + NoPermission(); return RedirectToAction(nameof(KwLevies)); }
			var refusal = await kw.ReverseAsync(co, id, _access.CurrentEmployeeId(), ct);
			if (refusal != null) TempData["KwErr"] = id + "|" + L[refusal.Message, refusal.Args].Value;
			else TempData["AccMsg"] = L["The computation and its journal were reversed; you can compute the levy again"].Value;
			return RedirectToAction(nameof(KwLevies));
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> KwLevySettings([FromServices] IKwLevyService kw, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			return View(new KwLevySettingsView(await kw.GetSettingsAsync(co, ct), null, Array.Empty<KwLevyRefusal>(),
				await _coa.GetFlatAsync(co, postableOnly: true), await _access.CanAsync("manage")));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("read")]
		public async Task<IActionResult> KwLevySettingsSave(int? boardRemunerationAccountId, string? reviewedByName, bool confirmReview,
			[FromServices] IKwLevyService kw, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			// each levy's fields arrive as "<Code>.<field>", one block per levy
			var rules = KwLevyCodes.All.Select(code =>
			{
				string? F(string f) => Request.Form[code + "." + f].FirstOrDefault();
				static decimal? Dec(string? s) => decimal.TryParse(s, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
				static int? Int(string? s) => int.TryParse(s, out var i) ? i : null;
				return new KwLevyRuleInput
				{
					LevyCode = code, IsApplicable = F("isApplicable") == "true", RatePct = Dec(F("ratePct")),
					ExpenseAccountId = Int(F("expenseAccountId")), PayableAccountId = Int(F("payableAccountId")),
					DeductStatutoryReserve = F("deductStatutoryReserve") == "true", StatutoryReservePct = Dec(F("statutoryReservePct")),
					OffsetLossesBroughtForward = F("offsetLossesBroughtForward") == "true", DueMonths = Int(F("dueMonths")), DueDay = Int(F("dueDay")),
					Sources = F("sources"),
				};
			}).ToList();
			var input = new KwLevySettingsInput { BoardRemunerationAccountId = boardRemunerationAccountId, ReviewedByName = reviewedByName, ConfirmReview = confirmReview, Rules = rules };
			var accounts = await _coa.GetFlatAsync(co, postableOnly: true);
			if (!await _access.CanAsync("manage"))
				return View("KwLevySettings", new KwLevySettingsView(await kw.GetSettingsAsync(co, ct), input,
					new[] { new KwLevyRefusal(null, "You do not have permission to perform this action") }, accounts, false));
			var r = await kw.SaveSettingsAsync(co, input, _access.CurrentEmployeeId(), ct);
			if (r.Refusals.Count > 0)
				return View("KwLevySettings", new KwLevySettingsView(await kw.GetSettingsAsync(co, ct), input, r.Refusals, accounts, true));
			TempData["AccMsg"] = r.ReviewCleared ? L["The levy settings were saved. A rule changed, so the earlier review was cleared: the rules show again as not reviewed by an accountant"].Value
				: L["The levy settings were saved"].Value;
			return RedirectToAction(nameof(KwLevySettings));
		}
	}
}
