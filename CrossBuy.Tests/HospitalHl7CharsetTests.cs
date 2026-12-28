using System.Text;
using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// p146: every MLLP frame and HTTPS HL7 body was decoded as UTF-8, so an analyser or a monitor that sends ISO 8859-6
	// (Arabic) or 8859-1 and says so in MSH-18 had its patient names and comments turned into replacement characters.
	// The frame is now decoded in the set MSH-18 names (ISO 8859 parts 1-9 and 15), read from the bytes first; anything else
	// stays UTF-8. Pure: no database.
	public class HospitalHl7CharsetTests
	{
		private static string Src(params string[] p)
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			return File.ReadAllText(Path.Combine(new[] { root, "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");   // a Windows checkout is CRLF
		}

		// MSH-13..17 empty, then MSH-18
		private static string Msg(string msh18, string name) =>
			"MSH|^~\\&|LIS|LAB|CB|HOSP|20261228093000||ORU^R01|C1|P|2.5||||||" + msh18 + "\rPID|1||MRN-100004||" + name + "\rOBX|1|NM|4548-4^HbA1c||6.1|%\r";

		private static readonly Encoding Arabic = CodePagesEncodingProvider.Instance.GetEncoding(28596)!;

		[Fact]
		public void Arabic_in_8859_6_is_read_as_Arabic()
		{
			var raw = Msg("8859/6", "مريم^أحمد");
			var bytes = Arabic.GetBytes(raw);
			Assert.Equal(28596, HospitalMllp.CharsetOf(bytes).CodePage);
			Assert.Contains("مريم^أحمد", HospitalMllp.CharsetOf(bytes).GetString(bytes));
		}

		[Fact]
		public void Latin_1_is_read_as_Latin_1()
		{
			var bytes = Encoding.Latin1.GetBytes(Msg("8859/1", "Müller^José"));
			Assert.Contains("Müller^José", HospitalMllp.CharsetOf(bytes).GetString(bytes));
		}

		[Theory]
		[InlineData("")]
		[InlineData("UNICODE UTF-8")]
		[InlineData("ASCII")]
		[InlineData("KLINGON")]
		[InlineData("8859/0")]
		[InlineData("8859/10")]
		public void Anything_else_is_UTF_8(string msh18)
		{
			var bytes = Encoding.UTF8.GetBytes(Msg(msh18, "مريم^أحمد"));
			Assert.Equal(Encoding.UTF8.CodePage, HospitalMllp.CharsetOf(bytes).CodePage);
			Assert.Contains("مريم^أحمد", HospitalMllp.CharsetOf(bytes).GetString(bytes));
		}

		[Fact]
		public void The_first_repetition_names_the_set()
		{
			var bytes = Arabic.GetBytes(Msg("8859/6~UNICODE UTF-8", "مريم"));
			Assert.Equal(28596, HospitalMllp.CharsetOf(bytes).CodePage);
		}

		[Fact]
		public void Short_MSH_or_no_MSH_is_UTF_8()
		{
			Assert.Equal(Encoding.UTF8.CodePage, HospitalMllp.CharsetOf(Encoding.ASCII.GetBytes("H|\\^&|||XN\rP|1\r")).CodePage);   // ASTM
			Assert.Equal(Encoding.UTF8.CodePage, HospitalMllp.CharsetOf(Encoding.ASCII.GetBytes("MSH|^~\\&|A|B\r")).CodePage);
			Assert.Equal(Encoding.UTF8.CodePage, HospitalMllp.CharsetOf(Array.Empty<byte>()).CodePage);
		}

		[Fact]
		public void Each_8859_part_maps_to_its_code_page()
		{
			for (int n = 2; n <= 9; n++) Assert.Equal(28590 + n, HospitalMllp.EncodingOf("8859/" + n).CodePage);
			Assert.Equal(28605, HospitalMllp.EncodingOf("8859/15").CodePage);
			Assert.Equal(28591, HospitalMllp.EncodingOf("8859/1").CodePage);
		}

		[Fact]
		public void A_framed_8859_6_message_comes_out_in_Arabic()
		{
			var body = Arabic.GetBytes(Msg("8859/6", "مريم"));
			var buffer = new List<byte> { 0x0B }; buffer.AddRange(body); buffer.Add(0x1C); buffer.Add(0x0D);
			var got = new List<string>();
			Assert.True(HospitalMllp.TryTake(buffer, got));
			Assert.Contains("PID|1||MRN-100004||مريم", Assert.Single(got));
		}

		[Fact]
		public async Task An_HTTPS_body_is_read_the_same_way()
		{
			Assert.Contains("مريم", await HospitalMllp.ReadHl7Async(new MemoryStream(Arabic.GetBytes(Msg("8859/6", "مريم"))), default));
			var bom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(Msg("", "مريم"))).ToArray();
			var s = await HospitalMllp.ReadHl7Async(new MemoryStream(bom), default);
			Assert.StartsWith("MSH|", s);
			Assert.Contains("مريم", s);
		}

		[Fact]
		public void The_five_HL7_endpoints_use_it()
		{
			var s = Src("Controllers", "HospitalInterfaceApiController.cs");
			Assert.Equal(5, s.Split("raw = await HospitalMllp.ReadHl7Async(Request.Body, ct);").Length - 1);
			Assert.DoesNotContain("new StreamReader(Request.Body, Encoding.UTF8)", s);
		}
	}
}
