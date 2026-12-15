using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	/// Dental phase 1a: how a tooth is WRITTEN. Every tooth is stored as its FDI number (ISO 3950: 11–48 permanent,
	/// 51–85 primary) and goes to a payer as FDI; a facility may show and type teeth in another system instead.
	///   FDI        two digits, quadrant then tooth: 16 = upper right first molar, 55 = upper right primary second molar
	///   Universal  permanent 1–32 from the upper right third molar round to the lower right third molar; primary A–T the same way
	///   Palmer     the tooth's place 1–8 (primary A–E) inside the quadrant's corner: 6┘ upper right, └6 upper left,
	///              6┐ lower right, ┌6 lower left (the corner points at the midline, as the dentist faces the patient)
	public static class HospitalToothNotation
	{
		public const string Fdi = "FDI", Universal = "Universal", Palmer = "Palmer";
		public static readonly IReadOnlyList<string> All = new[] { Fdi, Universal, Palmer };
		public const string UnknownNotation = "Choose how teeth are numbered";

		/// The notation a facility uses: null or anything unknown reads as FDI. Letter case is ignored, as the column's CHECK
		/// (case-insensitive collation) ignores it: a hand-written 'universal' must not pass the database and then read as FDI.
		public static string Of(string? stored) =>
			string.Equals(stored, Universal, StringComparison.OrdinalIgnoreCase) ? Universal
			: string.Equals(stored, Palmer, StringComparison.OrdinalIgnoreCase) ? Palmer : Fdi;

		// the Universal order: the upper arch from the patient's right to left, then the lower arch from left to right
		private static readonly int[] PermanentOrder = { 18, 17, 16, 15, 14, 13, 12, 11, 21, 22, 23, 24, 25, 26, 27, 28, 38, 37, 36, 35, 34, 33, 32, 31, 41, 42, 43, 44, 45, 46, 47, 48 };
		private static readonly int[] PrimaryOrder = { 55, 54, 53, 52, 51, 61, 62, 63, 64, 65, 75, 74, 73, 72, 71, 81, 82, 83, 84, 85 };

		/// Every permanent / primary tooth as FDI, in the Universal reading order (round the mouth): the order a tooth picker lists.
		public static IReadOnlyList<int> PermanentTeeth => PermanentOrder;
		public static IReadOnlyList<int> PrimaryTeeth => PrimaryOrder;

		/// Palmer's corner per FDI quadrant, and which side of the number it stands on.
		private static (string Mark, bool After) Corner(int quadrant) => quadrant switch
		{
			1 or 5 => ("┘", true),    // upper right: 6┘
			2 or 6 => ("└", false),   // upper left: └6
			4 or 8 => ("┐", true),    // lower right: 6┐
			_ => ("┌", false),        // lower left: ┌6
		};

		/// A tooth as the facility writes it; a number that is not a tooth is written as it is.
		public static string Label(int fdi, string? notation)
		{
			if (!HospitalDentalRules.IsTooth(fdi)) return fdi.ToString(System.Globalization.CultureInfo.InvariantCulture);
			switch (Of(notation))
			{
				case Universal:
					return HospitalDentalRules.IsPrimary(fdi)
						? ((char)('A' + Array.IndexOf(PrimaryOrder, fdi))).ToString()
						: (Array.IndexOf(PermanentOrder, fdi) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
				case Palmer:
					int unit = fdi % 10; var (mark, after) = Corner(fdi / 10);
					string place = HospitalDentalRules.IsPrimary(fdi) ? ((char)('A' + unit - 1)).ToString() : unit.ToString(System.Globalization.CultureInfo.InvariantCulture);
					return after ? place + mark : mark + place;
				default:
					return fdi.ToString(System.Globalization.CultureInfo.InvariantCulture);
			}
		}

		/// The label isolated left-to-right (LRI … PDI), so Palmer's corner stays on its side inside Arabic text.
		public static string Shown(int fdi, string? notation) => "\u2066" + Label(fdi, notation) + "\u2069";

		/// A tooth typed in the facility's notation, as its FDI number; null when it is not a tooth in that notation.
		/// Universal and FDI numbers overlap (16 is a molar in both, but different molars), so a number is read in the
		/// facility's notation only. Arabic-Indic digits are read as digits; letters in either case.
		public static int? Parse(string? text, string? notation)
		{
			var t = HospitalDrugSafetyRules.NormalizeDigits(text).Trim().ToUpperInvariant();
			if (t.Length == 0) return null;
			switch (Of(notation))
			{
				case Universal:
					if (int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var u))
						return u is >= 1 and <= 32 ? PermanentOrder[u - 1] : null;
					return t.Length == 1 && t[0] is >= 'A' and <= 'T' ? PrimaryOrder[t[0] - 'A'] : null;
				case Palmer:
					foreach (var q in new[] { 1, 2, 3, 4 })
					{
						var (mark, after) = Corner(q);
						if (!(after ? t.EndsWith(mark, StringComparison.Ordinal) : t.StartsWith(mark, StringComparison.Ordinal))) continue;
						var place = after ? t[..^mark.Length] : t[mark.Length..];
						if (place.Length != 1) return null;
						if (place[0] is >= '1' and <= '8') return q * 10 + (place[0] - '0');
						if (place[0] is >= 'A' and <= 'E') return (q + 4) * 10 + (place[0] - 'A' + 1);
						return null;
					}
					return null;
				default:
					return int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var f) && HospitalDentalRules.IsTooth(f) ? f : null;
			}
		}

		/// The facility's notation (FDI when unset): one indexed read of its settings row.
		public static async Task<string> NotationAsync(CrossDbContext db, int companyId, CancellationToken ct = default) =>
			Of(await db.Set<HospitalBillingSettings>().AsNoTracking().Where(s => s.CompanyId == companyId).Select(s => s.ToothNotation).FirstOrDefaultAsync(ct));

		/// Says how the facility writes teeth. A manager's act; the settings row is made when there is none yet.
		public static async Task<HospitalResult> SetAsync(CrossDbContext db, IHospitalAccessService access, BusinessContext ctx, string? notation, int? employeeId, CancellationToken ct = default)
		{
			if (!await access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			if (notation is null || !All.Contains(notation)) return HospitalResult.Fail(UnknownNotation);
			var row = await db.Set<HospitalBillingSettings>().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId, ct);
			if (row == null) { row = new HospitalBillingSettings { CompanyId = ctx.CompanyId }; db.Add(row); }
			row.ToothNotation = notation == Fdi ? null : notation;
			row.UpdatedAt = DateTime.UtcNow; row.UpdatedByEmployeeId = employeeId;
			try { await db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalInsuranceService.ConcurrentChange); }
			return HospitalResult.Success(row.ID);
		}
	}
}
