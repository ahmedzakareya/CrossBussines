using System.Security.Claims;

namespace CrossBuy.BL.Platform
{
    // =====================================================================================
    // WHO MAY SEE WHICH COMPANY IN THE COMPANY AND BRANCH DIRECTORIES (§21 PHASE 0.2).
    //
    // Companies and Branch are deliberately unfiltered by the query filters (CompanyQueryFilters
    // .DeliberatelyUnfiltered), so a screen that lists them lists the whole installation. The companies
    // list, the branches list and the company lookup carried only [SessionValidation]: any signed-in user
    // of any tenant read every other tenant's name, address, phone, e-mail, tax and registration numbers.
    //
    // The rule: the platform tier (GrantAdminIdentityRoles.PlatformSecurity, the same bar that guards
    // creating a company) sees every company; everyone else sees only the companies they hold an ACTIVE
    // employee row in, the same membership rule BusinessContextFactory and the private-file gate use.
    // =====================================================================================
    public static class CompanyDirectoryScope
    {
        public static bool SeesAll(ClaimsPrincipal? user) =>
            user != null && CrossBuy.Models.Platform.GrantAdminIdentityRoles.PlatformSecurity.Any(user.IsInRole);

        public static List<T> Visible<T>(IEnumerable<T> rows, Func<T, int> companyOf, bool seesAll, IReadOnlyCollection<int> mine) =>
            seesAll ? rows.ToList() : rows.Where(r => mine.Contains(companyOf(r))).ToList();

        public static bool MaySee(int companyId, bool seesAll, IReadOnlyCollection<int> mine) =>
            seesAll || (companyId > 0 && mine.Contains(companyId));
    }
}
