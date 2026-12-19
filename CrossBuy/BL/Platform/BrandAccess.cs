using System.Security.Claims;

namespace CrossBuy.BL.Platform
{
	// GAPS §22 0.1 — who may manage the company's trade names. A brand is company setup: it sits beside Companies and
	// Branches, and "activate the default brand" rewrites BrandId on every unbranded branch. Until now any signed-in
	// employee could edit, delete or activate. The bar is the own-company administration tier (Admin / Administrator)
	// or platform security (SuperAdmin / PlatformOps) - the identity roles the grant writer already names. One rule for
	// the controller, the screen's buttons and the menu entry, so none of them can drift from the others.
	public static class BrandAccess
	{
		public static bool MayManage(ClaimsPrincipal? user) =>
			user != null && CrossBuy.Models.Platform.GrantAdminIdentityRoles.PlatformSecurity
				.Concat(CrossBuy.Models.Platform.GrantAdminIdentityRoles.CompanyAdministration).Any(user.IsInRole);
	}
}
