using System.Globalization;
using System.Text.Json;

namespace CrossBuy.BL.Hospital
{
	/// One measurement of a tracing: its value in degrees (null until its landmarks are placed), the norm and its range,
	/// and where the value falls: "Low", "Normal" or "High".
	public sealed record HospitalCephMeasure(string Code, decimal? Value, decimal Norm, decimal Sd, string? Band);

	/// What a tracing says: every measurement, the skeletal class from ANB, the vertical pattern from SN–MP.
	public sealed record HospitalCephAnalysis(IReadOnlyList<HospitalCephMeasure> Measures, string? SkeletalClass, string? Vertical, IReadOnlyList<string> Missing);

	// ==========================================================================================
	// DENTAL PHASE 1 — ortho ceph. A lateral cephalogram is traced by placing landmarks on the X-ray (pixel coordinates of
	// the picture as stored; y grows downwards). The angles need no calibration. Measurements (Steiner/Tweed/Downs):
	//   SNA, SNB      the angle at N between S and A / B             norm 82 ± 2, 80 ± 2
	//   ANB           SNA − SNB (signed)                            norm 2 ± 2 → class I 0–4, II above 4, III below 0
	//   SN–MP         S→N against Go→Me (the acute angle)           norm 32 ± 5 → above 37 high angle, below 27 low angle
	//   FMA           Po→Or (Frankfort) against Go→Me               norm 25 ± 5
	//   IMPA          lower incisor axis (apex→tip) against Me→Go   norm 90 ± 5 (more is proclined)
	//   U1–SN         upper incisor axis (apex→tip) against N→S     norm 103 ± 6
	//   Interincisal  the two incisor axes, tip→apex each           norm 131 ± 6
	// Norms are the common textbook values, to be confirmed by the clinical lead.
	// ==========================================================================================
	public static class HospitalCephRules
	{
		public static readonly string[] Landmarks = { "S", "N", "A", "B", "Po", "Or", "Go", "Me", "U1T", "U1A", "L1T", "L1A" };

		private static readonly (string Code, decimal Norm, decimal Sd, string[] Needs)[] Defs =
		{
			("SNA", 82m, 2m, new[] { "S", "N", "A" }),
			("SNB", 80m, 2m, new[] { "S", "N", "B" }),
			("ANB", 2m, 2m, new[] { "S", "N", "A", "B" }),
			("SNMP", 32m, 5m, new[] { "S", "N", "Go", "Me" }),
			("FMA", 25m, 5m, new[] { "Po", "Or", "Go", "Me" }),
			("IMPA", 90m, 5m, new[] { "L1T", "L1A", "Go", "Me" }),
			("U1SN", 103m, 6m, new[] { "U1T", "U1A", "S", "N" }),
			("II", 131m, 6m, new[] { "U1T", "U1A", "L1T", "L1A" }),
		};
		public static IEnumerable<string> MeasureCodes => Defs.Select(d => d.Code);

		private static double Angle((double X, double Y) u, (double X, double Y) v)
		{
			double nu = Math.Sqrt(u.X * u.X + u.Y * u.Y), nv = Math.Sqrt(v.X * v.X + v.Y * v.Y);
			if (nu == 0 || nv == 0) return double.NaN;
			double c = Math.Clamp((u.X * v.X + u.Y * v.Y) / (nu * nv), -1, 1);
			return Math.Acos(c) * 180 / Math.PI;
		}
		private static (double X, double Y) V((double X, double Y) from, (double X, double Y) to) => (to.X - from.X, to.Y - from.Y);
		/// The acute angle between two lines (a plane against a plane).
		private static double Lines((double X, double Y) u, (double X, double Y) v) { var a = Angle(u, v); return a > 90 ? 180 - a : a; }

		public static HospitalCephAnalysis Analyse(IReadOnlyDictionary<string, (double X, double Y)> p)
		{
			bool Has(params string[] k) => k.All(p.ContainsKey);
			double? sna = Has("S", "N", "A") ? Angle(V(p["N"], p["S"]), V(p["N"], p["A"])) : null;
			double? snb = Has("S", "N", "B") ? Angle(V(p["N"], p["S"]), V(p["N"], p["B"])) : null;
			var raw = new Dictionary<string, double?>
			{
				["SNA"] = sna, ["SNB"] = snb, ["ANB"] = sna - snb,
				["SNMP"] = Has("S", "N", "Go", "Me") ? Lines(V(p["S"], p["N"]), V(p["Go"], p["Me"])) : null,
				["FMA"] = Has("Po", "Or", "Go", "Me") ? Lines(V(p["Po"], p["Or"]), V(p["Go"], p["Me"])) : null,
				["IMPA"] = Has("L1T", "L1A", "Go", "Me") ? Angle(V(p["L1A"], p["L1T"]), V(p["Me"], p["Go"])) : null,
				["U1SN"] = Has("U1T", "U1A", "S", "N") ? Angle(V(p["U1A"], p["U1T"]), V(p["N"], p["S"])) : null,
				["II"] = Has("U1T", "U1A", "L1T", "L1A") ? Angle(V(p["U1T"], p["U1A"]), V(p["L1T"], p["L1A"])) : null,
			};
			var measures = Defs.Select(d =>
			{
				decimal? v = raw[d.Code] is double x && !double.IsNaN(x) ? Math.Round((decimal)x, 1, MidpointRounding.AwayFromZero) : null;
				string? band = v is decimal y ? (y < d.Norm - d.Sd ? "Low" : y > d.Norm + d.Sd ? "High" : "Normal") : null;
				return new HospitalCephMeasure(d.Code, v, d.Norm, d.Sd, band);
			}).ToList();
			decimal? anb = measures.First(m => m.Code == "ANB").Value, snmp = measures.First(m => m.Code == "SNMP").Value;
			string? cls = anb is decimal a ? (a < 0 ? "III" : a > 4 ? "II" : "I") : null;
			string? vertical = snmp is decimal s ? (s > 37 ? "High" : s < 27 ? "Low" : "Normal") : null;
			return new HospitalCephAnalysis(measures, cls, vertical, Landmarks.Where(k => !p.ContainsKey(k)).ToList());
		}

		/// The stored landmarks: {"S":[x,y],…}, known codes only, finite non-negative pixel coordinates. Null when unreadable.
		public static Dictionary<string, (double X, double Y)>? Read(string? json)
		{
			if (string.IsNullOrWhiteSpace(json)) return new();
			try
			{
				var raw = JsonSerializer.Deserialize<Dictionary<string, double[]>>(json);
				if (raw == null) return null;
				var d = new Dictionary<string, (double, double)>();
				foreach (var (k, v) in raw)
				{
					if (!Landmarks.Contains(k) || v is not { Length: 2 } || v.Any(x => double.IsNaN(x) || double.IsInfinity(x) || x < 0 || x > 20000)) return null;
					d[k] = (v[0], v[1]);
				}
				return d;
			}
			catch (JsonException) { return null; }
		}

		/// The landmarks as stored, rounded to a tenth of a pixel, in the landmark order.
		public static string Write(IReadOnlyDictionary<string, (double X, double Y)> p) =>
			"{" + string.Join(",", Landmarks.Where(p.ContainsKey).Select(k => "\"" + k + "\":[" +
				Math.Round(p[k].X, 1).ToString(CultureInfo.InvariantCulture) + "," + Math.Round(p[k].Y, 1).ToString(CultureInfo.InvariantCulture) + "]")) + "}";
	}
}
