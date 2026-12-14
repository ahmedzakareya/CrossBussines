using System.Text.Json;
using CrossBuy.BL;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ACCOUNTING PHASE 1 (item 12): letters of guarantee and letters of credit.
	// Reading is accounting `read`; every action that saves or posts is `post`. A refusal that belongs to a field comes
	// back as TempData "BiErr" = "<form>|<field>|<message>" and is shown in red under that field when the dialog reopens
	// with what was typed (TempData "BiForm").
	public partial class AccountingController
	{
		private async Task BankInstrumentRefusedAsync(string form, BankInstrumentRefusal r, object typed, MoneyFormat fmt)
		{
			await fmt.LoadAsync();
			var args = r.Args.Select(a => a is decimal d ? (object)d.ToString(fmt.N) : a).ToArray();
			TempData["BiErr"] = form + "|" + (r.Field ?? "") + "|" + L[r.Message, args].Value;
			TempData["BiForm"] = JsonSerializer.Serialize(typed);
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> BankInstruments(string? q, string? kind, bool all = false, int page = 1, [FromServices] IBankInstrumentService bi = null!)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			const int size = 20;
			var today = DateTime.Today;
			var (rows, total, totals) = await bi.ListAsync(co, q, kind, !all, page, size, today);
			ViewBag.Q = q; ViewBag.Kind = kind; ViewBag.All = all; ViewBag.Page = Math.Max(1, page); ViewBag.PageSize = size; ViewBag.Total = total;
			ViewBag.Totals = totals; ViewBag.Today = today;
			ViewBag.Banks = await bi.BanksAsync(co);
			ViewBag.Accounts = (await _coa.GetFlatAsync(co, postableOnly: true)).Where(a => a.TypeCode == "ASSET").ToList();
			return View(rows);
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> BankInstrument(int id, [FromServices] IBankInstrumentService bi)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var d = await bi.GetAsync(co, id);
			if (d == null) return NotFound();
			var flat = await _coa.GetFlatAsync(co, postableOnly: true);
			ViewBag.Expenses = flat.Where(a => a.TypeCode == "EXP").ToList();
			ViewBag.AllAccounts = flat;
			ViewBag.Today = DateTime.Today;
			return View(d);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> CreateBankInstrument(BankInstrumentForm form, [FromServices] IBankInstrumentService bi, [FromServices] MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, id) = await bi.CreateAsync(co, form, _access.CurrentEmployeeId());
			if (refusal != null) { await BankInstrumentRefusedAsync("create", refusal, form, fmt); return RedirectToAction(nameof(BankInstruments)); }
			TempData["AccMsg"] = L["The letter was registered"].Value;
			return RedirectToAction(nameof(BankInstrument), new { id });
		}

		private async Task<IActionResult> BankInstrumentActAsync(string form, BankInstrumentActionForm f, Func<int, BankInstrumentActionForm, int?, Task<BankInstrumentRefusal?>> act, string done, MoneyFormat fmt)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await act(co, f, _access.CurrentEmployeeId());
			if (refusal != null) await BankInstrumentRefusedAsync(form, refusal, f, fmt);
			else TempData["AccMsg"] = L[done].Value;
			return RedirectToAction(nameof(BankInstrument), new { id = f.Id });
		}

		/// The daily expiry follow-up, now: provable on the spot instead of waiting for tomorrow's run. Idempotent.
		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> RunBankInstrumentFollowUp(CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var r = await new BankInstrumentExpiryFollowUp(_context).RunAsync(co, ct);
			TempData["AccMsg"] = L["Follow-up ran: {0} task(s) created, {1} already tracked", r.TasksCreated, r.AlreadyTracked].Value;
			return RedirectToAction(nameof(BankInstruments));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public Task<IActionResult> BankInstrumentFee(BankInstrumentActionForm form, [FromServices] IBankInstrumentService bi, [FromServices] MoneyFormat fmt)
			=> BankInstrumentActAsync("fee", form, bi.AddFeeAsync, "The bank charges were posted", fmt);

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public Task<IActionResult> BankInstrumentExtend(BankInstrumentActionForm form, [FromServices] IBankInstrumentService bi, [FromServices] MoneyFormat fmt)
			=> BankInstrumentActAsync("extend", form, bi.ExtendAsync, "The letter was extended", fmt);

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public Task<IActionResult> BankInstrumentRelease(BankInstrumentActionForm form, [FromServices] IBankInstrumentService bi, [FromServices] MoneyFormat fmt)
			=> BankInstrumentActAsync("release", form, bi.ReleaseAsync, "The letter was released", fmt);

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public Task<IActionResult> BankInstrumentClaim(BankInstrumentActionForm form, [FromServices] IBankInstrumentService bi, [FromServices] MoneyFormat fmt)
			=> BankInstrumentActAsync("claim", form, bi.ClaimAsync, "The claim was posted", fmt);
	}
}
