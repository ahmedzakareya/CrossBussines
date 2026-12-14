using System.Text.Json;
using CrossBuy.BL;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ACCOUNTING PHASE 1 (item 9): bank statement import and matching.
	// Reading is accounting `read`. Importing, matching, undoing a match, closing and removing need `manage` (what the
	// bank reconciliation screen needs); making a journal from a line needs `post` (what the journal screen needs).
	// The upload only REVIEWS: the file is read in memory and discarded; its rows travel back in the confirm form and are
	// checked again on the server. A refusal comes back as TempData "BsErr" = "<form>|<line id>|<field>|<message>" and is
	// shown in red under that field (or under the form) when the page reopens.
	public partial class AccountingController
	{
		public sealed record BankStatementImportPage(int? BankAccountId, BankStatementReview? Review, string? FileName, decimal? Opening, decimal? Closing,
			string? Payload, bool CanAct, string? FileError, BankStatementRefusal? Refusal, List<CrossBuy.Models.Context.Accounting.BankAccount> Banks);

		private sealed record BankStatementWire(string f, decimal? o, decimal? c, string? a, List<LedgerImportWire> rows);

		private void BankStatementRefused(string form, int? lineId, BankStatementRefusal r) =>
			TempData["BsErr"] = form + "|" + (lineId?.ToString() ?? "") + "|" + (r.Field ?? "") + "|" + L[r.Message, r.Args].Value;

		private string NoPermission() => L["You do not have permission to perform this action"].Value;

		private async Task<IActionResult> BankStatementImportViewAsync(int co, int? bankAccountId, BankStatementReview? review, string? fileName, decimal? opening, decimal? closing,
			BankStatementFile? file, string? fileError, BankStatementRefusal? refusal)
		{
			string? payload = file == null ? null : JsonSerializer.Serialize(new BankStatementWire(file.Format, file.Opening, file.Closing, file.Account,
				file.Rows.Select(x => new LedgerImportWire(x.RowNo, x.Cells)).ToList()));
			var banks = (await _banks.GetBankAccountsAsync(co)).Where(b => b.IsActive).ToList();
			return View("BankStatementImport", new BankStatementImportPage(bankAccountId, review, fileName, opening, closing, payload,
				await _access.CanAsync("manage"), fileError, refusal, banks));
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> BankStatements(string? q, int? bankAccountId, int page = 1, [FromServices] IBankStatementService bs = null!, CancellationToken ct = default)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			const int size = 20;
			var (total, rows) = await bs.ListAsync(co, q, bankAccountId, page, size, ct);
			ViewBag.Q = q; ViewBag.BankAccountId = bankAccountId; ViewBag.Page = Math.Max(1, page); ViewBag.PageSize = size; ViewBag.Total = total;
			ViewBag.Banks = await _banks.GetBankAccountsAsync(co);
			ViewBag.CanAct = await _access.CanAsync("manage");
			return View(rows);
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> BankStatementTemplate([FromServices] IBankStatementService bs)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			bool isAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			return File(bs.Template(k => L[k].Value, isAr), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"bank-statement-{DateTime.Today:yyyyMMdd}.xlsx");
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> BankStatementImport(int? bankAccountId)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			return await BankStatementImportViewAsync(co, bankAccountId, null, null, null, null, null, null, null);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("read")]
		[RequestSizeLimit(10_000_000)]
		public async Task<IActionResult> BankStatementUpload(int? bankAccountId, IFormFile? file, decimal? opening, decimal? closing, [FromServices] IBankStatementService bs, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (!await _access.CanAsync("manage")) { TempData["AccErr"] = NoPermission(); return RedirectToAction(nameof(BankStatements)); }
			if (file is not { Length: > 0 } || !BankStatementService.Extensions.Contains(Path.GetExtension(file.FileName).ToLowerInvariant()))
				return await BankStatementImportViewAsync(co, bankAccountId, null, null, opening, closing, null, BankStatementService.MsgWrongType, null);
			using var ms = new MemoryStream();
			await file.CopyToAsync(ms, ct);
			var parsed = BankStatementService.ReadFile(ms.ToArray(), file.FileName);
			if (parsed == null)
				return await BankStatementImportViewAsync(co, bankAccountId, null, null, opening, closing, null, BankStatementService.MsgUnreadable, null);
			var review = await bs.ReviewAsync(co, bankAccountId, parsed, opening, closing, ct);
			return await BankStatementImportViewAsync(co, bankAccountId, review, file.FileName, opening, closing, parsed, null, null);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("read")]
		public async Task<IActionResult> BankStatementApply(int? bankAccountId, string? payload, string? fileName, decimal? opening, decimal? closing, int days,
			[FromServices] IBankStatementService bs, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (!await _access.CanAsync("manage")) { TempData["AccErr"] = NoPermission(); return RedirectToAction(nameof(BankStatements)); }
			BankStatementFile? file = null;
			try
			{
				if (JsonSerializer.Deserialize<BankStatementWire>(payload ?? "") is BankStatementWire w)
					file = new BankStatementFile
					{
						Format = w.f is CrossBuy.Models.Context.Accounting.BankStatementFormats.Csv or CrossBuy.Models.Context.Accounting.BankStatementFormats.Mt940
							? w.f : CrossBuy.Models.Context.Accounting.BankStatementFormats.Excel,
						Opening = w.o, Closing = w.c, Account = w.a,
						Rows = (w.rows ?? new()).Take(LedgerImportService.MaxRows).Select(x => new LedgerImportCells(x.r, x.c ?? Array.Empty<string?>())).ToList(),
					};
			}
			catch (JsonException) { }
			if (file == null || file.Rows.Count == 0)
				return await BankStatementImportViewAsync(co, bankAccountId, null, null, opening, closing, null, LedgerImportService.MsgNothingToImport, null);

			var (review, result) = await bs.ImportAsync(co, bankAccountId, file, fileName ?? "statement", opening, closing, days, _access.CurrentEmployeeId(), ct);
			if (result.Refusal != null)
				return await BankStatementImportViewAsync(co, bankAccountId, review, fileName, opening, closing, file, null, result.Refusal);
			TempData["AccMsg"] = L["The statement was imported: {0} lines, {1} matched automatically", result.Imported, result.AutoMatched].Value;
			return RedirectToAction(nameof(BankStatement), new { id = result.StatementId });
		}

		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> BankStatement(int id, [FromServices] IBankStatementService bs, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var page = await bs.GetAsync(co, id, ct);
			if (page == null) return NotFound();
			ViewBag.CanAct = await _access.CanAsync("manage");
			ViewBag.CanPost = await _access.CanAsync("post");
			ViewBag.Accounts = await _coa.GetFlatAsync(co, postableOnly: true);
			var ccs = await _context.CostCenters.AsNoTracking().Where(c => c.CompanyID == co && c.IsActive).OrderBy(c => c.Code)
				.Select(c => new { c.ID, c.Code, c.Name, c.NameEn }).ToListAsync(ct);
			ViewBag.CostCentres = ccs.Select(c => (Id: c.ID, Code: c.Code, Name: c.Name, NameEn: c.NameEn)).ToList();
			return View(page);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("read")]
		public async Task<IActionResult> BankStatementAutoMatch(int id, int days, [FromServices] IBankStatementService bs, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (!await _access.CanAsync("manage")) { BankStatementRefused("auto", null, new(null, "You do not have permission to perform this action")); return RedirectToAction(nameof(BankStatement), new { id }); }
			var (refusal, n) = await bs.AutoMatchAsync(co, id, days, _access.CurrentEmployeeId(), ct);
			if (refusal != null) BankStatementRefused("auto", null, refusal);
			else TempData["AccMsg"] = L["{0} lines were matched automatically", n].Value;
			return RedirectToAction(nameof(BankStatement), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("read")]
		public async Task<IActionResult> BankStatementMatch(int id, int lineId, int? ledgerLineId, [FromServices] IBankStatementService bs, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (!await _access.CanAsync("manage")) { BankStatementRefused("match", lineId, new(null, "You do not have permission to perform this action")); return RedirectToAction(nameof(BankStatement), new { id }); }
			var refusal = await bs.MatchAsync(co, lineId, ledgerLineId, _access.CurrentEmployeeId(), ct);
			if (refusal != null) BankStatementRefused("match", lineId, refusal);
			else TempData["AccMsg"] = L["The line was matched"].Value;
			return RedirectToAction(nameof(BankStatement), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("read")]
		public async Task<IActionResult> BankStatementUnmatch(int id, int lineId, [FromServices] IBankStatementService bs, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (!await _access.CanAsync("manage")) { BankStatementRefused("unmatch", lineId, new(null, "You do not have permission to perform this action")); return RedirectToAction(nameof(BankStatement), new { id }); }
			var refusal = await bs.UnmatchAsync(co, lineId, ct);
			if (refusal != null) BankStatementRefused("unmatch", lineId, refusal);
			else TempData["AccMsg"] = L["The match was undone"].Value;
			return RedirectToAction(nameof(BankStatement), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("read")]
		public async Task<IActionResult> BankStatementJournal(int id, int lineId, int? accountId, int? costCentreId, string? description, [FromServices] IBankStatementService bs, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (!await _access.CanAsync("post")) { BankStatementRefused("journal", lineId, new(null, "You do not have permission to perform this action")); return RedirectToAction(nameof(BankStatement), new { id }); }
			var r = await bs.JournalAsync(co, lineId, accountId, costCentreId, description, _access.CurrentEmployeeId(), ct);
			if (r.Refusal != null) BankStatementRefused("journal", lineId, r.Refusal);
			else TempData["AccMsg"] = r.Posted ? L["The journal was posted and the line is matched"].Value
				: L["The journal was saved as a draft because it exceeds the approval threshold; the line will be matched once it is posted"].Value;
			return RedirectToAction(nameof(BankStatement), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("read")]
		public async Task<IActionResult> BankStatementClose(int id, decimal? closingBalance, [FromServices] IBankStatementService bs, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (!await _access.CanAsync("manage")) { BankStatementRefused("close", null, new(null, "You do not have permission to perform this action")); return RedirectToAction(nameof(BankStatement), new { id }); }
			var r = await bs.CloseAsync(co, id, closingBalance, _access.CurrentEmployeeId(), ct);
			if (r.Refusal != null) { BankStatementRefused("close", null, r.Refusal); return RedirectToAction(nameof(BankStatement), new { id }); }
			TempData["AccMsg"] = r.Difference == 0 ? L["The statement was closed and the bank account is reconciled"].Value
				: L["The statement was closed; the reconciliation shows a difference of {0}", r.Difference.ToString("#,##0.###", System.Globalization.CultureInfo.InvariantCulture)].Value;
			return RedirectToAction(nameof(BankStatement), new { id });
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("read")]
		public async Task<IActionResult> BankStatementRemove(int id, [FromServices] IBankStatementService bs, CancellationToken ct)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			if (!await _access.CanAsync("manage")) { BankStatementRefused("remove", null, new(null, "You do not have permission to perform this action")); return RedirectToAction(nameof(BankStatement), new { id }); }
			var refusal = await bs.RemoveAsync(co, id, ct);
			if (refusal != null) { BankStatementRefused("remove", null, refusal); return RedirectToAction(nameof(BankStatement), new { id }); }
			TempData["AccMsg"] = L["The statement was removed"].Value;
			return RedirectToAction(nameof(BankStatements));
		}
	}
}
