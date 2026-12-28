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

		// ---------------- sg113: who opened the window ----------------
		// A free revisit waives revenue, so the window is a control setting (ControlChangeAudit): a change to the company's
		// window, to the any-doctor choice or to a consultation service's own window asks for a reason and writes one
		// dbo.SecurityAuditLog row in the same save. A save that changes none of them asks for nothing.

		/// SecurityAuditLog.Scope of a free-revisit change.
		public const string AuditScope = "HospitalFreeRevisit";
		public const string FieldDays = "FreeRevisitDays", FieldAnyDoctor = "FreeRevisitAnyDoctor";
		public const string ReasonShort = "Write the reason for the change (at least five characters); it is kept in the security log";
		public const string ReasonLong = "The reason is longer than 400 characters";

		/// The reason as it is kept: control characters (line breaks, tabs, bidi controls stay out of a one-line log) removed,
		/// trimmed, at most 400 characters.
		public static string? CleanReason(string? reason)
		{
			if (reason == null) return null;
			var s = new string(reason.Where(c => !char.IsControl(c) && System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray()).Trim();
			return s.Length > 400 ? s[..400] : s;
		}

		/// The platform's own reason rule (5..400 characters), as the hospital's message keys - on the reason as typed, so a
		/// reason that is too long is refused rather than cut.
		public static string? ReasonRefusal(string? reason)
		{
			var typed = reason == null ? null : new string(reason.Where(c => !char.IsControl(c) && System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray());
			return CrossBuy.BL.Platform.ControlChangeAudit.ReasonRefusal(typed) == null ? null : (typed ?? "").Trim().Length > 400 ? ReasonLong : ReasonShort;
		}

		/// The field of a consultation service's own window: "FreeRevisitDays[CODE]".
		public static string ServiceField(string code) => FieldDays + "[" + code + "]";

		/// One change as stored: the field, the service's code when it is a service's window, and the two values
		/// (null = none: a service that follows the company's window).
		public sealed record ChangeLine(string Field, string? Service, string? Old, string? New);

		private static readonly System.Text.RegularExpressions.Regex Line = new(
			@"(?<f>FreeRevisitDays|FreeRevisitAnyDoctor)(?:\[(?<c>[^\]]{1,40})\])?: (?<o>[^;]*?) -> (?<n>[^;]*)",
			System.Text.RegularExpressions.RegexOptions.CultureInvariant);

		/// The changes ControlChangeAudit.Detail wrote ("field: old -> new; ..."), for the settings screen to say in words.
		public static IReadOnlyList<ChangeLine> ParseChanges(string? detail) =>
			string.IsNullOrEmpty(detail) ? Array.Empty<ChangeLine>()
			: Line.Matches(detail).Select(m => new ChangeLine(m.Groups["f"].Value, m.Groups["c"].Success ? m.Groups["c"].Value : null,
				None(m.Groups["o"].Value), None(m.Groups["n"].Value))).ToList();

		private static string? None(string v) => v.Trim() is "" or "(none)" ? null : v.Trim();
	}
}
