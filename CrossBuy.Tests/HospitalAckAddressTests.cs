using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// p147: every acknowledgement left MSH-5/MSH-6 empty and said version 2.5 whatever was received, so an engine that
	// routes ACKs by their receiving fields, or checks the version it is answered in, could not place them. The ACK now
	// repeats the sender's MSH-3/MSH-4 (only under the standard delimiters) and its version (2.3 to 2.8.2). Pure: no database.
	public class HospitalAckAddressTests
	{
		private static string Src(params string[] p)
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			return File.ReadAllText(Path.Combine(new[] { root, "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");   // a Windows checkout is CRLF
		}

		private static readonly DateTime Now = new(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc);
		private static string Raw(string head = "MSH|^~\\&|XN-LIS|CENTRAL LAB", string version = "2.6") =>
			head + "|CROSSBUSINESS|HOSPITAL|20261228095900||ORU^R01^ORU_R01|C77|P|" + version + "\rPID|1||MRN-100004\r";
		private static string[] Msh(string ack) => ack.Split('\r')[0].Split('|');

		[Fact]
		public void The_ack_is_addressed_to_its_sender_in_its_version()
		{
			var ack = HospitalInterfaceRules.AddressTo(HospitalInterfaceRules.Ack("C77", "AA", null, Now), Raw());
			var f = Msh(ack);
			Assert.Equal("XN-LIS", f[4]);
			Assert.Equal("CENTRAL LAB", f[5]);
			Assert.Equal("2.6", f[11]);
			Assert.Equal("ACK^R01^ACK", f[8]);
			Assert.Equal("MSA|AA|C77", ack.Split('\r')[1]);   // the rest of the ACK as it was
			Assert.EndsWith("\r", ack);
		}

		[Theory]
		[InlineData("2.3")]
		[InlineData("2.5.1")]
		[InlineData("2.8.2")]
		public void Known_versions_are_repeated(string v) => Assert.Equal(v, Msh(HospitalInterfaceRules.AddressTo(HospitalInterfaceRules.Ack("C77", "AA", null, Now), Raw(version: v)))[11]);

		[Theory]
		[InlineData("")]
		[InlineData("2.1")]
		[InlineData("3.0")]
		[InlineData("2.5|evil")]
		public void Other_versions_stay_2_5(string v) => Assert.Equal("2.5", Msh(HospitalInterfaceRules.AddressTo(HospitalInterfaceRules.Ack("C77", "AA", null, Now), Raw(version: v)))[11]);

		[Fact]
		public void Other_delimiters_leave_the_receiving_fields_empty()
		{
			var f = Msh(HospitalInterfaceRules.AddressTo(HospitalInterfaceRules.Ack("C77", "AA", null, Now), Raw("MSH|^~\\#|XN-LIS|CENTRAL LAB")));
			Assert.Equal("", f[4]);
			Assert.Equal("", f[5]);
			Assert.Equal("2.6", f[11]);
		}

		[Fact]
		public void A_non_ack_or_an_unreadable_message_is_left_alone()
		{
			var ack = HospitalInterfaceRules.Ack("C77", "AR", "x", Now);
			Assert.Equal(ack, HospitalInterfaceRules.AddressTo(ack, "not hl7"));
			Assert.Equal(ack, HospitalInterfaceRules.AddressTo(ack, null));
			const string rsp = "MSH|^~\\&|CB|HOSPITAL|||20261228||RSP^K11^RSP_K11|R1|P|2.5.1\rMSA|AA|Q1\r";
			Assert.Equal(rsp, HospitalInterfaceRules.AddressTo(rsp, Raw()));
		}

		[Fact]
		public void Control_characters_and_long_names_are_cleaned()
		{
			var f = Msh(HospitalInterfaceRules.AddressTo(HospitalInterfaceRules.Ack("C77", "AA", null, Now), Raw("MSH|^~\\&|A\u0001B|" + new string('L', 300))));
			Assert.Equal("AB", f[4]);
			Assert.Equal(180, f[5].Length);
		}

		[Fact]
		public void A_framed_raw_is_read()
		{
			var f = Msh(HospitalInterfaceRules.AddressTo(HospitalInterfaceRules.Ack("C77", "AA", null, Now), "\v" + Raw()));
			Assert.Equal("XN-LIS", f[4]);
		}

		[Fact]
		public void Mllp_and_the_five_https_endpoints_address_their_acks()
		{
			Assert.Contains("await stream.WriteAsync(HospitalMllp.Frame(HospitalInterfaceRules.AddressTo(ack, m)), stop);", Src("BL", "Hospital", "HospitalMllpListener.cs"));
			var c = Src("Controllers", "HospitalInterfaceApiController.cs");
			Assert.Equal(5, c.Split("return Content(HospitalInterfaceRules.AddressTo(await HospitalInterfaceInbound.").Length - 1);
			Assert.DoesNotContain("return Content(await HospitalInterfaceInbound.", c);
		}
	}
}
