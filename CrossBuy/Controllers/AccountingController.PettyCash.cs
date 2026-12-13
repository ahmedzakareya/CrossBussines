using System.Text.Json;
using CrossBuy.BL;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ACCOUNTING PHASE 1 (item 11): petty cash and custody, and the accounting view of employee advances.
	// Reading is accounting `read`; every action that saves or posts is `post`, the permission that posts a journal
	// entry by hand. A refusal that belongs to a field comes back as TempData "PcErr" = "<form>|<field>|<message>" and is
	// shown in red under that field when the dialog reopens with what was typed (TempData "PcForm").
	public partial class AccountingController
	{
		private async Task PettyCashRefusedAsync(string form, PettyCashRefusal r, object typed, MoneyFormat fmt)
		{
			await fmt.LoadAsync();
			var args = r.Args.Select(a => a is decimal d ? (object)d.ToString(fmt.N) : a).ToArray();
			TempData["PcErr"] = form + "|" + (r.Field ?? "") + "|" + L[r.Message, args].Value;
			TempData["PcForm"] = JsonSerializer.Serialize(typed);
		}

		private async Task<string> PettyCashMessageAsync(PettyCashRefusal r, MoneyFormat fmt)
		{
			await fmt.LoadAsync();
			return L[r.Message, r.Args.Select(a => a is decimal d ? (object)d.ToString(fmt.N) : a).ToArray()].Value;
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> PettyCash(string? q, int page = 1, [FromServices] IPettyCashService pc = null!)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			const int size = 20;
			var (rows, total) = await pc.ListAsync(co, q, page, size);
			ViewBag.Q = q; ViewBag.Page = Math.Max(1, page); ViewBag.PageSize = size; ViewBag.Total = total;
			ViewBag.Accounts = (await _coa.GetFlatAsync(co, postableOnly: true)).Where(a => a.TypeCode == "ASSET").ToList();
			ViewBag.Employees = (await _context.Employee.AsNoTracking().Where(e => e.EmpCompanyID == co && e.IsActive)
				.Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToListAsync())
				.Select(e => (e.ID, Name: EmployeeNames.Of(e.FullName, e.FullNameEn, e.ID))).OrderBy(e => e.Name).ToList();
			return View(rows);
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> PettyCashFund(int id, [FromServices] IPettyCashService pc)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var d = await pc.GetAsync(co, id);
			if (d == null) return NotFound();
			ViewBag.CashSources = await pc.CashSourcesAsync(co);
			ViewBag.Expenses = (await _coa.GetFlatAsync(co, postableOnly: true)).Where(a => a.TypeCode == "EXP").ToList();
			ViewBag.CostCenters = await _costCenters.GetFlatAsync(co);
			return View(d);
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> EmployeeAdvances(string? q, bool all = false, int page = 1, [FromServices] IPettyCashService pc = null!)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			const int size = 20;
			var v = await pc.AdvancesAsync(co, q, !all, page, size);
			ViewBag.Q = q; ViewBag.All = all; ViewBag.Page = Math.Max(1, page); ViewBag.PageSize = size;
			return View(v);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> CreatePettyCashFund(PettyCashFundForm form, [FromServices] IPettyCashService pc, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, id) = await pc.CreateFundAsync(co, form, _access.CurrentEmployeeId());
			if (refusal != null) { await PettyCashRefusedAsync("fund", refusal, form, fmt); return RedirectToAction(nameof(PettyCash)); }
			TempData["AccMsg"] = L["The fund was created"].Value;
			return RedirectToAction(nameof(PettyCashFund), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> PettyCashTopUp(PettyCashCashForm form, [FromServices] IPettyCashService pc, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await pc.TopUpAsync(co, form, _access.CurrentEmployeeId());
			if (refusal != null) await PettyCashRefusedAsync("topup", refusal, form, fmt);
			else TempData["AccMsg"] = L["The top-up was recorded"].Value;
			return RedirectToAction(nameof(PettyCashFund), new { id = form.FundId });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> PettyCashReturn(PettyCashCashForm form, [FromServices] IPettyCashService pc, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await pc.ReturnAsync(co, form, _access.CurrentEmployeeId());
			if (refusal != null) await PettyCashRefusedAsync("return", refusal, form, fmt);
			else TempData["AccMsg"] = L["The returned cash was recorded"].Value;
			return RedirectToAction(nameof(PettyCashFund), new { id = form.FundId });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> SubmitPettyCashClaim(PettyCashClaimForm form, [FromServices] IPettyCashService pc, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, _) = await pc.SubmitClaimAsync(co, form, _access.CurrentEmployeeId());
			if (refusal != null) await PettyCashRefusedAsync("claim", refusal, form, fmt);
			else TempData["AccMsg"] = L["The claim was saved for review"].Value;
			return RedirectToAction(nameof(PettyCashFund), new { id = form.FundId });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> ApprovePettyCashClaim(int id, int fundId, [FromServices] IPettyCashService pc, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await pc.ApproveClaimAsync(co, id, _access.CurrentEmployeeId());
			TempData[refusal == null ? "AccMsg" : "AccErr"] = refusal == null ? L["The claim was approved and posted"].Value : await PettyCashMessageAsync(refusal, fmt);
			return RedirectToAction(nameof(PettyCashFund), new { id = fundId });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> RejectPettyCashClaim(int id, int fundId, string? reason, [FromServices] IPettyCashService pc, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await pc.RejectClaimAsync(co, id, reason, _access.CurrentEmployeeId());
			if (refusal != null) await PettyCashRefusedAsync("reject", refusal, new { ClaimId = id, Reason = reason }, fmt);
			else TempData["AccMsg"] = L["The claim was rejected"].Value;
			return RedirectToAction(nameof(PettyCashFund), new { id = fundId });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> ClosePettyCashFund(int id, [FromServices] IPettyCashService pc, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await pc.CloseFundAsync(co, id, _access.CurrentEmployeeId());
			TempData[refusal == null ? "AccMsg" : "AccErr"] = refusal == null ? L["The fund was closed"].Value : await PettyCashMessageAsync(refusal, fmt);
			return RedirectToAction(nameof(PettyCashFund), new { id });
		}
	}
}
