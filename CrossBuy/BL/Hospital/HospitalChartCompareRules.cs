using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	/// One mark whose state differs between two moments. Before null: added since; After null: taken off the chart since.
	public sealed record HospitalChartChange(int MarkId, int Tooth, string? Surfaces, string? Work, string? Before, string? After, DateTime At);

	/// Dental phase 1 — chart compare: the chart at one moment against the chart at a later one. Each side is the chart as
	/// H180's AsOf rebuilds it (the marks recorded by then and not yet taken off, each in the state it had then), so the
	/// compare and the "chart as of" view can never disagree. A mark recorded and taken off inside the interval changed
	/// nothing between the two charts and is not listed.
	public static class HospitalChartCompareRules
	{
		public static IReadOnlyDictionary<int, HospitalDentalFinding> ChartAt(IEnumerable<HospitalDentalFinding> marks, DateTime at) =>
			HospitalDentalRules.AsOf(marks.Where(f => f.RecordedAt <= at && (f.VoidedAt == null || f.VoidedAt > at)), at).ToDictionary(f => f.ID);

		public static IReadOnlyList<HospitalChartChange> Compare(IEnumerable<HospitalDentalFinding> marks, DateTime fromUtc, DateTime toUtc)
		{
			var all = marks.ToList();
			var a = ChartAt(all, fromUtc); var b = ChartAt(all, toUtc); var byId = all.ToDictionary(f => f.ID);
			var list = new List<HospitalChartChange>();
			foreach (var id in a.Keys.Union(b.Keys))
			{
				a.TryGetValue(id, out var x); b.TryGetValue(id, out var y); var f = byId[id];
				if (x != null && y != null && x.Status == y.Status) continue;
				var at = x == null ? f.RecordedAt                       // added
					: y == null ? f.VoidedAt ?? toUtc                    // taken off
					: f.CompletedAt ?? toUtc;                            // its state moved (a planned or found mark completed)
				list.Add(new HospitalChartChange(id, f.Tooth, f.Surfaces, f.Work, x?.Status, y?.Status, at));
			}
			return list.OrderBy(c => c.Tooth).ThenBy(c => c.At).ThenBy(c => c.MarkId).ToList();
		}
	}
}
