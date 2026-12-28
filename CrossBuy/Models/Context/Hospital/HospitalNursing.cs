using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// HOSPITAL NURSING STATION (unit H14).
	//
	// An inpatient MEDICATION ORDER belongs to an admission (H3): the drug (an inventory item when the
	// pharmacy stocks it, H10), its dose and route, the hours of the day it is given (or "as needed"), and
	// whether it is a controlled drug. The MEDICATION ADMINISTRATION RECORD (MAR) keeps one entry per
	// scheduled dose — given, held or missed — with who recorded it, the reason when it was not given, and
	// for a controlled drug the witness who signed with them. NURSING TASKS are the ward's to-do list per
	// patient; a SHIFT HANDOVER is one note per ward, day and shift.
	// CrossBuy/deploy/sql/hospital_h14_nursing.sql builds the tables (prepared, not applied).
	// ==========================================================================================

	public static class HospitalMedRoute
	{
		public const string Oral = "PO";
		public const string Intravenous = "IV";
		public const string Intramuscular = "IM";
		public const string Subcutaneous = "SC";
		public const string Inhaled = "INH";
		public const string Topical = "TOP";
		public static readonly IReadOnlyList<string> All = new[] { Oral, Intravenous, Intramuscular, Subcutaneous, Inhaled, Topical };
	}

	public static class HospitalMedOrderStatus
	{
		public const string Active = "Active";
		public const string Stopped = "Stopped";
	}

	public static class HospitalMarStatus
	{
		public const string Given = "Given";
		public const string Held = "Held";
		public const string Missed = "Missed";
		public static readonly IReadOnlyList<string> All = new[] { Given, Held, Missed };
		/// SQL-149: a continuous infusion's actual end (the bag finished, the line removed), recorded by the nurse with
		/// its time and, if measured, the volume infused. Not an answer to a dose, so not in All.
		public const string Ended = "Ended";
		/// SQL-150: the nurse pauses a running infusion (the same bag stays up) and resumes it at the bedside. Neither is a
		/// start, so neither is charged. Not answers to a dose, so not in All.
		public const string Paused = "Paused";
		public const string Resumed = "Resumed";
	}

	/// SQL-150: why a nurse paused a continuous infusion (kept as the code in the MAR entry's Reason).
	public static class HospitalInfusionPauseReason
	{
		public const string Procedure = "Procedure";
		public const string LineProblem = "LineProblem";
		public const string DoctorAsked = "DoctorAsked";
		public static readonly IReadOnlyList<string> All = new[] { Procedure, LineProblem, DoctorAsked };
	}

	/// SQL-149: why a nurse ended a continuous infusion (kept as the code in the MAR entry's Reason).
	public static class HospitalInfusionEndReason
	{
		public const string Completed = "Completed";
		public const string LineRemoved = "LineRemoved";
		public static readonly IReadOnlyList<string> All = new[] { Completed, LineRemoved };
	}

	public static class HospitalShift
	{
		public const string Day = "Day";
		public const string Evening = "Evening";
		public const string Night = "Night";
		public static readonly IReadOnlyList<string> All = new[] { Day, Evening, Night };
	}

	public class HospitalMedOrder
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		/// sg93 (SQL-176): an order belongs to a ward stay OR to an emergency visit - exactly one of the two
		/// (CK_HospitalMedOrders_Owner). An emergency order is one dose, given now (HospitalErMedicationRules).
		public int? AdmissionId { get; set; }
		public int? ErVisitId { get; set; }
		public int PatientId { get; set; }
		public string Drug { get; set; } = "";
		public int? ItemId { get; set; }
		/// "1 g", "500 mg", "10 units" — as the doctor writes it.
		public string Dose { get; set; } = "";
		/// GAP-2: the dose as numbers, read from the text ("٥٠٠ مجم" → 500 mg); null when it could not be read.
		public decimal? DoseAmount { get; set; }
		public string? DoseUnit { get; set; }
		/// SQL-148: a continuous infusion's rate as numbers. RateValue in RateUnit (mL/h, mcg/kg/min, mg/h, units/h); the dosing
		/// weight and the bag's strength (ConcAmount ConcUnit in ConcVolumeMl mL) for a dose rate; RateMlH, the pump rate the
		/// server worked out at order entry; the volume to be infused and the duration. Null on an order that is not one (and on
		/// every order written before SQL-148, whose rate is still read from its text).
		public decimal? RateValue { get; set; }
		public string? RateUnit { get; set; }
		public decimal? WeightKg { get; set; }
		public decimal? ConcAmount { get; set; }
		public string? ConcUnit { get; set; }
		public decimal? ConcVolumeMl { get; set; }
		public decimal? RateMlH { get; set; }
		public decimal? VtbiMl { get; set; }
		public int? DurationMin { get; set; }
		public string Route { get; set; } = HospitalMedRoute.Oral;
		/// The ward-clock hours of the doses, "06,14,22"; empty for an as-needed order.
		public string? Hours { get; set; }
		public bool AsNeeded { get; set; }
		public bool Controlled { get; set; }
		public string? Note { get; set; }
		public string Status { get; set; } = HospitalMedOrderStatus.Active;
		public DateTime StartAt { get; set; }
		public DateTime? StoppedAt { get; set; }
		public int? OrderedByEmployeeId { get; set; }
		public int? StoppedByEmployeeId { get; set; }
		public DateTime CreatedAt { get; set; }
		/// SQL-129: a VERBAL order (Verbal, Phone; null = written by the doctor). The nurse who took it, the moment she read
		/// it back and the doctor confirmed it, and the doctor's own signature afterwards. OrderedByEmployeeId is then the
		/// doctor who gave it, never the nurse.
		public string? OrderMode { get; set; }
		public int? ReceivedByEmployeeId { get; set; }
		public DateTime? ReadBackAt { get; set; }
		public DateTime? SignedAt { get; set; }
		public int? SignedByEmployeeId { get; set; }
	}

	public class HospitalMarEntry
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int OrderId { get; set; }
		public int PatientId { get; set; }
		/// The scheduled dose this entry answers (UTC); null for an as-needed dose.
		public DateTime? DueAt { get; set; }
		public string Status { get; set; } = HospitalMarStatus.Given;
		public string? Reason { get; set; }
		public DateTime RecordedAt { get; set; }
		public int? RecordedByEmployeeId { get; set; }
		/// A controlled drug's second signature.
		public int? WitnessEmployeeId { get; set; }
		/// SQL-149: on an Ended entry, when the infusion actually ended (UTC) and the volume infused, if measured.
		public DateTime? EndAt { get; set; }
		public decimal? VolumeMl { get; set; }
		/// SQL-200 (D2): the time the dose was really given, when it is entered later (after an outage); null = when recorded.
		public DateTime? GivenAt { get; set; }
	}

	public class HospitalNursingTask
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int AdmissionId { get; set; }
		public int PatientId { get; set; }
		public string Title { get; set; } = "";
		public DateTime DueAt { get; set; }
		public DateTime? DoneAt { get; set; }
		public int? DoneByEmployeeId { get; set; }
		public DateTime CreatedAt { get; set; }
		public int? CreatedByEmployeeId { get; set; }
	}

	public class HospitalShiftHandover
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int WardId { get; set; }
		public DateTime ShiftDate { get; set; }
		public string Shift { get; set; } = HospitalShift.Day;
		public string Note { get; set; } = "";
		public DateTime UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	/// SQL-131: the structured handover of one patient (I-PASS: illness severity, patient summary, action list,
	/// situation awareness and contingency, synthesis by the receiver). The outgoing nurse writes it for the shift that
	/// ends; a nurse of the next shift accepts it by saying back, in their own words, what they took over.
	public class HospitalPatientHandover
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int WardId { get; set; }
		public int AdmissionId { get; set; }
		public int PatientId { get; set; }
		public DateTime ShiftDate { get; set; }
		public string Shift { get; set; } = HospitalShift.Day;
		public string Severity { get; set; } = HospitalHandoverSeverity.Stable;
		public string Summary { get; set; } = "";
		public string? Actions { get; set; }
		public string? Contingency { get; set; }
		public DateTime GivenAt { get; set; }
		public int? GivenByEmployeeId { get; set; }
		public DateTime? AcceptedAt { get; set; }
		public int? AcceptedByEmployeeId { get; set; }
		public string? Synthesis { get; set; }
	}

	/// SQL-131: I-PASS illness severity.
	public static class HospitalHandoverSeverity
	{
		public const string Stable = "Stable";
		public const string Watcher = "Watcher";
		public const string Unstable = "Unstable";
		public static readonly IReadOnlyList<string> All = new[] { Stable, Watcher, Unstable };
	}

	public static class HospitalNursingModel
	{
		public static void Configure(ModelBuilder b)
		{
			HospitalAcuityModel.Configure(b);   // H246: acuity classification and ward staffing
			HospitalBedsideScanModel.Configure(b);   // H205: every bedside scan, the ones that stopped a step included
			HospitalRestraintModel.Configure(b);   // H213: restraint and seclusion, with their checks
			HospitalRestoreDrillModel.Configure(b);   // sg108: the restore-drill log and its interval
			HospitalMilkModel.Configure(b);   // sg115: breast-milk bags scanned at the cot, and their storage hours
			b.Entity<HospitalMedOrder>(e =>
			{
				e.ToTable("HospitalMedOrders");   // no DbSet: without this EF would look for dbo.HospitalMedOrder
				e.HasIndex(x => new { x.CompanyId, x.AdmissionId, x.Status });
				e.HasIndex(x => new { x.CompanyId, x.ErVisitId, x.Status });   // sg93 (SQL-176)
				e.Property(x => x.DoseAmount).HasPrecision(12, 3);   // GAP-2
				e.Property(x => x.DoseUnit).HasMaxLength(10);
				e.Property(x => x.OrderMode).HasMaxLength(8).IsUnicode(false);   // SQL-129
				// SQL-148: the infusion's rate as numbers
				e.Property(x => x.RateValue).HasPrecision(10, 3);
				e.Property(x => x.RateUnit).HasMaxLength(16);
				e.Property(x => x.WeightKg).HasPrecision(6, 2);
				e.Property(x => x.ConcAmount).HasPrecision(12, 4);
				e.Property(x => x.ConcUnit).HasMaxLength(8);
				e.Property(x => x.ConcVolumeMl).HasPrecision(10, 2);
				e.Property(x => x.RateMlH).HasPrecision(10, 2);
				e.Property(x => x.VtbiMl).HasPrecision(10, 2);
			});
			b.Entity<HospitalMarEntry>(e =>
			{
				e.ToTable("HospitalMarEntries");
				e.HasOne<HospitalMedOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.NoAction);
				// one answer per scheduled dose: two nurses recording the same dose at once cannot both land
				e.HasIndex(x => new { x.OrderId, x.DueAt }, "UX_HospitalMarEntries_Dose").IsUnique().HasFilter("[DueAt] IS NOT NULL");
				e.HasIndex(x => new { x.CompanyId, x.PatientId, x.RecordedAt });
				e.Property(x => x.VolumeMl).HasPrecision(10, 2);   // SQL-149
			});
			b.Entity<HospitalNursingTask>(e =>
			{
				e.ToTable("HospitalNursingTasks");
				e.HasIndex(x => new { x.CompanyId, x.AdmissionId, x.DueAt });
			});
			b.Entity<HospitalShiftHandover>(e =>
			{
				e.ToTable("HospitalShiftHandovers");
				e.Property(x => x.ShiftDate).HasColumnType("date");
				e.HasIndex(x => new { x.CompanyId, x.WardId, x.ShiftDate, x.Shift }).IsUnique();
			});
			b.Entity<HospitalPatientHandover>(e =>   // SQL-131
			{
				e.ToTable("HospitalPatientHandovers");
				e.Property(x => x.ShiftDate).HasColumnType("date");
				e.Property(x => x.Shift).HasMaxLength(8).IsUnicode(false);
				e.Property(x => x.Severity).HasMaxLength(10).IsUnicode(false);
				e.Property(x => x.Summary).HasMaxLength(1000);
				e.Property(x => x.Actions).HasMaxLength(1000);
				e.Property(x => x.Contingency).HasMaxLength(1000);
				e.Property(x => x.Synthesis).HasMaxLength(500);
				e.HasIndex(x => new { x.CompanyId, x.AdmissionId, x.ShiftDate, x.Shift }).IsUnique().HasDatabaseName("UX_HospitalPatientHandovers_Shift");
				e.HasIndex(x => new { x.CompanyId, x.WardId, x.ShiftDate }).HasDatabaseName("IX_HospitalPatientHandovers_Ward");
			});
		}
	}
}
