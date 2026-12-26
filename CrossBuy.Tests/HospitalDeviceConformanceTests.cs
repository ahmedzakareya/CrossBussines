using System.Text;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using FellowOakDicom;
using Xunit;

namespace CrossBuy.Tests
{
	/// p126 (#4) — the conformance replay. Every device path is fed messages SHAPED like the published examples of the
	/// standards it speaks, before a real device ever is. No device, no database, no network: the parsers are static and
	/// the DICOM data sets are built here in memory.
	///
	/// Where each shape comes from (all public; the values are our own test values, never a vendor's or a patient's):
	///   · HL7 vital signs and alarms: IHE PCD Technical Framework Vol. 2, Rev 9.0 (2019): Appendix E.1.1 (PCD-01
	///     observation report of a physiological monitor), E.3.1 (PCD-04 numeric alarm), E.3.2 (PCD-04 technical alarm,
	///     start and end), Table B.8.5-11 (OBX-11, HL7 table 0085: X means no value). IEEE 11073-10101 unit codes as that
	///     appendix writes them (262688 %, 264864 /min, 264928 breaths/min, 266016 mmHg).
	///   · HL7 laboratory: IHE Laboratory Analytical Workflow (LAW) message shapes — OUL^R22 (LAB-29), QBP^Q11 with the
	///     WOS query (LAB-27), ORL^O34 (LAB-28); HL7 v2.5.1 escape sequences (chapter 2.7).
	///   · ASTM: built here to the public description of ASTM E1381 / CLSI LIS01-A2 framing (STX, frame number 1..7,0,
	///     ETB/ETX, checksum, CR LF; 240 characters a frame) and ASTM E1394 / CLSI LIS2-A2 records (H, P, O, R, C, Q, L).
	///     The CLSI texts are not public: these samples are our own, in that published shape.
	///   · POCT1-A2: OBS.R01 / HEL.R01 XML shapes (HDR, SVC, PT, OBS, OPR) from the public POCT1-A descriptions.
	///   · DICOM: PS3.16 TID 10011 (CT radiation dose), TID 10001/10002 (projection X-ray dose, one plane and two),
	///     TID 5000 (OB-GYN ultrasound), PS3.4 F.7 (MPPS N-CREATE / N-SET) and J.3 (Storage Commitment N-ACTION).
	///
	/// C1 found three gaps, each skipped with its finding; C2 closed them and pins them here:
	///   F1 an IEEE 11073 unit in OBX-6 is read (an unknown one still refused, by its name);
	///   F2 HL7 escape sequences in a result's value are decoded;
	///   F3 a two-plane X-ray dose report is read plane by plane, each plane checked against its own events.
	public class HospitalDeviceConformanceTests
	{
		static string Hl7(params string[] segments) => string.Join("\r", segments) + "\r";

		// =====================================================================================================
		// HL7 vital signs — IHE PCD-01 (ORU^R01)
		// =====================================================================================================

		const string PcdMsh = "MSH|^~\\&|MONITOR_GW^0012345600000001^EUI-64|GW|||20261226101500+0000||ORU^R01^ORU_R01|CF0001|P|2.6|||AL|NE||8859/1|EN^English^ISO639||IHE_PCD_001^IHE PCD^1.3.6.1.4.1.19376.1.6.1.1.1^ISO";

		/// PCD TF-2 E.1.1 in shape: the MDS, VMD and channel rows (OBX-11 X, no value), then the metrics with their IEEE
		/// 11073 codes, dotted OBX-4 and units; status as given (the published example writes X on its metrics too).
		static string Pcd01(string status) => Hl7(
			PcdMsh,
			"PID|||MRN-T0001^^^^MR||Test^Patient||19610101|M",
			"PV1||I|ICU^R1^B1",
			"OBR|1||CF0001OBR|69965^MDC_DEV_MON_PHYSIO_MULTI_PARAM_MDS^MDC|||20261226101456+0000",
			"OBX|1|ST|69965^MDC_DEV_MON_PHYSIO_MULTI_PARAM_MDS^MDC|1.0.0.0|||||||X",
			"OBX|2|ST|70686^MDC_DEV_PRESS_BLD_NONINV_VMD^MDC|1.1.0.0|||||||X",
			"OBX|3|ST|70675^MDC_DEV_PULS_CHAN^MDC|1.1.1.0|||||||X",
			$"OBX|4|NM|150021^MDC_PRESS_BLD_NONINV_SYS^MDC|1.1.1.5|117|266016^MDC_DIM_MMHG^MDC|90-160||||{status}|||20261226101000+0000",
			$"OBX|5|NM|150022^MDC_PRESS_BLD_NONINV_DIA^MDC|1.1.1.6|82|266016^MDC_DIM_MMHG^MDC|||||{status}|||20261226101000+0000",
			$"OBX|6|NM|150023^MDC_PRESS_BLD_NONINV_MEAN^MDC|1.1.1.7|90|266016^MDC_DIM_MMHG^MDC|||||{status}|||20261226101000+0000",
			"OBX|7|ST|4262^MDC_DEV_ECG_VMD^MDC|1.2.0.0|||||||X",
			$"OBX|8|NM|147842^MDC_ECG_CARD_BEAT_RATE^MDC|1.2.1.1|80|264864^MDC_DIM_BEAT_PER_MIN^MDC|50-120||||{status}",
			$"OBX|9|NM|147232^MDC_ECG_TIME_PD_QT_GL^MDC|1.2.1.14|360|264338^MDC_DIM_MILLI_SEC^MDC|||||{status}",
			$"OBX|10|NM|151562^MDC_RESP_RATE^MDC|1.2.1.19|18|264928^MDC_DIM_RESP_PER_MIN^MDC|8-45||||{status}",
			$"OBX|11|ST|184327^MDC_ECG_STAT_RHY^MDC|1.2.1.21|MDC_ECG_SINUS_RHY||||||{status}",
			$"OBX|12|NM|150456^MDC_PULS_OXIM_SAT_O2^MDC|1.3.1.1|99|262688^MDC_DIM_PERCENT^MDC|90-100||||{status}",
			$"OBX|13|NM|150448^MDC_PULS_OXIM_PERF_REL^MDC|1.3.1.3|3.9|262656^MDC_DIM_DIMLESS^MDC|||||{status}");

		/// The same set with LOINC codes and UCUM units, as many monitors' gateways send it.
		static string Loinc(string msh = PcdMsh, string? when = null) => Hl7(
			msh,
			"PID|||MRN-T0001^^^^MR",
			"PV1||I|ICU^R1^B1",
			$"OBX|1|NM|8867-4^Heart rate^LN||72|/min^/min^UCUM|||||F|||{when}",
			"OBX|2|NM|59408-5^SpO2^LN||97|%^%^UCUM|||||F",
			"OBX|3|NM|9279-1^Respiratory rate^LN||16|/min^^UCUM|||||F",
			"OBX|4|NM|8480-6^Systolic BP^LN||120|mm[Hg]^^UCUM|||||F",
			"OBX|5|NM|8462-4^Diastolic BP^LN||80|mm[Hg]^^UCUM|||||F",
			"OBX|6|NM|8310-5^Body temperature^LN||36.8|Cel^^UCUM|||||F");

		[Fact]
		public void Pcd01_a_monitor_report_with_ieee_codes_and_ieee_units_gives_every_vital_sign()
		{
			var (set, why) = HospitalDeviceVitalRules.Parse(Pcd01("R"));
			Assert.Null(why);
			Assert.Equal(80, set!.HeartRate); Assert.Equal(18, set.RespRate); Assert.Equal(99, set.SpO2);
			Assert.Equal(117, set.SystolicBp); Assert.Equal(82, set.DiastolicBp);
			Assert.Empty(set.Left);
			Assert.Equal("B1", set.BedCode); Assert.Equal("R1", set.RoomCode); Assert.Equal("MRN-T0001", set.Mrn);
			Assert.Equal(new DateTime(2026, 12, 26, 10, 10, 0, DateTimeKind.Utc), set.TakenAt);
			Assert.Equal("MONITOR_GW", set.Device); Assert.Equal("CF0001", set.MessageId);
		}

		[Fact]
		public void Pcd01_a_temperature_in_ieee_degrees_celsius_is_read()
		{
			var (set, why) = HospitalDeviceVitalRules.Parse(Hl7(PcdMsh, "PV1||I|ICU^R1^B1",
				"OBX|1|NM|150364^MDC_TEMP_BODY^MDC|1.4.1.1|37.2|268192^MDC_DIM_DEGC^MDC|||||R"));
			Assert.Null(why);
			Assert.Equal(37.2m, set!.TempC);
		}

		[Fact]
		public void Pcd01_an_ieee_unit_not_read_is_refused_by_its_name()
		{
			var (set, why) = HospitalDeviceVitalRules.Parse(Hl7(PcdMsh, "PV1||I|ICU^R1^B1",
				"OBX|1|NM|147842^MDC_ECG_CARD_BEAT_RATE^MDC|1.2.1.1|80|264864^MDC_DIM_BEAT_PER_MIN^MDC|||||R",
				"OBX|2|NM|150456^MDC_PULS_OXIM_SAT_O2^MDC|1.3.1.1|99|3843^MDC_DIM_KILO_PASCAL^MDC|||||R"));
			Assert.Null(why);
			Assert.Equal(80, set!.HeartRate);
			Assert.Null(set.SpO2);
			Assert.Equal(HospitalDeviceVitalRules.Pack(HospitalDeviceVitalRules.LeftUnit, "SpO2", "MDC_DIM_KILO_PASCAL"), Assert.Single(set.Left));
			Assert.Equal("MDC_DIM_KILO_PASCAL", HospitalDeviceVitalRules.Results(Hl7(PcdMsh, "OBX|1|NM|150456^MDC_PULS_OXIM_SAT_O2^MDC|1.3.1.1|99|3843^MDC_DIM_KILO_PASCAL^MDC|||||R"))[0].Units);
		}

		[Fact]
		public void Pcd04_an_alarms_value_keeps_its_unit_as_ucum()
		{
			Assert.Equal("%", HospitalDeviceAlarmRules.Parse(Alarm("start", "active")).Alarm!.Unit);
		}

		[Fact]
		public void Pcd01_rows_marked_X_carry_no_value_and_are_not_read_as_vital_signs()
		{
			// Table B.8.5-11: X (and N) mean a missing value, OBX-5 empty. A value under X is not a measurement.
			var (set, why) = HospitalDeviceVitalRules.Parse(Pcd01("X"));
			Assert.Null(set);
			Assert.Equal("The message holds no vital signs", why);
		}

		[Fact]
		public void Loinc_codes_with_ucum_units_give_every_vital_sign()
		{
			var (set, why) = HospitalDeviceVitalRules.Parse(Loinc());
			Assert.Null(why);
			Assert.Equal(72, set!.HeartRate); Assert.Equal(97, set.SpO2); Assert.Equal(16, set.RespRate);
			Assert.Equal(120, set.SystolicBp); Assert.Equal(80, set.DiastolicBp); Assert.Equal(36.8m, set.TempC);
			Assert.Empty(set.Left);
			Assert.Equal(new DateTime(2026, 12, 26, 10, 15, 0, DateTimeKind.Utc), set.TakenAt);   // MSH-7, +0000
		}

		[Fact]
		public void A_message_in_its_mllp_envelope_is_read_as_the_message_inside()
		{
			var raw = "\u000B" + Loinc() + "\u001C\r";
			var (set, why) = HospitalDeviceVitalRules.Parse(raw);
			Assert.Null(why);
			Assert.Equal(72, set!.HeartRate);
			Assert.Equal(6, HospitalDeviceVitalRules.Results(raw).Count);
		}

		[Theory]
		[InlineData("\r\n")]
		[InlineData("\n")]
		public void Segments_ended_by_crlf_or_lf_are_read(string end)
		{
			var (set, why) = HospitalDeviceVitalRules.Parse(Loinc().Replace("\r", end));
			Assert.Null(why);
			Assert.Equal(120, set!.SystolicBp);
		}

		[Theory]
		[InlineData("20261226101530.1234+0300", "2026-12-26T07:15:30Z")]
		[InlineData("20261226101530-0600", "2026-12-26T16:15:30Z")]
		[InlineData("202612261015+0000", "2026-12-26T10:15:00Z")]
		public void A_time_with_an_offset_seconds_or_a_fraction_is_read_in_utc(string ts, string utc)
		{
			var (set, why) = HospitalDeviceVitalRules.Parse(Loinc(when: ts));
			Assert.Null(why);
			Assert.Equal(DateTime.Parse(utc, null, System.Globalization.DateTimeStyles.AdjustToUniversal), set!.TakenAt);
		}

		[Fact]
		public void A_message_with_its_own_separators_is_read_by_them()
		{
			var raw = Loinc().Replace('|', '#').Replace('^', '$');
			Assert.StartsWith("MSH#$~\\&#", raw);
			var (set, why) = HospitalDeviceVitalRules.Parse(raw);
			Assert.Null(why);
			Assert.Equal(97, set!.SpO2); Assert.Equal("B1", set.BedCode);
		}

		[Fact]
		public void A_v231_message_type_without_its_structure_is_read()
		{
			var (set, why) = HospitalDeviceVitalRules.Parse(Loinc(msh: "MSH|^~\\&|MONITOR_GW|GW|||20261226101500+0000||ORU^R01|CF0002|P|2.3.1"));
			Assert.Null(why);
			Assert.Equal(72, set!.HeartRate);
		}

		[Fact]
		public void The_oximeters_pulse_is_the_heart_rate_only_without_an_ecg()
		{
			var (set, why) = HospitalDeviceVitalRules.Parse(Hl7(PcdMsh, "PV1||I|ICU^R1^B1",
				"OBX|1|NM|149530^MDC_PULS_OXIM_PULS_RATE^MDC|1.3.1.2|76|/min|||||R",
				"OBX|2|NM|150456^MDC_PULS_OXIM_SAT_O2^MDC|1.3.1.1|98|%|||||R",
				"OBX|3|NM|150456^MDC_PULS_OXIM_SAT_O2^MDC|1.3.2.1|91|%|||||R"));
			Assert.Null(why);
			Assert.Equal(76, set!.HeartRate);
			Assert.Equal(98, set.SpO2);   // the first of two channels
		}

		[Fact]
		public void A_blood_pressure_with_one_half_is_left_out_and_named()
		{
			var (set, why) = HospitalDeviceVitalRules.Parse(Hl7(PcdMsh, "PV1||I|ICU^R1^B1",
				"OBX|1|NM|8867-4^HR^LN||70|/min|||||F",
				"OBX|2|NM|8480-6^SBP^LN||125|mm[Hg]|||||F"));
			Assert.Null(why);
			Assert.Null(set!.SystolicBp); Assert.Null(set.DiastolicBp);
			Assert.Single(set.Left);
			Assert.StartsWith(HospitalDeviceVitalRules.LeftRange, set.Left[0]);
		}

		[Fact]
		public void Fahrenheit_is_read_as_celsius_and_kilopascals_of_co2_as_mmhg()
		{
			var (set, why) = HospitalDeviceVitalRules.Parse(Hl7(PcdMsh, "PV1||I|OR^THEATRE1^1",
				"OBX|1|NM|8310-5^Temp^LN||98.6|[degF]|||||F",
				"OBX|2|NM|151708^MDC_AWAY_CO2_ET^MDC|1.5.1.1|5.3|kPa|||||R"));
			Assert.Null(why);
			Assert.Equal(37.0m, set!.TempC);
			Assert.Equal(40, set.EtCo2);
		}

		// =====================================================================================================
		// HL7 alarms — IHE PCD-04 (ORU^R40)
		// =====================================================================================================

		static string Alarm(string phase, string state) => Hl7(
			"MSH|^~\\&|MONITOR_GW^0012345600000001^EUI-64|GW|ACM_MGR^0012345600000002^EUI-64|HOSP|20261226101500-0600||ORU^R40^ORU_R40|AL0001|P|2.6|||AL|NE||UNICODE UTF-8|||IHE_PCD_ACM_001^IHE PCD^1.3.6.1.4.1.19376.1.6.4.4.1^ISO",
			"PID|||MRN-T0001^^^HOSP^PI||Test^Patient||19800101|M",
			"PV1||I|ICU^R1^B1",
			"OBR|1|1^MONITOR_GW^0012345600000001^EUI-64|1^MONITOR_GW^0012345600000001^EUI-64|196616^MDC_EVT_ALARM^MDC|||20261226101500-0600",
			"OBX|1|ST|196670^MDC_EVT_LO^MDC|1.3.1.150456.1|Low SpO2|||L~PM~SP|||F|||20261226101500-0600",
			"OBX|2|NM|150456^MDC_PULS_OXIM_SAT_O2^MDC|1.3.1.150456.2|88|262688^MDC_DIM_PERCENT^MDC|90-96||||F|||20261226101500-0600",
			$"OBX|3|ST|68481^MDC_ATTR_EVENT_PHASE^MDC|1.3.1.150456.3|{phase}||||||F",
			$"OBX|4|ST|68482^MDC_ATTR_ALARM_STATE^MDC|1.3.1.150456.4|{state}||||||F",
			"OBX|5|ST|68483^MDC_ATTR_ALARM_INACTIVATION_STATE|1.3.1.150456.5|enabled|||||F");

		static string Occlusion(string control, string phase, string state) => Hl7(
			$"MSH|^~\\&|PUMP_GW^0012345600000003^EUI-64|GW|ACM_MGR^0012345600000002^EUI-64|HOSP|20261226101500-0600||ORU^R40^ORU_R40|{control}|P|2.6|||AL|NE||ASCII|EN^English^ISO639||IHE_PCD_ACM_001^IHE PCD^1.3.6.1.4.1.19376.1.6.4.4.1^ISO",
			"PID|||MRN-T0001^^^HOSP^PI||Test^Patient||19800101|M",
			"PV1||I|ICU^10^1",
			$"OBR|1|{control}^PUMP_GW^0012345600000003^EUI-64|P0001_4^PUMP_GW^0012345600000003^EUI-64|196616^MDC_EVT_ALARM^MDC|||20261226101500-0600",
			"OBX|1|CWE|196616^MDC_EVT_ALARM^MDC|1.0.0.0.1|196940^MDC_EVT_FLUID_LINE_OCCL^MDC^^^^^^Occlusion|||ST|||F",
			"OBX|2|CWE|68480^MDC_ATTR_ALERT_SOURCE^MDC|1.0.0.0.2|69985^MDC_DEV_PUMP_INFUS_MDS^MDC||||||F|||20261226101500-0600",
			$"OBX|3|ST|68481^MDC_ATTR_EVENT_PHASE^MDC|1.0.0.0.3|{phase}||||||F",
			$"OBX|4|ST|68482^MDC_ATTR_ALARM_STATE^MDC|1.0.0.0.4|{state}||||||F");

		[Fact]
		public void Pcd04_a_numeric_alarm_gives_its_event_priority_kind_value_bed_and_time()
		{
			var raw = Alarm("start", "active");
			Assert.True(HospitalDeviceAlarmRules.IsAlarm(raw));
			var (a, why) = HospitalDeviceAlarmRules.Parse(raw);
			Assert.Null(why);
			Assert.Equal("MDC_EVT_LO", a!.Event); Assert.Equal("Low SpO2", a.EventText);
			Assert.Equal(HospitalAlarmPriority.Medium, a.Priority); Assert.Equal(HospitalAlarmKind.Patient, a.Kind);
			Assert.Equal("SPO2", a.Parameter); Assert.Equal(88m, a.Value);
			Assert.False(a.Ends);
			Assert.Equal("1", a.AlertId); Assert.Equal("B1", a.BedCode); Assert.Equal("MRN-T0001", a.Mrn);
			Assert.Equal(new DateTime(2026, 12, 26, 16, 15, 0, DateTimeKind.Utc), a.At);
		}

		[Fact]
		public void Pcd04_the_end_phase_or_the_inactive_state_ends_the_alarm()
		{
			Assert.True(HospitalDeviceAlarmRules.Parse(Alarm("end", "inactive")).Alarm!.Ends);
			Assert.True(HospitalDeviceAlarmRules.Parse(Alarm("continue", "inactive")).Alarm!.Ends);
			Assert.True(HospitalDeviceAlarmRules.Parse(Alarm("end", "active")).Alarm!.Ends);
		}

		[Fact]
		public void Pcd04_a_pump_occlusion_is_a_technical_alarm_its_start_and_end_one_alert()
		{
			var (start, w1) = HospitalDeviceAlarmRules.Parse(Occlusion("OC0001", "start", "active"));
			var (end, w2) = HospitalDeviceAlarmRules.Parse(Occlusion("OC0002", "end", "inactive"));
			Assert.Null(w1); Assert.Null(w2);
			Assert.Equal("MDC_EVT_FLUID_LINE_OCCL", start!.Event);
			Assert.Equal(HospitalAlarmKind.Technical, start.Kind);
			Assert.Equal(HospitalAlarmPriority.Low, start.Priority);   // no priority given: a technical alarm stays with the nurses
			Assert.False(start.Ends); Assert.True(end!.Ends);
			Assert.Equal("P0001_4", start.AlertId); Assert.Equal(start.AlertId, end.AlertId);   // OBR-3 is the alert, OBR-2 the message
			Assert.Equal("1", start.BedCode);
		}

		// =====================================================================================================
		// HL7 laboratory — IHE LAW (OUL^R22, QBP^Q11 WOS, ORL^O34)
		// =====================================================================================================

		const string LawMsh = "MSH|^~\\&|ANALYZER01|LAB|LIS|HOSP|20261226101500||{0}|{1}|P|2.5.1|||NE|AL||UNICODE UTF-8|||{2}^IHE";

		static string Oul(params string[] body) => Hl7(new[] { string.Format(LawMsh, "OUL^R22^OUL_R22", "OUL0001", "LAB-29"), "PID|||MRN-T0001^^^HOSP^MR||Test^Patient||19800101|M" }.Concat(body).ToArray());

		static readonly string[] Specimen16 =
		{
			"SPM|1|LAB-000016&LIS^SPEC01&ANALYZER01||SER^Serum^HL70487|||||||P",
			"OBX|1|NM|SPECVOL^Specimen volume^L||1.5|mL^mL^UCUM|||||F",
			"SAC|||SPEC01",
			"OBR|1|LAB-000016||2345-7^Glucose^LN",
			"ORC|SC||||CM",
			"OBX|1|NM|2345-7^Glucose^LN||95|mg/dL^mg/dL^UCUM|70-99|N|||F|||20261226101000",
			"OBX|2|NM|2951-2^Sodium^LN||140|mmol/L^mmol/L^UCUM|135-145|N|||F|||20261226101000",
		};

		[Fact]
		public void Law_an_oul_r22_specimen_becomes_the_result_message_the_laboratory_reads()
		{
			var raw = Oul(Specimen16);
			Assert.True(HospitalHl7.IsOul(raw));
			var (specs, device, control, why) = HospitalHl7.SplitOul(raw);
			Assert.Null(why);
			Assert.Equal("ANALYZER01", device); Assert.Equal("OUL0001", control);
			var s = Assert.Single(specs!);
			Assert.Equal("LAB-000016", s.Accession);
			Assert.Equal(new[] { "MRN-T0001" }, s.PatientIds);
			var (oru, w2) = HospitalHl7.ParseOru(s.Oru);
			Assert.Null(w2);
			Assert.Equal(new[] { "2345-7", "2951-2" }, oru!.Results.Select(r => r.Code));   // the specimen's own OBX (volume) is not a result
			Assert.Equal("mg/dL", oru.Results[0].Units); Assert.Equal("95", oru.Results[0].Value);
			Assert.All(oru.Results, r => Assert.True(HospitalHl7.Files(r)));
		}

		[Fact]
		public void Law_two_specimens_are_two_messages_each_with_its_own_results()
		{
			var raw = Oul(Specimen16.Concat(new[]
			{
				"SPM|2|^SPEC02&ANALYZER01||SER^Serum^HL70487|||||||P",
				"OBR|1|||718-7^Hemoglobin^LN",
				"OBX|1|NM|718-7^Hemoglobin^LN||13.5|g/dL^g/dL^UCUM|12-16|N|||F",
			}).ToArray());
			var (specs, _, _, why) = HospitalHl7.SplitOul(raw);
			Assert.Null(why);
			Assert.Equal(new[] { "LAB-000016", "SPEC02" }, specs!.Select(x => x.Accession));   // no placer id: the filler's
			Assert.Equal(2, HospitalHl7.ParseOru(specs[0].Oru).Message!.Results.Count);
			Assert.Single(HospitalHl7.ParseOru(specs[1].Oru).Message!.Results);
			Assert.NotEqual(HospitalHl7.ParseOru(specs[0].Oru).Message!.MessageId, HospitalHl7.ParseOru(specs[1].Oru).Message!.MessageId);
		}

		[Theory]
		[InlineData("F", true)]
		[InlineData("C", true)]
		[InlineData("P", false)]
		[InlineData("X", false)]
		public void Law_only_final_or_corrected_results_are_filed(string status, bool files)
		{
			var raw = Hl7("MSH|^~\\&|ANALYZER01|LAB|LIS|HOSP|20261226101500||ORU^R01^ORU_R01|R0001|P|2.5.1",
				"OBR|1|LAB-000016", $"OBX|1|NM|2345-7^Glucose^LN||95|mg/dL|||||{status}");
			Assert.Equal(files, HospitalHl7.Files(HospitalHl7.ParseOru(raw).Message!.Results[0]));
		}

		[Fact]
		public void A_text_result_with_hl7_escape_sequences_is_filed_as_the_analyser_meant_it()
		{
			var raw = Hl7("MSH|^~\\&|ANALYZER01|LAB|LIS|HOSP|20261226101500||ORU^R01^ORU_R01|R0002|P|2.5.1",
				"OBR|1|LAB-000016",
				"OBX|1|ST|5778-6^Color of Urine^LN||Yellow \\T\\ clear|||||F",
				"OBX|2|ST|5767-9^Appearance of Urine^LN||Turbid\\F\\hazy \\S\\ see note|||||F",
				"OBX|3|ST|NOTE^Note^L||path C:\\E\\temp|||||F");
			var (m, why) = HospitalHl7.ParseOru(raw);
			Assert.Null(why);
			Assert.Equal("Yellow & clear", m!.Results[0].Value);
			Assert.Equal("Turbid|hazy ^ see note", m.Results[1].Value);
			Assert.Equal("path C:\\temp", m.Results[2].Value);
		}

		[Theory]
		[InlineData("QBP^Q11^QBP_Q11")]
		[InlineData("QBP^WOS^QBP_Q11")]
		public void Law_a_work_order_step_query_names_its_specimen(string type)
		{
			var raw = Hl7(string.Format(LawMsh, type, "Q0001", "LAB-27"),
				"QPD|WOS^Work Order Step^IHE_LABTF|TAG0001|LAB-000016&LIS^SPEC01&ANALYZER01",
				"RCP|I||R");
			Assert.True(HospitalHl7.IsQbp(raw));
			var (q, device, control, tag, why) = HospitalHl7.ParseQbp(raw);
			Assert.Null(why);
			Assert.Equal("ANALYZER01", device); Assert.Equal("Q0001", control); Assert.Equal("TAG0001", tag);
			Assert.Equal("WOS", q!.QueryName);
			Assert.Equal(new[] { "LAB-000016" }, q.Request.Specimens);
		}

		[Fact]
		public void Law_a_query_naming_only_the_analysers_specimen_id_asks_for_it()
		{
			var raw = Hl7(string.Format(LawMsh, "QBP^Q11^QBP_Q11", "Q0002", "LAB-27"),
				"QPD|WOS^Work Order Step^IHE_LABTF|TAG0002|^SPEC01&ANALYZER01", "RCP|I||R");
			Assert.Equal(new[] { "SPEC01" }, HospitalHl7.ParseQbp(raw).Query!.Request.Specimens);
		}

		[Fact]
		public void Law_an_orl_naming_its_error_by_obr_refuses_that_test()
		{
			var raw = Hl7(string.Format(LawMsh, "ORL^O34^ORL_O42", "ORL0001", "LAB-28"),
				"MSA|AE|OML0001",
				"ERR||OBR^2|103^Table value not found^HL70357|E||||Test not on this analyser",
				"PID|||MRN-T0001^^^HOSP^MR",
				"SPM|1|LAB-000016&LIS||SER",
				"ORC|OK", "OBR|1|LAB-000016||GLU^Glucose^L",
				"ORC|OK", "OBR|2|LAB-000016||NA^Sodium^L");
			var a = HospitalHl7.ParseOrl(raw, new[] { "GLU", "NA" });
			Assert.NotNull(a);
			Assert.Equal("AE", a!.Code); Assert.Equal("OML0001", a.Control);
			var r = Assert.Single(a.Refused);
			Assert.Equal("NA", r.Code); Assert.Equal("Test not on this analyser", r.Why);
		}

		[Fact]
		public void Law_an_orl_marking_an_order_unable_to_accept_refuses_that_test()
		{
			var raw = Hl7(string.Format(LawMsh, "ORL^O34^ORL_O42", "ORL0002", "LAB-28"),
				"MSA|AE|OML0002",
				"SPM|1|LAB-000016&LIS||SER",
				"ORC|OK", "OBR|1|LAB-000016||GLU^Glucose^L",
				"ORC|UA", "OBR|2|LAB-000016||NA^Sodium^L");
			var a = HospitalHl7.ParseOrl(raw, new[] { "GLU", "NA" });
			Assert.Equal(new[] { "NA" }, a!.Refused.Select(x => x.Code));
			Assert.Equal("unable to accept", a.Refused[0].Why);
		}

		// =====================================================================================================
		// ASTM — E1381 / LIS01-A2 framing, E1394 / LIS2-A2 records
		// =====================================================================================================

		static readonly string AstmResults = string.Join("\r",
			"H|\\^&|||ANALYSER01^1.0^SN0001|||||||P|LIS2-A2|20261226101500",
			"P|1||MRN-T0001||Test^Patient||19800101|M",
			"O|1|LAB-000016||^^^GLU\\^^^NA\\^^^K|R|20261226100000|||||N||||SERUM",
			"R|1|^^^GLU|5.4|mmol/L|3.9-6.1|N||F||||20261226101200",
			"R|2|^^^NA|140|mmol/L|135-145|N||F||||20261226101200",
			"R|3|^^^K|4.1|mmol/L|3.5-5.1|N||F||||20261226101200",
			"C|1|I|Sample checked|G",
			"L|1|N") + "\r";

		static void AssertTheThreeResults(string text)
		{
			var (m, why) = HospitalAstm.Parse(text);
			Assert.Null(why);
			Assert.Equal("ANALYSER01", m!.Device); Assert.Null(m.ControlId);
			var o = Assert.Single(m.Orders);
			Assert.Equal("LAB-000016", o.Specimen);
			Assert.Equal(new[] { "GLU", "NA", "K" }, o.Results.Select(r => r.Code));
			Assert.Equal(new[] { "5.4", "140", "4.1" }, o.Results.Select(r => r.Value));
			Assert.All(o.Results, r => { Assert.Equal("mmol/L", r.Units); Assert.Equal("N", r.Flag); Assert.Equal("F", r.Status); });
			Assert.Equal("3.9-6.1", o.Results[0].Range);
		}

		static byte[] Session(IEnumerable<byte[]> frames)
		{
			var b = new List<byte> { HospitalAstm.Enq };
			foreach (var f in frames) b.AddRange(f);
			b.Add(HospitalAstm.Eot);
			return b.ToArray();
		}

		[Fact]
		public void Astm_a_results_message_gives_its_analyser_order_and_results()
		{
			Assert.True(HospitalAstm.Looks(AstmResults));
			Assert.False(HospitalAstmQuery.Looks(AstmResults));
			AssertTheThreeResults(AstmResults);
		}

		[Fact]
		public void Astm_the_same_message_over_the_link_is_acknowledged_frame_by_frame_and_read_whole()
		{
			var frames = HospitalAstm.Frames(AstmResults);
			Assert.Equal(8, frames.Count);
			var rx = new HospitalAstmReceiver(); var got = new List<string>();
			var reply = rx.Feed(Session(frames), got);
			Assert.Equal(Enumerable.Repeat(HospitalAstm.Ack, 1 + frames.Count), reply);
			AssertTheThreeResults(Assert.Single(got));
			Assert.False(rx.InTransfer);
		}

		[Fact]
		public void Astm_a_record_longer_than_a_frame_goes_on_in_etb_frames_and_is_joined()
		{
			string note = new string('x', 300);
			var msg = AstmResults.Replace("C|1|I|Sample checked|G", "C|1|I|" + note + "|G");
			var frames = HospitalAstm.Frames(msg);
			Assert.Contains(frames, f => f[^5] == HospitalAstm.Etb);
			var got = new List<string>();
			new HospitalAstmReceiver().Feed(Session(frames), got);
			Assert.Contains("C|1|I|" + note + "|G\r", Assert.Single(got));
			AssertTheThreeResults(got[0]);
		}

		[Fact]
		public void Astm_frame_numbers_run_1_to_7_then_0_and_every_frame_is_taken()
		{
			var msg = "H|\\^&|||ANALYSER01\rO|1|LAB-000016||^^^GLU\r" + string.Concat(Enumerable.Range(1, 9).Select(i => $"R|{i}|^^^T{i}|{i}|mmol/L||N||F\r")) + "L|1|N\r";
			var frames = HospitalAstm.Frames(msg);
			Assert.Equal((byte)'0', frames[7][1]);   // the 8th frame
			var got = new List<string>();
			var reply = new HospitalAstmReceiver().Feed(Session(frames), got);
			Assert.DoesNotContain(HospitalAstm.Nak, reply);
			Assert.Equal(9, HospitalAstm.Parse(Assert.Single(got)).Message!.Orders[0].Results.Count);
		}

		[Fact]
		public void Astm_a_frame_with_a_wrong_checksum_is_refused_and_taken_when_sent_again()
		{
			var frames = HospitalAstm.Frames(AstmResults);
			var bad = (byte[])frames[2].Clone();
			bad[^4] = (byte)(bad[^4] == (byte)'0' ? '1' : '0');
			var rx = new HospitalAstmReceiver(); var got = new List<string>();
			var reply = new List<byte>();
			reply.AddRange(rx.Feed(new[] { HospitalAstm.Enq }, got));
			foreach (var f in frames.Take(2)) reply.AddRange(rx.Feed(f, got));
			reply.AddRange(rx.Feed(bad, got));
			Assert.Equal(HospitalAstm.Nak, reply[^1]);
			foreach (var f in frames.Skip(2)) reply.AddRange(rx.Feed(f, got));
			rx.Feed(new[] { HospitalAstm.Eot }, got);
			AssertTheThreeResults(Assert.Single(got));
		}

		[Fact]
		public void Astm_a_frame_sent_again_after_a_lost_ack_is_acknowledged_and_not_taken_twice()
		{
			var frames = HospitalAstm.Frames(AstmResults);
			var seq = frames.Take(3).Append(frames[2]).Concat(frames.Skip(3));
			var got = new List<string>();
			var reply = new HospitalAstmReceiver().Feed(Session(seq), got);
			Assert.DoesNotContain(HospitalAstm.Nak, reply);
			AssertTheThreeResults(Assert.Single(got));
		}

		[Fact]
		public void Astm_a_checksum_in_lower_case_hex_is_accepted()
		{
			var frames = HospitalAstm.Frames(AstmResults).Select(f =>
			{
				var c = (byte[])f.Clone();
				for (int k = c.Length - 4; k < c.Length - 2; k++) if (c[k] is >= (byte)'A' and <= (byte)'F') c[k] = (byte)(c[k] + 32);
				return c;
			}).ToList();
			var got = new List<string>();
			Assert.DoesNotContain(HospitalAstm.Nak, new HospitalAstmReceiver().Feed(Session(frames), got));
			AssertTheThreeResults(Assert.Single(got));
		}

		[Fact]
		public void Astm_a_header_with_other_separators_is_read_by_them()
		{
			var msg = "H!@^&!!!ANALYSER02^2.0\rP!1\rO!1!LAB-000017!!^^^GLU!R\rR!1!^^^GLU!5.4!mmol/L!3.9-6.1!N!!F\rL!1!N\r";
			var (m, why) = HospitalAstm.Parse(msg);
			Assert.Null(why);
			Assert.Equal("ANALYSER02", m!.Device);
			var r = Assert.Single(Assert.Single(m.Orders).Results);
			Assert.Equal("GLU", r.Code); Assert.Equal("5.4", r.Value); Assert.Equal("3.9-6.1", r.Range);
		}

		[Fact]
		public void Astm_escape_sequences_are_decoded_with_the_headers_escape_character()
		{
			var msg = "H|\\^&|||ANALYSER01\rO|1|LAB-000016||^^^ABO\rR|1|^^^ABO|A&S&Pos&F&RhD|||N||F\rL|1|N\r";
			Assert.Equal("A^Pos|RhD", HospitalAstm.Parse(msg).Message!.Orders[0].Results[0].Value);
		}

		[Fact]
		public void Astm_two_orders_in_one_message_are_two_specimens()
		{
			var msg = "H|\\^&|||ANALYSER01\rP|1\rO|1|LAB-000016||^^^GLU\rR|1|^^^GLU|5.4|mmol/L||N||F\rP|2\rO|1|LAB-000018||^^^GLU\rR|1|^^^GLU|6.1|mmol/L||N||\rL|1|N\r";
			var (m, why) = HospitalAstm.Parse(msg);
			Assert.Null(why);
			Assert.Equal(new[] { "LAB-000016", "LAB-000018" }, m!.Orders.Select(o => o.Specimen));
			Assert.Equal("F", HospitalAstm.Status(m.Orders[1].Results[0].Status));   // no status given: final
			Assert.Equal("ASTM-" + m.Fingerprint + "-2", HospitalAstm.ControlId(m, 1));
		}

		[Theory]
		[InlineData("Q|1|^LAB-000016||^^^ALL||||||||O", new[] { "LAB-000016" })]
		[InlineData("Q|1|^LAB-000016\\^LAB-000017||^^^ALL||||||||O", new[] { "LAB-000016", "LAB-000017" })]
		[InlineData("Q|1|^LAB-000016^0001^1^1||^^^ALL||||||||O", new[] { "LAB-000016" })]
		[InlineData("Q|1|^LAB-000016||^^^ALL||||||||A", new string[0])]
		public void Astm_a_host_query_names_the_specimens_it_asks_about(string q, string[] specimens)
		{
			var msg = "H|\\^&|||ANALYSER01^1.0\r" + q + "\rL|1|N\r";
			Assert.True(HospitalAstmQuery.Looks(msg));
			var (r, why) = HospitalAstmQuery.Parse(msg);
			Assert.Null(why);
			Assert.Equal("ANALYSER01", r!.Device);
			Assert.Equal(specimens, r.Specimens);
		}

		// =====================================================================================================
		// POCT1-A2 — OBS.R01, HEL.R01 and the conversation's bytes
		// =====================================================================================================

		static string Obs(string body) =>
			"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<OBS.R01>\n" +
			"  <HDR><HDR.message_type V=\"OBS.R01\"/><HDR.control_id V=\"10001\"/><HDR.version_id V=\"POCT1\"/><HDR.creation_dttm V=\"2026-12-26T10:15:00+03:00\"/></HDR>\n" +
			body + "\n</OBS.R01>";

		static string PatientSvc(string value = "5.4", string unit = "mmol/L") =>
			"  <SVC>\n    <SVC.role_cd V=\"OBS\"/>\n    <SVC.observation_dttm V=\"2026-12-26T10:14:00+03:00\"/>\n" +
			"    <PT>\n      <PT.patient_id V=\"MRN-T0001\"/>\n" +
			$"      <OBS><OBS.observation_id V=\"GLU\" SN=\"LOCAL\" SV=\"1.0\"/><OBS.value V=\"{value}\" U=\"{unit}\"/><OBS.normal_lo-hi_limit V=\"3.9-6.1\"/></OBS>\n" +
			"    </PT>\n    <OPR><OPR.operator_id V=\"OP0001\"/></OPR>\n  </SVC>";

		[Fact]
		public void Poct_an_observation_message_gives_the_patient_operator_time_and_result()
		{
			var xml = Obs(PatientSvc());
			Assert.True(HospitalPoct.Looks(xml));
			var (m, why) = HospitalPoct.Parse(xml);
			Assert.Null(why);
			Assert.Equal(HospitalPoct.Observations, m!.Type); Assert.Equal("10001", m.ControlId);
			var t = Assert.Single(m.Tests);
			Assert.Equal(HospitalPoct.PatientRole, t.Role); Assert.Equal("MRN-T0001", t.PatientId); Assert.Equal("OP0001", t.Operator);
			Assert.Equal(new DateTime(2026, 12, 26, 7, 14, 0, DateTimeKind.Utc), t.ObservedAt);
			var o = Assert.Single(t.Observations);
			Assert.Equal(("GLU", "5.4", "mmol/L", "3.9-6.1"), (o.Code, o.Value, o.Units, o.Range));
		}

		[Fact]
		public void Poct_a_quality_control_test_beside_a_patient_test_keeps_its_role()
		{
			var qc = "  <SVC><SVC.role_cd V=\"LQC\"/><SVC.observation_dttm V=\"2026-12-26T10:10:00+03:00\"/>" +
				"<OBS><OBS.observation_id V=\"GLU\"/><OBS.value V=\"2.2\" U=\"mmol/L\"/></OBS></SVC>\n";
			var (m, why) = HospitalPoct.Parse(Obs(qc + PatientSvc()));
			Assert.Null(why);
			Assert.Equal(new[] { "LQC", "OBS" }, m!.Tests.Select(t => t.Role));
			Assert.Null(m.Tests[0].PatientId);
		}

		[Fact]
		public void Poct_a_result_that_is_not_a_number_is_kept_as_text()
		{
			var (m, why) = HospitalPoct.Parse(Obs(PatientSvc(value: "HI")));
			Assert.Null(why);
			Assert.Equal("HI", m!.Tests[0].Observations[0].Value);
			Assert.Contains("|ST|GLU^GLU||HI|", HospitalPoct.ToHl7(m, 0, "POC-0001", "LAB-000020", new DateTime(2026, 12, 26, 7, 15, 0, DateTimeKind.Utc)));
		}

		[Fact]
		public void Poct_a_hello_names_the_device()
		{
			var xml = "<HEL.R01><HDR><HDR.message_type V=\"HEL.R01\"/><HDR.control_id V=\"1\"/><HDR.version_id V=\"POCT1\"/></HDR>" +
				"<DEV><DEV.device_id V=\"POC-0001\"/><DEV.vendor_id V=\"VENDOR01\"/><DEV.model_id V=\"MODEL01\"/></DEV></HEL.R01>";
			var (m, why) = HospitalPoct.Parse(xml);
			Assert.Null(why);
			Assert.Equal(HospitalPoct.Hello, m!.Type); Assert.Equal("POC-0001", m.Device);
		}

		[Fact]
		public void Poct_two_documents_split_anywhere_even_inside_a_character_are_each_read_whole()
		{
			var hello = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><HEL.R01><HDR><HDR.message_type V=\"HEL.R01\"/><HDR.control_id V=\"1\"/></HDR></HEL.R01>";
			var bytes = Encoding.UTF8.GetBytes(hello + "\r\n" + Obs(PatientSvc(unit: "\u00B5mol/L")));
			int cut = Array.IndexOf(bytes, (byte)0xC2) + 1;   // between the two bytes of µ
			var rx = new HospitalPoctReceiver(); var docs = new List<string>();
			rx.Feed(bytes.AsSpan(0, cut), docs);
			Assert.Single(docs);
			rx.Feed(bytes.AsSpan(cut), docs);
			Assert.Equal(2, docs.Count);
			Assert.Equal("\u00B5mol/L", HospitalPoct.Parse(docs[1]).Message!.Tests[0].Observations[0].Units);
		}

		// =====================================================================================================
		// DICOM — radiation dose SR, OB-GYN ultrasound SR, MPPS, Storage Commitment
		// =====================================================================================================

		static DicomDataset Code(string v, string scheme = "DCM", string? meaning = null) =>
			new() { { DicomTag.CodeValue, v }, { DicomTag.CodingSchemeDesignator, scheme }, { DicomTag.CodeMeaning, meaning ?? v } };

		static DicomDataset Num(string code, string value, string unit, string scheme = "DCM", params DicomDataset[] children)
		{
			var mv = new DicomDataset { { DicomTag.NumericValue, value } };
			mv.Add(new DicomSequence(DicomTag.MeasurementUnitsCodeSequence, Code(unit, "UCUM")));
			var it = new DicomDataset { { DicomTag.RelationshipType, "CONTAINS" }, { DicomTag.ValueType, "NUM" } };
			it.Add(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code(code, scheme)));
			it.Add(new DicomSequence(DicomTag.MeasuredValueSequence, mv));
			if (children.Length > 0) it.Add(new DicomSequence(DicomTag.ContentSequence, children));
			return it;
		}

		static DicomDataset Coded(string concept, string value, string scheme = "DCM", string conceptScheme = "DCM", string? meaning = null)
		{
			var it = new DicomDataset { { DicomTag.RelationshipType, "CONTAINS" }, { DicomTag.ValueType, "CODE" } };
			it.Add(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code(concept, conceptScheme)));
			it.Add(new DicomSequence(DicomTag.ConceptCodeSequence, Code(value, scheme, meaning)));
			return it;
		}

		static DicomDataset Text(string concept, string value, string scheme = "LN")
		{
			var it = new DicomDataset { { DicomTag.RelationshipType, "HAS OBS CONTEXT" }, { DicomTag.ValueType, "TEXT" }, { DicomTag.TextValue, value } };
			it.Add(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code(concept, scheme)));
			return it;
		}

		static DicomDataset Container(string code, params DicomDataset[] children)
		{
			var it = new DicomDataset { { DicomTag.RelationshipType, "CONTAINS" }, { DicomTag.ValueType, "CONTAINER" } };
			it.Add(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code(code)));
			it.Add(new DicomSequence(DicomTag.ContentSequence, children));
			return it;
		}

		static DicomDataset Sr(string sopClass, string template, string title, params DicomDataset[] children)
		{
			var ds = new DicomDataset
			{
				{ DicomTag.SOPClassUID, sopClass }, { DicomTag.SOPInstanceUID, "1.2.826.0.1.3680043.10.126." + template },
				{ DicomTag.Modality, "SR" }, { DicomTag.ValueType, "CONTAINER" }, { DicomTag.ContinuityOfContent, "SEPARATE" },
			};
			ds.Add(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code(title)));
			ds.Add(new DicomSequence(DicomTag.ContentTemplateSequence, new DicomDataset { { DicomTag.MappingResource, "DCMR" }, { DicomTag.TemplateIdentifier, template } }));
			ds.Add(new DicomSequence(DicomTag.ContentSequence, children));
			return ds;
		}

		static DicomDataset CtAcquisition(string ctdi, string dlp) => Container("113819",
			Coded("113820", "113804", meaning: "Sequenced Acquisition"),
			Coded("123014", "51185008", "SCT", meaning: "Chest"),
			Container("113822", Num("113824", "5.2", "s"), Num("113825", "300", "mm")),
			Container("113829", Num("113830", ctdi, "mGy"), Num("113838", dlp, "mGy.cm"), Coded("113835", "113691", meaning: "IEC Body Dosimetry Phantom")),
			Container("113900", Num("113904", "50", "mGy")));   // the dose check's alert value: not a dose given

		[Fact]
		public void Tid10011_a_ct_dose_report_as_a_scanner_writes_it_gives_its_dlp_ctdivol_events_and_region()
		{
			var ds = Sr(HospitalDicomDoseRules.SopClass, "10011", "113701",
				Coded("121058", "P5-08000", "SRT", meaning: "Computed Tomography X-Ray"),
				Container("113811", Num("113812", "2", "{events}"), Num("113813", "610", "mGy.cm")),
				CtAcquisition("12.3", "300"), CtAcquisition("8", "310"));
			var (r, why) = HospitalDicomDoseRules.Read(ds);
			Assert.Null(why);
			Assert.True(r!.Ct);
			Assert.Equal(610.0m, r.Dlp); Assert.False(r.DlpSummed); Assert.Equal(12.30m, r.CtdiVol);
			Assert.Equal(2, r.EventCount); Assert.Equal("Chest", r.Region);
		}

		static DicomDataset Plane(string plane, string dap, string rp, string fluoro) => Container("113702",
			Coded("113764", plane), Num("113722", dap, "Gy.m2"), Num("113725", rp, "Gy"), Num("113730", fluoro, "s"));

		static DicomDataset XrEvent(string plane, string dap) => Container("113706",
			Coded("113764", plane), Coded("123014", "51185008", "SCT", meaning: "Chest"), Num("122130", dap, "Gy.m2"), Num("113738", "0.01", "Gy"));

		[Fact]
		public void Tid10001_a_single_plane_dose_report_gives_its_dap_reference_point_dose_and_fluoroscopy_time()
		{
			var ds = Sr(HospitalDicomDoseRules.SopClass, "10001", "113701",
				Plane("113622", "0.0025", "0.12", "300"), XrEvent("113622", "0.0015"), XrEvent("113622", "0.0010"));
			var (r, why) = HospitalDicomDoseRules.Read(ds);
			Assert.Null(why);
			Assert.False(r!.Ct);
			Assert.Equal(25.00m, r.Dap); Assert.Equal(120.00m, r.DoseRpMgy); Assert.Equal(300, r.FluoroSeconds); Assert.Equal(2, r.EventCount);
		}

		[Fact]
		public void Tid10001_a_two_plane_dose_report_gives_the_total_of_both_planes()
		{
			// TID 10002: one Accumulated X-Ray Dose container a plane (Acquisition Plane A 113620, B 113621)
			var ds = Sr(HospitalDicomDoseRules.SopClass, "10001", "113701",
				Plane("113620", "0.0020", "0.10", "200"), Plane("113621", "0.0010", "0.05", "100"),
				XrEvent("113620", "0.0012"), XrEvent("113620", "0.0008"), XrEvent("113621", "0.0010"));
			var (r, why) = HospitalDicomDoseRules.Read(ds);
			Assert.Null(why);
			Assert.Equal(30.00m, r!.Dap); Assert.Equal(150.00m, r.DoseRpMgy); Assert.Equal(300, r.FluoroSeconds); Assert.Equal(3, r.EventCount);
		}

		[Fact]
		public void Tid10001_a_plane_whose_total_disagrees_with_its_own_events_is_still_refused()
		{
			// plane A's total (20) matches the sum of ALL events (12 + 8), but its own events give 12 only
			var ds = Sr(HospitalDicomDoseRules.SopClass, "10001", "113701",
				Plane("113620", "0.0020", "0.10", "200"), Plane("113621", "0.0008", "0.05", "100"),
				XrEvent("113620", "0.0012"), XrEvent("113621", "0.0008"));
			Assert.Equal(string.Format(HospitalDicomDoseRules.Disagree, "DAP"), HospitalDicomDoseRules.Read(ds).Refusal);
		}

		static DicomDataset Derived(string meaning) => Coded("121401", "R-00317", "SRT", meaning: meaning);

		[Fact]
		public void Tid5000_an_ob_report_in_centimetres_and_weeks_gives_its_measures_in_mm_g_and_days()
		{
			var ds = Sr(HospitalDicomMeasureRules.SopClasses[1], "5000", "125000",
				Container("125008", Num("11878-6", "1", "{fetuses}", "LN")),
				Container("125002",
					Container("125005",
						Num("11820-8", "8.95", "cm", "LN", Derived("Mean")), Num("11820-8", "8.90", "cm", "LN"), Num("11820-8", "9.00", "cm", "LN"),
						Num("11984-2", "32.1", "cm", "LN"), Num("11979-2", "30.2", "cm", "LN"), Num("11963-6", "6.8", "cm", "LN")),
					Num("11727-5", "2400", "g", "LN"), Num("11888-5", "35", "wk", "LN")));
			var (r, why) = HospitalDicomMeasureRules.Read(ds);
			Assert.Null(why);
			Assert.Equal(1, r!.FetusCount);
			var by = r.Measures.ToDictionary(m => m.Measure, m => m.Value);
			Assert.Equal(89.5m, by[HospitalRadMeasure.Bpd]); Assert.Equal(321m, by[HospitalRadMeasure.Hc]);
			Assert.Equal(302m, by[HospitalRadMeasure.Ac]); Assert.Equal(68m, by[HospitalRadMeasure.Fl]);
			Assert.Equal(2400m, by[HospitalRadMeasure.Efw]); Assert.Equal(245m, by[HospitalRadMeasure.Ga]);
		}

		[Fact]
		public void Tid5000_twins_each_named_by_its_fetus_id_keep_their_own_measures()
		{
			DicomDataset Fetus(string id, string bpd) => Container("125002", Text("11951-1", id), Container("125005", Num("11820-8", bpd, "mm", "LN")));
			var ds = Sr(HospitalDicomMeasureRules.SopClasses[0], "5000", "125000",
				Container("125008", Num("11878-6", "2", "{fetuses}", "LN")), Fetus("A", "88"), Fetus("B", "86"));
			var (r, why) = HospitalDicomMeasureRules.Read(ds);
			Assert.Null(why);
			Assert.Equal(2, r!.FetusCount);
			Assert.Equal(new[] { ("A", 88m), ("B", 86m) }, r.Measures.Select(m => (m.Fetus, m.Value)));
		}

		static DicomDataset Images(int n) => new()
		{
			{ DicomTag.SeriesInstanceUID, "1.2.826.0.1.3680043.10.126.9." + n },
		};

		[Fact]
		public void Mpps_an_n_create_names_its_accession_patient_and_start()
		{
			var ds = new DicomDataset
			{
				{ DicomTag.PerformedProcedureStepStatus, "IN PROGRESS" }, { DicomTag.PatientID, "MRN-T0001" },
				{ DicomTag.PerformedProcedureStepStartDate, "20261226" }, { DicomTag.PerformedProcedureStepStartTime, "101530.123456" },
				{ DicomTag.PerformedProcedureStepID, "PPS0001" }, { DicomTag.Modality, "CT" },
			};
			ds.Add(new DicomSequence(DicomTag.ScheduledStepAttributesSequence, new DicomDataset
			{
				{ DicomTag.AccessionNumber, "RAD-000031" }, { DicomTag.StudyInstanceUID, "1.2.826.0.1.3680043.10.126.1" },
				{ DicomTag.ScheduledProcedureStepID, "SPS0001" },
			}));
			var m = HospitalDicomMppsRules.Read(ds);
			Assert.Equal(HospitalRadMppsState.InProgress, HospitalDicomMppsRules.State(m.State));
			Assert.Equal("RAD-000031", m.Accession); Assert.Equal("MRN-T0001", m.PatientId);
			Assert.Equal(DateTime.SpecifyKind(new DateTime(2026, 12, 26, 10, 15, 30), DateTimeKind.Local).ToUniversalTime(), m.StartedAt);
			Assert.Null(m.EndedAt);
		}

		[Fact]
		public void Mpps_an_n_set_completed_counts_its_series_and_images()
		{
			DicomDataset Series(int images)
			{
				var s = Images(images);
				s.Add(new DicomSequence(DicomTag.ReferencedImageSequence, Enumerable.Range(1, images).Select(k => new DicomDataset
				{
					{ DicomTag.ReferencedSOPClassUID, "1.2.840.10008.5.1.4.1.1.2" }, { DicomTag.ReferencedSOPInstanceUID, $"1.2.826.0.1.3680043.10.126.{images}.{k}" },
				}).ToArray()));
				return s;
			}
			var ds = new DicomDataset
			{
				{ DicomTag.PerformedProcedureStepStatus, "COMPLETED" },
				{ DicomTag.PerformedProcedureStepEndDate, "20261226" }, { DicomTag.PerformedProcedureStepEndTime, "1032" },
			};
			ds.Add(new DicomSequence(DicomTag.PerformedSeriesSequence, Series(3), Series(2)));
			var m = HospitalDicomMppsRules.Read(ds);
			Assert.Equal(HospitalRadMppsState.Completed, HospitalDicomMppsRules.State(m.State));
			Assert.Equal(2, m.Series); Assert.Equal(5, m.Images);
			Assert.Equal(DateTime.SpecifyKind(new DateTime(2026, 12, 26, 10, 32, 0), DateTimeKind.Local).ToUniversalTime(), m.EndedAt);
		}

		[Fact]
		public void Mpps_a_discontinued_step_gives_its_reason()
		{
			var ds = new DicomDataset { { DicomTag.PerformedProcedureStepStatus, "DISCONTINUED" } };
			ds.Add(new DicomSequence(DicomTag.PerformedProcedureStepDiscontinuationReasonCodeSequence, Code("110514", "DCM", "Incorrect worklist entry selected")));
			var m = HospitalDicomMppsRules.Read(ds);
			Assert.Equal(HospitalRadMppsState.Discontinued, HospitalDicomMppsRules.State(m.State));
			Assert.Equal("110514", m.ReasonCode); Assert.Equal("Incorrect worklist entry selected", m.ReasonText);
		}

		static DicomDataset CommitAsk(bool withStep)
		{
			var ds = new DicomDataset { { DicomTag.TransactionUID, "1.2.826.0.1.3680043.10.126.77" } };
			ds.Add(new DicomSequence(DicomTag.ReferencedSOPSequence,
				new DicomDataset { { DicomTag.ReferencedSOPClassUID, "1.2.840.10008.5.1.4.1.1.2" }, { DicomTag.ReferencedSOPInstanceUID, "1.2.826.0.1.3680043.10.126.3.1" } },
				new DicomDataset { { DicomTag.ReferencedSOPClassUID, "1.2.840.10008.5.1.4.1.1.2" }, { DicomTag.ReferencedSOPInstanceUID, "1.2.826.0.1.3680043.10.126.3.2" } }));
			if (withStep)
				ds.Add(new DicomSequence(DicomTag.ReferencedPerformedProcedureStepSequence, new DicomDataset
				{ { DicomTag.ReferencedSOPClassUID, "1.2.840.10008.3.1.2.3.3" }, { DicomTag.ReferencedSOPInstanceUID, "1.2.826.0.1.3680043.10.126.88" } }));
			return ds;
		}

		[Fact]
		public void Commitment_an_n_action_names_its_transaction_and_pictures_and_is_taken()
		{
			var a = HospitalDicomCommitRules.Read(CommitAsk(false));
			Assert.Equal("1.2.826.0.1.3680043.10.126.77", a.TransactionUid);
			Assert.Equal(new[] { "1.2.826.0.1.3680043.10.126.3.1", "1.2.826.0.1.3680043.10.126.3.2" }, a.Pictures.Select(p => p.SopInstance));
			Assert.Null(a.StepUid);
			Assert.Null(HospitalDicomCommitRules.Refusal(a));
		}

		[Fact]
		public void Commitment_an_n_action_naming_its_performed_step_keeps_it()
		{
			var a = HospitalDicomCommitRules.Read(CommitAsk(true));
			Assert.Equal("1.2.826.0.1.3680043.10.126.88", a.StepUid);
			Assert.Null(HospitalDicomCommitRules.Refusal(a));
		}
	}
}
