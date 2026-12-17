using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.CrmImport
{
	public sealed record LeadImportResult(ImportText? Refusal, int Created);

	public interface ICrmLeadImportService
	{
		Task<LeadImportReview> ReviewAsync(int cid, IReadOnlyList<ImportCells> rows, CancellationToken ct = default);
		Task<(LeadImportReview Review, LeadImportResult Result)> ApplyAsync(int cid, IReadOnlyList<ImportCells> rows, string? userId, CancellationToken ct = default);
	}

	/// <summary>
	/// CRM gaps §7 PHASE 1 item 6 — the lead import's reads and its write. The checks are CrmLeadImport's (pure); this
	/// class gathers what is on file and writes through the ONE lead writer, ICrmService.SaveLeadAsync, so an imported
	/// lead gets the same score, event and timeline as a typed one. The automation rules pick new leads up in the
	/// worker's sweep (LeadCreated by CreatedAt), under their loop and storm guards, as they do for every other door.
	/// </summary>
	public sealed class CrmLeadImportService : ICrmLeadImportService
	{
		private readonly CrossDbContext _db;
		private readonly ICrmService _crm;
		private readonly ICrmAccessService _access;

		public CrmLeadImportService(CrossDbContext db, ICrmService crm, ICrmAccessService access) { _db = db; _crm = crm; _access = access; }

		/// Every lead, contact and account of the company with a phone or an e-mail: duplicates are found company-wide,
		/// so a rep cannot import a colleague's customer a second time. Visible says whether the importer may see the
		/// record; a hidden one is named to nobody.
		public async Task<List<ImportExisting>> ExistingAsync(int cid, CancellationToken ct = default)
		{
			var scope = await _access.VisibleOwnerIdsAsync();
			var list = new List<ImportExisting>();
			var leads = await _db.Leads.AsNoTracking().Where(l => l.CompanyID == cid && (l.Phone != null || l.Email != null))
				.Select(l => new { l.ID, l.Name, l.OwnerEmployeeId, l.Phone, l.Email }).ToListAsync(ct);
			list.AddRange(leads.Select(l => new ImportExisting("Lead", l.ID, l.Name, CrmOwnerScope.Sees(scope, l.OwnerEmployeeId), l.Phone, l.Email)));
			var accounts = await _db.CrmAccounts.AsNoTracking().Where(a => a.CompanyID == cid)
				.Select(a => new { a.ID, a.Name, a.OwnerEmployeeId, a.Phone, a.Email }).ToListAsync(ct);
			var accountSeen = accounts.ToDictionary(a => a.ID, a => CrmOwnerScope.Sees(scope, a.OwnerEmployeeId));
			list.AddRange(accounts.Where(a => a.Phone != null || a.Email != null).Select(a => new ImportExisting("Account", a.ID, a.Name, accountSeen[a.ID], a.Phone, a.Email)));
			// a contact is visible when its account is (the contact grid's rule)
			var contacts = await _db.CrmContacts.AsNoTracking().Where(c => c.CompanyID == cid && (c.Phone != null || c.Email != null))
				.Select(c => new { c.ID, c.Name, c.AccountId, c.Phone, c.Email }).ToListAsync(ct);
			list.AddRange(contacts.Select(c => new ImportExisting("Contact", c.ID, c.Name, accountSeen.TryGetValue(c.AccountId, out var v) && v, c.Phone, c.Email)));
			return list;
		}

		public async Task<LeadImportReview> ReviewAsync(int cid, IReadOnlyList<ImportCells> rows, CancellationToken ct = default)
		{
			if (rows.Count == 0) return new LeadImportReview { Refusal = CrmLeadImport.NoRows };
			if (rows.Count > CrmLeadImport.MaxRows) return new LeadImportReview { Refusal = CrmLeadImport.TooManyRows(rows.Count) };
			return new LeadImportReview { Rows = CrmLeadImport.Check(rows, await ExistingAsync(cid, ct)) };
		}

		/// Checked again from the start (the rows came back from a browser); one failing row and nothing is written.
		/// All rows go in one transaction: SaveLeadAsync joins it, so a failure on row 900 takes rows 1..899 back too.
		public async Task<(LeadImportReview Review, LeadImportResult Result)> ApplyAsync(int cid, IReadOnlyList<ImportCells> rows, string? userId, CancellationToken ct = default)
		{
			var review = await ReviewAsync(cid, rows, ct);
			if (review.Refusal != null) return (review, new LeadImportResult(review.Refusal, 0));
			if (!review.CanApply) return (review, new LeadImportResult(CrmLeadImport.RowsChanged, 0));
			if (_access.CurrentEmployeeId() is not int me) return (review, new LeadImportResult(CrmLeadImport.NoEmployee, 0));

			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			var created = 0;
			foreach (var r in review.Rows)
			{
				var (ok, err) = await _crm.SaveLeadAsync(cid, CrmLeadImport.ToLead(r, me), userId);
				if (!ok)
				{
					await tx.RollbackAsync();   // the owner clears the tracker too (ScopedTx)
					return (review, new LeadImportResult(new ImportText($"تعذّر حفظ الصف {r.RowNo}: {err}", $"Row {r.RowNo} could not be saved: {err}"), 0));
				}
				created++;
			}
			await tx.CommitAsync();
			return (review, new LeadImportResult(null, created));
		}
	}
}
