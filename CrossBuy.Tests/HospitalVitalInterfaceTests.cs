using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// Device linking (SQL-121): a bedside monitor as a machine interface. Its set of vital signs goes through the same
	// receive path as one pasted on Inpatient > Bedside monitors and still waits for a nurse; the monitor is told AA (waiting),
	// AE (waiting, some values left out, which) or AR (refused, why) in plain English; the interface screen's tester reads
	// each line by the same rule. Pure: no database.
	public class HospitalVitalInterfaceTests
	{
		private static HospitalHl7Obx Obx(string code, string value, string? units, string status = "F", string text = "") => new(code, text, value, units, status);

		public static IEnumerable<object?[]> Lines() => new[]
		{
			new object?[] { Obx("8867-4", "88", "/min"), "HR", 88m, null },
			new object?[] { Obx("MDC_PULS_OXIM_SAT_O2", "97", "%"), "SPO2", 97m, null },
			new object?[] { Obx("8310-5", "100.4", "[degF]"), "TEMP", 38.0m, null },                          // °F becomes °C
			new object?[] { Obx("8867-4", "88", "mmHg"), "HR", null, HospitalObxProblem.UnitDiffers },
			new object?[] { Obx("9279-1", "18", "/min", "X"), "RR", null, HospitalObxProblem.NotFinal },       // struck by the monitor
			new object?[] { Obx("9279-1", "--", "/min"), "RR", null, HospitalObxProblem.NotRecognised },       // not a number
			new object?[] { Obx("BATT", "97", "%"), null, null, HospitalObxProblem.NotRecognised },            // not a vital sign
			new object?[] { Obx("X1", "120", "mmHg", text: "MDC_PRESS_BLD_NONINV_SYS"), "SBP", 120m, null },   // known by its text
		};

		[Theory, MemberData(nameof(Lines))]
		public void Each_line_is_read_by_one_rule(HospitalHl7Obx o, string? p, decimal? value, string? problem) =>
			Assert.Equal((p, value, problem), HospitalDeviceVitalRules.Read(o));

		private const string Msg =
			"MSH|^~\\&|MX450|ICU|CROSSBUSINESS|HOSPITAL|20261221090000||ORU^R01|MX-77|P|2.5\r" +
			"PID|1||MR-000010\rPV1|1|I|ICU^^ICU-03\rOBR|1|||VS\r" +
			"OBX|1|NM|8867-4^Heart rate||88|/min|||||F|||20261221085500\r" +
			"OBX|2|NM|MDC_PULS_OXIM_PULS_RATE^Pulse||90|/min|||||F\r" +
			"OBX|3|NM|59408-5^SpO2||96|mmHg|||||F\r" +
			"OBX|4|NM|9279-1^Resp||400|/min|||||F\r" +
			"OBX|5|NM|8480-6^SBP||118|mm[Hg]|||||F\rOBX|6|NM|8462-4^DBP||72|mm[Hg]|||||F\r" +
			"OBX|7|NM|8310-5^Temp||37.2|Cel|||||F\rOBX|8|NM|BATT^Battery||97|%|||||F\r";

		[Fact]
		public void The_set_is_read_as_before()
		{
			var (set, why) = HospitalDeviceVitalRules.Parse(Msg);
			Assert.Null(why);
			Assert.Equal(("MX450", "MX-77", "ICU-03", "MR-000010"), (set!.Device, set.MessageId, set.BedCode, set.Mrn));
			Assert.Equal((88, (int?)null, (int?)null, 118, 72, 37.2m), (set.HeartRate, set.SpO2, set.RespRate, set.SystolicBp, set.DiastolicBp, set.TempC));   // the ECG rate wins over the pulse
			Assert.Equal(new[] { "SpO2: in mmHg", "RR: 400 is out of range" }, set.Left.Select(HospitalDeviceVitalRules.Plain));
			Assert.Equal(new DateTime(2026, 12, 21, 8, 55, 0, DateTimeKind.Local).ToUniversalTime(), set.TakenAt);
		}

		[Fact]
		public void The_tester_shows_each_line_as_the_set_took_it()
		{
			var lines = HospitalHl7TesterRules.VitalLines(HospitalDeviceVitalRules.Results(Msg), HospitalDeviceVitalRules.Parse(Msg).Set);
			Assert.Equal(8, lines.Count);
			Assert.Equal(new string?[] { "HR", "PULSE", "SPO2", "RR", "SBP", "DBP", "TEMP", null }, lines.Select(l => l.Field));
			Assert.Equal(new string?[] { null, null, HospitalObxProblem.UnitDiffers, HospitalObxProblem.OutOfRange, null, null, null, HospitalObxProblem.NotRecognised }, lines.Select(l => l.Problem));
			// a message with no set at all: every readable line is out of range
			var none = HospitalHl7TesterRules.VitalLines(new[] { Obx("8867-4", "88", "/min") }, null);
			Assert.Equal(HospitalObxProblem.OutOfRange, none[0].Problem);
			Assert.Empty(HospitalDeviceVitalRules.Results("hello"));
		}

		[Fact]
		public void The_monitor_is_told_what_became_of_its_set()
		{
			Assert.Equal(("AA", (string?)null), HospitalDeviceVitalRules.Ack(HospitalDeviceVitalStatus.Pending, null));
			Assert.Equal(("AE", (string?)"SpO2: in mmHg; RR: 400 is out of range"), HospitalDeviceVitalRules.Ack(HospitalDeviceVitalStatus.Pending,
				HospitalDeviceVitalRules.Pack(HospitalDeviceVitalRules.LeftUnit, "SpO2", "mmHg") + "; " + HospitalDeviceVitalRules.Pack(HospitalDeviceVitalRules.LeftRange, "RR", 400)));
			Assert.Equal(("AA", (string?)null), HospitalDeviceVitalRules.Ack(HospitalDeviceVitalStatus.Duplicate, null));
			var who = HospitalDeviceVitalRules.WhoRefusal("ICU-03", "MR-000010", 4, true, 9, true)!;
			Assert.Equal(("AR", (string?)"The patient in bed ICU-03 is not MR-000010: the monitor may have moved"),
				HospitalDeviceVitalRules.Ack(HospitalDeviceVitalStatus.Refused, HospitalDeviceVitalRules.Pack(who, "ICU-03", "MR-000010")));
			Assert.Equal(("AR", (string?)"The message holds no vital signs"), HospitalDeviceVitalRules.Ack(HospitalDeviceVitalStatus.Refused, "The message holds no vital signs"));
		}

		[Fact]
		public void The_link_log_keeps_a_reason_each_screen_can_say_in_its_language()
		{
			var stored = HospitalDeviceVitalRules.Pack(HospitalDeviceVitalRules.LeftRange, "RR", 300) + "; " + HospitalDeviceVitalRules.Pack(HospitalDeviceVitalRules.LeftUnit, "SpO2", "mmHg");
			var ar = new Dictionary<string, string> { [HospitalDeviceVitalRules.LeftRange] = "{0}: القيمة {1} خارج النطاق", [HospitalDeviceVitalRules.LeftUnit] = "{0}: بوحدة {1}" };
			Assert.Equal(new[] { "\u2066RR\u2069: القيمة \u2066300\u2069 خارج النطاق", "\u2066SpO2\u2069: بوحدة \u2066mmHg\u2069" }, HospitalDeviceVitalRules.Said(stored, k => ar[k]));
			Assert.Equal(new[] { "The message holds no vital signs" }, HospitalDeviceVitalRules.Said("The message holds no vital signs", k => k));   // a lab or ECG reason: a key alone
			Assert.Empty(HospitalDeviceVitalRules.Said(null, k => k));
			// the monitor's own reply stays plain English
			Assert.Equal("RR: 300 is out of range; SpO2: in mmHg", HospitalDeviceVitalRules.Plain(stored));
		}

		[Fact]
		public void The_kind_is_offered_tested_and_watched()
		{
			Assert.Contains(HospitalInterfaceKind.VitalSigns, HospitalInterfaceKind.All);
			Assert.True(HospitalHl7TesterRules.Takes(HospitalInterfaceKind.VitalSigns));   // the tester button and the link health column
			Assert.False(HospitalHl7TesterRules.Takes(HospitalInterfaceKind.ImagingWorklist));
		}

		// stand-ins: the services are only built, never used
		public class NoAccess : System.Reflection.DispatchProxy { protected override object? Invoke(System.Reflection.MethodInfo? m, object?[]? a) => throw new NotSupportedException(); }

		[Fact]
		public void The_inbound_path_can_build_the_monitors_service()
		{
			var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
			Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, typeof(CrossBuy.Models.Context.CrossDbContext),
				System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(CrossBuy.Models.Context.CrossDbContext)));
			Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, typeof(CrossBuy.BL.IHospitalAccessService),
				System.Reflection.DispatchProxy.Create<CrossBuy.BL.IHospitalAccessService, NoAccess>());
			using var sp = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
			Assert.NotNull(HospitalInterfaceInbound.DeviceVitals(sp));
			// the trap it avoids: the container has no observation service of its own
			Assert.Throws<InvalidOperationException>(() => Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<HospitalDeviceVitalService>(sp));
		}

		[Fact]
		public void Both_doors_take_the_kind_and_the_database_allows_every_kind()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			string Src(string p) => File.ReadAllText(Path.Combine(root, p));
			var api = Src("CrossBuy/Controllers/HospitalInterfaceApiController.cs");
			Assert.Matches(@"\[HttpPost\(""\{code\}/vitals""\)\][\s\S]{0,200}OpenAsync\(code, HospitalInterfaceKind\.VitalSigns, ct\)", api);
			var inbound = Src("CrossBuy/BL/Hospital/HospitalMllpListener.cs");
			Assert.Contains("HospitalInterfaceKind.NerveResults, HospitalInterfaceKind.VitalSigns", inbound);   // the MLLP port opens the kind
			Assert.Contains("HospitalInterfaceKind.VitalSigns ? await VitalsAsync(", inbound);
			var sql = Src("CrossBuy/deploy/sql/hospital_interface_vitals.sql");
			var check = Regex.Match(sql, @"CHECK \(Kind IN \(([^)]*)\)\)").Groups[1].Value;
			Assert.Equal(HospitalInterfaceKind.All.Where(k => k != HospitalInterfaceKind.TherapyDevices).OrderBy(x => x), check.Split(',').Select(x => x.Trim().Trim('\'')).OrderBy(x => x));
			Assert.Contains("\"sliceId\": \"SQL-121\"", Src("governance/registry/sql-slices.json"));
			foreach (var r in new[] { "", ".en", ".ar", ".fr" })
			{
				var resx = Src("CrossBuy/Resources/HospitalResources" + r + ".resx");
				foreach (var k in new[] { "ifk:VitalSigns", "obx:PULSE", "obx:SPO2", "obx:RR", "obx:SBP", "obx:DBP", "obx:TEMP", "obx:HR" })
					Assert.Contains("name=\"" + k + "\"", resx);
			}
		}
	}
}
