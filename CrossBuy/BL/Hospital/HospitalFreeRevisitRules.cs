using System;
using System.Collections.Generic;
using System.Linq;

namespace CrossBuy.BL.Hospital
{
	/// <summary>
	/// sg112: «مراجعة مجانية خلال N يومًا». A patient who comes back to the same department and doctor within N calendar
	/// days of a PAID consultation is not charged the consultation again - once per paid visit, never a chain. The window
	/// is the company's (HospitalBillingSettings.FreeRevisitDays) unless the consultation service sets its own; 0 is off.
	/// Pure: the billing service reads the candidates, this decides.
	/// </summary>
	public static class HospitalFreeRevisitRules
	{
		public const int MaxDays = 365;
		public const string DaysRange = "The free revisit window is 0 to 365 days";

		/// A window outside 0..365 days is refused (null = the service follows the company's window).
		public static string? DaysRefusal(int? days) => days is < 0 or > MaxDays ? DaysRange : null;

		/// The window that applies: the service's own when it sets one, else the company's.
		public static int Window(int companyDays, int? serviceDays) => Math.Max(0, serviceDays ?? companyDays);

		/// Calendar days on the ward's clock, from the paid visit's signing to this one's, day N included:
		/// signed on the 1st with N = 14, a revisit signed on the 15th is free and one on the 16th is charged.
		public static bool Within(DateTime paidSignedWard, DateTime thisWard, int n)
		{
			if (n <= 0) return false;
			int d = (thisWard.Date - paidSignedWard.Date).Days;
			return d >= 0 && d <= n;
		}

		/// A paid consultation that could make this visit free: its bill, when it was signed (ward time), by whom, what is
		/// still due on its bill, and whether a free revisit already used it.
		public sealed record Candidate(int BillId, string BillNo, DateTime SignedWard, int PractitionerId, decimal Due, bool Used);

		/// The most recent paid visit that still grants a free revisit, or null (charged as usual).
		public static Candidate? Pick(IEnumerable<Candidate> paidVisits, int practitionerId, bool anyDoctor, DateTime thisWard, int n) =>
			n <= 0 ? null : paidVisits
				.Where(c => !c.Used && c.Due <= 0 && (anyDoctor || c.PractitionerId == practitionerId) && Within(c.SignedWard, thisWard, n))
				.OrderByDescending(c => c.SignedWard).ThenByDescending(c => c.BillId)
				.FirstOrDefault();
	}
}
