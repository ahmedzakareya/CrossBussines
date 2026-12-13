using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H19 — the rules of doctors' fees, with no database: which rule applies, what a part of a line
	// earns, and when the patient's part counts as collected.
	// ==========================================================================================
	public static class HospitalFeeRules
	{
		/// A service's own rule wins over its category's; no rule = the line earns nothing.
		public static HospitalFeeRule? Pick(IEnumerable<HospitalFeeRule> rules, int? serviceId, string category)
		{
			var list = rules.ToList();
			return (serviceId is int s ? list.FirstOrDefault(r => r.ServiceId == s) : null)
				?? list.FirstOrDefault(r => r.ServiceId == null && string.Equals(r.Category, category, StringComparison.Ordinal));
		}

		/// What one part of a line earns: a percent of what that part collected; or, per unit, the amount times the
		/// line's quantity — counted once, on the line's first part (the patient's when he owes anything, else the payer's).
		public static decimal Share(HospitalFeeRule rule, string part, decimal collected, decimal quantity, bool patientOwesAnything, int decimals)
		{
			if (rule.Basis == HospitalFeeBasis.Percent) return Math.Round(collected * rule.Value / 100m, decimals, MidpointRounding.AwayFromZero);
			bool first = patientOwesAnything ? part == HospitalFeePart.Patient : part == HospitalFeePart.Payer;
			return first ? Math.Round(rule.Value * quantity, decimals, MidpointRounding.AwayFromZero) : 0;
		}

		/// A payer's accepted claim line counts toward the fee only when the bill's own split gave that line a payer share,
		/// and only for the payer that split names. A bill closed without a split (self-pay, or before H18) was posted to
		/// the patient in full: a claim found on it is a duplicate, never a second collection.
		public static bool PayerPartCounts(decimal lineInsurerShare, int? splitPayerId, int claimPayerId) =>
			lineInsurerShare > 0 && splitPayerId == claimPayerId;

		/// The day the patient finished paying what he owed on a bill (null = not yet, or he owed nothing).
		public static DateTime? PatientCollectedOn(decimal patientDue, IEnumerable<(DateTime At, decimal Amount)> payments)
		{
			if (patientDue <= 0) return null;
			decimal sum = 0;
			foreach (var p in payments.OrderBy(p => p.At)) { sum += p.Amount; if (sum >= patientDue) return p.At; }
			return null;
		}

		public static string Period(DateTime d) => d.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
		public static bool IsPeriod(string? p) => p is { Length: 7 } && DateTime.TryParseExact(p + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _);

		/// Why a rule cannot be kept, or null.
		/// Dental phase 3a: the part of a line's lab cost that one part of the line carries, in proportion to what that
		/// part billed (a crown billed half to the patient, half to the payer carries half its lab cost on each). Never
		/// more than the part collected: a share is never negative because of a lab bill.
		public static decimal LabPart(decimal labCost, decimal partBilled, decimal lineBilled, decimal collected, int decimals)
		{
			if (labCost <= 0 || lineBilled <= 0 || partBilled <= 0) return 0;
			var part = Math.Round(labCost * partBilled / lineBilled, decimals, MidpointRounding.AwayFromZero);
			return Math.Min(part, Math.Max(0, collected));
		}

		/// Dental phase 3a: the bill lines of a dentist's work that sit on a patient's general bill (no visit): his done
		/// plan lines (the line's provider, else the plan's dentist) and his ortho cases' instalments. Each bill maps to
		/// the lines of it that are his; a bill of his own visits counts whole (null).
		public static Dictionary<int, HashSet<int>?> DentistBills(IEnumerable<int> visitBills, IEnumerable<(int BillId, int LineId)> dentalLines)
		{
			var map = new Dictionary<int, HashSet<int>?>();
			foreach (var b in visitBills) map[b] = null;
			foreach (var (bill, line) in dentalLines)
			{
				if (map.TryGetValue(bill, out var set) && set == null) continue;   // the whole bill is already his
				if (set == null) { set = new HashSet<int>(); map[bill] = set; }
				set.Add(line);
			}
			return map;
		}

		public static string? RuleRefusal(string category, string basis, decimal value)
		{
			if (!HospitalServiceCategories.IsKnown(category)) return "Choose the category";
			if (!HospitalFeeBasis.All.Contains(basis)) return "Choose how it is calculated";
			if (value < 0) return "A fee cannot be negative";
			if (basis == HospitalFeeBasis.Percent && value > 100) return "A percent is 0 to 100";
			return null;
		}

		/// The approval path: generated → medical director → finance, one step at a time.
		public static string? Next(string status) => status switch
		{
			HospitalFeeStatus.Generated => HospitalFeeStatus.DirectorApproved,
			HospitalFeeStatus.DirectorApproved => HospitalFeeStatus.FinanceApproved,
			_ => null,
		};
	}
}
