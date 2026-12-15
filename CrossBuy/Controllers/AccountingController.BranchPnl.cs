using CrossBuy.BL;
using CrossBuy.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.Controllers
{
	// ACCOUNTING-GAPS-BRIEF item 17: Reports › Income statement by branch. Reading is accounting `read`, like the income
	// statement. Printing goes through Report Studio (Accounting.IncomeStatementByBranch), never from this view.
	public partial class AccountingController
	{
		[SessionValidation][HttpGet]
		[AccPerm("read")]
		public async Task<IActionResult> IncomeStatementByBranch(DateTime? from, DateTime? to)
		{
			var co = await CompanyIdAsync();
			if (co == 0) return CompanyRefusedView();
			var f = from ?? await FiscalCalendar.YearStartAsync(_context, co, DateTime.Today);
			var t = to ?? DateTime.Today;
			int dp = await HttpContext.RequestServices.GetRequiredService<ICurrencyRounding>().DecimalsAsync(co, null);
			var st = await BranchPnl.LoadAsync(_context, co, f, t, dp);
			// the reconciliation shown under the table: the income statement's own net for the same window
			ViewBag.StatementNet = (await _statements.IncomeStatementAsync(co, f, t)).NetProfit;
			return View(st);
		}
	}
}
