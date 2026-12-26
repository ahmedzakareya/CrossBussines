using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// HOSPITAL SQL-124 — REMOTE EXAM SESSIONS (owner 2026-12-22: «استشاري في المانيا يقوم بعمليه كشف طبي عندنا في الكويت
	// … يستخدم الاجهزه ال عندنا بنظام الاتصال ال عندنا والنتائج تكون عندنا»). A live exam held over our own video call, on
	// a LIVE consult grant: the treating doctor (or the technician beside the patient) in Kuwait starts it and examines;
	// the consultant abroad joins from the consultant portal, sees and hears, and guides. Several sources travel at once:
	// the room camera, the device computer's screen, the device's own video output (an HDMI capture card is a camera to
	// the browser) and a digital stethoscope on its own audio channel with the voice filters off.
	//   · The call is peer to peer (WebRTC, through the hospital's TURN relay when IT has set one); the server passes only
	//     the set-up messages and keeps nothing of the picture or the sound.
	//   · The device's RESULTS do not travel in the call: they reach the record through the machine interfaces (HL7) and
	//     the session shows the consultant what arrived since it began.
	//   · Nobody controls a device from abroad.
	//   · One live session per grant; it ends when the doctor ends it, or by itself when the grant ends or is revoked.
	// CrossBuy/deploy/sql/hospital_consult_exam_sessions.sql (SQL-124) builds the tables.
	// ==========================================================================================
	public static class HospitalConsultSessionStatus
	{
		public const string Live = "Live";
		public const string Ended = "Ended";
		public static readonly IReadOnlyList<string> All = new[] { Live, Ended };
	}

	/// Why a session ended: the doctor ended it, the consultant's access (the grant) ended under it, or (SQL-182) nobody
	/// was in it for the company's idle limit.
	public static class HospitalConsultSessionEnd
	{
		public const string Doctor = "doctor";
		public const string Access = "access";
		public const string Idle = "idle";
		public static readonly IReadOnlyList<string> All = new[] { Doctor, Access, Idle };
	}

	/// SQL-182: the idle limit's range and default (Fee and access rules), how often activity is written, how often the
	/// sweep looks.
	public static class HospitalConsultSessionIdle
	{
		public const int DefaultMinutes = 60;
		public const int MinMinutes = 5;
		public const int MaxMinutes = 1440;
		public static readonly TimeSpan StampEvery = TimeSpan.FromMinutes(1);
		public static readonly TimeSpan SweepEvery = TimeSpan.FromMinutes(5);
	}

	/// The side a set-up message comes from: the hospital ("D") or the consultant ("C").
	public static class HospitalConsultSessionSide
	{
		public const string Doctor = "D";
		public const string Consultant = "C";
	}

	public static class HospitalConsultSessionSignalKind
	{
		public const string Hello = "hello";
		public const string Offer = "offer";
		public const string Answer = "answer";
		public const string Ice = "ice";
		/// The hospital side names each of its streams: which is the room camera, the device screen, the device video, the stethoscope.
		public const string Tracks = "tracks";
		public const string Bye = "bye";
		/// SQL-136: the consultant asks the hospital side to keep a snapshot of a device's picture; the hospital decides.
		public const string Snap = "snap";
		public static readonly IReadOnlyList<string> All = new[] { Hello, Offer, Answer, Ice, Tracks, Bye, Snap };
	}

	/// What a stream of the exam is.
	public static class HospitalExamSource
	{
		public const string Camera = "camera";
		public const string Screen = "screen";
		public const string Device = "device";
		public const string Steth = "steth";
		// a heart sound made in the hospital's browser at the simulated monitor's rate: a demonstration with no stethoscope
		public const string SimSteth = "sim-steth";
		public static readonly IReadOnlyList<string> All = new[] { Camera, Screen, Device, Steth, SimSteth };
	}

	public class HospitalConsultSession
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int GrantId { get; set; }
		public string Status { get; set; } = HospitalConsultSessionStatus.Live;
		public DateTime StartedAt { get; set; }
		public int StartedByEmployeeId { get; set; }
		public DateTime? ConsultantJoinedAt { get; set; }
		/// SQL-182: the last poll or set-up message of either side, stamped at most once a minute; NULL on a session from
		/// before the slice (it then counts from the consultant's joining, or its start).
		public DateTime? LastActivityAt { get; set; }
		public DateTime? EndedAt { get; set; }
		public int? EndedByEmployeeId { get; set; }
		public string? EndReason { get; set; }
	}

	/// The call's set-up messages, passed between the two sides.
	public class HospitalConsultSessionSignal
	{
		public long ID { get; set; }
		public int CompanyId { get; set; }
		public int SessionId { get; set; }
		public string FromSide { get; set; } = HospitalConsultSessionSide.Doctor;
		public string Kind { get; set; } = HospitalConsultSessionSignalKind.Hello;
		public string? Payload { get; set; }
		public DateTime At { get; set; }
	}

	public static class HospitalConsultSessionModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalConsultSession>(e =>
			{
				e.ToTable("HospitalConsultSessions");
				e.Property(x => x.Status).HasMaxLength(10);
				e.Property(x => x.EndReason).HasMaxLength(10);
				e.HasIndex(x => new { x.CompanyId, x.GrantId }).IsUnique().HasFilter("[Status] = N'Live'").HasDatabaseName("UX_HospitalConsultSessions_LiveGrant");
			});
			b.Entity<HospitalConsultSessionSignal>(e =>
			{
				e.ToTable("HospitalConsultSessionSignals");
				e.Property(x => x.FromSide).HasMaxLength(1);
				e.Property(x => x.Kind).HasMaxLength(10);
				e.Property(x => x.Payload).HasMaxLength(20000);
				e.HasIndex(x => new { x.CompanyId, x.SessionId, x.ID });
			});
		}
	}
}
