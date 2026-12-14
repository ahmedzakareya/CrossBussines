using System.Text.Json;
using CrossBuy.BL;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ACCOUNTING PHASE 1 (item 14): payment reminders by aging stage.
	// Reading (the proposal, a letter's preview, the log, the holds, the levels) is accounting `read`. Sending reminders and
	// holding or releasing a customer are `post`, the permission of the sales invoice being chased. The levels and the
	// settings (including automatic sending) are `manage`. A refusal that belongs to a field comes back as TempData
	// "DnErr" = "<form>|<field>|<message>" (form: send | level | settings | hold | lift | retry | seed) and is shown in red
	// under that field, with what was typed (TempData "DnForm"); one with no field is shown in one place on its page.
	public partial class AccountingController
	{
		private async Task DunningRefusedAsync(string form, DunningRefusal r, object? typed, MoneyFormat fmt)
		{
			await fmt.LoadAsync();
			// every value is isolated (U+2066 ... U+2069), so a number or a name keeps its own order inside an Arabic sentence
			var args = r.Args.Select(a => (object)("⁦" + (a is decimal d ? d.ToString(fmt.N) : Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture)) + "⁩")).ToArray();
			TempData["DnErr"] = form + "|" + (r.Field ?? "") + "|" + L[r.Message, args].Value;
			if (typed != null) TempData["DnForm"] = JsonSerializer.Serialize(typed);
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> Dunning(string? q, string? decision, int page = 1, [FromServices] IDunningService dn = null!, CancellationToken ct = default)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			const int size = 25;
			var all = await dn.ProposeAsync(co, DateTime.Today, ct);
			var term = (q ?? "").Trim();
			IEnumerable<DunningCandidate> shown = all;
			if (term.Length > 0) shown = shown.Where(c => c.Name.Contains(term, StringComparison.OrdinalIgnoreCase) || (c.Email ?? "").Contains(term, StringComparison.OrdinalIgnoreCase));
			if (!string.IsNullOrEmpty(decision)) shown = shown.Where(c => c.Decision == decision);
			var list = shown.ToList();
			var p = Math.Max(1, page);
			ViewBag.Q = q; ViewBag.Decision = decision; ViewBag.Page = p; ViewBag.PageSize = size; ViewBag.Total = list.Count;
			ViewBag.DueCount = all.Count(c => c.Decision == DunningService.Decisions.Due);
			ViewBag.DueTotal = all.Where(c => c.Decision == DunningService.Decisions.Due).Sum(c => c.OverdueTotal);
			ViewBag.Settings = await dn.SettingsAsync(co, ct);
			ViewBag.HasLevels = (await dn.LevelsAsync(co, ct)).Any(l => l.IsActive);
			ViewBag.SmsConfigured = dn.SmsConfigured;
			ViewBag.CanPost = await _access.CanAsync("post");
			ViewBag.CanManage = await _access.CanAsync("manage");
			return View(list.Skip((p - 1) * size).Take(size).ToList());
		}

		/// The reminder this customer would get today, exactly as it would be written (shown in a sandboxed frame).
		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> DunningPreview(int customerId, [FromServices] IDunningService dn, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, letter) = await dn.PreviewAsync(co, customerId, DateTime.Today, ct);
			if (refusal != null) { await fmt.LoadAsync(); return Json(new { ok = false, error = L[refusal.Message].Value }); }
			return Json(new { ok = true, subject = letter!.Subject, html = letter.Html, sms = letter.Sms });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> SendDunning(int[]? customerIds, string? q, string? decision, [FromServices] IDunningService dn, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, s) = await dn.SendAsync(co, customerIds, DateTime.Today, _access.CurrentEmployeeId(), ct);
			if (refusal != null) await DunningRefusedAsync("send", refusal, null, fmt);
			else TempData["AccMsg"] = L["Reminders written to {0} customers: {1} emails to the outbox, {2} text messages sent, {3} failed, {4} skipped",
				s!.Customers, s.Emails, s.Texts, s.Failed, s.Skipped].Value;
			return RedirectToAction(nameof(Dunning), new { q, decision });
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> DunningLog(string? q, string? channel, string? status, int page = 1, [FromServices] IDunningService dn = null!, CancellationToken ct = default)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			const int size = 25;
			var (rows, total) = await dn.LettersAsync(co, q, channel, status, page, size, ct);
			ViewBag.Q = q; ViewBag.Channel = channel; ViewBag.Status = status; ViewBag.Page = Math.Max(1, page); ViewBag.PageSize = size; ViewBag.Total = total;
			var people = rows.Where(r => r.SentBy != null).Select(r => r.SentBy!.Value).Distinct().ToList();
			ViewBag.People = _context.Employee.Where(e => people.Contains(e.ID)).Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToList()
				.ToDictionary(e => e.ID, e => EmployeeNames.Arabic ? e.FullName : DisplayName.Or(e.FullNameEn, e.FullName));
			ViewBag.SmsConfigured = dn.SmsConfigured;
			ViewBag.CanPost = await _access.CanAsync("post");
			return View(rows);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> RetryDunningTexts([FromServices] IDunningService dn, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, sent) = await dn.RetryTextsAsync(co, _access.CurrentEmployeeId(), ct);
			if (refusal != null) await DunningRefusedAsync("retry", refusal, null, fmt);
			else TempData["AccMsg"] = L["{0} waiting text messages were sent", sent].Value;
			return RedirectToAction(nameof(DunningLog));
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> DunningLevels([FromServices] IDunningService dn, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Settings = await dn.SettingsAsync(co, ct);
			ViewBag.SmsConfigured = dn.SmsConfigured;
			ViewBag.CanManage = await _access.CanAsync("manage");
			return View(await dn.LevelsAsync(co, ct));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("manage")]
		public async Task<IActionResult> SaveDunningLevel(DunningLevelForm form, [FromServices] IDunningService dn, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await dn.SaveLevelAsync(co, form, _access.CurrentEmployeeId(), ct);
			if (refusal != null) await DunningRefusedAsync("level", refusal, form, fmt);
			else TempData["AccMsg"] = L["The reminder level was saved"].Value;
			return RedirectToAction(nameof(DunningLevels));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("manage")]
		public async Task<IActionResult> SetDunningLevelActive(int id, bool active, [FromServices] IDunningService dn, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await dn.SetLevelActiveAsync(co, id, active, _access.CurrentEmployeeId(), ct);
			if (refusal != null) await DunningRefusedAsync("level", refusal with { Field = null }, null, fmt);
			else TempData["AccMsg"] = (active ? L["The reminder level is active again"] : L["The reminder level was stopped: no customer gets it from now on"]).Value;
			return RedirectToAction(nameof(DunningLevels));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("manage")]
		public async Task<IActionResult> SeedDunningLevels([FromServices] IDunningService dn, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await dn.SeedLevelsAsync(co, _access.CurrentEmployeeId(), ct);
			if (refusal != null) await DunningRefusedAsync("seed", refusal, null, fmt);
			else TempData["AccMsg"] = L["The three suggested reminder levels were created: review their texts before sending"].Value;
			return RedirectToAction(nameof(DunningLevels));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("manage")]
		public async Task<IActionResult> SaveDunningSettings(DunningSettingsForm form, [FromServices] IDunningService dn, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await dn.SaveSettingsAsync(co, form, _access.CurrentEmployeeId(), ct);
			if (refusal != null) await DunningRefusedAsync("settings", refusal, form, fmt);
			else TempData["AccMsg"] = L["The reminder settings were saved"].Value;
			return RedirectToAction(nameof(DunningLevels));
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> DunningHolds(string? q, int page = 1, [FromServices] IDunningService dn = null!, CancellationToken ct = default)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			const int size = 25;
			var (rows, total) = await dn.HoldsAsync(co, q, DateTime.Today, page, size, ct);
			ViewBag.Q = q; ViewBag.Page = Math.Max(1, page); ViewBag.PageSize = size; ViewBag.Total = total;
			var people = rows.Select(r => r.CreatedBy).Distinct().ToList();
			ViewBag.People = _context.Employee.Where(e => people.Contains(e.ID)).Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToList()
				.ToDictionary(e => e.ID, e => EmployeeNames.Arabic ? e.FullName : DisplayName.Or(e.FullNameEn, e.FullName));
			ViewBag.Customers = _context.Customers.Where(c => c.CompanyID == co).OrderBy(c => c.Name).Select(c => new { c.ID, c.Name, c.NameEn }).ToList()
				.Select(c => (c.ID, EmployeeNames.Arabic ? c.Name : DisplayName.Or(c.NameEn, c.Name))).ToList();
			ViewBag.Today = DateTime.Today;
			ViewBag.CanPost = await _access.CanAsync("post");
			return View(rows);
		}

		public sealed record DunningHoldTyped(int? CustomerId, string? Reason, string? Until);

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> SaveDunningHold(int? customerId, string? reason, DateTime? until, string? q, [FromServices] IDunningService dn, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await dn.SaveHoldAsync(co, customerId, reason, until, DateTime.Today, _access.CurrentEmployeeId(), ct);
			if (refusal != null) await DunningRefusedAsync("hold", refusal, new DunningHoldTyped(customerId, reason, until?.ToString("yyyy-MM-dd")), fmt);
			else TempData["AccMsg"] = L["Reminders to this customer are held"].Value;
			return RedirectToAction(nameof(DunningHolds), new { q });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> LiftDunningHold(int id, string? q, [FromServices] IDunningService dn, [FromServices] MoneyFormat fmt, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await dn.LiftHoldAsync(co, id, DateTime.Today, _access.CurrentEmployeeId(), ct);
			if (refusal != null) await DunningRefusedAsync("lift", refusal, null, fmt);
			else TempData["AccMsg"] = L["The hold was lifted: reminders resume from the next run"].Value;
			return RedirectToAction(nameof(DunningHolds), new { q });
		}
	}
}
