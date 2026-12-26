using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL p125 — the theatre monitor. What must never happen: a reading charted on the wrong operation (two in
	// progress in one theatre, another company's operation, a monitor moved to another patient), a ward reading pulled
	// into theatre by a room number, a reading from before the operation or after recovery, or end-tidal CO2 lost or
	// misread (kPa taken as mmHg, an artefact kept).
	// ==========================================================================================
	public class HospitalTheatreMonitorTests
	{
		private const int Co = 1, Other = 2;
		private static readonly DateTime Start = new(2026, 12, 26, 9, 0, 0);

		private static HospitalMonitorCase Op(int id, string room = "OR3", string mrn = "MRN-900301", int co = Co, string status = HospitalSurgeryStatus.InProgress,
			int? anaesthesia = 70, DateTime? pacuIn = null, DateTime? pacuOut = null, string kind = HospitalRoomKinds.Theatre) =>
			new(id, co, 900 + id, 800 + id, mrn, room, kind, status, Start, "OP-" + id, anaesthesia, pacuIn, pacuOut);

		[Fact]
		public void A_theatre_reading_finds_its_operation_by_the_room()
		{
			var (c, why) = HospitalTheatreMonitorRules.Match(Co, "or3", "MRN-900301", Start.AddMinutes(20), new[] { Op(1), Op(2, room: "OR4", mrn: "MRN-900302") });
			Assert.Null(why);
			Assert.Equal((1, 70), (c!.SurgeryId, c.AnaesthesiaId!.Value));
			// no file number named: the room alone
			Assert.Equal(1, HospitalTheatreMonitorRules.Match(Co, "OR3", null, Start.AddMinutes(20), new[] { Op(1) }).Case!.SurgeryId);
		}

		[Fact]
		public void Two_operations_in_progress_in_one_theatre_are_refused()
		{
			var (c, why) = HospitalTheatreMonitorRules.Match(Co, "OR3", null, Start.AddMinutes(20), new[] { Op(1), Op(2, mrn: "MRN-900302") });
			Assert.Null(c);
			Assert.Equal(HospitalTheatreMonitorRules.TwoInRoom, why);
			// a file number does not choose between them: still refused
			Assert.Equal(HospitalTheatreMonitorRules.TwoInRoom, HospitalTheatreMonitorRules.Match(Co, "OR3", "MRN-900301", Start, new[] { Op(1), Op(2, mrn: "MRN-900302") }).Refusal);
			// a finished operation in the same room does not count
			Assert.Equal(1, HospitalTheatreMonitorRules.Match(Co, "OR3", null, Start, new[] { Op(1), Op(2, status: HospitalSurgeryStatus.Done) }).Case!.SurgeryId);
		}

		[Fact]
		public void Another_companys_operation_is_never_chosen()
		{
			// only the other company operates in a theatre of that number: not a theatre reading here at all
			Assert.Equal((null, null), Pair(HospitalTheatreMonitorRules.Match(Co, "OR3", "MRN-900301", Start, new[] { Op(5, co: Other) })));
			// both companies operate in a theatre of that number: ours is the one, and it is not "two in the room"
			var (c, why) = HospitalTheatreMonitorRules.Match(Co, "OR3", null, Start.AddMinutes(1), new[] { Op(5, co: Other), Op(1) });
			Assert.Null(why);
			Assert.Equal(1, c!.SurgeryId);
			// by file number too
			Assert.Equal((null, null), Pair(HospitalTheatreMonitorRules.Match(Co, null, "MRN-900301", Start, new[] { Op(5, co: Other) })));
		}

		[Fact]
		public void A_monitor_naming_another_patient_is_refused()
		{
			var (c, why) = HospitalTheatreMonitorRules.Match(Co, "OR3", "MRN-900399", Start, new[] { Op(1) });
			Assert.Null(c);
			Assert.Equal(HospitalTheatreMonitorRules.NotThisPatient, why);
		}

		[Fact]
		public void A_ward_room_number_never_pulls_a_reading_into_theatre()
		{
			Assert.Equal((null, null), Pair(HospitalTheatreMonitorRules.Match(Co, "211", "MRN-900301", Start, new[] { Op(1, room: "211", kind: HospitalRoomKinds.Ward) })));
			Assert.Equal((null, null), Pair(HospitalTheatreMonitorRules.Match(Co, null, null, Start, new[] { Op(1) })));
		}

		[Fact]
		public void By_file_number_the_patient_in_theatre_or_in_recovery()
		{
			Assert.Equal(1, HospitalTheatreMonitorRules.Match(Co, null, "MRN-900301", Start.AddMinutes(5), new[] { Op(1) }).Case!.SurgeryId);
			var pacu = Op(1, status: HospitalSurgeryStatus.Done, pacuIn: Start.AddHours(2));
			Assert.Equal(1, HospitalTheatreMonitorRules.Match(Co, null, "MRN-900301", Start.AddHours(2.5), new[] { pacu }).Case!.SurgeryId);
			// left recovery, or never came: the ward's way
			Assert.Equal((null, null), Pair(HospitalTheatreMonitorRules.Match(Co, null, "MRN-900301", Start.AddHours(4), new[] { pacu with { PacuOutAt = Start.AddHours(3) } })));
			Assert.Equal((null, null), Pair(HospitalTheatreMonitorRules.Match(Co, null, "MRN-900301", Start, new[] { Op(1, status: HospitalSurgeryStatus.Done) })));
			Assert.Equal(HospitalTheatreMonitorRules.TwoForPatient, HospitalTheatreMonitorRules.Match(Co, null, "MRN-900301", Start, new[] { Op(1), Op(2, room: "OR4") }).Refusal);
		}

		[Fact]
		public void No_record_or_a_reading_outside_the_operation_is_refused()
		{
			Assert.Equal(HospitalTheatreMonitorRules.NoRecord, HospitalTheatreMonitorRules.Match(Co, "OR3", null, Start, new[] { Op(1, anaesthesia: null) }).Refusal);
			Assert.Equal(HospitalTheatreMonitorRules.Before, HospitalTheatreMonitorRules.Match(Co, "OR3", null, Start.AddMinutes(-6), new[] { Op(1) }).Refusal);
			// a monitor's clock a little ahead is kept
			Assert.Null(HospitalTheatreMonitorRules.Match(Co, "OR3", null, Start.AddMinutes(-HospitalTheatreMonitorRules.GraceMinutes), new[] { Op(1) }).Refusal);
			var pacu = Op(1, status: HospitalSurgeryStatus.Done, pacuIn: Start.AddHours(2));
			Assert.Equal(HospitalTheatreMonitorRules.After, HospitalTheatreMonitorRules.Match(Co, null, "MRN-900301", Start.AddHours(5),
				new[] { pacu with { Status = HospitalSurgeryStatus.InProgress, PacuOutAt = Start.AddHours(3) } }).Refusal);
			foreach (var k in HospitalTheatreMonitorRules.Refusals) Assert.True(k.Length <= 120, k);
		}

		private const string Theatre =
			"MSH|^~\\&|THEATRE-MON-3|OR|CROSSBUSINESS|HOSPITAL|20261226091500||ORU^R01^ORU_R01|TM-000017|P|2.6\r" +
			"PID|1||MRN-900301^^^HOSP\r" +
			"PV1|1|I|THEATRES^OR3^\r" +
			"OBR|1|||VITALS|||20261226091500\r" +
			"OBX|1|NM|147842^MDC_ECG_HEART_RATE^MDC||76|/min|||||F\r" +
			"OBX|2|NM|151708^MDC_AWAY_CO2_ET^MDC||4.8|kPa|||||F\r";

		[Fact]
		public void End_tidal_CO2_is_read_and_the_theatre_named()
		{
			var (s, why) = HospitalDeviceVitalRules.Parse(Theatre);
			Assert.Null(why);
			Assert.Equal((76, 36, "OR3", "THEATRES"), (s!.HeartRate!.Value, s.EtCo2!.Value, s.RoomCode, s.BedCode));   // 4.8 kPa = 36 mmHg
			Assert.Equal("OR3", HospitalTheatreMonitorRules.Room(s.RoomCode, s.BedCode));
			Assert.Equal(38, HospitalDeviceVitalRules.Parse(Theatre.Replace("||4.8|kPa|", "||38|mm[Hg]|")).Set!.EtCo2);
			// a capnograph alone is vital signs
			Assert.Equal(41, HospitalDeviceVitalRules.Parse(Theatre.Replace("OBX|1|NM|147842^MDC_ECG_HEART_RATE^MDC||76|/min|||||F\r", "").Replace("||4.8|kPa|", "||41|mmHg|")).Set!.EtCo2);
			// an artefact or a foreign unit is left out and named
			var art = HospitalDeviceVitalRules.Parse(Theatre.Replace("||4.8|kPa|", "||140|mmHg|")).Set!;
			Assert.Null(art.EtCo2);
			Assert.Contains(HospitalDeviceVitalRules.Pack(HospitalDeviceVitalRules.LeftRange, "EtCO2", 140), art.Left);
			Assert.Null(HospitalDeviceVitalRules.Parse(Theatre.Replace("||4.8|kPa|", "||4.8|%|")).Set!.EtCo2);
			// a ward monitor still names its bed, and its room besides
			var ward = HospitalDeviceVitalRules.Parse(Theatre.Replace("PV1|1|I|THEATRES^OR3^", "PV1|1|I|ICU^211^211-A")).Set!;
			Assert.Equal(("211-A", "211"), (ward.BedCode, ward.RoomCode));
		}

		// ---- p125 B2: the anaesthetist decides ----
		[Fact]
		public void Readings_group_by_five_minutes()
		{
			Assert.Equal(new DateTime(2026, 12, 26, 9, 10, 0), HospitalTheatreMonitorRules.Bucket(new DateTime(2026, 12, 26, 9, 14, 59)));
			Assert.Equal(new DateTime(2026, 12, 26, 9, 15, 0), HospitalTheatreMonitorRules.Bucket(new DateTime(2026, 12, 26, 9, 15, 0)));
			Assert.Equal(new DateTime(2026, 12, 26, 23, 55, 0), HospitalTheatreMonitorRules.Bucket(new DateTime(2026, 12, 26, 23, 59, 30)));
		}

		[Fact]
		public void A_refusal_needs_its_reason()
		{
			Assert.Equal(HospitalTheatreMonitorRules.NoReason, HospitalTheatreMonitorRules.ReasonRefusal(null));
			Assert.Equal(HospitalTheatreMonitorRules.NoReason, HospitalTheatreMonitorRules.ReasonRefusal("   "));
			Assert.Equal(HospitalTheatreMonitorRules.ShortReason, HospitalTheatreMonitorRules.ReasonRefusal(" ab "));
			Assert.Equal(HospitalTheatreMonitorRules.ShortReason, HospitalTheatreMonitorRules.ReasonRefusal(new string('x', 201)));
			Assert.Null(HospitalTheatreMonitorRules.ReasonRefusal("cuff moved"));
		}

		private static readonly HospitalAnaesthesia Rec = new() { ID = 70, CompanyId = Co, SurgeryId = 1, AssessedAt = Start.AddHours(-2) };

		[Fact]
		public void A_reading_becomes_a_chart_entry_under_the_hand_rules()
		{
			var v = new HospitalDeviceVital { ID = 5, HeartRate = 76, SystolicBp = 118, DiastolicBp = 71, SpO2 = 98, EtCo2 = 36, RespRate = 14, TempC = 36.8m };
			var i = HospitalTheatreMonitorRules.EntryFrom(v, Start.AddMinutes(20));
			// p125 B3: all six values reach the chart; a taken reading loses none
			Assert.Equal((HospitalAnaesthesiaEntryKind.Vitals, Start.AddMinutes(20), 76, 118, 71, 98, 36), (i.Kind, i.At!.Value, i.HeartRate!.Value, i.SystolicBp!.Value, i.DiastolicBp!.Value, i.SpO2!.Value, i.EtCo2!.Value));
			Assert.Equal((14, 36.8m), (i.RespRate!.Value, i.TempC!.Value));
			Assert.Null(HospitalAnaesthesiaRules.EntryRefusal(i, HospitalSurgeryStatus.InProgress, Rec, Array.Empty<string>(), i.At.Value, Start.AddMinutes(21)));
			// a reading failing the rules is refused whole, with the rule: half a pressure, nothing a chart can take, a closed record
			var half = HospitalTheatreMonitorRules.EntryFrom(new HospitalDeviceVital { SystolicBp = 118 }, Start);
			Assert.Equal("Enter both pressures", HospitalAnaesthesiaRules.EntryRefusal(half, HospitalSurgeryStatus.InProgress, Rec, Array.Empty<string>(), Start, Start));
			var none = HospitalTheatreMonitorRules.EntryFrom(new HospitalDeviceVital(), Start);
			Assert.Equal("Enter at least one reading", HospitalAnaesthesiaRules.EntryRefusal(none, HospitalSurgeryStatus.InProgress, Rec, Array.Empty<string>(), Start, Start));
			// the respiratory rate alone, or the temperature alone, is a reading the chart takes now; out of the ward's range it is refused
			foreach (var only in new[] { new HospitalDeviceVital { RespRate = 14 }, new HospitalDeviceVital { TempC = 37m } })
				Assert.Null(HospitalAnaesthesiaRules.EntryRefusal(HospitalTheatreMonitorRules.EntryFrom(only, Start), HospitalSurgeryStatus.InProgress, Rec, Array.Empty<string>(), Start, Start));
			Assert.Equal("Respiration must be 0 to 80 a minute", HospitalAnaesthesiaRules.EntryRefusal(HospitalTheatreMonitorRules.EntryFrom(new HospitalDeviceVital { RespRate = 90 }, Start), HospitalSurgeryStatus.InProgress, Rec, Array.Empty<string>(), Start, Start));
			Assert.Equal("Temperature must be 30 to 45 °C", HospitalAnaesthesiaRules.EntryRefusal(HospitalTheatreMonitorRules.EntryFrom(new HospitalDeviceVital { HeartRate = 80, TempC = 46m }, Start), HospitalSurgeryStatus.InProgress, Rec, Array.Empty<string>(), Start, Start));
			var shut = new HospitalAnaesthesia { ID = 70, AssessedAt = Rec.AssessedAt, PacuInAt = Start.AddHours(2), PacuOutAt = Start.AddHours(3) };
			Assert.Equal("The record closed when the patient left recovery", HospitalAnaesthesiaRules.EntryRefusal(i, HospitalSurgeryStatus.Done, shut, Array.Empty<string>(), i.At.Value, Start.AddHours(4)));
		}

		private static (HospitalMonitorCase?, string?) Pair((HospitalMonitorCase? Case, string? Refusal) r) => (r.Case, r.Refusal);
	}
}
