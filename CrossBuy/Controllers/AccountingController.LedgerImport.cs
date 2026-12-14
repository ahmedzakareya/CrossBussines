using System.Text.Json;
using CrossBuy.BL;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ACCOUNTING PHASE 1 (item 5): Excel import of the chart of accounts, the opening balances and journals.
	// The page and the templates are accounting `read`. Reviewing and importing need what the screen they replace needs:
	// `manage` for accounts and opening balances (the chart-of-accounts and opening-balance screens), `post` for journals
	// (the manual journal screen). The upload only REVIEWS: the workbook is read in memory and discarded (it is not an
	// attachment); the rows travel back in the confirm form and are checked again on the server before anything is written.
	public partial class AccountingController
	{
		public sealed record LedgerImportPage(string Kind, LedgerImportReview? Review, string? FileName, DateTime? Cutoff, bool Post,
			string? Payload, bool CanAct, DateTime? FixedCutoff, string? FileError, LedgerImportIssue? Refusal);

		private sealed record LedgerImportWire(int r, string?[] c);

		private Task<bool> CanImportAsync(string kind) => _access.CanAsync(kind == LedgerImportKinds.Journals ? "post" : "manage");

		private async Task<IActionResult> LedgerImportViewAsync(int co, string kind, LedgerImportReview? review, string? fileName, DateTime? cutoff, bool post,
			IReadOnlyList<LedgerImportCells>? rows, string? fileError, LedgerImportIssue? refusal)
		{
			var control = await _context.OpeningBalanceControls.AsNoTracking().Where(c => c.CompanyID == co).Select(c => c.CutoffDate).FirstOrDefaultAsync();
			string? payload = rows == null ? null : JsonSerializer.Serialize(rows.Select(x => new LedgerImportWire(x.RowNo, x.Cells)));
			return View("LedgerImport", new LedgerImportPage(kind, review, fileName, cutoff ?? control, post, payload, await CanImportAsync(kind), control, fileError, refusal));
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> LedgerImport(string? kind)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			return await LedgerImportViewAsync(co, LedgerImportKinds.Norm(kind), null, null, null, false, null, null, null);
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> LedgerImportTemplate(string? kind, [FromServices] ILedgerImportService imp, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			kind = LedgerImportKinds.Norm(kind);
			bool isAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var bytes = await imp.TemplateAsync(co, kind, k => L[k].Value, isAr, ct);
			return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"import-{kind}-{DateTime.Today:yyyyMMdd}.xlsx");
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("read")]
		[RequestSizeLimit(10_000_000)]
		public async Task<IActionResult> LedgerImportUpload(string? kind, IFormFile? file, DateTime? cutoff, bool post, [FromServices] ILedgerImportService imp, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			kind = LedgerImportKinds.Norm(kind);
			if (!await CanImportAsync(kind)) { TempData["AccErr"] = L["You do not have permission to perform this action"].Value; return RedirectToAction(nameof(LedgerImport), new { kind }); }
			if (file is not { Length: > 0 } || !file.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
				return await LedgerImportViewAsync(co, kind, null, null, cutoff, post, null, "Choose an Excel file (.xlsx)", null);
			await using var s = file.OpenReadStream();
			using var ms = new MemoryStream();
			await s.CopyToAsync(ms, ct); ms.Position = 0;
			var rows = LedgerImportService.Parse(ms, kind);
			if (rows == null)
				return await LedgerImportViewAsync(co, kind, null, null, cutoff, post, null, "The file could not be read: use the template downloaded from this screen", null);
			if (rows.Count == 0)
				return await LedgerImportViewAsync(co, kind, null, file.FileName, cutoff, post, null, LedgerImportService.MsgNothingToImport, null);
			var review = await imp.ReviewAsync(co, kind, rows, cutoff, ct);
			return await LedgerImportViewAsync(co, kind, review, file.FileName, cutoff, post, rows, null, null);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("read")]
		public async Task<IActionResult> LedgerImportApply(string? kind, string? payload, string? fileName, DateTime? cutoff, bool post, [FromServices] ILedgerImportService imp, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			kind = LedgerImportKinds.Norm(kind);
			if (!await CanImportAsync(kind)) { TempData["AccErr"] = L["You do not have permission to perform this action"].Value; return RedirectToAction(nameof(LedgerImport), new { kind }); }
			List<LedgerImportCells> rows;
			try
			{
				rows = (JsonSerializer.Deserialize<List<LedgerImportWire>>(payload ?? "[]") ?? new())
					.Take(LedgerImportService.MaxRows).Select(w => new LedgerImportCells(w.r, w.c ?? Array.Empty<string?>())).ToList();
			}
			catch (JsonException) { rows = new(); }
			if (rows.Count == 0)
				return await LedgerImportViewAsync(co, kind, null, null, cutoff, post, null, LedgerImportService.MsgNothingToImport, null);

			var (review, result) = await imp.ApplyAsync(co, kind, rows, cutoff, post, _access.CurrentEmployeeId(), ct);
			if (result.Refusal != null)
				return await LedgerImportViewAsync(co, kind, review, fileName, cutoff, post, rows, null, result.Refusal);

			switch (kind)
			{
				case LedgerImportKinds.Accounts:
					TempData["AccMsg"] = L["{0} accounts were added to the chart of accounts", result.Created].Value;
					return RedirectToAction(nameof(ChartOfAccounts));
				case LedgerImportKinds.Opening:
					TempData["AccMsg"] = L["The opening balances of {0} accounts were posted in one entry", result.Created].Value;
					return result.FirstEntryId is int je ? RedirectToAction(nameof(JournalEntry), new { id = je }) : RedirectToAction(nameof(Journals));
				default:
					TempData["AccMsg"] = result.Drafts > 0 && post
						? L["{0} entries imported: {1} posted, {2} saved as drafts because they exceed the approval threshold", result.Created, result.Posted, result.Drafts].Value
						: post ? L["{0} entries imported and posted", result.Created].Value
						: L["{0} entries imported as drafts", result.Created].Value;
					return RedirectToAction(nameof(Journals));
			}
		}
	}
}
