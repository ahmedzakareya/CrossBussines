using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	/// One site whose pocket or attachment moved by the threshold or more between two exams.
	/// Site is 0–5 in the stored order: buccal DB·B·MB, then lingual DL·L·ML.
	public sealed record HospitalPerioSiteChange(int Tooth, int Site, int DepthBefore, int DepthAfter, int LossBefore, int LossAfter, bool BleedBefore, bool BleedAfter)
	{
		public int DepthChange => DepthAfter - DepthBefore;
		public int LossChange => LossAfter - LossBefore;
	}

	/// Two perio exams side by side: each exam's own figures, and the sites that changed on the teeth both exams probed.
	public sealed record HospitalPerioComparison(
		HospitalPerioStats Before, HospitalPerioStats After,
		decimal MeanDepthBefore, decimal MeanDepthAfter, decimal MeanLossBefore, decimal MeanLossAfter,
		int SitesCompared, IReadOnlyList<HospitalPerioSiteChange> Worse, IReadOnlyList<HospitalPerioSiteChange> Better,
		IReadOnlyList<int> OnlyBefore, IReadOnlyList<int> OnlyAfter);

	/// Dental phase 1 — perio compare. Attachment loss = pocket depth + recession (the chart's own definition). A site
	/// counts as changed when its depth or its attachment loss moved by 2 mm or more — the usual threshold beyond probing
	/// error; worse wins when one measure rose and the other fell. Teeth probed in only one exam are listed, not compared.
	public static class HospitalPerioCompareRules
	{
		public const int Threshold = 2;
		public static readonly string[] SiteNames = { "DB", "B", "MB", "DL", "L", "ML" };

		private sealed record Probe(int[] Depth, int[] Loss, bool[] Bleed);

		private static Probe? Read(HospitalPerioTooth t)
		{
			var d = HospitalDentalRules.Sites(t.Depths, 0, 15); var r = HospitalDentalRules.Sites(t.Recession, -5, 15); var b = HospitalDentalRules.Bleeding(t.Bleeding);
			if (d == null || r == null || b == null) return null;
			return new Probe(d, d.Select((x, i) => x + r[i]).ToArray(), b);
		}

		private static (decimal Depth, decimal Loss) Means(IEnumerable<Probe> probes)
		{
			var list = probes.ToList(); int n = list.Count * 6;
			if (n == 0) return (0, 0);
			return (Math.Round(list.Sum(p => p.Depth.Sum()) / (decimal)n, 1, MidpointRounding.AwayFromZero),
				Math.Round(list.Sum(p => p.Loss.Sum()) / (decimal)n, 1, MidpointRounding.AwayFromZero));
		}

		public static HospitalPerioComparison Compare(IEnumerable<HospitalPerioTooth> before, IEnumerable<HospitalPerioTooth> after)
		{
			var b = before.ToList(); var a = after.ToList();
			var pb = b.Select(t => (t.Tooth, P: Read(t))).Where(x => x.P != null).GroupBy(x => x.Tooth).ToDictionary(g => g.Key, g => g.First().P!);
			var pa = a.Select(t => (t.Tooth, P: Read(t))).Where(x => x.P != null).GroupBy(x => x.Tooth).ToDictionary(g => g.Key, g => g.First().P!);
			var worse = new List<HospitalPerioSiteChange>(); var better = new List<HospitalPerioSiteChange>(); int compared = 0;
			foreach (var tooth in pb.Keys.Intersect(pa.Keys).OrderBy(x => x))
			{
				var x = pb[tooth]; var y = pa[tooth];
				for (int i = 0; i < 6; i++)
				{
					compared++;
					var c = new HospitalPerioSiteChange(tooth, i, x.Depth[i], y.Depth[i], x.Loss[i], y.Loss[i], x.Bleed[i], y.Bleed[i]);
					if (c.DepthChange >= Threshold || c.LossChange >= Threshold) worse.Add(c);
					else if (c.DepthChange <= -Threshold || c.LossChange <= -Threshold) better.Add(c);
				}
			}
			var mb = Means(pb.Values); var ma = Means(pa.Values);
			return new HospitalPerioComparison(HospitalDentalRules.PerioStats(b), HospitalDentalRules.PerioStats(a), mb.Depth, ma.Depth, mb.Loss, ma.Loss, compared,
				worse.OrderByDescending(c => Math.Max(c.DepthChange, c.LossChange)).ThenBy(c => c.Tooth).ThenBy(c => c.Site).ToList(),
				better.OrderBy(c => Math.Min(c.DepthChange, c.LossChange)).ThenBy(c => c.Tooth).ThenBy(c => c.Site).ToList(),
				pb.Keys.Except(pa.Keys).OrderBy(x => x).ToList(), pa.Keys.Except(pb.Keys).OrderBy(x => x).ToList());
		}

		/// Why these two exams cannot be compared, or null: two different exams, the earlier one first.
		public static string? Refusal(DateTime? beforeDate, DateTime? afterDate, bool same)
		{
			if (beforeDate == null || afterDate == null) return "Choose two perio exams of this patient";
			if (same) return "Choose two different perio exams";
			if (beforeDate > afterDate) return "The earlier exam must come before the later one";
			return null;
		}
	}
}
