using CrossBuy.BL;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// ACCOUNTING-GAPS-BRIEF item 20: Settings › Account mapping. Reading is accounting `read`; mapping a role is `manage`,
	// like the other accounting settings. Every remap lands in the change log (PostingRule is an audited type).
	public partial class AccountingController
	{
		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> AccountMap()
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			ViewBag.Accounts = await _coa.GetFlatAsync(co);
			ViewBag.CashAccountIds = await CashAccounts.IdsAsync(_context, co);   // kept off the roles marked NoCash
			return View(await new BL.AccountMap(_context).RowsAsync(co));
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		[AccPerm("manage")]
		public async Task<IActionResult> SaveAccountMap(string role, int? accountId)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var r = AccountRoles.Parse(role);
			if (r == null) return RedirectToAction(nameof(AccountMap));
			if (accountId is <= 0) accountId = null;
			var refusal = await new BL.AccountMap(_context).SaveAsync(co, r.Value, accountId, _access.CurrentEmployeeId());
			if (refusal != null)
			{
				// shown in red under that role's picker
				// the minus stays in front on an Arabic page (MoneyFormat.Signed)
				var args = refusal.Args.Select(a => a is decimal d ? CrossBuy.BL.MoneyFormat.Signed(d, "#,##0.###") : a).ToArray();
				TempData["AmErr"] = AccountRoles.Key(r.Value) + "|" + L[refusal.Text, args].Value;
				return RedirectToAction(nameof(AccountMap));
			}
			TempData["AccMsg"] = L["The account mapping was saved"].Value;
			return RedirectToAction(nameof(AccountMap));
		}
	}
}
