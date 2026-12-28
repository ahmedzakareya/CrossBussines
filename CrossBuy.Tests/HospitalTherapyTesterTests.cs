using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// p148: the interface screen's "Test a message" refused pump and ventilator interfaces ("This interface does not
	// receive results"), so a gateway's first message could only be tried live on a patient. The tester now reads such a
	// message line by line through the therapy import's own rules (parameter, unit, range) and places it by bed and file
	// number as a monitor's set is. Nothing is saved. Pure: no database.
	public class HospitalTherapyTesterTests
	{
		private static string Src(params string[] p)
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			return File.ReadAllText(Path.Combine(new[] { root, "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");   // a Windows checkout is CRLF
		}

		private const string Pump =
			"MSH|^~\\&|PUMP-GW|ICU|CB|HOSP|20261228100000||ORU^R01^ORU_R01|T1|P|2.6\r" +
			"PID|1||MRN-100004^^^HOSP\rPV1|1|I|^^B-12\r" +
			"OBR|1|||69986^MDC_DEV_PUMP_INFUS_VMD^MDC\r" +
			"OBX|1|ST|MDC_DRUG_NAME_TYPE^Drug||Heparin||||||F\r" +
			"OBX|2|NM|157784^MDC_FLOW_FLUID_PUMP^MDC||12.5|265266^MDC_DIM_MILLI_L_PER_HR^MDC|||||F\r" +
			"OBX|3|NM|MDC_VOL_FLUID_TBI^VTBI||250|L/h|||||F\r" +
			"OBX|4|NM|MDC_FLOW_FLUID_PUMP^Rate||5000|mL/h|||||F\r" +
			"OBX|5|NM|MDC_VOL_FLUID_DELIV^Volume||40|mL|||||X\r" +
			"OBX|6|NM|MDC_TEMP_BODY^Temp||37|Cel|||||F\r" +
			"OBX|7|NM|MDC_VOL_FLUID_DELIV^Volume||abc|mL|||||F\r";

		[Fact]
		public void Each_line_is_read_by_the_therapy_rules()
		{
			var lines = HospitalHl7TesterRules.TherapyLines(HospitalDeviceVitalRules.Results(Pump));
			Assert.Equal(7, lines.Count);
			Assert.Equal(("DRUG", (string?)null), (lines[0].Field, lines[0].Problem));
			Assert.Equal(("RATE", (string?)null), (lines[1].Field, lines[1].Problem));   // a unit sent by its MDC number
			Assert.Equal(HospitalObxProblem.UnitNotRead, lines[2].Problem);              // L/h is not a volume
			Assert.Equal(HospitalObxProblem.OutOfRange, lines[3].Problem);               // 5000 mL/h
			Assert.Equal(HospitalObxProblem.NotFinal, lines[4].Problem);                 // X: passed over by the import
			Assert.Equal((null, HospitalObxProblem.NotRecognised), (lines[5].Field, lines[5].Problem));
			Assert.Equal(HospitalObxProblem.NotRecognised, lines[6].Problem);             // not a number
		}

		[Fact]
		public void The_message_parses_as_the_import_parses_it()
		{
			var (msg, why) = HospitalTherapyRules.Parse(Pump);
			Assert.Null(why);
			Assert.Equal(("PUMP-GW", "T1", "B-12", "MRN-100004"), (msg!.Device, msg.MessageId, msg.BedCode, msg.Mrn));
			Assert.Equal(12.5m, Assert.Single(msg.Sets).RateMlH);
		}

		[Fact]
		public void A_ventilator_line_and_its_units()
		{
			const string vent = "MSH|^~\\&|VENT|ICU|CB|HOSP|20261228100000||ORU^R01|V1|P|2.6\rOBR|1|||VENT\r" +
				"OBX|1|NM|MDC_PRESS_AWAY_END_EXP_POS^PEEP||8|mbar|||||F\rOBX|2|NM|MDC_CONC_AWAY_O2_INSP^FiO2||15|%|||||F\r";
			var lines = HospitalHl7TesterRules.TherapyLines(HospitalDeviceVitalRules.Results(vent));
			Assert.Equal(("PEEP", (string?)null), (lines[0].Field, lines[0].Problem));
			Assert.Equal(HospitalObxProblem.OutOfRange, lines[1].Problem);   // FiO2 below 21 %
		}

		[Fact]
		public void Pumps_are_tested_imaging_is_not()
		{
			Assert.True(HospitalHl7TesterRules.Takes(HospitalInterfaceKind.TherapyDevices));
			Assert.False(HospitalHl7TesterRules.Takes(HospitalInterfaceKind.ImagingWorklist));
			Assert.False(HospitalHl7TesterRules.Takes(HospitalInterfaceKind.ClinicalRead));
		}

		[Fact]
		public void The_service_routes_pumps_and_places_them_as_monitors()
		{
			var s = Src("BL", "Hospital", "HospitalHl7Tester.cs");
			Assert.Contains("if (itf.Kind == HospitalInterfaceKind.TherapyDevices) return await TherapyAsync(ctx.CompanyId, raw!, ct);", s);
			Assert.Contains("var (who, refuse) = await PlaceAsync(co, msg.BedCode, msg.Mrn, msg.TakenAt, ct);", s);
			Assert.Contains("var (who, refuse) = await PlaceAsync(co, set.BedCode, set.Mrn, set.TakenAt, ct);", s);
		}

		[Theory]
		[InlineData("ar")]
		[InlineData("en")]
		[InlineData("fr")]
		public void Every_field_and_the_new_problem_are_said(string lang)
		{
			var x = Src("Resources", "HospitalResources." + lang + ".resx");
			foreach (var k in new[] { "RATE", "VOL", "VTBI", "DRUG", "STATE", "MODE", "RR", "VT", "PEEP", "FIO2", "PEAK" })
				Assert.Contains("<data name=\"obx:" + k + "\"", x);
			Assert.Contains("<data name=\"" + HospitalObxProblem.UnitNotRead + "\"", x);
		}
	}
}
