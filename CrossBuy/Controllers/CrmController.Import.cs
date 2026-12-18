using System.Text.Json;
using CrossBuy.BL;
using CrossBuy.BL.CrmIdentity;
using CrossBuy.BL.CrmImport;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// CRM gaps §7 PHASE 1 item 6 — import and export.
	//
	// THE LEAD IMPORT (the ledger import's three steps): the template; the upload, read in memory and discarded (it is
	// not an attachment, nothing is stored), every row checked and its reasons shown under it; the confirm, the rows
	// sent back and checked again from the start, all or nothing. The page is CRM "read"; reviewing and importing
	// are "edit", the right the New lead button needs. The company is the request's (ResolveCompanyAsync), never a
	// constant, and a file over the size or row cap is refused whole, with the limit in the message.
	//
	// THE EXPORTS the lists lacked (accounts, contacts, tickets) read through the SAME scoped search as each list's
	// Data action, so a file holds exactly the rows the grid would show. Accounts are checked a second time against
	// CrmOwnerScope before the sheet is written; contacts and tickets carry their visibility in the search itself
	// (a contact by its account, a ticket by owner OR unit), which no row-level owner check could restate.
	public partial class CrmController
	{
		public sealed record LeadImportPage(LeadImportReview? Review, string? FileName, string? Payload, bool CanImport, ImportText? Notice);

		private sealed record ImportWire(int r, string?[] c);

		private ICrmLeadImportService LeadImport => _leadImport ??= ActivatorUtilities.CreateInstance<CrmLeadImportService>(HttpContext.RequestServices);
		private ICrmLeadImportService? _leadImport;

		private async Task<IActionResult> LeadImportViewAsync(LeadImportReview? review, string? fileName, IReadOnlyList<ImportCells>? rows, ImportText? notice)
		{
			var payload = rows == null ? null : JsonSerializer.Serialize(rows.Select(x => new ImportWire(x.RowNo, x.Cells)));
			return View("LeadsImport", new LeadImportPage(review, fileName, payload, await _access.CanAsync("edit"), notice));
		}

		[HttpGet] public async Task<IActionResult> LeadsImport()
		{
			var (ok, _, deny) = await ResolveCompanyAsync();
			if (!ok) return deny;
			return await LeadImportViewAsync(null, null, null, null);
		}

		[HttpGet] public async Task<IActionResult> LeadsImportTemplate()
		{
			var (ok, _, deny) = await ResolveCompanyAsync();
			if (!ok) return deny;
			return File(CrmLeadImport.Template(IsAr), ExcelExporter.ContentType, $"leads-import-{DateTime.Today:yyyyMMdd}.xlsx");
		}

		[HttpPost][ValidateAntiForgeryToken][CrmPerm("edit")]
		[RequestSizeLimit(10_000_000)]   // above the cap on purpose: the cap answers with a sentence, not a bare 413
		public async Task<IActionResult> LeadsImportUpload(IFormFile? file, CancellationToken ct)
		{
			var (ok, cid, deny) = await ResolveCompanyAsync();
			if (!ok) return deny;
			if (file is not { Length: > 0 } || !file.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
				return await LeadImportViewAsync(null, null, null, CrmLeadImport.ChooseFile);
			if (file.Length > CrmLeadImport.MaxBytes)
				return await LeadImportViewAsync(null, file.FileName, null, CrmLeadImport.TooBig(file.Length));
			using var ms = new MemoryStream();
			await using (var s = file.OpenReadStream()) await s.CopyToAsync(ms, ct);
			ms.Position = 0;
			var (rows, refusal) = CrmLeadImport.Parse(ms);
			if (rows == null) return await LeadImportViewAsync(null, file.FileName, null, refusal);
			var review = await LeadImport.ReviewAsync(cid, rows, ct);
			return await LeadImportViewAsync(review, file.FileName, rows, review.Refusal);
		}

		[HttpPost][ValidateAntiForgeryToken][CrmPerm("edit")]
		public async Task<IActionResult> LeadsImportApply(string? payload, string? fileName, CancellationToken ct)
		{
			var (ok, cid, deny) = await ResolveCompanyAsync();
			if (!ok) return deny;
			List<ImportCells> rows;
			try
			{
				// one more than the cap is read, so an oversized payload is refused by the service rather than cut short
				rows = (JsonSerializer.Deserialize<List<ImportWire>>(payload ?? "[]") ?? new())
					.Take(CrmLeadImport.MaxRows + 1).Select(w => new ImportCells(w.r, (w.c ?? Array.Empty<string?>()).Take(CrmLeadImport.Columns.Count).ToArray())).ToList();
			}
			catch (JsonException) { rows = new(); }
			var (review, result) = await LeadImport.ApplyAsync(cid, rows, User?.Identity?.Name, ct);
			if (result.Refusal != null) return await LeadImportViewAsync(review, fileName, rows.Count > CrmLeadImport.MaxRows ? null : rows, result.Refusal);
			TempData["CrmMsg"] = IsAr ? $"تم الاستيراد. عدد العملاء المحتملين المضافين: {result.Created}" : $"{result.Created} leads were imported";
			return RedirectToAction(nameof(Leads));
		}

		// ---------------- exports ----------------

		/// WHO EXPORTED WHICH LIST, AND HOW MANY ROWS. Written to Report Studio's run history (ReportRuns), the
		/// platform's existing append-only record of every produced file: no new table, and the line shows in the
		/// exporter's own report history (an administrator sees everyone's). The filters go in the parameters, so
		/// "who took the whole customer list last Thursday" is answerable. Never throws: the history writer swallows
		/// its own failure, because a file the user already holds is not undone by a missing log line.
		private async Task AuditExportAsync(string list, int rows, object filters)
		{
			var sp = HttpContext.RequestServices;
			var bc = await sp.GetRequiredService<CrossBuy.BL.Platform.IBusinessContextAccessor>().TryGetCurrentAsync();
			if (bc == null) return;
			var now = sp.GetRequiredService<CrossBuy.BL.Reporting.IReportClock>().LocalNow;
			await sp.GetRequiredService<CrossBuy.BL.Reporting.IReportHistoryService>().RecordAsync(new CrossBuy.BL.Reporting.ReportRunRecord
			{
				ReportCode = CrmExportCodes.Prefix + list,
				Kind = CrossBuy.Models.Context.Reporting.ReportRunKind.Full,
				Status = CrossBuy.Models.Context.Reporting.ReportRunStatus.Succeeded,
				Format = CrossBuy.BL.Reporting.ReportOutputFormat.Xlsx,
				ParametersJson = JsonSerializer.Serialize(filters),
				RowCount = rows,
				StartedAt = now,
				CorrelationId = bc.CorrelationId,
			}, bc);
		}

		[HttpGet] public async Task<IActionResult> AccountsExport(string? q, int[]? tagIds = null, bool tagMatchAll = false, bool unassigned = false)
		{
			var (okCo, cid, denyCo) = await ResolveCompanyAsync();
			if (!okCo) return denyCo;
			var (found, _) = await _crm.SearchAccountsAsync(cid, q, 1, 100000, tagIds, tagMatchAll, unassigned);
			var rows = CrmOwnerScope.Visible(found, a => a.OwnerEmployeeId, await _access.VisibleOwnerIdsAsync());
			var ar = IsAr;
			var headers = ar ? new[] { "الحساب", "القطاع", "الشريحة", "الهاتف", "جهات الاتصال", "الفرص", "نشط" }
				: new[] { "Account", "Industry", "Segment", "Phone", "Contacts", "Opportunities", "Active" };
			var data = rows.Select(a => (IReadOnlyList<object?>)new object?[] {
				ar ? a.Name : DisplayName.Or(a.NameEn, a.Name), ar ? a.Industry : DisplayName.Or(a.IndustryEn, a.Industry ?? ""), a.Segment, a.Phone,
				a.Contacts, a.Opps, a.IsActive ? (ar ? "نعم" : "Yes") : (ar ? "لا" : "No") });
			await AuditExportAsync("accounts", rows.Count, new { q, tagIds, tagMatchAll, unassigned });
			return File(ExcelExporter.Build(ar ? "الحسابات" : "Accounts", headers, data, ar ? "الحسابات — CrossBuy" : "Accounts — CrossBuy"), ExcelExporter.ContentType, "accounts.xlsx");
		}

		[HttpGet] public async Task<IActionResult> ContactsExport(string? q, string? consent)
		{
			var (ok, cid, deny) = await ResolveCompanyAsync();
			if (!ok) return deny;
			var (rows, _) = await Identity.SearchContactsAsync(cid, await _access.VisibleOwnerIdsAsync(), q, consent, 1, 100000, 100000);
			var ar = IsAr;
			string Consent(ContactRow c, string ch) => c.Consent.TryGetValue(ch, out var s) ? (s.State == "OptIn" ? (ar ? "موافق" : "Opted in") : s.State == "OptOut" ? (ar ? "رافض" : "Opted out") : s.State) : "";
			var headers = ar ? new[] { "الاسم", "المسمى", "الحساب", "الهاتف", "البريد الإلكتروني", "جهة الاتصال الرئيسية", "واتساب", "البريد" }
				: new[] { "Name", "Title", "Account", "Phone", "Email", "Primary contact", "WhatsApp", "Email consent" };
			var data = rows.Select(c => (IReadOnlyList<object?>)new object?[] {
				ar ? c.Name : DisplayName.Or(c.NameEn, c.Name), ar ? c.Title : DisplayName.Or(c.TitleEn, c.Title ?? ""),
				ar ? c.AccountName : DisplayName.Or(c.AccountNameEn, c.AccountName), c.Phone, c.Email,
				c.IsPrimary ? (ar ? "نعم" : "Yes") : "", Consent(c, "WhatsApp"), Consent(c, "Email") });
			await AuditExportAsync("contacts", rows.Count, new { q, consent });
			return File(ExcelExporter.Build(ar ? "جهات الاتصال" : "Contacts", headers, data, ar ? "جهات الاتصال — CrossBuy" : "Contacts — CrossBuy"), ExcelExporter.ContentType, "contacts.xlsx");
		}

		[HttpGet] public async Task<IActionResult> TicketsExport(string? q, string? status, string? priority, bool myUnit = false)
		{
			var (okCo, cid, denyCo) = await ResolveCompanyAsync();
			if (!okCo) return denyCo;
			var (rows, _) = await _crm.SearchTicketsAsync(cid, q, status, priority, 1, 100000, myUnit);
			var units = await _crm.DepartmentNamesAsync(rows.Select(r => r.DepartmentId ?? 0));
			var ar = IsAr;
			var headers = ar ? new[] { "رقم التذكرة", "الموضوع", "الحساب", "الأولوية", "الحالة", "الوحدة", "تاريخ الفتح", "موعد الرد الأول", "موعد الحل", "تاريخ الحل" }
				: new[] { "Ticket No.", "Subject", "Account", "Priority", "Status", "Unit", "Opened", "First response due", "Resolution due", "Resolved" };
			var data = rows.Select(t => (IReadOnlyList<object?>)new object?[] {
				t.Id, ar ? t.Subject : DisplayName.Or(t.SubjectEn, t.Subject), t.AccountName, t.Priority, t.Status,
				t.DepartmentId is int d && units.TryGetValue(d, out var u) ? (ar ? u.NameAr : DisplayName.Or(u.NameEn, u.NameAr)) : null,
				t.CreatedAt, t.FirstResponseDueAt, t.ResolutionDueAt, t.ResolvedAt });
			await AuditExportAsync("tickets", rows.Count, new { q, status, priority, myUnit });
			return File(ExcelExporter.Build(ar ? "التذاكر" : "Tickets", headers, data, ar ? "التذاكر — CrossBuy" : "Tickets — CrossBuy"), ExcelExporter.ContentType, "tickets.xlsx");
		}
	}

	/// The run-history codes of the CRM list exports: crm.export.accounts, .contacts, .tickets, .leads, .opportunities,
	/// .campaigns, .activities.
	public static class CrmExportCodes
	{
		public const string Prefix = "crm.export.";
	}
}
