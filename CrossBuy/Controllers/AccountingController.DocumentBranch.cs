using CrossBuy.BL;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// ACCOUNTING item 17b (stage B): the sales invoice, receipt, purchase invoice and payment screens choose the
	// document's branch. The list holds only this company's branches; a branch of another company (a tampered form)
	// is refused before the service runs, and the refusal is shown in red under the branch field (TempData "BranchErr").
	public partial class AccountingController
	{
		internal const string BranchErrKey = "BranchErr";

		// Branch names are inverted: Name = English, NameAr = Arabic (see Branch.cs).
		private async Task<List<(int id, string text)>> BranchPickAsync(int co)
		{
			var rows = await _context.Branches.AsNoTracking().Where(b => b.CompanyID == co)
				.OrderBy(b => b.Name).Select(b => new { b.ID, b.Name, b.NameAr }).ToListAsync();
			return rows.Select(b => (b.ID, DisplayName.Of(b.NameAr, b.Name))).ToList();
		}

		// true = refused; the message waits under the field on the screen the caller redirects to.
		private async Task<bool> BranchRefusedAsync(int co, int? branchId)
		{
			if (await DocumentBranch.RefusalAsync(_context, co, branchId) is not string refusal) return false;
			TempData[BranchErrKey] = L[refusal].Value;
			return true;
		}
	}
}
