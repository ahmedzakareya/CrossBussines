using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL — the HIMSS EMRAM evidence (assessment report, Phase B; sg107 the digital-maturity screen). EMRAM's hard
	// stop for stages 6 and 7: 95 % or more over the previous four months - medications, blood products, human milk and
	// specimen collections scanned at the bedside, and orders entered by the prescriber (CPOE).
	//
	// sg107: every rate is counted over the ACTS, never over the scan rows. Before it the scan rate was matched over
	// matched + overrides, so a dose given with no scan at all counted nowhere and could not lower it; and CPOE counted
	// medication orders only, without asking whether the person who entered one prescribes. Now:
	//   - each act (a dose given, a unit transfused, a specimen collected, a baby banded, an order placed, a delivery
	//     prescribed, a result released) is one row of the denominator;
	//   - it is Done (to the standard), WithReason (an override written down, or a verbal/telephone order), or Missing
	//     (no scan, not entered by a prescriber, not verified before it was given, not reviewed);
	//   - a refused scan is a near miss: the check that stopped a wrong patient or medicine, never an act.
	// Each measure has a row per month and one for the whole period, for the whole hospital and for each ward. A ward's
	// cell with fewer than five acts is suppressed (no count, no rate), so one patient cannot be told from it.
	// Human milk is measured since sg115: a bag fed at the cot is one act, scanned like the other four. Pure: the service reads, this counts.
	// ==========================================================================================
	public static class HospitalHimssOutcome
	{
		public const string Done = "Done", WithReason = "WithReason", Missing = "Missing";
	}

	/// One act of the period. At is local time; WardId is the ward the patient was on at that moment (0 = not on a ward).
	public sealed record HospitalHimssAct(string Measure, DateTime At, int WardId, string Outcome, bool? OnTime = null);

	/// A refused scan: a wrong patient, medicine, bag or tube stopped at the bedside.
	public sealed record HospitalHimssNearMiss(string Measure, DateTime At, int WardId);

	/// WardId null = the whole hospital; 0 = not on a ward (outpatient, emergency, or no bed recorded at the time).
	public sealed record HospitalHimssRow(DateTime? Month, int? WardId, string Measure, bool Measured, bool Suppressed,
		int Total, int Done, int WithReason, int Missing, int? NearMisses, int? OnTime, double? Percent, bool Met);

	public static class HospitalHimssRules
	{
		/// EMRAM's published threshold: an external standard, not a hospital setting.
		public const double Target = 95.0;
		/// A ward's cell with fewer acts than this shows no count and no rate.
		public const int MinCell = 5;
		public const int NotOnAWard = 0;

		public const string Cpoe = "Cpoe", CpoeMedication = "CpoeMedication", CpoeLab = "CpoeLab", CpoeRad = "CpoeRad";
		public const string Verification = "Verification", Review = "Review";
		/// sg115: human milk is a scan kind now (the bag scanned at the cot), measured like the other four.
		public const string HumanMilk = HospitalBedsideScanKind.HumanMilk;

		/// The measures in the report's order: the four scan kinds, CPOE (all orders, then by kind), the pharmacist's
		/// verification, results reviewed, and human milk fed.
		public static readonly IReadOnlyList<string> Measures = new[]
		{
			HospitalBedsideScanKind.Medication, HospitalBedsideScanKind.Blood, HospitalBedsideScanKind.Specimen, HospitalBedsideScanKind.Baby,
			Cpoe, CpoeMedication, CpoeLab, CpoeRad, Verification, Review, HumanMilk,
		};

		/// The scan kinds whose refused scans are near misses.
		public static readonly IReadOnlyList<string> ScanMeasures = new[]
		{ HospitalBedsideScanKind.Medication, HospitalBedsideScanKind.Blood, HospitalBedsideScanKind.Specimen, HospitalBedsideScanKind.Baby, HospitalBedsideScanKind.HumanMilk };

		/// What the records cannot say: no row is counted for it, the screen and the report say why. Empty since sg115
		/// (human milk was the last); kept so a measure the records cannot yet count can be named again.
		public static readonly IReadOnlyList<string> NotMeasured = Array.Empty<string>();
		public static bool IsMeasured(string measure) => !NotMeasured.Contains(measure);

		/// EMRAM reads the previous four full months: [first of the month four months back, first of this month).
		public static (DateTime From, DateTime ToExclusive) DefaultPeriod(DateTime todayLocal)
		{
			var first = new DateTime(todayLocal.Year, todayLocal.Month, 1);
			return (first.AddMonths(-4), first);
		}

		/// The first day of each month the period touches, [from, toExclusive).
		public static IReadOnlyList<DateTime> Months(DateTime from, DateTime toExclusive)
		{
			var list = new List<DateTime>();
			for (var m = new DateTime(from.Year, from.Month, 1); m < toExclusive; m = m.AddMonths(1)) list.Add(m);
			return list;
		}

		/// Done over every act, as a percent with one decimal; null when there was nothing to count.
		public static double? Percent(int done, int total) =>
			total == 0 ? null : Math.Round(100.0 * done / total, 1, MidpointRounding.AwayFromZero);

		/// The rows: for each measure, the whole hospital (WardId null) and each ward, a row per month and one for the
		/// whole period (Month null). Wards with nothing in the period still have rows, so a ward's absence is visible.
		public static IReadOnlyList<HospitalHimssRow> Build(DateTime from, DateTime toExclusive, IEnumerable<HospitalHimssAct> acts,
			IEnumerable<HospitalHimssNearMiss> nearMisses, IEnumerable<int> wardIds)
		{
			var a = acts.Where(x => x.At >= from && x.At < toExclusive).ToList();
			var n = nearMisses.Where(x => x.At >= from && x.At < toExclusive).ToList();
			var months = Months(from, toExclusive).Select(m => (DateTime?)m).Append(null).ToList();
			var wards = new int?[] { null }.Concat(wardIds.Append(NotOnAWard).Concat(a.Select(x => x.WardId)).Distinct().OrderBy(w => w == NotOnAWard ? int.MaxValue : w).Select(w => (int?)w)).ToList();
			var rows = new List<HospitalHimssRow>();
			foreach (var measure in Measures)
			{
				if (!IsMeasured(measure))
				{
					rows.Add(new HospitalHimssRow(null, null, measure, false, false, 0, 0, 0, 0, null, null, null, false));
					continue;
				}
				bool scans = ScanMeasures.Contains(measure), review = measure == Review;
				foreach (var w in wards)
					foreach (var m in months)
					{
						bool In(DateTime at, int ward) => (w == null || ward == w) && (m == null || (at.Year == m.Value.Year && at.Month == m.Value.Month));
						var mine = a.Where(x => Of(x.Measure, measure) && In(x.At, x.WardId)).ToList();
						int done = mine.Count(x => x.Outcome == HospitalHimssOutcome.Done);
						int reason = mine.Count(x => x.Outcome == HospitalHimssOutcome.WithReason);
						int missing = mine.Count(x => x.Outcome == HospitalHimssOutcome.Missing);
						int? near = scans ? n.Count(x => x.Measure == measure && In(x.At, x.WardId)) : null;
						int? onTime = review ? mine.Count(x => x.OnTime == true) : null;
						rows.Add(Row(m, w, measure, mine.Count, done, reason, missing, near, onTime));
					}
			}
			return rows;
		}

		/// CPOE counts every order; each order kind is counted on its own row as well.
		private static bool Of(string act, string measure) =>
			act == measure || (measure == Cpoe && act is CpoeMedication or CpoeLab or CpoeRad);

		private static HospitalHimssRow Row(DateTime? month, int? ward, string measure, int total, int done, int reason, int missing, int? near, int? onTime)
		{
			// a ward's cell this small would point at a patient: nothing of it is shown
			if (ward != null && total > 0 && total < MinCell)
				return new HospitalHimssRow(month, ward, measure, true, true, 0, 0, 0, 0, near == null ? null : 0, onTime == null ? null : 0, null, false);
			var pct = Percent(done, total);
			return new HospitalHimssRow(month, ward, measure, true, false, total, done, reason, missing, near, onTime, pct, pct is double p && p >= Target);
		}

		// ---------------- classifying one act (the service reads, these decide) ----------------

		/// A scanned act: matched is Done, an override written down is WithReason, no scan at all is Missing.
		public static string Scanned(bool matched, bool overridden) =>
			matched ? HospitalHimssOutcome.Done : overridden ? HospitalHimssOutcome.WithReason : HospitalHimssOutcome.Missing;

		/// An order: entered by someone who prescribes, and for a medication not taken verbally or by telephone.
		public static string Ordered(bool byPrescriber, bool verbal) =>
			verbal ? HospitalHimssOutcome.WithReason : byPrescriber ? HospitalHimssOutcome.Done : HospitalHimssOutcome.Missing;

		/// A pharmacy delivery: verified by someone other than its prescriber, and before the dose was given.
		public static string Verified(DateTime? verifiedAt, int? verifiedBy, int? prescribedBy, DateTime? administeredAt) =>
			verifiedAt is DateTime v && verifiedBy is int by && by != prescribedBy && (administeredAt is not DateTime g || v <= g)
				? HospitalHimssOutcome.Done : HospitalHimssOutcome.Missing;

		/// A released result: reviewed (or, for a critical one, acknowledged); on time when within the review screen's
		/// own limit for its severity (24 h critical, 72 h abnormal, 7 days otherwise).
		public static (string Outcome, bool OnTime) Reviewed(DateTime releasedAt, DateTime? reviewedAt, DateTime? acknowledgedAt, string severity)
		{
			var at = new[] { reviewedAt, acknowledgedAt }.Where(x => x != null).Min();
			if (at is not DateTime t) return (HospitalHimssOutcome.Missing, false);
			return (HospitalHimssOutcome.Done, t - releasedAt <= HospitalResultReviewRules.ReviewWithin(severity));
		}
	}
}
