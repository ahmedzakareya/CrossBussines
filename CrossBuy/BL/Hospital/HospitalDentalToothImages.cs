using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// DENTAL PHASE 2b — a tooth's images: every imaging order of the patient tagged with that tooth (H180's FDI list),
	// with the pictures and DICOM files attached to it, for the tooth panel of the chart. The chart's own X-rays tab keeps
	// its latest-12 window; this list has none, so an older radiograph of the tooth is never lost from its panel.
	public sealed record HospitalToothImageOrder(int Id, string AccessionNo, string Name, string NameEn, string Modality, string Status, DateTime At,
		IReadOnlyList<int> Teeth, IReadOnlyList<HospitalRadImageRow> Files);

	public static class HospitalToothImageRules
	{
		/// The teeth an order is tagged with ("11,21,36"): valid FDI numbers only, each once, in their order.
		public static IReadOnlyList<int> Teeth(string? csv) =>
			string.IsNullOrWhiteSpace(csv) ? Array.Empty<int>()
			: csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Select(s => int.TryParse(s, out var n) ? n : 0).Where(HospitalDentalRules.IsTooth).Distinct().ToList();

		/// Whether the order shows this tooth: an exact number, never a substring ("11" is not in "111" or "21,114").
		public static bool Shows(string? csv, int tooth) => Teeth(csv).Contains(tooth);

		/// Newest first; an order with no file still counts (the radiograph was ordered for this tooth).
		public static IReadOnlyList<HospitalToothImageOrder> Order(IEnumerable<HospitalToothImageOrder> rows) =>
			rows.OrderByDescending(r => r.At).ThenByDescending(r => r.Id).ToList();
	}

	public sealed class HospitalDentalToothImagesService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly HospitalRadImageService _images;

		public HospitalDentalToothImagesService(CrossDbContext db, IHospitalAccessService access, HospitalRadImageService images)
		{ _db = db; _access = access; _images = images; }

		/// null = not allowed (clinical read is needed: these are the patient's radiographs).
		public async Task<IReadOnlyList<HospitalToothImageOrder>?> ForToothAsync(BusinessContext ctx, int patientId, int tooth, DateTime? asOfUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.ClinicalRead, null, ct)) return null;
			if (!HospitalDentalRules.IsTooth(tooth)) return Array.Empty<HospitalToothImageOrder>();
			var key = tooth.ToString();
			// the database narrows by text; the exact tooth is decided here (Shows), never by LIKE alone
			var q = _db.HospitalRadOrders.AsNoTracking().Where(o => o.CompanyId == ctx.CompanyId && o.PatientId == patientId && o.Teeth != null && o.Teeth.Contains(key));
			if (asOfUtc is DateTime cut) q = q.Where(o => o.OrderedAt <= cut);
			var orders = (await q.Select(o => new { o.ID, o.AccessionNo, o.Name, o.NameEn, o.Modality, o.Status, o.OrderedAt, o.Teeth }).ToListAsync(ct))
				.Where(o => HospitalToothImageRules.Shows(o.Teeth, tooth)).ToList();
			if (orders.Count == 0) return Array.Empty<HospitalToothImageOrder>();
			var files = await _images.OfOrdersAsync(ctx, orders.Select(o => o.ID).ToList(), ct);
			return HospitalToothImageRules.Order(orders.Select(o => new HospitalToothImageOrder(o.ID, o.AccessionNo, o.Name, o.NameEn, o.Modality, o.Status, o.OrderedAt,
				HospitalToothImageRules.Teeth(o.Teeth), files.GetValueOrDefault(o.ID) ?? (IReadOnlyList<HospitalRadImageRow>)Array.Empty<HospitalRadImageRow>())));
		}
	}
}
