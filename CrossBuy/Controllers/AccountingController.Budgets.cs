using System.Text.Json;
using CrossBuy.BL;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ACCOUNTING PHASE 1 (item 7): GL budgets and budget vs actual.
	// Reading is accounting `read`, as the other reports are. Every change, and approval, is `post`.
	// A refusal comes back as TempData "BudErr" = "<form>|<field>|<message>": a field refusal is shown in red under
	// that field when the form reopens; a refusal of the whole form (no field) in a red notice on the page.
	// "BudForm" carries what was typed, so a refused line form reopens with the user's own numbers.
	public partial class AccountingController
	{
		private void BudgetRefused(string form, GlBudgetRefusal r)
			=> TempData["BudErr"] = form + "|" + (r.Field ?? "") + "|" + L[r.Message].Value;

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> Budgets(string? q, int page = 1, [FromServices] IGlBudgetService bud = null!)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var rows = await bud.ListAsync(co);
			if (!string.IsNullOrWhiteSpace(q))
			{
				var t = q.Trim();
				rows = rows.Where(r => r.Name.Contains(t, StringComparison.OrdinalIgnoreCase) || (r.NameEn ?? "").Contains(t, StringComparison.OrdinalIgnoreCase)
									|| r.FiscalYearName.Contains(t, StringComparison.OrdinalIgnoreCase)).ToList();
			}
			const int size = 20;
			page = Math.Max(1, page);
			ViewBag.Q = q; ViewBag.Page = page; ViewBag.PageSize = size; ViewBag.Total = rows.Count;
			var years = await _context.FiscalYears.Where(y => y.CompanyID == co).OrderByDescending(y => y.StartDate)
				.Select(y => new { y.ID, y.Name }).ToListAsync();
			ViewBag.Years = years.Select(y => (y.ID, y.Name)).ToList();
			return View(rows.Skip((page - 1) * size).Take(size).ToList());
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> CreateBudget(int fiscalYearId, string? name, string? nameEn, bool warnOnPosting, [FromServices] IGlBudgetService bud)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, id) = await bud.CreateAsync(co, fiscalYearId, name, nameEn, warnOnPosting, _access.CurrentEmployeeId());
			if (refusal != null)
			{
				BudgetRefused("create", refusal);
				TempData["BudForm"] = JsonSerializer.Serialize(new { fiscalYearId, name, nameEn, warnOnPosting });
				return RedirectToAction(nameof(Budgets));
			}
			TempData["AccMsg"] = L["The budget was created"].Value;
			return RedirectToAction(nameof(Budget), new { id });
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> Budget(int id, [FromServices] IGlBudgetService bud)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var d = await bud.GetAsync(co, id);
			if (d == null) { TempData["AccErr"] = L["Budget not found"].Value; return RedirectToAction(nameof(Budgets)); }
			ViewBag.Accounts = await _coa.GetFlatAsync(co, postableOnly: true);
			ViewBag.CostCenters = await _costCenters.GetFlatAsync(co);
			return View(d);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> SaveBudgetLine(int id, GlBudgetLineForm form, [FromServices] IGlBudgetService bud)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await bud.SaveLineAsync(co, id, form, _access.CurrentEmployeeId());
			if (refusal != null)
			{
				BudgetRefused("line" + (form.LineId?.ToString() ?? "new"), refusal);
				TempData["BudForm"] = JsonSerializer.Serialize(form);
			}
			else TempData["AccMsg"] = L["The budget line was saved"].Value;
			return RedirectToAction(nameof(Budget), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> DeleteBudgetLine(int id, int lineId, [FromServices] IGlBudgetService bud)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await bud.DeleteLineAsync(co, id, lineId, _access.CurrentEmployeeId());
			if (refusal != null) BudgetRefused("page", refusal);
			else TempData["AccMsg"] = L["The budget line was deleted"].Value;
			return RedirectToAction(nameof(Budget), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> ApproveBudget(int id, [FromServices] IGlBudgetService bud)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await bud.ApproveAsync(co, id, _access.CurrentEmployeeId());
			if (refusal != null) BudgetRefused("page", refusal);
			else TempData["AccMsg"] = L["The budget was approved and is now the active budget of its year"].Value;
			return RedirectToAction(nameof(Budget), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> NewBudgetVersion(int id, [FromServices] IGlBudgetService bud)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, newId) = await bud.NewVersionAsync(co, id, _access.CurrentEmployeeId());
			if (refusal != null) { BudgetRefused("page", refusal); return RedirectToAction(nameof(Budget), new { id }); }
			TempData["AccMsg"] = L["A new draft version was made from this budget"].Value;
			return RedirectToAction(nameof(Budget), new { id = newId });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> DeleteBudget(int id, [FromServices] IGlBudgetService bud)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await bud.DeleteAsync(co, id, _access.CurrentEmployeeId());
			if (refusal != null) { BudgetRefused("page", refusal); return RedirectToAction(nameof(Budget), new { id }); }
			TempData["AccMsg"] = L["The draft budget was deleted"].Value;
			return RedirectToAction(nameof(Budgets));
		}

		// الموازنة مقابل الفعلي — budget vs actual, to date. Default: the active budget of today's year, through this month.
		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> BudgetVsActual(int? id, int? through, int? costCenterId, [FromServices] IGlBudgetService bud)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var all = await bud.ListAsync(co);
			ViewBag.Budgets = all;
			ViewBag.CostCenters = await _costCenters.GetFlatAsync(co);
			ViewBag.CostCenterId = costCenterId;
			var budgetId = id ?? await bud.ActiveBudgetIdAsync(co, DateTime.Today) ?? all.FirstOrDefault(b => b.IsActive)?.Id ?? all.FirstOrDefault()?.Id;
			if (budgetId == null) return View((BudgetVarianceReport?)null);

			int month = through ?? 12;
			if (through == null)
			{
				var d = await bud.GetAsync(co, budgetId.Value);
				if (d != null && d.MonthPeriods.Count == 12)
				{
					var m = BudgetMath.MonthOf(d.MonthPeriods, DateTime.Today);
					month = m == 0 ? (DateTime.Today < d.MonthPeriods[0].Start ? 1 : 12) : m;
				}
			}
			return View(await bud.VarianceAsync(co, budgetId.Value, month, costCenterId));
		}
	}
}
