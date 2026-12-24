using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H267 — RESTRICTED FILES IN POPULATION LISTS. A restricted file (H64: a VIP, a member of staff) opens only
	// to the privileged, the care team or a reviewed break-glass. Lists that sweep many patients — disease registries,
	// the peer-review sample, the operative-note worklist — must not show such a file's name and clinical values to
	// everyone with the list's permission. The restricted files the viewer may not open are left out of the list. Since step 3 that is ONE rule with the file
	// and every register (HospitalNameMask): the privileged see everything, and so do the care team and an open
	// break-glass for their own patient. A population list leaves the file out; a register shows it by its number.
	// ==========================================================================================
	public static class HospitalRestrictedLists
	{
		/// The restricted patients this viewer may not see in a list (empty for the privileged, or when not installed).
		public static async Task<HashSet<int>> HiddenAsync(CrossDbContext db, IHospitalAccessService access, BusinessContext ctx, CancellationToken ct = default)
			=> (await HospitalNameMask.ForAsync(db, access, ctx, ct)).Hidden.ToHashSet();
	}
}
