using CrossBuy.Models;
using CrossBuy.Models.Context.Crm;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// CRM — linking a prospect account to an EXISTING financial customer by hand. Until now the only link was the
	// automatic one on the first won deal, which always CREATES a customer: an account for a company that is
	// already a customer in accounting ended up with a second, duplicate customer. One account ↔ one customer:
	// the picker offers only active customers of this company that no other account holds, and the POST re-checks
	// all of it (company, active, not taken, account still unlinked) because the picker is only a convenience.
	public partial class CrmController
	{
		/// select2 source for the link picker: this company's active customers not linked to any CRM account.
		[HttpGet] public async Task<IActionResult> LinkableCustomers(string? term)
		{
			var (okCo, cid, denyCo) = await ResolveCompanyAsync();
			if (!okCo) return denyCo;
			var t = (term ?? "").Trim();
			var taken = _context.CrmAccounts.Where(a => a.CompanyID == cid && a.CustomerId != null).Select(a => a.CustomerId!.Value);
			var q = _context.Customers.AsNoTracking().Where(c => c.CompanyID == cid && c.IsActive && !taken.Contains(c.ID));
			if (t.Length > 0) q = q.Where(c => c.Name.Contains(t) || (c.NameEn != null && c.NameEn.Contains(t)) || (c.Phone != null && c.Phone.Contains(t)) || (c.Email != null && c.Email.Contains(t)));
			var isAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var rows = await q.OrderBy(c => c.Name).Take(20).Select(c => new { c.ID, c.Name, c.NameEn, c.Phone }).ToListAsync();
			return Json(new { results = rows.Select(c => new {
				id = c.ID,
				text = (!isAr && !string.IsNullOrWhiteSpace(c.NameEn) ? c.NameEn : c.Name) + (string.IsNullOrWhiteSpace(c.Phone) ? "" : " — " + c.Phone) }) });
		}

		/// Link the account to the chosen customer. A refusal that belongs to the picker comes back under it (TempData).
		[HttpPost][ValidateAntiForgeryToken][CrossBuy.Models.CrmPerm("edit")]
		public async Task<IActionResult> LinkAccountCustomer(int accountId, int? customerId)
		{
			var (okCo, cid, denyCo) = await ResolveCompanyAsync();
			if (!okCo) return denyCo;
			// read through the service first: it applies the caller's record visibility, the raw set does not
			if (await _crm.GetAccountAsync(cid, accountId) == null) return NotFound();
			var isAr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			var error = await LinkRefusalAsync(cid, accountId, customerId, isAr);
			if (error != null)
			{
				TempData["CrmLinkError"] = error;
				return RedirectToAction(nameof(AccountEditor), new { id = accountId });
			}
			var acct = await _context.CrmAccounts.FirstAsync(a => a.CompanyID == cid && a.ID == accountId);
			var cust = await _context.Customers.AsNoTracking().Where(c => c.CompanyID == cid && c.ID == customerId!.Value).Select(c => new { c.Name, c.NameEn }).FirstAsync();
			acct.CustomerId = customerId!.Value;
			_context.Activities.Add(new Activity
			{
				CompanyID = cid, Type = "System", Done = true,
				// \u2068…\u2069 isolate the name: an Arabic name inside the English line (or a Latin one inside the Arabic)
				// must not drag the quote marks and "(#id)" into its own direction.
				Subject = "رُبط الحساب بالعميل المالي «\u2068" + cust.Name + "\u2069» (#" + customerId + ")",
				SubjectEn = "Account linked to the financial customer “\u2068" + (cust.NameEn ?? cust.Name) + "\u2069” (#" + customerId + ")",
				EntityType = "Account", EntityId = accountId,
				OwnerEmployeeId = _access.CurrentEmployeeId(), CreatedBy = User?.Identity?.Name, CreatedAt = DateTime.UtcNow,
			});
			await _context.SaveChangesAsync();
			this.ToastResult(true, isAr ? "تم ربط الحساب بالعميل المالي" : "The account is linked to the financial customer");
			return RedirectToAction(nameof(AccountEditor), new { id = accountId });
		}

		private async Task<string?> LinkRefusalAsync(int cid, int accountId, int? customerId, bool isAr)
		{
			if (customerId is not int c || c <= 0) return isAr ? "اختر العميل المالي." : "Choose the financial customer.";
			var linked = await _context.CrmAccounts.AsNoTracking().Where(a => a.CompanyID == cid && a.ID == accountId).Select(a => a.CustomerId).FirstAsync();
			if (linked != null) return isAr ? "هذا الحساب مرتبط بعميل مالي بالفعل." : "This account is already linked to a financial customer.";
			if (!await _context.Customers.AsNoTracking().AnyAsync(x => x.CompanyID == cid && x.ID == c && x.IsActive))
				return isAr ? "العميل المختار غير موجود أو غير نشط." : "The chosen customer does not exist or is inactive.";
			if (await _context.CrmAccounts.AsNoTracking().AnyAsync(a => a.CompanyID == cid && a.CustomerId == c && a.ID != accountId))
				return isAr ? "هذا العميل مرتبط بحساب آخر في إدارة العملاء." : "This customer is already linked to another CRM account.";
			return null;
		}
	}
}
