using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL — the HIMSS EMRAM evidence (assessment report, Phase B). EMRAM's hard stop for stages 6 and 7: scanned
	// 95 % or more over the previous four months - medications, blood products, human milk, specimen collections - and
	// computerised order entry (CPOE) at 95 % or more. Each measure, month by month and for the whole period, from the
	// hospital's own records: the bedside scans (compliance is Matched over Matched + Override, the scanning screen's
	// own formula) and the medication orders (a verbal or telephone order, SQL-129, is not entered by its prescriber).
	// Human milk is not tracked by the hospital, so it has no row. Pure: the report's source reads, this counts.
	// ==========================================================================================
	public sealed record HospitalHimssRow(DateTime? Month, string Measure, int Done, int Exceptions, int? Stopped, double? Percent, bool Met);

	public static class HospitalHimssRules
	{
		public const double Target = 95.0;
		public const string Cpoe = "Cpoe";

		/// The measures in the report's order: the four scan kinds, then CPOE.
		public static readonly IReadOnlyList<string> Measures = new[]
		{ HospitalBedsideScanKind.Medication, HospitalBedsideScanKind.Blood, HospitalBedsideScanKind.Specimen, HospitalBedsideScanKind.Baby, Cpoe };

		/// The first day of each month the period touches, [from, toExclusive).
		public static IReadOnlyList<DateTime> Months(DateTime from, DateTime toExclusive)
		{
			var list = new List<DateTime>();
			for (var m = new DateTime(from.Year, from.Month, 1); m < toExclusive; m = m.AddMonths(1)) list.Add(m);
			return list;
		}

		/// The rows: for each measure, one per month and one for the whole period (Month null). A month with nothing to
		/// count has no percent and does not meet the target; neither does a period with nothing to count.
		/// scans: (local time, kind, outcome); orders: (local time, entered by the prescriber).
		public static IReadOnlyList<HospitalHimssRow> Build(DateTime from, DateTime toExclusive,
			IEnumerable<(DateTime At, string Kind, string Outcome)> scans, IEnumerable<(DateTime At, bool Entered)> orders)
		{
			var s = scans.Where(x => x.At >= from && x.At < toExclusive).ToList();
			var o = orders.Where(x => x.At >= from && x.At < toExclusive).ToList();
			var months = Months(from, toExclusive);
			var rows = new List<HospitalHimssRow>();
			foreach (var measure in Measures)
			{
				foreach (var m in months.Select(m => (DateTime?)m).Append(null))
				{
					bool In(DateTime at) => m == null || (at.Year == m.Value.Year && at.Month == m.Value.Month);
					if (measure == Cpoe)
					{
						var mine = o.Where(x => In(x.At)).ToList();
						int done = mine.Count(x => x.Entered), other = mine.Count - done;
						rows.Add(Row(m, measure, done, other, null));
					}
					else
					{
						var mine = s.Where(x => x.Kind == measure && In(x.At)).ToList();
						rows.Add(Row(m, measure, mine.Count(x => x.Outcome == HospitalBedsideScanOutcome.Matched),
							mine.Count(x => x.Outcome == HospitalBedsideScanOutcome.Override), mine.Count(x => x.Outcome == HospitalBedsideScanOutcome.Refused)));
					}
				}
			}
			return rows;
		}

		private static HospitalHimssRow Row(DateTime? month, string measure, int done, int exceptions, int? stopped)
		{
			var pct = HospitalBedsideScanRules.Percent(done, exceptions);   // the same formula as the scanning screen
			return new HospitalHimssRow(month, measure, done, exceptions, stopped, pct, pct is double p && p >= Target);
		}
	}
}
