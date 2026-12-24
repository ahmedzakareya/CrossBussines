using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H14 — the nursing rules, pure: no database, no clock, no access. The service applies them;
	// the tests pin them (CrossBuy.Tests/HospitalNursingRulesTests, database-free).
	// ==========================================================================================

	/// SQL-129: how a verbal medication order was given.
	public static class HospitalOrderMode
	{
		public const string Verbal = "Verbal";
		public const string Phone = "Phone";
		public static readonly IReadOnlyList<string> All = new[] { Verbal, Phone };
	}

	/// SQL-129: verbal and telephone medication orders (The Joint Commission's read-back; CMS 482.24: the prescriber
	/// authenticates the order within the time the hospital's policy sets). Pure.
	public static class HospitalVerbalOrderRules
	{
		public const int MinHours = 1, MaxHours = 168;
		public const string NotAllowed = "Verbal orders are not taken in this hospital (pharmacy settings)";
		public const string ChooseMode = "Choose how the order was given";
		public const string ChoosePrescriber = "Choose the doctor who gave the order";
		public const string OwnOrder = "The doctor who gives the order does not take it: write it as your own order";
		public const string NeedsReadBack = "Read the order back to the doctor and tick that they confirmed it";
		public const string Written = "This order was written by the doctor: it needs no signature";
		public const string AlreadySigned = "This order is already signed";
		public const string NotTheirs = "Only the doctor who gave the order signs it";
		public const string HoursRange = "The doctor signs within 1 to 168 hours";

		/// Why a nurse cannot record this verbal order, or null. The prescriber is the doctor who gave it (an employee
		/// who is one of the hospital's practitioners); the receiver is the nurse taking it.
		public static string? Refusal(bool allowed, string? mode, int? prescriberEmployeeId, bool prescriberIsDoctor, int? receiverEmployeeId, bool readBack)
		{
			if (!allowed) return NotAllowed;
			if (mode == null || !HospitalOrderMode.All.Contains(mode)) return ChooseMode;
			if (prescriberEmployeeId == null || !prescriberIsDoctor) return ChoosePrescriber;
			if (prescriberEmployeeId == receiverEmployeeId) return OwnOrder;
			return readBack ? null : NeedsReadBack;
		}

		/// Why this employee cannot sign this order now, or null: a verbal order, not yet signed, by the doctor who gave it.
		public static string? SignRefusal(HospitalMedOrder o, int? employeeId)
		{
			if (o.OrderMode == null) return Written;
			if (o.SignedAt != null) return AlreadySigned;
			return employeeId != null && employeeId == o.OrderedByEmployeeId ? null : NotTheirs;
		}

		/// When the doctor's signature is due.
		public static DateTime SignDue(HospitalMedOrder o, int hours) => o.CreatedAt.AddHours(hours);

		/// A verbal order still unsigned after its window (a stopped one too: the record still needs its signature).
		public static bool SignLate(HospitalMedOrder o, int hours, DateTime nowUtc) => o.OrderMode != null && o.SignedAt == null && nowUtc > SignDue(o, hours);

		public static string? HoursRefusal(int hours) => hours is < MinHours or > MaxHours ? HoursRange : null;
	}

	/// SQL-131: the structured patient handover (I-PASS). Pure.
	public static class HospitalHandoverRules
	{
		public const string ChooseSeverity = "Choose how ill the patient is";
		public const string WriteSummary = "Write the patient summary";
		public const string WriteContingency = "Write what to do if the patient worsens";
		public const string Accepted = "This handover is already accepted: it can no longer be changed";
		public const string NotGiven = "There is no handover to accept";
		public const string OwnHandover = "The nurse who gave the handover does not accept it";
		public const string WriteSynthesis = "Say back what you took over, in your own words";
		public const string NotNextShift = "The handover is accepted by the shift that follows it";

		/// Why this handover cannot be saved, or null. A patient on watch or unstable needs the plan if they worsen.
		public static string? Refusal(string? severity, string? summary, string? contingency)
		{
			if (severity == null || !HospitalHandoverSeverity.All.Contains(severity)) return ChooseSeverity;
			if (string.IsNullOrWhiteSpace(summary)) return WriteSummary;
			return severity != HospitalHandoverSeverity.Stable && string.IsNullOrWhiteSpace(contingency) ? WriteContingency : null;
		}

		/// Why the outgoing nurse cannot change it now: once accepted it is the record of what was handed over.
		public static string? EditRefusal(HospitalPatientHandover? h) => h?.AcceptedAt != null ? Accepted : null;

		/// Why this nurse cannot accept it, or null.
		public static string? AcceptRefusal(HospitalPatientHandover? h, int? employeeId, string? synthesis, DateTime nowShiftDate, string nowShift)
		{
			if (h == null) return NotGiven;
			if (h.AcceptedAt != null) return Accepted;
			if (Previous(nowShiftDate, nowShift) != (h.ShiftDate.Date, h.Shift)) return NotNextShift;
			if (employeeId != null && employeeId == h.GivenByEmployeeId) return OwnHandover;
			return string.IsNullOrWhiteSpace(synthesis) ? WriteSynthesis : null;
		}

		/// The shift before this one: the handover a nurse of this shift accepts.
		public static (DateTime Date, string Shift) Previous(DateTime shiftDate, string shift) => shift switch
		{
			HospitalShift.Day => (shiftDate.AddDays(-1), HospitalShift.Night),
			HospitalShift.Evening => (shiftDate, HospitalShift.Day),
			_ => (shiftDate, HospitalShift.Evening),
		};
	}

	public static class HospitalNursingRules
	{
		/// A dose is "due" from this many minutes before its hour to this many after; later it is overdue.
		public const int WindowMinutes = 60;

		/// SQL-135: the refusal of a late dose given with no reason, and the setting's range (NULL = off).
		public const string LateNeedsReason = "This dose is late: write why it is given late";
		public const string LateMinutesRange = "A late dose needs its reason after 15 to 1440 minutes";
		public const int LateMinutesMin = 15, LateMinutesMax = 1440;
		public static string? LateMinutesRefusal(int? minutes) => minutes is int m && (m < LateMinutesMin || m > LateMinutesMax) ? LateMinutesRange : null;

		/// Whether a scheduled dose given now is past the hospital's late limit (never, when the setting is off or the dose
		/// is as needed).
		public static bool IsLate(DateTime? dueUtc, DateTime nowUtc, int? lateReasonMinutes)
			=> dueUtc is DateTime d && lateReasonMinutes is int m && nowUtc > d.AddMinutes(m);

		public const string Upcoming = "upcoming", Due = "due", Overdue = "overdue";

		/// The schedule hours of an order, from "06,14,22" (sorted, distinct); null when the text is not a
		/// list of hours 0–23. An empty text is an empty schedule (an as-needed order).
		public static IReadOnlyList<int>? ParseHours(string? csv)
		{
			if (string.IsNullOrWhiteSpace(csv)) return Array.Empty<int>();
			var hours = new SortedSet<int>();
			foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				if (!int.TryParse(part, out var h) || h is < 0 or > 23) return null;
				hours.Add(h);
			}
			return hours.ToList();
		}

		/// The hours an order's doses fall on. A continuous infusion (SQL-148: its rate in numbers) has none - it runs at
		/// its rate - so no dose cell, no overdue dose, no cart dose and no late-dose reason ever comes from it.
		public static IReadOnlyList<int> DoseHours(HospitalMedOrder o) => HospitalInfusionRules.IsContinuous(o) ? Array.Empty<int>() : ParseHours(o.Hours) ?? Array.Empty<int>();

		public static string FormatHours(IEnumerable<int> hours) => string.Join(",", hours.Distinct().OrderBy(h => h).Select(h => h.ToString("00")));

		/// Why an order cannot be written as it is (null = it can): a drug and a dose, a known route, and either
		/// a schedule or "as needed" — not both, not neither.
		public static string? OrderRefusal(string? drug, string? dose, string route, string? hours, bool asNeeded, bool continuous = false)
		{
			if (string.IsNullOrWhiteSpace(drug)) return "Enter the drug";
			if (string.IsNullOrWhiteSpace(dose)) return "Enter the dose";
			if (!HospitalMedRoute.All.Contains(route)) return "Choose the route";
			if (continuous) return null;   // SQL-148: it runs at its rate - its hours are not asked, and not kept
			var h = ParseHours(hours);
			if (h == null) return "The hours are a list like 06,14,22";
			if (asNeeded && h.Count > 0) return "An as-needed order has no fixed hours";
			if (!asNeeded && h.Count == 0) return "Give the hours of the doses, or mark the order as needed";
			return null;
		}

		/// The scheduled doses of an order on a ward-clock day, as UTC instants, from its start to its stop.
		/// `toUtc` turns a ward-clock time into UTC (the facility's zone lives outside this rule).
		public static IReadOnlyList<DateTime> DosesOn(DateTime wardDay, IReadOnlyList<int> hours, DateTime startUtc, DateTime? stoppedUtc, Func<DateTime, DateTime> toUtc)
			=> hours.Select(h => toUtc(wardDay.Date.AddHours(h)))
				.Where(t => t >= startUtc.AddMinutes(-WindowMinutes) && (stoppedUtc == null || t < stoppedUtc)).ToList();

		/// Where an unrecorded dose stands now.
		public static string DoseState(DateTime dueUtc, DateTime nowUtc)
			=> nowUtc < dueUtc.AddMinutes(-WindowMinutes) ? Upcoming : nowUtc <= dueUtc.AddMinutes(WindowMinutes) ? Due : Overdue;

		/// Why an administration cannot be recorded (null = it can). A dose not given carries its reason; a
		/// controlled drug given carries a witness who is not the nurse recording it; a dose is not recorded
		/// before its window opens.
		public static string? RecordRefusal(string status, string? reason, bool controlled, int? recorder, int? witness, DateTime? dueUtc, DateTime nowUtc, int? lateReasonMinutes = null)
		{
			if (!HospitalMarStatus.All.Contains(status)) return "Choose what happened to the dose";
			if (status != HospitalMarStatus.Given && string.IsNullOrWhiteSpace(reason)) return "Write why the dose was not given";
			if (status == HospitalMarStatus.Given && controlled)
			{
				if (witness == null) return "A controlled drug needs a witness";
				if (recorder != null && witness == recorder) return "The witness must be someone else";
			}
			if (dueUtc != null && status == HospitalMarStatus.Given && nowUtc < dueUtc.Value.AddMinutes(-WindowMinutes)) return "This dose is not due yet";
			// SQL-135: past the hospital's limit, a dose given carries why it is late (off by default: nothing asked)
			if (status == HospitalMarStatus.Given && IsLate(dueUtc, nowUtc, lateReasonMinutes) && string.IsNullOrWhiteSpace(reason)) return LateNeedsReason;
			return null;
		}

		/// The shift a ward-clock time falls in: day 07–15, evening 15–23, night 23–07.
		public static string ShiftOf(DateTime wardTime) => wardTime.Hour is >= 7 and < 15 ? HospitalShift.Day : wardTime.Hour is >= 15 and < 23 ? HospitalShift.Evening : HospitalShift.Night;

		/// The date a shift is filed under: the night that starts at 23:00 belongs to the day it started.
		public static DateTime ShiftDate(DateTime wardTime) => wardTime.Hour < 7 ? wardTime.Date.AddDays(-1) : wardTime.Date;
	}
}
