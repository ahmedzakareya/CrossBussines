using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// SQL-137 — infusion pumps and ventilators, READ ONLY (the device-linking study, phase 5). A pump's and a
	// ventilator's message (IHE PCD-01: one OBR group a device, IEEE 11073 MDC names) is read value by value in its unit;
	// what the simulated pair sends meets the same parser; nothing is charted and nothing goes back to a device.
	// DATABASE-FREE.
	public sealed class HospitalTherapyDeviceTests
	{
		private static readonly DateTime Now = new(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);

		private const string Pcd01 =
			"MSH|^~\\&|GW-ICU-3|ICU|CROSSBUSINESS|HOSPITAL|20261223100000+0000||ORU^R01^ORU_R01|PCD-77|P|2.6\r" +
			"PID|1||MRN-100003^^^HOSP||PATIENT^THREE\r" +
			"PV1|1|I|^^103-A\r" +
			"OBR|1|||PUMP^Infusion pump|||20261223095900+0000\r" +
			"OBX|1|ST|MDC_DRUG_NAME_TYPE^Drug^MDC||Noradrenaline 4 mg/50 mL||||||F\r" +
			"OBX|2|NM|157784^MDC_FLOW_FLUID_PUMP^MDC||6.5|265266^MDC_DIM_MILLI_L_PER_HR^MDC|||||F\r" +
			"OBX|3|NM|MDC_VOL_FLUID_DELIV^Volume infused^MDC||42|mL|||||F\r" +
			"OBX|4|NM|MDC_VOL_FLUID_TBI^VTBI^MDC||50|mL|||||F\r" +
			"OBX|5|CWE|MDC_PUMP_STAT^State^MDC||inf^Infusing^MDC||||||F\r" +
			"OBR|2|||VENT^Ventilator|||20261223095900+0000\r" +
			"OBX|6|ST|MDC_VENT_MODE^Mode^MDC||SIMV||||||F\r" +
			"OBX|7|NM|MDC_VENT_RESP_RATE^RR^MDC||16|/min|||||F\r" +
			"OBX|8|NM|151980^MDC_VOL_AWAY_TIDAL^MDC||0.48|L|||||F\r" +
			"OBX|9|NM|151976^MDC_PRESS_AWAY_END_EXP_POS^MDC||6|mbar|||||F\r" +
			"OBX|10|NM|MDC_CONC_AWAY_O2_INSP^FiO2^MDC||140|%|||||F\r" +
			"OBX|11|NM|MDC_PRESS_AWAY_INSP_PEAK^Ppeak^MDC||22|kPa|||||F\r";

		[Fact]
		public void A_pump_and_a_ventilator_are_read_each_in_its_group_and_its_unit()
		{
			var (m, why) = HospitalTherapyRules.Parse(Pcd01);
			Assert.Null(why);
			Assert.Equal(("GW-ICU-3", "PCD-77", "103-A", "MRN-100003"), (m!.Device, m.MessageId, m.BedCode, m.Mrn));
			Assert.Equal(new DateTime(2026, 12, 23, 9, 59, 0, DateTimeKind.Utc), m.TakenAt);
			Assert.Equal(2, m.Sets.Count);
			var pump = m.Sets[0];
			Assert.Equal(HospitalTherapyDeviceKind.Pump, pump.Kind);
			Assert.Equal(("Noradrenaline 4 mg/50 mL", 6.5m, 42m, 50m, "Infusing"), (pump.Drug, pump.RateMlH, pump.VolumeInfusedMl, pump.VtbiMl, pump.PumpState));   // a unit by its MDC number; a coded state by its text
			Assert.Empty(pump.Left);
			var vent = m.Sets[1];
			Assert.Equal(HospitalTherapyDeviceKind.Ventilator, vent.Kind);
			Assert.Equal(("SIMV", 16m, 480m, 6.1m), (vent.VentMode, vent.RespRate, vent.TidalVolumeMl, vent.PeepCmH2O));   // litres to mL, mbar to cmH2O
			Assert.Null(vent.FiO2Pct);    // 140% is no FiO2: left out, named
			Assert.Null(vent.PeakCmH2O);  // kPa is not read: left out, named
			Assert.Equal(new[] { "{0}: {1} is out of range\tFiO2\t140", "{0}: in {1}\tPpeak\tkPa" }, vent.Left);
		}

		[Fact]
		public void Without_an_OBR_name_the_values_say_which_device_it_is_and_a_message_with_neither_is_refused()
		{
			const string head = "MSH|^~\\&|VENT-9|ICU|X|H|20261223100000||ORU^R01|C1|P|2.6\rPID|1||MRN-1\r";
			var (m, _) = HospitalTherapyRules.Parse(head + "OBR|1\rOBX|1|NM|MDC_VOL_AWAY_TIDAL^VT^MDC||450|mL|||||F\rOBX|2|NM|MDC_CONC_AWAY_O2_INSP^FiO2^MDC||35|%|||||F\r");
			Assert.Equal(HospitalTherapyDeviceKind.Ventilator, Assert.Single(m!.Sets).Kind);
			Assert.Equal(HospitalTherapyRules.NoSets, HospitalTherapyRules.Parse(head + "OBR|1\rOBX|1|NM|8867-4^HR^LN||80|/min|||||F\r").Refusal);   // a monitor's value is not a pump's
			Assert.Equal(HospitalTherapyRules.NoneRead, HospitalTherapyRules.Parse(head + "OBR|1|||PUMP\rOBX|1|NM|MDC_FLOW_FLUID_PUMP^Rate^MDC||9000|mL/h|||||F\r").Refusal);
			Assert.Equal(HospitalTherapyRules.NoSets, HospitalTherapyRules.Parse(head + "OBR|1|||PUMP\rOBX|1|NM|MDC_FLOW_FLUID_PUMP^Rate^MDC||5|mL/h|||||X\r").Refusal);   // a struck result is not read
			Assert.Equal("Only result messages (ORU^R01) are read", HospitalTherapyRules.Parse("MSH|^~\\&|P|I|X|H|20261223||ADT^A01|C|P|2.6\r").Refusal);
			Assert.Equal("The message is empty", HospitalTherapyRules.Parse(" ").Refusal);
		}

		[Fact]
		public void The_acknowledgement_only_says_the_message_was_read()
		{
			Assert.Equal(("AA", (string?)null), HospitalTherapyRules.Ack(HospitalTherapyReadingStatus.Shown, null));
			Assert.Equal(("AE", "FiO2: 140 is out of range"), HospitalTherapyRules.Ack(HospitalTherapyReadingStatus.Shown, "{0}: {1} is out of range\tFiO2\t140"));
			Assert.Equal(("AA", (string?)null), HospitalTherapyRules.Ack(HospitalTherapyReadingStatus.Duplicate, null));
			Assert.Equal("AR", HospitalTherapyRules.Ack(HospitalTherapyReadingStatus.Refused, "Nobody is in bed {0}\t9-Z\t").Code);
		}

		[Fact]
		public void A_reading_reads_in_one_line_by_the_bedside_abbreviations()
		{
			Assert.Equal("Propofol 1% · 12.5 mL/h · 42.0 mL infused · VTBI 50.0 mL · Infusing", HospitalTherapyRules.Line(new HospitalTherapyReading
			{ DeviceKind = HospitalTherapyDeviceKind.Pump, Drug = "Propofol 1%", RateMlH = 12.5m, VolumeInfusedMl = 42m, VtbiMl = 50m, PumpState = "Infusing" }));
			Assert.Equal("PC-AC · RR 16 · VT 480 mL · PEEP 6 cmH2O · FiO2 40% · Ppeak 22.5 cmH2O", HospitalTherapyRules.Line(new HospitalTherapyReading
			{ DeviceKind = HospitalTherapyDeviceKind.Ventilator, VentMode = "PC-AC", RespRate = 16m, TidalVolumeMl = 480m, PeepCmH2O = 6m, FiO2Pct = 40m, PeakCmH2O = 22.5m }));
		}

		[Fact]
		public void What_the_simulated_pair_sends_meets_the_same_parser_inside_an_ordinary_setting()
		{
			Assert.Equal(HospitalInterfaceKind.TherapyDevices, HospitalSimulatedKind.InterfaceKind(HospitalSimulatedKind.Therapy));
			Assert.Null(HospitalDeviceSimulatorRules.CreateRefusal(true, HospitalInterfaceKind.TherapyDevices));
			for (int seed = 0; seed < 40; seed++)
			{
				var raw = HospitalDeviceSimulatorRules.Therapy("SIM-1", "MRN|3", "103^A", Now, new Random(seed));
				var (m, why) = HospitalTherapyRules.Parse(raw);
				Assert.Null(why);
				Assert.True(HospitalDeviceSimulatorRules.IsSimulated(m!.Device));
				Assert.Equal(("MRN3", "103A"), (m.Mrn, m.BedCode));   // HL7 delimiters cannot break the message open
				Assert.Equal(new[] { HospitalTherapyDeviceKind.Pump, HospitalTherapyDeviceKind.Ventilator }, m.Sets.Select(s => s.Kind));
				var p = m.Sets[0]; var v = m.Sets[1];
				Assert.Empty(p.Left); Assert.Empty(v.Left);
				Assert.NotNull(p.Drug); Assert.InRange(p.RateMlH!.Value, 4.5m, 12m); Assert.Equal(50m, p.VtbiMl); Assert.True(p.VolumeInfusedMl < p.VtbiMl);
				Assert.InRange(v.RespRate!.Value, 14m, 18m); Assert.InRange(v.TidalVolumeMl!.Value, 420m, 520m); Assert.InRange(v.PeepCmH2O!.Value, 5m, 8m);
				Assert.InRange(v.FiO2Pct!.Value, 30m, 45m); Assert.InRange(v.PeakCmH2O!.Value, 18m, 26m);
			}
		}

		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root not found");
		}

		[Fact]
		public void The_slice_creates_what_the_model_reads_and_takes_every_interface_kind()
		{
			var model = HospitalSliceParity.Model(HospitalTherapyReadingModel.Configure);
			var s = HospitalSliceParity.Slice("hospital_therapy_devices.sql");
			HospitalSliceParity.NamesItsTable(model, s, typeof(HospitalTherapyReading), "HospitalTherapyReadings");
			HospitalSliceParity.ColumnsMatch(model, s, typeof(HospitalTherapyReading), "HospitalTherapyReadings");
			var check = Regex.Match(s, @"CK_HospitalInterfaces_Kind CHECK \(Kind IN \(([^)]*)\)\)").Groups[1].Value;
			Assert.Equal(HospitalInterfaceKind.All.OrderBy(x => x), check.Split(',').Select(x => x.Trim().Trim('\'')).OrderBy(x => x));
			foreach (var k in HospitalTherapyDeviceKind.All.Concat(HospitalTherapyReadingStatus.All)) Assert.Contains("'" + k + "'", s);
			Assert.Contains("\"sliceId\": \"SQL-137\"", File.ReadAllText(Path.Combine(Root(), "governance", "registry", "sql-slices.json")));
		}

		[Fact]
		public void Nothing_is_charted_and_only_a_confirmed_programme_goes_back_to_a_pump()
		{
			string root = Root();
			string Src(string p) => File.ReadAllText(Path.Combine(root, p));
			// the readings are only listed; the screen's two POSTs are SQL-141's: a programme sent from a verified order, and the
			// gateway of a real pump interface. Nothing else goes back to a device from here.
			var screen = Src("CrossBuy/Controllers/HospitalController.TherapyDevices.cs");
			Assert.Contains("[HttpGet(\"Wards/Pumps\")]", screen);
			Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(screen, "HttpPost").Count);
			Assert.Contains("[HttpPost(\"Wards/Pumps/Program\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Admit)]", screen);
			Assert.Contains("[HttpPost(\"Interfaces/{id:int}/PumpGateway\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]", screen);
			// the service writes its own readings only: no observation, no task, no outbound message
			var svc = Src("CrossBuy/BL/Hospital/HospitalTherapyDevices.cs");
			foreach (var w in new[] { "HospitalObservation", "RecordAsync", "TcpClient", "HttpClient", "Mllp" }) Assert.DoesNotContain(w, svc);
			var inbound = Src("CrossBuy/BL/Hospital/HospitalMllpListener.cs");
			Assert.Contains("HospitalInterfaceKind.VitalSigns, HospitalInterfaceKind.TherapyDevices }", inbound);
			Assert.Contains("HospitalInterfaceKind.TherapyDevices ? await TherapyAsync(", inbound);
			Assert.Matches(@"\[HttpPost\(""\{code\}/therapy""\)\][\s\S]{0,200}OpenAsync\(code, HospitalInterfaceKind\.TherapyDevices, ct\)", Src("CrossBuy/Controllers/HospitalInterfaceApiController.cs"));
			foreach (var r in new[] { "", ".en", ".ar", ".fr" })
			{
				var resx = Src("CrossBuy/Resources/HospitalResources" + r + ".resx");
				foreach (var k in new[] { "ifk:TherapyDevices", "tdk:Pump", "tdk:Ventilator", "tds:Shown", "tds:Refused", "tds:Duplicate", "Pumps and ventilators", "Read only",
					HospitalTherapyRules.NoSets, HospitalTherapyRules.NoneRead, HospitalDeviceSimulatorRules.NotSimulable, HospitalDeviceSimulator.NotAdmittedTherapy })
					Assert.Contains("name=\"" + k + "\"", resx);
			}
		}
	}
}
