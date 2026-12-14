using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// DENTAL PHASE 3i — clinic chains. A chair stands in a branch of the company (none = the facility's own, shown in
	// every branch). A chair visit keeps the branch its chair stood in when it was booked, so moving a chair later
	// does not move its history; a lab case keeps the branch of whoever prescribed it. The chair board opens on the
	// user's own branch when that branch has chairs; the indicators break the work down by branch.
	// CrossBuy/deploy/sql/hospital_dental_p3i_branches.sql adds the columns.
	// ==========================================================================================

	public sealed record HospitalBranchOption(int Id, string Name, string NameEn);

	public static class HospitalDentalBranchRules
	{
		/// The board's "every branch" choice.
		public const int AllBranches = 0;
		public const string NotABranch = "Choose a branch of this company";

		/// The branch the chair board shows: the one asked for when chairs stand in it (0 = every branch); with nothing
		/// asked, the user's own branch when chairs stand in it; otherwise every branch.
		public static int? Board(int? asked, int? mine, IReadOnlyCollection<int> withChairs)
		{
			if (asked == AllBranches) return null;
			if (asked is int a) return withChairs.Contains(a) ? a : null;
			return mine is int m && withChairs.Contains(m) ? m : null;
		}

		/// A chair shows on a branch's board when it stands in that branch or in none.
		public static bool Shows(int? chairBranch, int? board) => board == null || chairBranch == null || chairBranch == board;

		/// The control of the chair window a refusal is shown under ("" = the window as a whole).
		public static string ChairField(string? error) => error switch
		{
			"Enter a code of up to 20 characters" or "Another chair uses this code" => "code",
			"Enter the name in both languages" => "name",
			NotABranch => "branchId",
			_ => "",
		};

		/// The company's branches, each with both names. Branches.Name is the ENGLISH name and NameAr the Arabic one.
		public static async Task<IReadOnlyList<HospitalBranchOption>> OptionsAsync(CrossDbContext db, int companyId, CancellationToken ct = default) =>
			(await db.Branches.AsNoTracking().Where(b => b.CompanyID == companyId).OrderBy(b => b.Name)
				.Select(b => new { b.ID, b.Name, b.NameAr }).ToListAsync(ct))
				.Select(b => new HospitalBranchOption(b.ID, string.IsNullOrWhiteSpace(b.NameAr) ? b.Name ?? "" : b.NameAr, string.IsNullOrWhiteSpace(b.Name) ? b.NameAr ?? "" : b.Name)).ToList();
	}
}
