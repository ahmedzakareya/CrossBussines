using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Models.Context.Hospital
{
	// ==========================================================================================
	// SQL-141 — the pump link both ways (IHE PIV, PCD-03): the nurse sends a medication order's infusion — the drug, the
	// rate and the volume to be infused — to the pump at the patient's bed, the pump (or its maker's gateway) answers
	// that it took the programme or refused it, and the pump's next reading is compared with what was sent.
	// The pump is never started from here: the nurse checks the programme at the pump and starts it there.
	// ==========================================================================================
	public static class HospitalPumpProgramStatus
	{
		/// Sent and taken by the pump; waiting for a reading to compare.
		public const string Accepted = "Accepted";
		/// The pump or its gateway refused it (AR / AE), with why.
		public const string Rejected = "Rejected";
		/// The pump could not be reached, or did not answer.
		public const string Failed = "Failed";
		/// The pump's reading after the programme shows the same drug and rate.
		public const string Verified = "Verified";
		/// The pump's reading after the programme shows another drug or rate.
		public const string Mismatch = "Mismatch";
		public static readonly IReadOnlyList<string> All = new[] { Accepted, Rejected, Failed, Verified, Mismatch };
	}

	public class HospitalPumpProgram
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		/// The pump interface the programme went through.
		public int InterfaceId { get; set; }
		/// The pump, by the name it reports itself with (MSH-3 of its readings).
		public string Device { get; set; } = "";
		public int AdmissionId { get; set; }
		public int PatientId { get; set; }
		public int OrderId { get; set; }
		public string? BedCode { get; set; }
		public string Drug { get; set; } = "";
		public string? Dose { get; set; }
		public decimal RateMlH { get; set; }
		public decimal? VtbiMl { get; set; }
		public string Status { get; set; } = HospitalPumpProgramStatus.Accepted;
		/// The control id of the programme message (MSH-10).
		public string MessageId { get; set; } = "";
		public string Raw { get; set; } = "";
		/// What the pump answered (its acknowledgement code), and why when it refused or was not reached.
		public string? AckCode { get; set; }
		public string? Detail { get; set; }
		public DateTime SentAt { get; set; }
		public int? SentByEmployeeId { get; set; }
		/// The pump's reading compared with the programme, and when.
		public int? ReadingId { get; set; }
		public DateTime? CheckedAt { get; set; }
	}

	/// Where the programmes of a (real) pump interface go: the maker's gateway, by MLLP. A simulated pump answers itself.
	public class HospitalPumpGateway
	{
		public int InterfaceId { get; set; }
		public int CompanyId { get; set; }
		public string Host { get; set; } = "";
		public int Port { get; set; }
		public DateTime UpdatedAt { get; set; }
		public int? UpdatedByEmployeeId { get; set; }
	}

	public static class HospitalPumpProgramModel
	{
		public static void Configure(ModelBuilder b)
		{
			b.Entity<HospitalPumpProgram>(e =>
			{
				e.ToTable("HospitalPumpPrograms");   // no DbSet: it names its table
				e.Property(x => x.Device).HasMaxLength(60);
				e.Property(x => x.BedCode).HasMaxLength(30);
				e.Property(x => x.Drug).HasMaxLength(200);
				e.Property(x => x.Dose).HasMaxLength(60);
				e.Property(x => x.RateMlH).HasPrecision(9, 2);
				e.Property(x => x.VtbiMl).HasPrecision(9, 2);
				e.Property(x => x.Status).HasMaxLength(10);
				e.Property(x => x.MessageId).HasMaxLength(60);
				e.Property(x => x.AckCode).HasMaxLength(4);
				e.Property(x => x.Detail).HasMaxLength(500);
				e.HasIndex(x => new { x.CompanyId, x.Device, x.Status });
				e.HasIndex(x => new { x.CompanyId, x.SentAt });
			});
			b.Entity<HospitalPumpGateway>(e =>
			{
				e.ToTable("HospitalPumpGateways");
				e.HasKey(x => x.InterfaceId);
				e.Property(x => x.InterfaceId).ValueGeneratedNever();
				e.Property(x => x.Host).HasMaxLength(200);
			});
		}
	}
}
