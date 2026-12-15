using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	/// Dental phase 1d: the root canal record's rules, pure (no database) so they are tested on their own.
	public static class HospitalRootCanalRules
	{
		/// The canals a tooth usually has, offered when a treatment is opened (the dentist adds or removes what the tooth
		/// really shows: an MB2, a second canal in a lower incisor).
		public static IReadOnlyList<string> UsualCanals(int fdi)
		{
			int q = fdi / 10, u = fdi % 10;
			bool upper = q is 1 or 2 or 5 or 6, primary = q >= 5;
			if (primary) return u >= 4 ? (upper ? new[] { "MB", "DB", "P" } : new[] { "MB", "ML", "D" }) : new[] { "C" };
			if (u >= 6) return upper ? new[] { "MB", "DB", "P" } : new[] { "MB", "ML", "D" };   // molars
			if (u == 4 && upper) return new[] { "B", "P" };                                         // upper first premolar
			return new[] { "C" };                                                                    // other premolars, canines, incisors
		}

		/// A canal's measurements as typed; null when they are acceptable, else the refusal (the field it is about first).
		public static (string? Error, string? Field) CanalRefusal(string? canal, decimal? workingLength, string? lengthBy, int? fileSize, int? taper)
		{
			if (canal == null || !HospitalRootCanalNames.All.Contains(canal)) return ("Choose the canal", "canal");
			if (workingLength is decimal wl && (wl < 5m || wl > 35m || decimal.Round(wl, 1) != wl)) return ("The working length is 5 to 35 mm, to a tenth", "length");
			if (lengthBy != null && !HospitalRootCanalLengthBy.All.Contains(lengthBy)) return ("Choose how the length was found", "lengthBy");
			if (workingLength != null && lengthBy == null) return ("Choose how the length was found", "lengthBy");
			if (fileSize is int f && !HospitalRootCanalNames.FileSizes.Contains(f)) return ("Choose an ISO file size", "file");
			if (taper is int t && !HospitalRootCanalNames.Tapers.Contains(t)) return ("Choose the taper", "taper");
			return (null, null);
		}

		/// Ready to fill: at least one canal, and every canal has its working length and master file.
		public static string? ObturationRefusal(IReadOnlyCollection<HospitalRootCanalLine> canals)
		{
			if (canals.Count == 0) return "Record the canals first";
			if (canals.Any(c => c.WorkingLength == null || c.FileSize == null)) return "Every canal needs its working length and master file before it is filled";
			return null;
		}

		/// Filling the canals marks the tooth "root canal, done here" on the chart, unless a plan line carries the
		/// treatment (completing that line marks it, with its bill) or the tooth already shows a root canal.
		public static bool MarksTheChartWhenFilled(int? planLineId, bool toothAlreadyShowsRootCanal) => planLineId == null && !toothAlreadyShowsRootCanal;

		/// "25/.06" — the master apical file as dentists write it.
		public static string? File(int? size, int? taper) => size is int s ? s + (taper is int t ? "/." + t.ToString("00", System.Globalization.CultureInfo.InvariantCulture) : "") : null;
	}
}
