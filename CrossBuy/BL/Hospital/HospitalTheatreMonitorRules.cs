using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL p125 (SQL-175) — the theatre monitor's readings wait on the operation's anaesthesia record. A theatre is not
	// a bed: a monitor in theatre names its room (PV1-3, the room component, else the location it names) and/or the
	// patient's file number (PID-3). Before the ward's bed rules are asked, the reading is matched to an operation:
	//   · only this company's operations, in progress, in a theatre (a room of kind Theatre: a ward's room number never
	//     pulls a ward reading here) with that number; two such operations: refused (the
	//     monitor cannot be told apart); a file number that is not the operation's patient: refused (the monitor moved);
	//   · naming no room, a file number whose patient is in theatre now, or in recovery (arrived, not yet left);
	//   · the operation must have its anaesthesia record (the assessment saved); the reading may not be older than the
	//     operation's start (five minutes' grace for a monitor's clock) nor later than the patient's leaving recovery.
	// A reading matched to no operation goes the ward's way, unchanged. A matched one waits for the anaesthetist, who
	// alone accepts it into the chart or refuses it: never a nurse on the ward, never by itself.
	// ==========================================================================================
	/// One operation a theatre reading may belong to (times are the theatre's: local, as the operation keeps them).
	public sealed record HospitalMonitorCase(int SurgeryId, int CompanyId, int PatientId, int? AdmissionId, string Mrn, string RoomCode, string RoomKind, string Status,
		DateTime? StartedAt, string CaseNo, int? AnaesthesiaId, DateTime? PacuInAt, DateTime? PacuOutAt);

	public static class HospitalTheatreMonitorRules
	{
		/// A monitor's clock may run a little ahead of the theatre's: a reading this many minutes before the start is kept.
		public const int GraceMinutes = 5;
		/// Each takes the room {0}, the file number named {1} and the operation's case number {2} (HospitalDeviceVitalRules.Pack).
		public const string TwoInRoom = "Two operations are in progress in theatre {0}: the monitor cannot be told apart";
		public const string NotThisPatient = "The patient in theatre {0} is not {1}: the monitor may have moved";
		public const string TwoForPatient = "The patient {1} has two operations in progress";
		public const string NoRecord = "Operation {2} has no anaesthesia record yet";
		public const string Before = "The reading was taken before operation {2} started";
		public const string After = "The reading was taken after the patient left recovery";
		public static readonly IReadOnlyList<string> Refusals = new[] { TwoInRoom, NotThisPatient, TwoForPatient, NoRecord, Before, After };

		/// The operation a reading belongs to, or why it is refused; (null, null): not a theatre reading (the ward's way).
		public static (HospitalMonitorCase? Case, string? Refusal) Match(int companyId, string? room, string? mrn, DateTime? takenLocal, IEnumerable<HospitalMonitorCase> cases)
		{
			var own = cases.Where(c => c.CompanyId == companyId).ToList();   // another company's operation is never a candidate
			room = string.IsNullOrWhiteSpace(room) ? null : room.Trim();
			mrn = string.IsNullOrWhiteSpace(mrn) ? null : mrn.Trim();
			List<HospitalMonitorCase> hits;
			if (room != null)
			{
				hits = own.Where(c => c.Status == HospitalSurgeryStatus.InProgress && c.RoomKind == HospitalRoomKinds.Theatre && string.Equals(c.RoomCode, room, StringComparison.OrdinalIgnoreCase)).ToList();
				if (hits.Count == 0) return (null, null);
				if (hits.Count > 1) return (null, TwoInRoom);
				if (mrn != null && !string.Equals(hits[0].Mrn, mrn, StringComparison.OrdinalIgnoreCase)) return (null, NotThisPatient);
			}
			else if (mrn != null)
			{
				hits = own.Where(c => string.Equals(c.Mrn, mrn, StringComparison.OrdinalIgnoreCase)
					&& (c.Status == HospitalSurgeryStatus.InProgress || (c.Status == HospitalSurgeryStatus.Done && c.PacuInAt != null && c.PacuOutAt == null))).ToList();
				if (hits.Count == 0) return (null, null);
				if (hits.Count > 1) return (null, TwoForPatient);
			}
			else return (null, null);
			var hit = hits[0];
			if (hit.AnaesthesiaId == null) return (hit, NoRecord);
			if (takenLocal is DateTime t)
			{
				if (hit.StartedAt is DateTime s && t < s.AddMinutes(-GraceMinutes)) return (hit, Before);
				if (hit.PacuOutAt is DateTime o && t > o) return (hit, After);
			}
			return (hit, null);
		}

		// ---- p125 B2: the anaesthetist decides ----
		/// The card groups the waiting readings by five minutes, as an anaesthesia chart is read.
		public const int BucketMinutes = 5;
		public const int ReasonMin = 3, ReasonMax = 200;
		public const string NoReason = "Write why the reading is not charted";
		public const string ShortReason = "The reason must be 3 to 200 characters";
		public const string InChart = "This reading is already in the chart";
		public const string Decided = "This reading was already decided";

		/// The start of the five minutes a reading falls in (theatre-local).
		public static DateTime Bucket(DateTime local) =>
			new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute / BucketMinutes * BucketMinutes, 0, local.Kind);

		/// Why a refusal's reason is not enough, or null.
		public static string? ReasonRefusal(string? reason)
		{
			if (string.IsNullOrWhiteSpace(reason)) return NoReason;
			int n = reason.Trim().Length;
			return n < ReasonMin || n > ReasonMax ? ShortReason : null;
		}

		/// The chart's Vitals entry a monitor reading becomes, at the time it was taken (theatre-local): the same rules as one
		/// typed by hand (HospitalAnaesthesiaRules.EntryRefusal) decide it, so a reading that fails them is refused whole.
		public static HospitalAnaesthesiaEntryInput EntryFrom(HospitalDeviceVital v, DateTime takenLocal) => new()
		{
			Kind = HospitalAnaesthesiaEntryKind.Vitals, At = takenLocal,
			HeartRate = v.HeartRate, SystolicBp = v.SystolicBp, DiastolicBp = v.DiastolicBp, SpO2 = v.SpO2, EtCo2 = v.EtCo2,
			RespRate = v.RespRate, TempC = v.TempC,   // p125 B3: all six values, so a taken reading loses none
		};

		/// The room a monitor names: PV1-3's room component, else the location it names.
		public static string? Room(string? roomComponent, string? location) =>
			!string.IsNullOrWhiteSpace(roomComponent) ? roomComponent.Trim() : string.IsNullOrWhiteSpace(location) ? null : location.Trim();
	}
}
