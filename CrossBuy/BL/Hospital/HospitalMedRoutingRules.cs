using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H21 — medication routing rules, with no database.
	// ==========================================================================================
	public static class HospitalMedRoutingRules
	{
		/// sg97: an emergency dose given after the visit's bill was closed goes on the patient's own open bill (H10); the nurse
		/// reads where it went, and the line names the visit it was given in.
		public const string ClosedVisitNotice = "The visit's bill is already closed, so this dose was charged to the patient's own open bill {0}; the line names the visit {1}";

		/// sg97: a bill line's description that names the visit it came from ("Paracetamol 500 mg · ER-000017"), within the
		/// column's 300 characters; the visit number is never cut.
		public static string NamingVisit(string description, string visitNo)
		{
			var tail = " · " + visitNo;
			var head = description ?? "";
			if (head.Length + tail.Length > 300) head = head[..Math.Max(0, 300 - tail.Length)];
			return head + tail;
		}

		/// SQL-156: who may ask the pharmacy for an infusion's next bag - the pharmacy's right always; the ward's (Admit)
		/// only where the pharmacy settings allow it (NULL or false = not, as before).
		public static bool MayAskNextBag(bool pharmacy, bool admit, bool? wardAsks) => pharmacy || (admit && wardAsks == true);

		/// H131: why a delivery cannot be cancelled, or null. A dose given is in the patient; a cancelled one is gone already.
		public static string? CancelRefusal(byte stage, bool cancelled) =>
			cancelled ? "This delivery is already cancelled" : stage >= HospitalMedStage.Administered ? "The dose was given: it cannot be cancelled" : null;

		/// sg101: a delivery still on its way to the patient (not given, not cancelled).
		public static bool Open(byte stage, bool cancelled) => !cancelled && stage < HospitalMedStage.Administered;

		/// sg101: the nursing chart refuses a dose of an order whose delivery is on its way: it is given from the delivery,
		/// so it is charged once and never twice.
		public const string OnItsWay = "This dose is on its way from the pharmacy ({0}): give it from its delivery";

		/// sg101: a discharge refuses while a delivery of the stay is open (the hospital may choose to return it instead).
		public const string DischargeOpenDelivery = "This stay has a medicine delivery not yet given ({0}): give it or cancel it first";

		/// sg101: the reason a cancelled delivery carries when a discharge returned it (DischargeReturnsDeliveries).
		public const string ReturnedAtDischarge = "Returned to the pharmacy at discharge";

		/// sg101: step 5 with no dose of the order due now: like the chart (H270), the dose is given with its reason.
		public const string NoDoseDue = "No dose of this order is due now: give it with its reason";

		/// sg101: whether step 5 may give the dose now - one of the order's doses is due, or none is and a reason is written.
		public static bool MayGiveNow(DateTime? due, string? reason) => due != null || !string.IsNullOrWhiteSpace(reason);

		/// sg101: why a delivery cannot be closed on chart entry `entry`, or null. Only a delivery the ward received, on a
		/// dose of the same order and patient that was given after it arrived, that no other delivery closes, with a reason.
		public static string? ChartLinkRefusal(byte stage, bool cancelled, DateTime? receivedAt, bool sameOrder, bool given, bool linked, DateTime entryAt, string? reason)
		{
			if (cancelled) return "This delivery is already cancelled";
			if (stage >= HospitalMedStage.Administered) return "This dose is already given";
			if (stage != HospitalMedStage.Received || receivedAt == null) return "Only a delivery the ward received is closed on a chart entry";
			if (!sameOrder || !given) return "This chart entry is not a dose given of this order";
			if (linked) return "This chart entry already closes another delivery";
			if (entryAt < receivedAt.Value) return "This dose was charted before the delivery reached the ward";
			if (string.IsNullOrWhiteSpace(reason)) return "Write why the dose was charted directly";
			return null;
		}

		/// H131: cancelling returns the dose to the store when the store had issued it (it left: the delivery names its store).
		public static bool Returns(int? warehouseId) => warehouseId != null;

		/// The routing the prototype's rules suggest: a controlled drug and a STAT dose go by porter; anything else by tube.
		/// (The ward cabinet is chosen by the pharmacist when the ward stocks the drug.)
		public static string SuggestedVia(string priority, bool controlled) =>
			controlled || priority == HospitalMedPriority.Stat ? HospitalMedVia.Porter : HospitalMedVia.Tube;

		/// The minutes from prescription to the bedside the hospital aims for.
		public static int TargetMinutes(string priority) => priority switch
		{
			HospitalMedPriority.Stat => 15,
			HospitalMedPriority.Urgent => 30,
			_ => 60,
		};

		/// From the ward cabinet the drug is not prepared nor dispatched: those steps are not needed.
		public static bool Skips(string via, byte stage) =>
			via == HospitalMedVia.Cabinet && (stage == HospitalMedStage.Prepared || stage == HospitalMedStage.Dispatched);

		/// The step that comes after `stage` on this route (null once administered).
		public static byte? Next(string via, byte stage)
		{
			for (int s = stage + 1; s <= HospitalMedStage.Last; s++)
				if (!Skips(via, (byte)s)) return (byte)s;
			return null;
		}

		/// Why a delivery cannot be raised, or null.
		public static string? CreateRefusal(string? priority, string? via, bool controlled, decimal quantity, bool stocked)
		{
			if (priority == null || !HospitalMedPriority.All.Contains(priority)) return "Choose the priority";
			if (via == null || !HospitalMedVia.All.Contains(via)) return "Choose how it travels";
			if (controlled && via != HospitalMedVia.Porter) return "A controlled drug goes by porter, signed for on receipt";
			if (quantity < 0) return "The quantity cannot be negative";
			if (stocked && quantity <= 0) return "Enter how many units leave the store";
			if (quantity > 1000) return "That is more than one delivery carries";
			return null;
		}

		/// Why the step `next` cannot be done now, or null: in order, once, and the second signature for a controlled drug.
		public static string? StepRefusal(byte current, byte next, string via, bool cancelled, bool controlled, int? by, int? witness)
		{
			if (cancelled) return "This delivery is cancelled";
			if (current >= HospitalMedStage.Last) return "This dose is already given";
			if (Next(via, current) != next) return "This step is not the next one";
			if (controlled && (next == HospitalMedStage.Received || next == HospitalMedStage.Administered))
			{
				if (witness == null) return "A controlled drug needs a second signature";
				if (witness == by) return "The witness must be someone else";
			}
			return null;
		}

		/// The wristband scan must read the patient's own MRN.
		/// Batch 2a: the dose given from routing goes to the MAR's one writer with what was scanned at the bedside — the
		/// wristband, the pack, or why they could not be scanned — so H205's bedside rule judges it exactly as at the station.
		public static HospitalMarInput MarInput(int orderId, DateTime? dueAt, int? witnessEmployeeId, string? wristband, string? pack, string? scanOverride, string? lateReason = null) => new()
		{
			OrderId = orderId, DueAt = dueAt, Status = HospitalMarStatus.Given, WitnessEmployeeId = witnessEmployeeId,
			Reason = string.IsNullOrWhiteSpace(lateReason) ? null : lateReason.Trim(),   // SQL-135: why a late dose is given late
			Wristband = string.IsNullOrWhiteSpace(wristband) ? null : wristband.Trim(),
			Pack = string.IsNullOrWhiteSpace(pack) ? null : pack.Trim(),
			ScanOverride = string.IsNullOrWhiteSpace(scanOverride) ? null : scanOverride.Trim(),
		};

		public static bool WristbandMatches(string? scanned, string mrn) =>
			!string.IsNullOrWhiteSpace(scanned) && string.Equals(scanned.Trim(), mrn.Trim(), StringComparison.OrdinalIgnoreCase);

		/// Late: still on its way past its target (an administered or cancelled delivery is never late).
		public static bool IsLate(string priority, DateTime prescribedAt, DateTime? administeredAt, DateTime? cancelledAt, DateTime nowUtc) =>
			administeredAt == null && cancelledAt == null && (nowUtc - prescribedAt).TotalMinutes > TargetMinutes(priority);

		/// The average minutes from prescription to the bedside over the deliveries given (null when none).
		public static int? Turnaround(IEnumerable<(DateTime PrescribedAt, DateTime AdministeredAt)> given)
		{
			var m = given.Select(g => (g.AdministeredAt - g.PrescribedAt).TotalMinutes).Where(x => x >= 0).ToList();
			return m.Count == 0 ? null : (int)Math.Round(m.Average(), MidpointRounding.AwayFromZero);
		}

		/// The scheduled dose a delivery answers: the earliest of the day's doses not yet recorded, up to an hour ahead.
		public static DateTime? DoseToAnswer(IEnumerable<DateTime> dosesToday, IEnumerable<DateTime> recorded, DateTime nowUtc)
		{
			var taken = recorded.ToHashSet();
			return dosesToday.Where(d => !taken.Contains(d) && d <= nowUtc.AddHours(1)).OrderBy(d => d).Cast<DateTime?>().FirstOrDefault();
		}
	}
}
