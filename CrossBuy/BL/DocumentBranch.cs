using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL
{
	// Item 17b: a back-office document (sales/purchase invoice, receipt, payment) names one of its own company's branches,
	// or none. The composite key of SQL-103 refuses another company's branch in the database too; this refuses it first,
	// with words a user can act on, before anything is written.
	public static class DocumentBranch
	{
		public const string Refusal = "Choose a branch of this company";

		/// null when the branch is acceptable (none, or one of the company's own); the refusal text otherwise.
		public static async Task<string?> RefusalAsync(CrossDbContext db, int companyId, int? branchId, CancellationToken ct = default)
		{
			if (branchId is not int id) return null;
			return await db.Branches.AsNoTracking().AnyAsync(b => b.ID == id && b.CompanyID == companyId, ct) ? null : Refusal;
		}
	}
}
