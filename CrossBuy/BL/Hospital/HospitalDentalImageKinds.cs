using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// DENTAL PHASE 2a — the dental kind of an imaging order (periapical, bitewing, panoramic…), read from the CDT code of
	// its service's dental profile (phase 1b). It is DERIVED, never stored: the radiology modality stays XR/CT/MR/US for
	// the department (rooms, worklists, statistics), and the kind is what the dentist reads beside it. No CDT code, or a
	// code outside the imaging range, is no kind: the order shows as before.
	public static class HospitalDentalImageKind
	{
		public const string FullMouth = "FullMouth";     // D0210 intraoral complete series
		public const string Periapical = "Periapical";   // D0220, D0230
		public const string Occlusal = "Occlusal";       // D0240
		public const string Extraoral = "Extraoral";     // D0250, D0251
		public const string Bitewing = "Bitewing";       // D0270, D0272, D0273, D0274, D0277
		public const string Panoramic = "Panoramic";     // D0330
		public const string Ceph = "Ceph";               // D0340
		public const string Photo = "Photo";             // D0350, D0351 oral/facial photographic images
		public const string Cbct = "Cbct";               // D0364–D0368, D0380–D0386 cone beam CT
		public const string Scan3D = "Scan3D";           // D0801–D0804 3D surface scans (intraoral scanner)
		public static readonly IReadOnlyList<string> All = new[] { FullMouth, Periapical, Bitewing, Occlusal, Panoramic, Ceph, Cbct, Extraoral, Photo, Scan3D };

		/// The kind a CDT code images, or null (not an imaging code, or no code).
		public static string? Of(string? cdt)
		{
			if (cdt is null || cdt.Length != 5 || (cdt[0] != 'D' && cdt[0] != 'd') || !int.TryParse(cdt.AsSpan(1), out var n)) return null;
			return n switch
			{
				210 => FullMouth,
				220 or 230 => Periapical,
				240 => Occlusal,
				250 or 251 => Extraoral,
				270 or 272 or 273 or 274 or 277 => Bitewing,
				330 => Panoramic,
				340 => Ceph,
				350 or 351 => Photo,
				>= 364 and <= 368 => Cbct,
				>= 380 and <= 386 => Cbct,
				>= 801 and <= 804 => Scan3D,
				_ => null,
			};
		}

		/// The kinds of these orders (only those whose service has a dental profile with an imaging CDT code), in one read.
		public static async Task<Dictionary<int, string>> OfOrdersAsync(CrossDbContext db, int companyId, IReadOnlyCollection<int> orderIds, CancellationToken ct = default)
		{
			if (orderIds.Count == 0) return new();
			var rows = await (from o in db.HospitalRadOrders.AsNoTracking()
							  join p in db.Set<HospitalDentalProcedure>().AsNoTracking() on new { o.CompanyId, o.ServiceId } equals new { p.CompanyId, p.ServiceId }
							  where o.CompanyId == companyId && orderIds.Contains(o.ID) && p.CdtCode != null
							  select new { o.ID, p.CdtCode }).ToListAsync(ct);
			return rows.Select(r => (r.ID, Kind: Of(r.CdtCode))).Where(r => r.Kind != null).GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First().Kind!);
		}
	}
}
