using System.Reflection;
using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Controllers;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace CrossBuy.Tests
{
	// SQL-141 — the pump link both ways (IHE PIV). A programme is written as IHE PCD-03 writes it (RGV^O15, AL/AL, the
	// drug and volume and rate in RXG, the rate and volume as IEEE 11073 OBX); the pump's acknowledgement decides its fate;
	// the pump's next reading matches it or not; the simulated pump's answer and its running reading meet the same
	// parsers the real ones do; a gateway is host:port; the screen's doors carry the rights they need.
	// DATABASE-FREE.
	public sealed class HospitalPumpProgramTests
	{
		private static readonly DateTime Now = new(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);

		private static string[] Seg(string raw, string id) => raw.Split('\r').First(s => s.StartsWith(id + "|", StringComparison.Ordinal)).Split('|');

		[Fact]
		public void A_programme_is_an_rgv_o15_with_the_drug_volume_and_rate()
		{
			var raw = HospitalPumpProgramRules.Build("PRG1", "PUMP-07", "MRN-100003", "103-A", 15, "Furosemide", "40 mg", 12.5m, 250m, Now);
			var msh = Seg(raw, "MSH");
			Assert.Equal("RGV^O15^RGV_O15", msh[8]);
			Assert.Equal("PRG1", msh[9]);
			Assert.Equal("PUMP-07", msh[4]);
			Assert.Equal("AL", msh[14]); Assert.Equal("AL", msh[15]);
			Assert.StartsWith("IHE_PCD_RGV_O15", msh[20]);
			Assert.Equal("MRN-100003^^^HOSP", Seg(raw, "PID")[3]);
			Assert.Equal("^^103-A", Seg(raw, "PV1")[3]);
			Assert.Equal("15^HOSPITAL", Seg(raw, "ORC")[2]);
			var rxg = Seg(raw, "RXG");
			Assert.Equal("^Furosemide 40 mg^HOSP", rxg[4]);
			Assert.Equal("250", rxg[5]);
			Assert.Equal("12.5", rxg[15]);
			Assert.StartsWith("mL/h", rxg[16]);
			Assert.Contains("|157784^MDC_FLOW_FLUID_PUMP^MDC|1.1.1.1|12.5|", raw);
			Assert.Contains("MDC_VOL_FLUID_TBI", raw);
		}

		[Fact]
		public void Without_a_volume_the_programme_has_no_vtbi_and_text_is_escaped()
		{
			var raw = HospitalPumpProgramRules.Build("PRG2", "PUMP-07", "MRN-1", null, 3, "A|B^C", null, 5m, null, Now);
			Assert.DoesNotContain("MDC_VOL_FLUID_TBI", raw);
			Assert.Equal("", Seg(raw, "RXG")[5]);
			Assert.Equal("", Seg(raw, "PV1")[3]);
			Assert.Equal(6, raw.Split('\r', StringSplitOptions.RemoveEmptyEntries).Length);   // MSH PID PV1 ORC RXG and the rate's OBX
			Assert.DoesNotContain("A|B", raw);
		}

		[Theory]
		[InlineData(null, 1, HospitalPumpProgramRules.ChoosePump)]
		[InlineData(" ", 1, HospitalPumpProgramRules.ChoosePump)]
		[InlineData("P", 0, HospitalPumpProgramRules.ChooseOrder)]
		[InlineData("P", 3, null)]
		public void A_programme_names_a_pump_and_an_order(string? device, int order, string? why) =>
			Assert.Equal(why, HospitalPumpProgramRules.Refusal(device, order));

		[Theory]
		[InlineData("80 mL/h", 80.0)]
		[InlineData("12.5 ml/hr", 12.5)]
		[InlineData("Normal saline 1000 mL at 125 mL per hour", 125.0)]
		[InlineData("٨٠ مل/ساعة", 80.0)]
		[InlineData("4,5 ml/h", 4.5)]
		[InlineData("40 mg", null)]
		[InlineData("80 mL", null)]
		[InlineData("80 mL/hrs2", null)]
		[InlineData(null, null)]
		public void The_rate_is_read_from_what_the_doctor_wrote(string? dose, double? rate) =>
			Assert.Equal((decimal?)rate, HospitalPumpProgramRules.RateOf(dose));

		private static HospitalMedOrder Order(string dose = "80 mL/h", string route = HospitalMedRoute.Intravenous, string status = HospitalMedOrderStatus.Active,
			bool asNeeded = false, string? mode = null, DateTime? signed = null, DateTime? stopped = null) =>
			new() { ID = 15, Drug = "Normal saline 0.9%", Dose = dose, Route = route, Status = status, AsNeeded = asNeeded, OrderMode = mode, SignedAt = signed, StoppedAt = stopped };

		[Fact]
		public void Only_a_verified_order_with_the_doctors_rate_goes_to_a_pump()
		{
			Assert.Null(HospitalPumpProgramRules.OrderRefusal(Order()));
			Assert.Equal(HospitalPumpProgramRules.OrderGone, HospitalPumpProgramRules.OrderRefusal(Order(status: HospitalMedOrderStatus.Stopped)));
			Assert.Equal(HospitalPumpProgramRules.OrderGone, HospitalPumpProgramRules.OrderRefusal(Order(stopped: Now)));
			Assert.Equal(HospitalPumpProgramRules.OrderGone, HospitalPumpProgramRules.OrderRefusal(Order(route: HospitalMedRoute.Oral)));
			Assert.Equal(HospitalPumpProgramRules.AsNeeded, HospitalPumpProgramRules.OrderRefusal(Order(asNeeded: true)));
			Assert.Equal(HospitalPumpProgramRules.NotSigned, HospitalPumpProgramRules.OrderRefusal(Order(mode: "Verbal")));   // not yet signed by the doctor
			Assert.Null(HospitalPumpProgramRules.OrderRefusal(Order(mode: "Verbal", signed: Now)));
			Assert.Equal(HospitalPumpProgramRules.NoRate, HospitalPumpProgramRules.OrderRefusal(Order(dose: "40 mg")));   // no rate: the nurse may not supply one
			Assert.Equal(HospitalPumpProgramRules.RateRule, HospitalPumpProgramRules.OrderRefusal(Order(dose: "1200 mL/h")));
			Assert.Equal(HospitalPumpProgramRules.RateRule, HospitalPumpProgramRules.OrderRefusal(Order(dose: "0 mL/h")));
		}

		[Fact]
		public void The_input_carries_no_rate_or_dose_of_its_own()
		{
			var names = typeof(HospitalPumpProgramInput).GetProperties().Select(x => x.Name).OrderBy(x => x).ToArray();
			Assert.Equal(new[] { "Device", "OrderId" }, names);
		}

		[Fact]
		public void A_gateway_of_another_company_or_of_a_simulated_or_off_interface_is_never_used()
		{
			var i = new HospitalInterface { ID = 9, CompanyId = 1, Kind = HospitalInterfaceKind.TherapyDevices, IsActive = true };
			var g = new HospitalPumpGateway { InterfaceId = 9, CompanyId = 1, Host = "10.0.0.5", Port = 2575 };
			Assert.Same(g, HospitalPumpProgramRules.GatewayFor(1, i, g));
			Assert.Null(HospitalPumpProgramRules.GatewayFor(2, i, g));   // the caller's company is another
			Assert.Null(HospitalPumpProgramRules.GatewayFor(1, i, new HospitalPumpGateway { InterfaceId = 9, CompanyId = 2, Host = "10.0.0.5", Port = 2575 }));
			Assert.Null(HospitalPumpProgramRules.GatewayFor(1, new HospitalInterface { ID = 9, CompanyId = 2, Kind = HospitalInterfaceKind.TherapyDevices, IsActive = true }, g));
			Assert.Null(HospitalPumpProgramRules.GatewayFor(1, i, new HospitalPumpGateway { InterfaceId = 8, CompanyId = 1, Host = "10.0.0.5", Port = 2575 }));
			Assert.Null(HospitalPumpProgramRules.GatewayFor(1, new HospitalInterface { ID = 9, CompanyId = 1, Kind = HospitalInterfaceKind.TherapyDevices, IsActive = false }, g));
			Assert.Null(HospitalPumpProgramRules.GatewayFor(1, new HospitalInterface { ID = 9, CompanyId = 1, Kind = HospitalInterfaceKind.TherapyDevices, IsActive = true, IsSimulated = true }, g));
			Assert.Null(HospitalPumpProgramRules.GatewayFor(1, new HospitalInterface { ID = 9, CompanyId = 1, Kind = HospitalInterfaceKind.VitalSigns, IsActive = true }, g));
			Assert.Null(HospitalPumpProgramRules.GatewayFor(1, i, null));   // no default host
			Assert.Null(HospitalPumpProgramRules.GatewayFor(1, i, new HospitalPumpGateway { InterfaceId = 9, CompanyId = 1, Host = " ", Port = 2575 }));
		}

		[Theory]
		[InlineData("MSH|^~\\&|P|||||ACK|1|P|2.6\rMSA|AA|PRG1\r", "AA", null, HospitalPumpProgramStatus.Accepted)]
		[InlineData("\vMSH|^~\\&|P|||||ACK|1|P|2.6\rMSA|AR|PRG1|Above the limit\r\u001c\r", "AR", "Above the limit", HospitalPumpProgramStatus.Rejected)]
		[InlineData("MSH|^~\\&|P|||||ACK|1|P|2.6\rMSA|AE|PRG1|Unknown drug\r", "AE", "Unknown drug", HospitalPumpProgramStatus.Rejected)]
		[InlineData("", null, null, HospitalPumpProgramStatus.Failed)]
		[InlineData("MSH|^~\\&|P|||||ORU|1|P|2.6\r", null, null, HospitalPumpProgramStatus.Failed)]
		public void The_pumps_acknowledgement_decides(string reply, string? code, string? text, string status)
		{
			var (c, t) = HospitalPumpProgramRules.Answer(reply);
			Assert.Equal(code, c); Assert.Equal(text, t);
			Assert.Equal(status, HospitalPumpProgramRules.Status(c));
		}

		[Fact]
		public void The_pumps_reading_matches_or_says_why_not()
		{
			Assert.Null(HospitalPumpProgramRules.Mismatch("Furosemide", 12.5m, "Furosemide 40 mg", 12.5m));
			Assert.Null(HospitalPumpProgramRules.Mismatch("Noradrenaline 4 mg/50 mL", 6m, "NORADRENALINE", 6.04m));
			Assert.Null(HospitalPumpProgramRules.Mismatch("Heparin sodium", 2m, "Heparin 25000 units/50 mL", 2m));
			Assert.Equal("The pump did not report its rate", HospitalPumpProgramRules.Mismatch("Furosemide", 12.5m, "Furosemide", null));
			Assert.Equal("The pump did not report the drug", HospitalPumpProgramRules.Mismatch("Furosemide", 12.5m, null, 12.5m));
			var rate = HospitalPumpProgramRules.Mismatch("Furosemide", 12.5m, "Furosemide", 125m)!;
			var (k, a) = HospitalDeviceVitalRules.Unpack(rate);
			Assert.Equal("The pump runs at {0} mL/h, the programme says {1} mL/h", k);
			Assert.Equal(new[] { "125", "12.5" }, a);
			var drug = HospitalPumpProgramRules.Mismatch("Furosemide", 12.5m, "Propofol 1%", 12.5m)!;
			Assert.Equal("The pump shows {0}, the programme says {1}", HospitalDeviceVitalRules.Unpack(drug).Key);
		}

		[Theory]
		[InlineData(HospitalPumpProgramStatus.Accepted, true, null)]
		[InlineData(HospitalPumpProgramStatus.Verified, true, null)]      // the simulated pump's reading already matched it
		[InlineData(HospitalPumpProgramStatus.Rejected, false, "The pump refused the programme: {0}")]
		[InlineData(HospitalPumpProgramStatus.Failed, false, "The pump could not be reached: {0}")]
		public void A_taken_programme_is_never_told_as_a_pump_out_of_reach(string status, bool ok, string? error)
		{
			var r = HospitalPumpProgramRules.Outcome(status, 9, "Above the drug library limit", "AR", null);
			Assert.Equal(ok, r.Ok);
			Assert.Equal(error, r.Error);
			if (ok) Assert.Equal(9, r.Id);
		}

		[Theory]
		[InlineData("10.0.0.5:2575", "10.0.0.5", 2575)]
		[InlineData(" pumps.hospital.local:6661 ", "pumps.hospital.local", 6661)]
		[InlineData("10.0.0.5", null, 0)]
		[InlineData("10.0.0.5:0", null, 0)]
		[InlineData("10.0.0.5:70000", null, 0)]
		[InlineData(":2575", null, 0)]
		[InlineData("a b:2575", null, 0)]
		[InlineData("http://x:2575", null, 0)]
		public void A_gateway_is_host_and_port(string text, string? host, int port)
		{
			var g = HospitalPumpProgramRules.Gateway(text);
			if (host == null) Assert.Null(g);
			else { Assert.Equal(host, g!.Value.Host); Assert.Equal(port, g.Value.Port); }
		}

		[Fact]
		public void The_simulated_pump_takes_a_rate_within_its_library_and_refuses_one_above()
		{
			var raw = HospitalPumpProgramRules.Build("PRG9", "SIMULATED-PUMP-VENT", "MRN-1", "103-A", 1, "Furosemide", null, 12m, null, Now);
			var (ok, _) = HospitalPumpProgramRules.Answer(HospitalDeviceSimulatorRules.PumpAnswer(raw, 12m, Now));
			Assert.Equal("AA", ok);
			var (no, why) = HospitalPumpProgramRules.Answer(HospitalDeviceSimulatorRules.PumpAnswer(raw, 600m, Now));
			Assert.Equal("AR", no);
			Assert.Equal("Above the drug library limit (500 mL/h)", why);
			Assert.Contains("|PRG9", HospitalDeviceSimulatorRules.PumpAnswer(raw, 12m, Now));   // MSA-2 names the programme
		}

		[Fact]
		public void The_simulated_pump_reports_what_it_was_sent_and_that_reading_matches()
		{
			var raw = HospitalDeviceSimulatorRules.PumpRunning("SIM-1", "MRN-100003", "103-A", "Furosemide 40 mg", 12.5m, 250m, Now);
			var (m, why) = HospitalTherapyRules.Parse(raw);
			Assert.Null(why);
			var s = Assert.Single(m!.Sets);
			Assert.Equal(HospitalTherapyDeviceKind.Pump, s.Kind);
			Assert.Equal("Furosemide 40 mg", s.Drug);
			Assert.Equal(12.5m, s.RateMlH);
			Assert.Equal(250m, s.VtbiMl);
			Assert.True(HospitalDeviceSimulatorRules.IsSimulated(m.Device));
			Assert.Null(HospitalPumpProgramRules.Mismatch("Furosemide", 12.5m, s.Drug, s.RateMlH));
		}

		[Fact]
		public void Programming_a_pump_needs_admit_and_its_gateway_needs_manage()
		{
			static string? Perm(string name) => typeof(HospitalController).GetMethod(name)!.GetCustomAttribute<HospitalPermAttribute>()!.PermissionAction;
			Assert.Equal(HospitalActions.Admit, Perm(nameof(HospitalController.TherapyDevices)));
			Assert.Equal(HospitalActions.Admit, Perm(nameof(HospitalController.PumpOrders)));
			Assert.Equal(HospitalActions.Admit, Perm(nameof(HospitalController.PumpProgram)));
			Assert.Equal(HospitalActions.Manage, Perm(nameof(HospitalController.InterfacePumpGateway)));
			foreach (var n in new[] { nameof(HospitalController.PumpProgram), nameof(HospitalController.InterfacePumpGateway) })
				Assert.NotNull(typeof(HospitalController).GetMethod(n)!.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
		}
	}
}
