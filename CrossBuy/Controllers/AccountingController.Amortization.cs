using System.Text.Json;
using CrossBuy.BL;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ACCOUNTING PHASE 1 (item 18): prepaid expenses and deferred revenue.
	// Reading is accounting `read`; creating, stopping and running a schedule are `post`, the permission that
	// posts a journal entry by hand. A refusal that belongs to a field comes back as TempData "AmzErr" =
	// "<form>|<field>|<message>" and is shown in red under that field when the dialog reopens with what was typed.
	public partial class AccountingController
	{
		private void AmortizationRefused(string form, AmortizationRefusal r)
			=> TempData["AmzErr"] = form + "|" + (r.Field ?? "") + "|" + L[r.Message].Value;

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> Amortizations(string? q, int page = 1, [FromServices] IAmortizationService amz = null!)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			const int size = 20;
			var today = DateTime.Today;
			var (rows, total) = await amz.ListAsync(co, q, page, size, today);
			ViewBag.Q = q; ViewBag.Page = Math.Max(1, page); ViewBag.PageSize = size; ViewBag.Total = total;
			ViewBag.Due = await amz.DueCountAsync(co, today);
			ViewBag.Accounts = await _coa.GetFlatAsync(co, postableOnly: true);
			ViewBag.CostCenters = await _costCenters.GetFlatAsync(co);
			return View(rows);
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> Amortization(int id, [FromServices] IAmortizationService amz)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var d = await amz.GetAsync(co, id, DateTime.Today);
			if (d == null) return NotFound();
			return View(d);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> CreateAmortization(AmortizationForm form, [FromServices] IAmortizationService amz)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, id) = await amz.CreateAsync(co, form, _access.CurrentEmployeeId());
			if (refusal != null)
			{
				AmortizationRefused("create", refusal);
				TempData["AmzForm"] = JsonSerializer.Serialize(form);
				return RedirectToAction(nameof(Amortizations));
			}
			TempData["AccMsg"] = L["The schedule was created"].Value;
			return RedirectToAction(nameof(Amortization), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> CancelAmortization(int id, [FromServices] IAmortizationService amz)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await amz.CancelAsync(co, id, _access.CurrentEmployeeId());
			TempData[refusal == null ? "AccMsg" : "AccErr"] = refusal == null ? L["The schedule was stopped"].Value : L[refusal.Message].Value;
			return RedirectToAction(nameof(Amortization), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> RunAmortizationDue(int? id, [FromServices] IAmortizationService amz)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var r = await amz.RunDueAsync(co, DateTime.Today, _access.CurrentEmployeeId(), id);
			// The outcome is a report, not a refusal of a field: it is shown as a card on the screen.
			TempData["AmzRun"] = JsonSerializer.Serialize(new
			{
				r.Posted, r.Drafts,
				Failures = r.Failures.Select(f => new { f.What, Date = f.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), Error = L[f.Error, f.Amount].Value }).ToList(),
			});
			return id != null ? RedirectToAction(nameof(Amortization), new { id }) : RedirectToAction(nameof(Amortizations));
		}
	}
}
