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
	// SQL-140 — device alarms (IHE ACM). A monitor's ORU^R40 (IHE PCD-04) is read for its event, priority, type, the
	// measurement that set it off and its phase; it is told apart from a set of vital signs on the same interface; an
	// alarm nobody acknowledged goes to the attending doctor, then to the on-call doctor, by its priority; what the
	// simulated monitor sends meets the same parser; the screen's doors carry the rights they need.
	// DATABASE-FREE.
	public sealed class HospitalDeviceAlarmTests
	{
		private static readonly DateTime Now = new(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);

		private const string Pcd04 =
			"MSH|^~\\&|MON-ICU-07|ICU|CROSSBUSINESS|HOSPITAL|20261224095930+0000||ORU^R40^ORU_R40|ALM-901|P|2.6\r" +
			"PID|1||MRN-100003^^^HOSP||PATIENT^THREE\r" +
			"PV1|1|I|^^103-A\r" +
			"OBR|1||7741^MON-ICU-07|196616^MDC_EVT_ALARM^MDC|||20261224095900+0000\r" +
			"OBX|1|ST|196616^MDC_EVT_ALARM^MDC|1.0.0.0.1|196648^MDC_EVT_LO^MDC|||PH~SP|||F\r" +
			"OBX|2|NM|150456^MDC_PULS_OXIM_SAT_O2^MDC|1.0.0.0.2|84|%^%^UCUM|||||F\r" +
			"OBX|3|ST|68481^MDC_ATTR_EVENT_PHASE^MDC|1.0.0.0.3|start||||||F\r" +
			"OBX|4|ST|68482^MDC_ATTR_ALARM_STATE^MDC|1.0.0.0.4|active||||||F\r";

		private static HospitalDeviceAlarm Alarm(string priority, int minutesAgo, string status = HospitalDeviceAlarmStatus.Active) =>
			new() { Priority = priority, Status = status, ReceivedAt = Now.AddMinutes(-minutesAgo), Event = "MDC_EVT_LO" };

		[Fact]
		public void An_alarm_is_read_for_its_event_priority_measurement_and_place()
		{
			var (m, why) = HospitalDeviceAlarmRules.Parse(Pcd04);
			Assert.Null(why);
			Assert.Equal(("MON-ICU-07", "ALM-901", "7741", "103-A", "MRN-100003"), (m!.Device, m.MessageId, m.AlertId, m.BedCode, m.Mrn));
			Assert.Equal("MDC_EVT_LO", m.Event);   // the specific event in OBX-5 wins over the generic MDC_EVT_ALARM
			Assert.Equal((HospitalAlarmPriority.High, HospitalAlarmKind.Patient), (m.Priority, m.Kind));
			Assert.Equal(("SPO2", 84m, "%"), (m.Parameter, m.Value, m.Unit));
			Assert.False(m.Ends);
			Assert.Equal(new DateTime(2026, 12, 24, 9, 59, 0, DateTimeKind.Utc), m.At);
			Assert.Equal(("alarm:low", "SPO2"), HospitalDeviceAlarmRules.Label(m.Event, m.EventText, m.Parameter));
		}

		[Fact]
		public void The_end_of_an_alarm_is_read_from_its_phase_or_its_state()
		{
			Assert.True(HospitalDeviceAlarmRules.Parse(Pcd04.Replace("|start|", "|end|")).Alarm!.Ends);
			Assert.True(HospitalDeviceAlarmRules.Parse(Pcd04.Replace("|start|", "|continue|").Replace("|active|", "|inactive|")).Alarm!.Ends);
		}

		[Fact]
		public void An_alarm_message_is_told_apart_from_a_set_of_vital_signs()
		{
			Assert.True(HospitalDeviceAlarmRules.IsAlarm(Pcd04));
			Assert.True(HospitalDeviceAlarmRules.IsAlarm("\u000b" + Pcd04));
			Assert.False(HospitalDeviceAlarmRules.IsAlarm(Pcd04.Replace("ORU^R40^ORU_R40", "ORU^R01^ORU_R01")));
			Assert.False(HospitalDeviceAlarmRules.IsAlarm("not hl7"));
			Assert.Equal("Only alarm messages (ORU^R40) are read here", HospitalDeviceAlarmRules.Parse(Pcd04.Replace("ORU^R40", "ORU^R01")).Refusal);
		}

		[Theory]
		[InlineData("MSH|^~\\&|MON|ICU|X|Y|20261224095930||ORU^R40|C1|P|2.6\rOBX|1|NM|150456^MDC_PULS_OXIM_SAT_O2^MDC||84|%|||||F\r", "The message names no alarm (an MDC_EVT_ event)")]
		[InlineData("MSH|^~\\&||ICU|X|Y|20261224095930||ORU^R40|C1|P|2.6\r", "The message names no sending device (MSH-3)")]
		[InlineData("MSH|^~\\&|MON|ICU|X|Y|20261224095930||ORU^R40||P|2.6\r", "The message has no control id (MSH-10)")]
		[InlineData("", "The message is empty")]
		public void A_message_that_is_not_an_alarm_is_refused_with_why(string raw, string why) =>
			Assert.Equal(why, HospitalDeviceAlarmRules.Parse(raw).Refusal);

		[Fact]
		public void A_device_problem_without_a_priority_is_technical_and_low()
		{
			var raw = Pcd04.Replace("196616^MDC_EVT_ALARM^MDC|1.0.0.0.1|196648^MDC_EVT_LO^MDC|||PH~SP", "MDC_EVT_LEAD_DISCONN^Lead off^MDC|1.0.0.0.1|Leads off|||");
			var m = HospitalDeviceAlarmRules.Parse(raw).Alarm!;
			Assert.Equal(("MDC_EVT_LEAD_DISCONN", HospitalAlarmKind.Technical, HospitalAlarmPriority.Low), (m.Event, m.Kind, m.Priority));
			Assert.Equal("Leads off", m.EventText);
			Assert.Equal(("alarm:lead", (string?)null), HospitalDeviceAlarmRules.Label(m.Event, m.EventText, m.Parameter));
			Assert.Equal(("alarm:other", "Something new"), HospitalDeviceAlarmRules.Label("MDC_EVT_NEW_THING", "Something new", null));
		}

		[Theory]
		[InlineData("PH", HospitalAlarmPriority.High)]
		[InlineData("PM", HospitalAlarmPriority.Medium)]
		[InlineData("PL", HospitalAlarmPriority.Low)]
		[InlineData("PN", HospitalAlarmPriority.Low)]
		public void The_priority_is_read_from_the_flags(string flag, string priority) =>
			Assert.Equal(priority, HospitalDeviceAlarmRules.Flags(flag + "~SP", '~', '^').Priority);

		[Fact]
		public void A_high_alarm_goes_to_the_attending_doctor_at_2_minutes_and_to_the_on_call_doctor_at_5()
		{
			Assert.Empty(HospitalDeviceAlarmRules.Due(Alarm(HospitalAlarmPriority.High, 1), Now));
			Assert.Equal(new[] { HospitalDeviceAlarmRules.Attending }, HospitalDeviceAlarmRules.Due(Alarm(HospitalAlarmPriority.High, 2), Now));
			Assert.Equal(new[] { HospitalDeviceAlarmRules.Attending, HospitalDeviceAlarmRules.OnCall }, HospitalDeviceAlarmRules.Due(Alarm(HospitalAlarmPriority.High, 5), Now));
			var told = Alarm(HospitalAlarmPriority.High, 5); told.EscalatedAt = Now.AddMinutes(-3);
			Assert.Equal(new[] { HospitalDeviceAlarmRules.OnCall }, HospitalDeviceAlarmRules.Due(told, Now));
		}

		[Fact]
		public void An_alarm_nobody_took_shows_as_sent_to_no_one_after_a_minute_due()
		{
			// due at 2 minutes; the sweep runs every 30 seconds, so only a step due for over a minute and still unclaimed is «no one»
			Assert.False(HospitalDeviceAlarmRules.NobodyToTell(Alarm(HospitalAlarmPriority.High, 2), Now));
			Assert.True(HospitalDeviceAlarmRules.NobodyToTell(Alarm(HospitalAlarmPriority.High, 3), Now));
			var toldAttending = Alarm(HospitalAlarmPriority.High, 30); toldAttending.EscalatedAt = Now.AddMinutes(-28); toldAttending.EscalatedToEmployeeId = 7;
			Assert.False(HospitalDeviceAlarmRules.NobodyToTell(toldAttending, Now));
			Assert.False(HospitalDeviceAlarmRules.WentStraightToOnCall(toldAttending));
			var straight = Alarm(HospitalAlarmPriority.High, 30); straight.EscalatedAt = Now.AddMinutes(-28); straight.OnCallAt = Now.AddMinutes(-28); straight.OnCallEmployeeId = 9;
			Assert.False(HospitalDeviceAlarmRules.NobodyToTell(straight, Now));
			Assert.True(HospitalDeviceAlarmRules.WentStraightToOnCall(straight));
			var acked = Alarm(HospitalAlarmPriority.High, 30); acked.AcknowledgedAt = Now.AddMinutes(-29);
			Assert.False(HospitalDeviceAlarmRules.NobodyToTell(acked, Now));
			Assert.False(HospitalDeviceAlarmRules.NobodyToTell(Alarm(HospitalAlarmPriority.Low, 120), Now));
			Assert.False(HospitalDeviceAlarmRules.NobodyToTell(Alarm(HospitalAlarmPriority.High, 30, HospitalDeviceAlarmStatus.Ended), Now));
		}

		[Fact]
		public void A_medium_alarm_waits_5_and_10_minutes_and_a_low_one_never_leaves_the_nurses()
		{
			Assert.Empty(HospitalDeviceAlarmRules.Due(Alarm(HospitalAlarmPriority.Medium, 4), Now));
			Assert.Equal(new[] { HospitalDeviceAlarmRules.Attending }, HospitalDeviceAlarmRules.Due(Alarm(HospitalAlarmPriority.Medium, 5), Now));
			Assert.Equal(2, HospitalDeviceAlarmRules.Due(Alarm(HospitalAlarmPriority.Medium, 10), Now).Count);
			Assert.Empty(HospitalDeviceAlarmRules.Due(Alarm(HospitalAlarmPriority.Low, 120), Now));
		}

		[Fact]
		public void An_acknowledged_or_ended_alarm_is_not_sent_up_the_line()
		{
			var acked = Alarm(HospitalAlarmPriority.High, 30); acked.AcknowledgedAt = Now.AddMinutes(-29);
			Assert.Empty(HospitalDeviceAlarmRules.Due(acked, Now));
			Assert.Empty(HospitalDeviceAlarmRules.Due(Alarm(HospitalAlarmPriority.High, 30, HospitalDeviceAlarmStatus.Ended), Now));
			Assert.Empty(HospitalDeviceAlarmRules.Due(Alarm(HospitalAlarmPriority.High, 30, HospitalDeviceAlarmStatus.Refused), Now));
		}

		[Fact]
		public void An_alarm_is_acknowledged_once_and_a_refused_one_not_at_all()
		{
			Assert.Null(HospitalDeviceAlarmRules.AckRefusal(Alarm(HospitalAlarmPriority.High, 1)));
			Assert.Null(HospitalDeviceAlarmRules.AckRefusal(Alarm(HospitalAlarmPriority.High, 1, HospitalDeviceAlarmStatus.Ended)));
			var acked = Alarm(HospitalAlarmPriority.High, 1); acked.AcknowledgedAt = Now;
			Assert.Equal("This alarm was already acknowledged", HospitalDeviceAlarmRules.AckRefusal(acked));
			Assert.Equal("This alarm reached no patient: there is nothing to acknowledge", HospitalDeviceAlarmRules.AckRefusal(Alarm(HospitalAlarmPriority.High, 1, HospitalDeviceAlarmStatus.Refused)));
			Assert.Equal("not_found", HospitalDeviceAlarmRules.AckRefusal(null));
		}

		[Fact]
		public void The_device_is_told_read_or_refused_never_that_a_nurse_saw_it()
		{
			Assert.Equal(("AA", (string?)null), HospitalDeviceAlarmRules.Ack(HospitalDeviceAlarmStatus.Active, null));
			Assert.Equal(("AA", (string?)null), HospitalDeviceAlarmRules.Ack(HospitalDeviceAlarmStatus.Ended, null));
			Assert.Equal("AR", HospitalDeviceAlarmRules.Ack(HospitalDeviceAlarmStatus.Refused, "Nobody is in bed {0}\t103-A\t").Code);
		}

		[Fact]
		public void The_simulated_monitor_alarm_meets_the_same_parser_and_is_marked_simulated()
		{
			var raw = HospitalDeviceSimulatorRules.Alarm("SIM-0000ABCD", "MRN-100003", "103-A", Now, new Random(7));
			Assert.True(HospitalDeviceAlarmRules.IsAlarm(raw));
			var (m, why) = HospitalDeviceAlarmRules.Parse(raw);
			Assert.Null(why);
			Assert.True(HospitalDeviceSimulatorRules.IsSimulated(m!.Device));
			Assert.Equal(("SIM-0000ABCD", "MRN-100003", "103-A", "MDC_EVT_LO", HospitalAlarmPriority.High, "SPO2"), (m.AlertId, m.Mrn, m.BedCode, m.Event, m.Priority, m.Parameter));
			Assert.InRange(m.Value!.Value, 82m, 87m);
			Assert.Equal(HospitalInterfaceKind.VitalSigns, HospitalSimulatedKind.InterfaceKind(HospitalSimulatedKind.Alarm));
		}

		[Fact]
		public void Reading_alarms_needs_read_and_acknowledging_needs_admit()
		{
			static string? Perm(string name) => typeof(HospitalController).GetMethod(name)!.GetCustomAttribute<HospitalPermAttribute>()!.PermissionAction;
			Assert.Equal(HospitalActions.Read, Perm(nameof(HospitalController.DeviceAlarms)));
			Assert.Equal(HospitalActions.Read, Perm(nameof(HospitalController.DeviceAlarmPanel)));
			Assert.Equal(HospitalActions.Admit, Perm(nameof(HospitalController.DeviceAlarmAcknowledge)));
			Assert.NotNull(typeof(HospitalController).GetMethod(nameof(HospitalController.DeviceAlarmAcknowledge))!.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
		}

		[Fact]
		public void Turning_the_background_sending_on_or_off_is_for_managers_and_needs_the_token()
		{
			var m = typeof(HospitalController).GetMethod(nameof(HospitalController.DeviceAlarmSettings))!;
			Assert.Equal(HospitalActions.Manage, m.GetCustomAttribute<HospitalPermAttribute>()!.PermissionAction);
			Assert.NotNull(m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
		}

		[Fact]
		public void The_background_escalator_is_a_singleton_that_holds_no_scoped_service()
		{
			// a hosted service lives for the whole application: a DbContext or a request service taken in its constructor would
			// outlive its scope (Stage1 rule). It takes the scope factory and makes one scope per company instead.
			var t = typeof(HospitalDeviceAlarmEscalatorService);
			Assert.True(typeof(Microsoft.Extensions.Hosting.BackgroundService).IsAssignableFrom(t));
			var allowed = new[] { typeof(Microsoft.Extensions.DependencyInjection.IServiceScopeFactory), typeof(CrossBuy.BL.Platform.IWorkerGate),
				typeof(CrossBuy.BL.Platform.CertificationRuntimeState), typeof(Microsoft.Extensions.Logging.ILogger<HospitalDeviceAlarmEscalatorService>),
				typeof(Microsoft.Extensions.Configuration.IConfiguration) };
			foreach (var c in t.GetConstructors())
				foreach (var prm in c.GetParameters()) Assert.Contains(prm.ParameterType, allowed);
		}

		[Fact]
		public void The_background_escalator_is_registered_and_its_slice_is_written()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			var root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			Assert.Contains("AddHostedService<CrossBuy.BL.Hospital.HospitalDeviceAlarmEscalatorService>()", File.ReadAllText(Path.Combine(root, "CrossBuy", "Program.cs")));
			Assert.Contains("AddHostedService<CrossBuy.BL.Hospital.HospitalDeviceAlarmEscalatorService>()", File.ReadAllText(Path.Combine(root, "CrossBuy.Tests", "Stage1DiWiringTests.cs")));
			var sql = File.ReadAllText(Path.Combine(root, "CrossBuy", "deploy", "sql", "hospital_device_alarm_settings.sql"));
			Assert.Contains("BackgroundEscalation   bit NOT NULL CONSTRAINT DF_HospitalDeviceAlarmSettings_Background DEFAULT (1)", sql);
		}
	}
}
