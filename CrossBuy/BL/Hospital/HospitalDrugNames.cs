using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// A MEDICINE ORDER'S NAME ON AN ENGLISH SCREEN. The order keeps its text as the doctor wrote it, usually the
	// pharmacy item's Arabic name. Medication routing already showed a stocked item's English name on the English
	// screen (batch 2d); this gives the ward board and medication reconciliation the same rule, by order: an order
	// linked to an item with an English name reads that name when the screen is not Arabic. An order with no item
	// (free text) reads as written, in every language.
	// ==========================================================================================
	public static class HospitalDrugNames
	{
		/// Each order of these admissions that names a stocked item with an English name: order id -> that name.
		public static async Task<IReadOnlyDictionary<int, string>> EnglishByOrderAsync(CrossDbContext db, int companyId, IReadOnlyCollection<int> admissionIds, CancellationToken ct)
		{
			if (admissionIds.Count == 0) return new Dictionary<int, string>();
			var rows = await (from o in db.Set<HospitalMedOrder>().AsNoTracking()
							  join i in db.Items.AsNoTracking() on o.ItemId equals i.ID
							  where o.CompanyId == companyId && i.CompanyID == companyId && o.AdmissionId != null && admissionIds.Contains(o.AdmissionId.Value) && i.NameEn != null && i.NameEn != ""
							  select new { o.ID, i.NameEn }).ToListAsync(ct);
			return rows.ToDictionary(x => x.ID, x => x.NameEn!.Trim());
		}

		/// The name to show: the item's English name on a non-Arabic screen when the order has one, else the text as written.
		public static string Show(string drug, int? orderId, IReadOnlyDictionary<int, string>? english) =>
			DisplayName.Of(drug, orderId is int o && english != null && english.TryGetValue(o, out var en) ? en : null);
	}
}
