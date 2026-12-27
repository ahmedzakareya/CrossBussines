using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// Device linking (SQL-120): each results interface's health on the interface screen. A silent device is flagged only
	// when its alarm is set (no alarm: never flagged, as before); every message leaves one log line, and the log never
	// decides what the device is told. Pure: no database.
	public class HospitalInterfaceHealthTests
	{
		private static readonly DateTime Now = new(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);
		private const string S = HospitalInterfaceHealthState.Silent, F = HospitalInterfaceHealthState.Failing, W = HospitalInterfaceHealthState.Working,
			Wt = HospitalInterfaceHealthState.Waiting, O = HospitalInterfaceHealthState.Off;

		public static IEnumerable<object?[]> States() => new[]
		{
			new object?[] { false, -1.0, 6, 0, 0, O },        // switched off: never flagged
			new object?[] { true, -7.0, 6, 0, 0, S },         // the alarm is 6 h and the last message is 7 h old
			new object?[] { true, -5.0, 6, 0, 0, W },         // inside the alarm
			new object?[] { true, -7.0, null, 0, 0, W },      // no alarm: a quiet device is not flagged (today's behaviour)
			new object?[] { true, null, 6, 0, 0, S },         // the alarm is set and the device never spoke
			new object?[] { true, null, null, 0, 0, Wt },     // nothing yet, no alarm
			new object?[] { true, -1.0, null, 3, 3, F },      // every message today refused
			new object?[] { true, -1.0, null, 3, 2, W },      // one got through
		};

		[Theory, MemberData(nameof(States))]
		public void The_state_of_a_link(bool active, double? lastHoursAgo, int? quiet, int today, int refused, string state) =>
			Assert.Equal(state, HospitalInterfaceHealthRules.State(active, lastHoursAgo is double h ? Now.AddHours(h) : null, quiet, today, refused, Now));

		[Fact]
		public void Today_starts_at_the_ward_midnight()
		{
			var start = HospitalInterfaceHealthRules.WardDayStartUtc(Now);
			var ward = HospitalNursingService.UtcToWard(start);
			Assert.Equal(TimeSpan.Zero, ward.TimeOfDay);
			Assert.Equal(HospitalNursingService.UtcToWard(Now).Date, ward.Date);
		}

		[Theory]
		[InlineData(0, null)]
		[InlineData(1, null)]
		[InlineData(720, null)]
		[InlineData(721, "Enter a number of hours from 0 to 720 (0 switches the alarm off)")]
		[InlineData(-1, "Enter a number of hours from 0 to 720 (0 switches the alarm off)")]
		[InlineData(null, "Enter a number of hours from 0 to 720 (0 switches the alarm off)")]
		public void The_alarm_takes_0_to_720_hours(int? hours, string? refusal) =>
			Assert.Equal(refusal, HospitalInterfaceHealthRules.QuietRefusal(hours));

		[Fact]
		public void A_log_line_keeps_no_body_and_fits_its_columns()
		{
			var i = new HospitalInterface { ID = 5, CompanyId = 1, Code = "SUDO-10239" };
			var r = HospitalInterfaceHealthRules.LogRow(i, HospitalInterfaceChannel.Mllp, new string('M', 80), "AE", new string('d', 600), Now);
			Assert.Equal((5, 1, "MLLP", "AE"), (r.InterfaceId, r.CompanyId, r.Channel, r.Ack));
			Assert.Equal(60, r.MessageId!.Length);
			Assert.Equal(500, r.Detail!.Length);
			var odd = HospitalInterfaceHealthRules.LogRow(i, "FTP", "", "XX", null, Now);
			Assert.Equal(("HTTPS", "AR", (string?)null, (string?)null), (odd.Channel, odd.Ack, odd.MessageId, odd.Detail));   // the table's checks never refuse a line
		}

		[Fact]
		public void Every_results_path_logs_and_the_slice_is_registered()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			string Src(string p) => File.ReadAllText(Path.Combine(root, p));
			var inbound = Src("CrossBuy/BL/Hospital/HospitalMllpListener.cs");
			// every results path logs on the channel its caller names, refused or answered: lab refused + lab answered, ECG,
			// nerve, vital signs refused + answered, a device alarm refused + answered + its table missing (SQL-140), therapy
			// refused + answered (SQL-137) - 11
			Assert.Equal(11, System.Text.RegularExpressions.Regex.Matches(inbound, @"return await LoggedAsync\(sp, i, channel,").Count);
			// and the callers name the right channel: the device port MLLP, ASTM and POCT theirs, the HTTPS address the default;
			// the DICOM store (SQL-146) logs each picture on DICOM
			// p124 B1: OulAsync (OUL^R22) is the seventh entry; it logs once, after every specimen, so the returns above stay 11; p140 OrdersAsync (several orders in one ORU^R01) the same
			Assert.Contains("var mllp = HospitalInterfaceChannel.Mllp;", inbound);
			Assert.Contains("ct, HospitalInterfaceChannel.Astm));", inbound);
			Assert.Contains("const string poct = HospitalInterfaceChannel.Poct;", inbound);
			Assert.Equal(7, System.Text.RegularExpressions.Regex.Matches(inbound, @"public static async Task<string> \w+Async\(IServiceProvider sp, HospitalInterface i, BusinessContext ctx, string raw, CancellationToken ct, string channel = HospitalInterfaceChannel\.Https\)").Count);
			Assert.Contains("HospitalInterfaceInbound.LoggedAsync(sp, open.Value.I, HospitalInterfaceChannel.Dicom,", Src("CrossBuy/BL/Hospital/HospitalDicomStore.cs"));
			Assert.Single(System.Text.RegularExpressions.Regex.Matches(inbound, @"return HospitalInterfaceRules\.Ack\(HospitalInterfaceRules\.ControlId\(raw\)"));   // only a key that opens nothing is answered unlogged: there is no interface to log against
			Assert.Contains("CREATE TABLE dbo.HospitalInterfaceMessages", Src("CrossBuy/deploy/sql/hospital_interface_messages.sql"));
			Assert.Contains("\"sliceId\": \"SQL-120\"", Src("governance/registry/sql-slices.json"));
			Assert.Contains("data-if-quiet", Src("CrossBuy/Views/Hospital/Interfaces.cshtml"));
		}
	}
}
