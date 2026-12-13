using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace CrossBuy.BL.CrmIdentity
{
	/// The words for what a deal still needs before a stage, localized. A custom field is named by its own label;
	/// every other requirement by its "req:" resource. ONE place: the deal workspace, the stage gate's refusal and
	/// the assistant's move act all say the same words.
	public static class CrmRequirementLabels
	{
		public static async Task<List<string>> ForAsync(CrossDbContext db, IStringLocalizer<CrossBuy.CrmResources> cl, int cid,
			IEnumerable<CrmDealRules.Requirement> reqs, bool isAr, CancellationToken ct = default)
		{
			var list = reqs.ToList();
			var ids = list.Where(r => r.FieldId != null).Select(r => r.FieldId!.Value).ToList();
			var labels = await db.CrmCustomFields.AsNoTracking().Where(f => f.CompanyID == cid && ids.Contains(f.ID))
				.ToDictionaryAsync(f => f.ID, f => !isAr && !string.IsNullOrWhiteSpace(f.LabelEn) ? f.LabelEn! : f.Label, ct);
			return list.Select(r => r.Kind == "CustomField" && r.FieldId is int f && labels.TryGetValue(f, out var l) ? l : cl["req:" + r.Kind].Value).ToList();
		}
	}
}
