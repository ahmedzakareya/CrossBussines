using System.Text.Json;
using CrossBuy.BL;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ACCOUNTING PHASE 1 (item 10): cheques we write, and every cheque's due date.
	// Reading is accounting `read`. Writing, clearing and voiding a cheque is `pay`, the permission of the payment
	// voucher it is (and of the customers' cheques screen). The cheque settings are `manage`. A refusal that belongs to a
	// field comes back as TempData "IcErr" = "<form>|<field>|<message>" (form: issue | clear:<id> | void:<id> | settings)
	// and is shown in red under that field when the dialog reopens with what was typed (TempData "IcForm").
	public partial class AccountingController
	{
		private async Task IssuedChequeRefusedAsync(string form, IssuedChequeRefusal r, object? typed, MoneyFormat fmt)
		{
			await fmt.LoadAsync();
			// every value is isolated (U+2066 … U+2069): a date or an amount inside an Arabic sentence keeps its own order
			// («2026-12-24», not «24-12-2026»); the message is plain text under the field, so the isolate is a character, not markup
			var args = r.Args.Select(a => (object)("\u2066" + (a is decimal d ? d.ToString(fmt.N) : Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture)) + "\u2069")).ToArray();
			TempData["IcErr"] = form + "|" + (r.Field ?? "") + "|" + L[r.Message, args].Value;
			if (typed != null) TempData["IcForm"] = JsonSerializer.Serialize(typed);
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> IssuedCheques(string? q, string? stage, int page = 1, [FromServices] IIssuedChequeService ic = null!, CancellationToken ct = default)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			const int size = 20;
			var today = DateTime.Today;
			var (rows, total, totals) = await ic.ListAsync(co, q, stage, page, size, today, ct);
			ViewBag.Q = q; ViewBag.Stage = stage; ViewBag.Page = Math.Max(1, page); ViewBag.PageSize = size; ViewBag.Total = total;
			ViewBag.Totals = totals; ViewBag.Today = today;
			ViewBag.Banks = await ic.BanksAsync(co);
			ViewBag.Vendors = (await _context.Vendors.AsNoTracking().Where(v => v.CompanyID == co && v.IsActive).OrderBy(v => v.Name)
				.Select(v => new { v.ID, v.Name, v.NameEn }).ToListAsync(ct)).Select(v => (v.ID, EmployeeNames.Arabic ? v.Name : DisplayName.Or(v.NameEn, v.Name))).ToList();
			var flat = await _coa.GetFlatAsync(co, postableOnly: true);
			ViewBag.Accounts = flat;
			ViewBag.Liabilities = flat.Where(a => a.TypeCode == "LIAB").ToList();
			ViewBag.Settings = await ic.SettingsAsync(co, ct);
			ViewBag.CanPay = await _access.CanAsync("pay");
			ViewBag.CanManage = await _access.CanAsync("manage");
			return View(rows);
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> ChequesDue(string? side, string? q, int days = 14, int page = 1, [FromServices] IIssuedChequeService ic = null!, CancellationToken ct = default)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			days = Math.Clamp(days, 0, 90);
			var s = side is "Issued" or "Received" ? side : null;
			var today = DateTime.Today;
			ViewBag.Side = s; ViewBag.Days = days; ViewBag.Today = today;
			ViewBag.CanPay = await _access.CanAsync("pay");
			// the period is at most 90 days, so the list is filtered and paged here; the totals cover the whole period
			var all = await ic.DueAsync(co, today, days, s, EmployeeNames.Arabic, ct);
			ViewBag.IssuedTotal = all.Where(r => r.Side == "Issued").Sum(r => r.Amount);
			ViewBag.ReceivedTotal = all.Where(r => r.Side == "Received").Sum(r => r.Amount);
			var terms = SearchTerms.Parse(q).ToList();
			var hit = all.Where(r => terms.All(t => r.ChequeNo.Contains(t, StringComparison.OrdinalIgnoreCase) || r.Party.Contains(t, StringComparison.OrdinalIgnoreCase)
				|| (r.Bank?.Contains(t, StringComparison.OrdinalIgnoreCase) ?? false))).ToList();
			const int size = 25;
			page = Math.Max(1, page);
			ViewBag.Q = q; ViewBag.Total = hit.Count; ViewBag.Page = page; ViewBag.PageSize = size;
			return View(hit.Skip((page - 1) * size).Take(size).ToList());
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("pay")]
		public async Task<IActionResult> IssueCheque(IssuedChequeForm form, [FromServices] IIssuedChequeService ic, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, _) = await ic.IssueAsync(co, form, _access.CurrentEmployeeId(), ct);
			if (refusal != null) await IssuedChequeRefusedAsync("issue", refusal, form, fmt);
			else TempData["AccMsg"] = L["The cheque was written and its entry posted"].Value;
			return RedirectToAction(nameof(IssuedCheques));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("pay")]
		public async Task<IActionResult> ClearIssuedCheque(IssuedChequeActionForm form, [FromServices] IIssuedChequeService ic, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await ic.ClearAsync(co, form, _access.CurrentEmployeeId(), ct);
			if (refusal != null) await IssuedChequeRefusedAsync("clear:" + form.Id, refusal, form, fmt);
			else TempData["AccMsg"] = L["The bank's payment of the cheque was posted"].Value;
			return RedirectToAction(nameof(IssuedCheques));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("pay")]
		public async Task<IActionResult> VoidIssuedCheque(IssuedChequeActionForm form, [FromServices] IIssuedChequeService ic, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await ic.VoidAsync(co, form, _access.CurrentEmployeeId(), ct);
			if (refusal != null) await IssuedChequeRefusedAsync("void:" + form.Id, refusal, form, fmt);
			else TempData["AccMsg"] = L["The cheque was voided and its entry reversed"].Value;
			return RedirectToAction(nameof(IssuedCheques));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("manage")]
		public async Task<IActionResult> ChequeSettingsSave(int? issuedPayableAccountId, int? reminderDays, [FromServices] IIssuedChequeService ic, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await ic.SaveSettingsAsync(co, issuedPayableAccountId, reminderDays, _access.CurrentEmployeeId(), ct);
			if (refusal != null) await IssuedChequeRefusedAsync("settings", refusal, new { IssuedPayableAccountId = issuedPayableAccountId, ReminderDays = reminderDays }, fmt);
			else TempData["AccMsg"] = L["The cheque settings were saved"].Value;
			return RedirectToAction(nameof(IssuedCheques));
		}

		/// The daily due-date follow-up, now: provable on the spot instead of waiting for tomorrow's run. Idempotent.
		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("pay")]
		public async Task<IActionResult> RunChequeFollowUp(CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var r = await new ChequeDueFollowUp(_context).RunAsync(co, ct);
			TempData["AccMsg"] = L["Follow-up ran: {0} task(s) created, {1} already tracked", r.TasksCreated, r.AlreadyTracked].Value;
			return RedirectToAction(nameof(ChequesDue));
		}
	}
}
