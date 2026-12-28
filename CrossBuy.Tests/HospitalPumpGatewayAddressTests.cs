using System.Net;
using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// p144: a programme for an infusion pump went to whatever host:port was written as the gateway, so a public address
	// (or a name pointing to one) would carry a patient's drug, dose and bed off the hospital's network. The gateway is now
	// held to the rule a dialled device link keeps (HospitalMllp.DialAllowed without AllowPublic): an address is refused when
	// saved, and a name is resolved at each send; the send connects to the private address found, never the name again.
	// Pure: no database.
	public class HospitalPumpGatewayAddressTests
	{
		private static string Src(params string[] p)
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			return File.ReadAllText(Path.Combine(new[] { root, "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");   // a Windows checkout is CRLF
		}

		[Theory]
		[InlineData("10.0.0.5")]
		[InlineData("172.16.4.1")]
		[InlineData("192.168.1.20")]
		[InlineData("127.0.0.1")]
		[InlineData("169.254.3.3")]
		[InlineData("fd00::5")]
		[InlineData("pumps.ward.local")]   // a name is checked at each send, not when saved
		public void Private_addresses_and_names_are_saved(string host) => Assert.Null(HospitalPumpProgramRules.AddressRefusal(host));

		[Theory]
		[InlineData("8.8.8.8")]
		[InlineData("172.32.0.1")]
		[InlineData("192.169.0.1")]
		[InlineData("0.0.0.0")]
		[InlineData("255.255.255.255")]
		[InlineData("224.0.0.1")]
		[InlineData("2001:db8::1")]
		public void Public_or_unusable_addresses_are_refused(string host) =>
			Assert.Equal(HospitalPumpProgramRules.PrivateGateway, HospitalPumpProgramRules.AddressRefusal(host));

		[Fact]
		public void Send_goes_to_the_first_private_address_found()
		{
			var (to, why) = HospitalPumpProgramRules.Pick(new[] { IPAddress.Parse("8.8.8.8"), IPAddress.Parse("10.1.2.3"), IPAddress.Parse("10.9.9.9") });
			Assert.Equal("10.1.2.3", to?.ToString());
			Assert.Null(why);
		}

		[Fact]
		public void Nothing_is_sent_when_no_private_address_or_none_at_all()
		{
			Assert.Equal((null, HospitalPumpProgramRules.PrivateGateway), HospitalPumpProgramRules.Pick(new[] { IPAddress.Parse("8.8.4.4") }));
			Assert.Equal((null, HospitalPumpProgramRules.GatewayNoAddress), HospitalPumpProgramRules.Pick(Array.Empty<IPAddress>()));
		}

		[Fact]
		public void Save_and_send_use_the_rule_and_connect_to_the_checked_address()
		{
			var s = Src("BL", "Hospital", "HospitalPumpPrograms.cs");
			Assert.Contains("if (!clear && HospitalPumpProgramRules.AddressRefusal(g!.Value.Host) is string bad) return HospitalResult.Fail(bad);", s);
			Assert.Contains("var (addr, noSend) = HospitalPumpProgramRules.Pick(found);\n\t\t\t\t\tif (addr == null) return HospitalResult.Fail(noSend!);", s);
			Assert.Contains("await Transport(to, gw!.Port,", s);
			Assert.Contains("await HospitalOutboundService.TcpAsync(to, gw!.Port,", s);
			Assert.DoesNotContain("TcpAsync(gw!.Host", s);
			int resolve = s.IndexOf("Dns.GetHostAddressesAsync", StringComparison.Ordinal), send = s.IndexOf("TcpAsync(to,", StringComparison.Ordinal);
			Assert.True(resolve > 0 && resolve < send);
		}

		[Theory]
		[InlineData("ar")]
		[InlineData("en")]
		[InlineData("fr")]
		public void Both_refusals_are_said_in_each_language(string lang)
		{
			var x = Src("Resources", "HospitalResources." + lang + ".resx");
			foreach (var k in new[] { HospitalPumpProgramRules.PrivateGateway, HospitalPumpProgramRules.GatewayNoAddress })
				Assert.Contains("<data name=\"" + System.Security.SecurityElement.Escape(k).Replace("&apos;", "'") + "\"", x);
		}
	}
}
