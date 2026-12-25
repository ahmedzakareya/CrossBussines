using System.Net;
using CrossBuy.BL.Hospital;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// p123 B1: the server dials the device. Many analysers, and every serial one behind a serial-to-Ethernet converter,
	// are the TCP server themselves; the hospital then connects to them. What must never happen: a dial to the internet
	// by accident (a public address without AllowPublic, checked on the address the host resolves to), a bad entry that
	// stops the application instead of being refused loudly, two connections for one interface, a dialled port taken for
	// one of ours, or a loop that does not stop when the application stops.
	// ==========================================================================================
	public class HospitalDialOutTests
	{
		private static HospitalMllpListenerOptions Dial(string host, int port = 5000, string iface = "ASTM-DIAL-1", bool pub = false, string mode = "Connect") =>
			new() { Mode = mode, Host = host, Port = port, Interface = iface, Key = "k", Protocol = "ASTM", AllowPublic = pub };

		private static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy", "sql"))) return d.FullName;
			throw new InvalidOperationException("the repository root was not found");
		}
		private static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");

		[Fact]
		public void A_dialled_link_needs_its_host_a_private_address_and_one_entry_per_interface()
		{
			var (ok, skipped) = HospitalMllp.Validate(new[]
			{
				Dial("192.168.10.20"),                                   // kept
				Dial("", iface: "ASTM-DIAL-2"),                          // no host
				Dial("8.8.8.8", iface: "ASTM-DIAL-3"),                   // public, AllowPublic off
				Dial("8.8.8.8", iface: "ASTM-DIAL-4", pub: true),        // public, allowed in so many words: kept
				Dial("10.0.0.7", iface: "ASTM-DIAL-1"),                  // the same interface dialled twice
				Dial("10.0.0.8", iface: "ASTM-DIAL-5", mode: "Call"),    // no such mode
				Dial("analyser-7.lab", iface: "ASTM-DIAL-6"),            // a name: checked when it is resolved, at each dial
			});
			Assert.Equal(new[] { "ASTM-DIAL-1", "ASTM-DIAL-4", "ASTM-DIAL-6" }, ok.Select(o => o.Interface).ToArray());
			Assert.Equal(4, skipped.Count);
			Assert.All(skipped, s => Assert.StartsWith("dial ", s, StringComparison.Ordinal));   // what the log refuses loudly
			Assert.Contains(skipped, s => s.Contains("no host to dial", StringComparison.Ordinal));
			Assert.Contains(skipped, s => s.Contains("8.8.8.8 is not a private address and AllowPublic is off", StringComparison.Ordinal));
			Assert.Contains(skipped, s => s.Contains("is dialled twice", StringComparison.Ordinal));
			Assert.Contains(skipped, s => s.Contains("mode 'Call' is not Listen or Connect", StringComparison.Ordinal));
		}

		[Fact]
		public void A_dialled_port_is_the_devices_and_never_clashes_with_ours()
		{
			var listen = new HospitalMllpListenerOptions { Port = 2576, Interface = "ASTM-XN-1", Key = "k", Protocol = "ASTM" };
			var (ok, skipped) = HospitalMllp.Validate(new[] { listen, Dial("10.0.0.9", port: 2576) });
			Assert.Equal(2, ok.Count); Assert.Empty(skipped);
			Assert.True(HospitalMllp.IsConnect(ok[1])); Assert.False(HospitalMllp.IsConnect(ok[0]));
			Assert.Equal("dial 10.0.0.9:2576", HospitalMllp.Where(ok[1])); Assert.Equal("port 2576", HospitalMllp.Where(ok[0]));
			// the test exchange's «is this port a device's?» counts only the ports we listen on
			IConfiguration cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
			{
				["Hospital:Mllp:Listeners:0:Mode"] = "Connect", ["Hospital:Mllp:Listeners:0:Host"] = "10.0.0.9", ["Hospital:Mllp:Listeners:0:Port"] = "2576",
				["Hospital:Mllp:Listeners:0:Interface"] = "ASTM-DIAL-9", ["Hospital:Mllp:Listeners:0:Key"] = "k", ["Hospital:Mllp:Listeners:0:Protocol"] = "ASTM",
			}).Build();
			Assert.Single(HospitalMllp.Read(cfg).Ok);   // armed: the entry is read and kept
			Assert.False(HospitalTestExchange.TakenByDevice(cfg, 2576));
		}

		[Theory]
		[InlineData("127.0.0.1", true)] [InlineData("10.1.2.3", true)] [InlineData("172.16.0.1", true)] [InlineData("172.31.255.254", true)]
		[InlineData("172.32.0.1", false)] [InlineData("172.15.0.1", false)] [InlineData("192.168.1.10", true)] [InlineData("169.254.3.4", true)]
		[InlineData("8.8.8.8", false)] [InlineData("100.64.0.1", false)] [InlineData("::1", true)] [InlineData("fd12:3456::1", true)]
		[InlineData("fe80::1", true)] [InlineData("2001:4860:4860::8888", false)] [InlineData("::ffff:10.0.0.1", true)] [InlineData("::ffff:8.8.8.8", false)]
		public void Only_a_private_address_is_dialled_unless_public_is_allowed(string address, bool allowed)
		{
			var a = IPAddress.Parse(address);
			Assert.Equal(allowed, HospitalMllp.DialAllowed(a, false));
			Assert.True(HospitalMllp.DialAllowed(a, true));   // AllowPublic opens any real host address
		}

		[Theory]
		[InlineData("0.0.0.0")] [InlineData("255.255.255.255")] [InlineData("224.0.0.1")] [InlineData("::")] [InlineData("ff02::1")]
		public void No_address_that_is_not_one_host_is_ever_dialled(string address)
		{
			Assert.False(HospitalMllp.DialAllowed(IPAddress.Parse(address), false));
			Assert.False(HospitalMllp.DialAllowed(IPAddress.Parse(address), true));
		}

		[Fact]
		public void A_failing_link_waits_longer_each_time_up_to_a_minute()
		{
			Assert.Equal(new[] { 5, 10, 20, 40, 60, 60, 60 }, new[] { 0, 1, 2, 3, 4, 5, 50 }.Select(HospitalMllp.Backoff).ToArray());
		}

		[Fact]
		public void The_screen_keeps_the_time_a_link_went_down_while_it_retries()
		{
			var t0 = new DateTime(2026, 12, 25, 17, 0, 0, DateTimeKind.Utc);
			const string code = "ASTM-DIAL-STATE-TEST";
			HospitalDialState.Down(code, HospitalDialState.NotYet, t0);
			HospitalDialState.Down(code, HospitalDialState.Refused, t0.AddMinutes(3));
			Assert.Equal(new HospitalDialState.Status(false, t0, HospitalDialState.Refused), HospitalDialState.Of(code));   // still «since 17:00», the latest reason
			HospitalDialState.Up(code, t0.AddMinutes(5)); HospitalDialState.Up(code, t0.AddMinutes(9));
			Assert.Equal(new HospitalDialState.Status(true, t0.AddMinutes(5), null), HospitalDialState.Of(code));
			HospitalDialState.Down(code, HospitalDialState.Closed, t0.AddMinutes(20));
			Assert.Equal(new HospitalDialState.Status(false, t0.AddMinutes(20), HospitalDialState.Closed), HospitalDialState.Of(code));
			Assert.Null(HospitalDialState.Of("ASTM-NEVER-DIALLED"));
		}

		[Fact]
		public void Every_reason_on_the_screen_has_its_words_in_all_four_languages()
		{
			var res = new[] { "", ".en", ".ar", ".fr" }.Select(s => Src("Resources", "HospitalResources" + s + ".resx")).ToArray();
			foreach (var key in HospitalDialState.Problems.Select(p => "dial:" + p).Concat(new[] { "The server dials the device at {0}", "connected since {0}", "not connected since {0}" }))
				Assert.All(res, r => Assert.Contains("<data name=\"" + key + "\"", r, StringComparison.Ordinal));
		}

		[Fact]
		public void The_dial_loop_resolves_each_time_stops_with_the_application_and_serves_with_the_same_code()
		{
			var src = Src("BL", "Hospital", "HospitalMllpListener.cs");
			int at = src.IndexOf("private async Task DialAsync(", StringComparison.Ordinal);
			var body = src.Substring(at, src.IndexOf("_log.LogInformation(\"Hospital MLLP: stopped dialling", at, StringComparison.Ordinal) - at);
			foreach (var pin in new[]
			{
				"while (!stop.IsCancellationRequested)",
				"var found = await Dns.GetHostAddressesAsync(l.Host.Trim(), stop);",           // resolved at each dial
				"found.FirstOrDefault(a => HospitalMllp.DialAllowed(a, l.AllowPublic))",       // the address itself is checked
				"limit.CancelAfter(TimeSpan.FromSeconds(10));",
				"await ServeAsync(l, client, stop);",                                           // one session code for both directions
				"catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }",
				"try { await Task.Delay(TimeSpan.FromSeconds(wait), stop); } catch (OperationCanceledException) { break; }",
				"using var client = new TcpClient(addr.AddressFamily);",                       // one client at a time, closed before the next dial
			}) Assert.Contains(pin, body, StringComparison.Ordinal);
			Assert.Contains("HospitalMllp.IsConnect(l) ? DialAsync(l, stop) : ListenAsync(l, stop)", src, StringComparison.Ordinal);
			Assert.Contains("if (HospitalMllp.Loud(s)) _log.LogError(", src, StringComparison.Ordinal);   // p123 B2: a dialled link, or one interface on two links
			Assert.True(HospitalMllp.Loud("dial 10.0.0.8:5000: mode 'Call' is not Listen or Connect"));
			var view = Src("Views", "Hospital", "Interfaces.cshtml");
			Assert.Contains("HospitalMllp.Read(Config).Ok.Where(HospitalMllp.IsConnect)", view, StringComparison.Ordinal);
			Assert.Contains("T[\"dial:\" + (st?.Problem ?? HospitalDialState.NotYet)]", view, StringComparison.Ordinal);
		}
	}
}
