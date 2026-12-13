using CrossBuy.BL;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ACCOUNTING PHASE 1 (items 3 and 4): recurring journals and auto-reversing accruals.
	// Reading is accounting `read`, as the other screens are; every change and the run are `post`, the
	// permission that posts a journal entry by hand (CreateJournal, ReverseJournal).
	// A refusal that belongs to a field comes back as TempData "RecErr" = "<form>|<field>|<message>" and is
	// shown in red under that field when the form reopens.
	public partial class AccountingController
	{
		private void RecurringRefused(string form, RecurringRefusal r)
			=> TempData["RecErr"] = form + "|" + (r.Field ?? "") + "|" + L[r.Message].Value;

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> RecurringJournals(string? q, int page = 1, [FromServices] IRecurringJournalService rec = null!)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			const int size = 20;
			var today = DateTime.Today;
			var (rows, total) = await rec.ListAsync(co, q, page, size, today);
			ViewBag.Q = q; ViewBag.Page = Math.Max(1, page); ViewBag.PageSize = size; ViewBag.Total = total;
			ViewBag.Reversals = await rec.ReversalsAsync(co, today);
			var (dueT, dueR) = await rec.DueCountAsync(co, today);
			ViewBag.DueTemplates = dueT; ViewBag.DueReversals = dueR;
			return View(rows);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> MakeRecurring(int entryId, RecurringJournalForm form, [FromServices] IRecurringJournalService rec)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var (refusal, _) = await rec.CreateFromEntryAsync(co, entryId, form, _access.CurrentEmployeeId());
			if (refusal != null) { RecurringRefused("make", refusal); return RedirectToAction(nameof(JournalEntry), new { id = entryId }); }
			TempData["AccMsg"] = L["The recurring entry was saved"].Value;
			return RedirectToAction(nameof(RecurringJournals));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> UpdateRecurring(int id, RecurringJournalForm form, [FromServices] IRecurringJournalService rec)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await rec.UpdateAsync(co, id, form, _access.CurrentEmployeeId());
			if (refusal != null) RecurringRefused("edit" + id, refusal);
			else TempData["AccMsg"] = L["The recurring entry was saved"].Value;
			return RedirectToAction(nameof(RecurringJournals));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> DeleteRecurring(int id, [FromServices] IRecurringJournalService rec)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await rec.DeleteAsync(co, id, _access.CurrentEmployeeId());
			TempData[refusal == null ? "AccMsg" : "AccErr"] = refusal == null ? L["The recurring entry was stopped and removed"].Value : L[refusal.Message].Value;
			return RedirectToAction(nameof(RecurringJournals));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> ScheduleReversal(int entryId, DateTime? reverseOn, [FromServices] IRecurringJournalService rec)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (reverseOn == null) { RecurringRefused("reverse", new RecurringRefusal("reverseOn", "The reversal date is required")); return RedirectToAction(nameof(JournalEntry), new { id = entryId }); }
			var refusal = await rec.ScheduleReversalAsync(co, entryId, reverseOn.Value, _access.CurrentEmployeeId());
			if (refusal != null) RecurringRefused("reverse", refusal);
			else TempData["AccMsg"] = L["The automatic reversal was scheduled"].Value;
			return RedirectToAction(nameof(JournalEntry), new { id = entryId });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> CancelReversal(int id, int? entryId, [FromServices] IRecurringJournalService rec)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var refusal = await rec.CancelReversalAsync(co, id, _access.CurrentEmployeeId());
			TempData[refusal == null ? "AccMsg" : "AccErr"] = refusal == null ? L["The automatic reversal was cancelled"].Value : L[refusal.Message].Value;
			return entryId != null ? RedirectToAction(nameof(JournalEntry), new { id = entryId }) : RedirectToAction(nameof(RecurringJournals));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("post")]
		public async Task<IActionResult> RunRecurringDue([FromServices] IRecurringJournalService rec)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var r = await rec.RunDueAsync(co, DateTime.Today, _access.CurrentEmployeeId());
			// The outcome is a report, not a refusal of a field: it is shown as a card on the screen.
			TempData["RecRun"] = System.Text.Json.JsonSerializer.Serialize(new
			{
				r.Posted, r.Drafts, r.Reversed,
				Failures = r.Failures.Select(f => new { f.What, Date = f.Date.ToString("yyyy-MM-dd"), Error = L[f.Error, f.Amount].Value }).ToList(),
			});
			return RedirectToAction(nameof(RecurringJournals));
		}
	}
}
