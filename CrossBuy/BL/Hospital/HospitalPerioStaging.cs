using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	/// The stage the probing alone supports, with the reasons for it. Stage is 1–4 (I–IV), or null when no interdental
	/// site has lost attachment (no periodontitis on this exam). Extent: "L" localized, "G" generalized, "MI" molar–incisor.
	public sealed record HospitalPerioStage(int? Stage, string? Extent, int MaxInterdentalLoss, int MaxDepth, int MaxFurcation, int MaxMobility,
		int TeethProbed, int TeethInvolved, IReadOnlyList<string> Reasons);

	/// Dental phase 1 — specialty records: the periodontitis stage of the 2017 AAP/EFP classification, suggested from one
	/// perio exam. It reads only what the chart records; the dentist confirms the stage and sets the grade (which needs the
	/// radiographic bone loss for the age, smoking and HbA1c) in the periodontal diagnosis note (DENT-PDX).
	///   Severity, by the worst interdental attachment loss: 1–2 mm → I, 3–4 mm → II, 5 mm or more → III.
	///   Complexity: a pocket of 6 mm or more, or a class II/III furcation, raises stage II to III; at stage III a
	///   mobility of 2 or more raises it to IV. Teeth lost to periodontitis (5 or more → IV) is the dentist's call: the
	///   chart cannot tell why a tooth is missing.
	///   Extent: involved teeth under 30% of those probed → localized, else generalized; only first molars and incisors
	///   involved (two teeth or more) → the molar–incisor pattern.
	/// Interdental sites are the four proximal ones of the stored order DB·B·MB·DL·L·ML: indices 0, 2, 3 and 5.
	public static class HospitalPerioStaging
	{
		public static readonly int[] Interdental = { 0, 2, 3, 5 };
		public const int LocalizedBelowPercent = 30;

		/// A first molar (x6) or an incisor (x1, x2), permanent FDI quadrants 1–4.
		public static bool MolarIncisor(int tooth) => tooth / 10 is >= 1 and <= 4 && (tooth % 10) is 1 or 2 or 6;

		public static HospitalPerioStage Suggest(IEnumerable<HospitalPerioTooth> exam)
		{
			int maxLoss = 0, maxDepth = 0, maxFurc = 0, maxMob = 0, probed = 0;
			var involved = new List<int>();
			foreach (var t in exam.GroupBy(x => x.Tooth).Select(g => g.First()))
			{
				var d = HospitalDentalRules.Sites(t.Depths, 0, 15); var r = HospitalDentalRules.Sites(t.Recession, -5, 15);
				if (d == null || r == null) continue;
				probed++;
				int loss = Interdental.Max(i => d[i] + r[i]);
				maxLoss = Math.Max(maxLoss, loss); maxDepth = Math.Max(maxDepth, d.Max());
				maxFurc = Math.Max(maxFurc, t.Furcation ?? 0); maxMob = Math.Max(maxMob, t.Mobility ?? 0);
				if (loss >= 1) involved.Add(t.Tooth);
			}
			var why = new List<string>();
			if (maxLoss < 1) return new HospitalPerioStage(null, null, Math.Max(maxLoss, 0), maxDepth, maxFurc, maxMob, probed, 0, why);

			int stage = maxLoss <= 2 ? 1 : maxLoss <= 4 ? 2 : 3;
			why.Add("loss:" + maxLoss);
			if (stage == 2 && (maxDepth >= 6 || maxFurc >= 2)) { stage = 3; why.Add(maxDepth >= 6 ? "depth:" + maxDepth : "furcation:" + maxFurc); }
			if (stage == 3 && maxMob >= 2) { stage = 4; why.Add("mobility:" + maxMob); }

			string extent = involved.Count >= 2 && involved.All(MolarIncisor) ? "MI"
				: involved.Count * 100 < LocalizedBelowPercent * probed ? "L" : "G";
			return new HospitalPerioStage(stage, extent, maxLoss, maxDepth, maxFurc, maxMob, probed, involved.Count, why);
		}

		/// "I"…"IV" for the screen; the stage number is what the record keeps.
		public static string Roman(int stage) => stage switch { 1 => "I", 2 => "II", 3 => "III", 4 => "IV", _ => "" };
	}
}
