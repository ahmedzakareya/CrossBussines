using System.Text;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL SQL-130 — analysers that speak ASTM. What must never happen: a frame with a wrong checksum taken, a frame
	// sent again taken twice, a record cut across frames filed in pieces, a result filed on another specimen than the one
	// its order names, a preliminary result filed as final, or a message the HL7 path cannot read.
	// ==========================================================================================
	public class HospitalAstmTests
	{
		private static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

		// a haematology analyser's message as the Sysmex/Mindray family sends it: the specimen in O-4's third component
		private const string Cbc =
			"H|\\^&|||XN-350^00-26^11001^^^^12345||||||||E1394-97\r" +
			"P|1|||||||U\r" +
			"O|1||^^LAB-000016^B|^^^^WBC\\^^^^RBC\\^^^^HGB|||||||N||||||||||||||F\r" +
			"R|1|^^^^WBC^1|6.52|10*9/L|4.00-11.00|N||F||||20261222115800\r" +
			"R|2|^^^^RBC^1|4.71|10*12/L||N||F\r" +
			"R|3|^^^^HGB^1|13.9|g/dL|13.0-17.0|N||\r" +
			"C|1|I|Specimen read by barcode|G\r" +
			"L|1|N\r";

		private static (List<byte> Replies, List<string> Messages) Send(HospitalAstmReceiver rx, IEnumerable<byte> bytes, int chunk)
		{
			var replies = new List<byte>(); var got = new List<string>(); var all = bytes.ToArray();
			for (int at = 0; at < all.Length; at += chunk)
				replies.AddRange(rx.Feed(all.AsSpan(at, Math.Min(chunk, all.Length - at)), got));
			return (replies, got);
		}

		private static IEnumerable<byte> Session(string message) =>
			new[] { HospitalAstm.Enq }.Concat(HospitalAstm.Frames(message).SelectMany(f => f)).Append(HospitalAstm.Eot);

		[Fact]
		public void The_checksum_is_the_sum_of_the_number_through_etx_modulo_256_in_two_hex_digits()
		{
			var body = Encoding.ASCII.GetBytes("1H|\\^&\r").Append(HospitalAstm.Etx).ToArray();
			Assert.Equal((body.Sum(b => (int)b) % 256).ToString("X2"), HospitalAstm.Checksum(body));
			var f = HospitalAstm.Frames("H|\\^&\rL|1|N\r");
			Assert.Equal(2, f.Count);
			Assert.Equal(new byte[] { 0x02, (byte)'1' }, f[0][..2]);
			Assert.Equal((byte)'2', f[1][1]);
			Assert.Equal(new[] { HospitalAstm.Etx }, f[0][^5..^4]);
			Assert.Equal(new byte[] { 0x0D, 0x0A }, f[0][^2..]);
		}

		[Theory]
		[InlineData(1)]
		[InlineData(3)]
		[InlineData(17)]
		[InlineData(100000)]
		public void A_message_arrives_whole_however_the_stream_is_cut_and_every_frame_is_acknowledged(int chunk)
		{
			var (replies, got) = Send(new HospitalAstmReceiver(), Session(Cbc), chunk);
			Assert.Equal(1 + HospitalAstm.Frames(Cbc).Count, replies.Count);
			Assert.All(replies, r => Assert.Equal(HospitalAstm.Ack, r));
			Assert.Equal(Cbc, Assert.Single(got));
		}

		[Fact]
		public void A_frame_with_a_wrong_checksum_is_refused_and_taken_when_sent_again()
		{
			var frames = HospitalAstm.Frames(Cbc);
			var rx = new HospitalAstmReceiver(); var got = new List<string>();
			Assert.Equal(new[] { HospitalAstm.Ack }, rx.Feed(new[] { HospitalAstm.Enq }, got));
			var bad = frames[0].ToArray(); bad[^4] = bad[^4] == (byte)'0' ? (byte)'1' : (byte)'0';
			Assert.Equal(new[] { HospitalAstm.Nak }, rx.Feed(bad, got));
			Assert.Equal(new[] { HospitalAstm.Ack }, rx.Feed(frames[0], got));
			Assert.Equal(new[] { HospitalAstm.Ack }, rx.Feed(frames[0], got));   // our ACK was lost: the same frame again is taken once
			Assert.Equal(new[] { HospitalAstm.Nak }, rx.Feed(frames[2], got));   // a frame skipped: not the next
			foreach (var f in frames.Skip(1)) Assert.Equal(new[] { HospitalAstm.Ack }, rx.Feed(f, got));
			rx.Feed(new[] { HospitalAstm.Eot }, got);
			Assert.Equal(Cbc, Assert.Single(got));
		}

		[Fact]
		public void A_long_record_goes_on_in_etb_frames_and_the_numbers_wrap_after_seven()
		{
			var longComment = "C|1|I|" + new string('x', 600) + "|G\r";
			var msg = "H|\\^&|||XN-350\r" + string.Concat(Enumerable.Repeat("P|1\r", 8)) + longComment + "L|1|N\r";
			var frames = HospitalAstm.Frames(msg);
			Assert.Contains(frames, f => f[^5] == HospitalAstm.Etb);
			Assert.All(frames, f => Assert.True(f.Length <= HospitalAstm.MaxFrameText + 7));
			Assert.Equal(new[] { '1', '2', '3', '4', '5', '6', '7', '0', '1' }, frames.Take(9).Select(f => (char)f[1]));
			var (replies, got) = Send(new HospitalAstmReceiver(), Session(msg), 64);
			Assert.All(replies, r => Assert.Equal(HospitalAstm.Ack, r));
			Assert.Equal(msg, Assert.Single(got));
		}

		[Fact]
		public void Noise_before_the_enquiry_is_ignored_and_a_message_over_the_limit_ends_the_session()
		{
			var (replies, got) = Send(new HospitalAstmReceiver(), Encoding.ASCII.GetBytes("garbage\r\n").Concat(Session(Cbc)), 50);
			Assert.Equal(Cbc, Assert.Single(got));
			Assert.All(replies, r => Assert.Equal(HospitalAstm.Ack, r));
			var huge = "H|\\^&\r" + string.Concat(Enumerable.Repeat("C|1|I|" + new string('y', 200) + "|G\r", 5200));
			var rx = new HospitalAstmReceiver();
			Send(rx, Session(huge), 4096);
			Assert.True(rx.Overflowed);
		}

		[Fact]
		public void The_records_give_the_sender_each_specimen_and_each_result_in_its_unit()
		{
			var (m, why) = HospitalAstm.Parse(Cbc);
			Assert.Null(why);
			Assert.Equal("XN-350", m!.Device);
			Assert.Null(m.ControlId);
			var o = Assert.Single(m.Orders);
			Assert.Equal("LAB-000016", o.Specimen);
			Assert.Equal(new[] { "WBC", "RBC", "HGB" }, o.Results.Select(r => r.Code));
			Assert.Equal(new[] { "6.52", "4.71", "13.9" }, o.Results.Select(r => r.Value));
			Assert.Equal(new[] { "10*9/L", "10*12/L", "g/dL" }, o.Results.Select(r => r.Units));
			Assert.Equal(new[] { "4.00-11.00", null, "13.0-17.0" }, o.Results.Select(r => r.Range));
			Assert.Equal(new[] { "F", "F", "" }, o.Results.Select(r => r.Status));
		}

		[Fact]
		public void Each_order_becomes_the_hl7_result_the_laboratory_already_reads()
		{
			var (m, _) = HospitalAstm.Parse(Cbc);
			var hl7 = HospitalAstm.ToHl7(m!, 0, Now);
			var (oru, why) = HospitalHl7.ParseOru(hl7);
			Assert.Null(why);
			Assert.Equal(("XN-350", "LAB-000016"), (oru!.Device, oru.Placer));
			Assert.Contains("|XN-350|ASTM|CROSSBUSINESS|", hl7);   // MSH-4 says where it came from
			Assert.Equal(new[] { "WBC", "RBC", "HGB" }, oru.Results.Select(r => r.Code));
			Assert.Equal(new[] { "10*9/L", "10*12/L", "g/dL" }, oru.Results.Select(r => r.Units));
			Assert.All(oru.Results, r => Assert.True(HospitalHl7.Files(r)));   // F, F and none given: final
			Assert.Equal("ASTM-" + m!.Fingerprint, oru.MessageId);
			Assert.Equal(HospitalAstm.ControlId(HospitalAstm.Parse(Cbc).Message!, 0), oru.MessageId);   // the same message again: the same id
		}

		[Theory]
		[InlineData("F", "F", true)]
		[InlineData("V", "F", true)]
		[InlineData("", "F", true)]
		[InlineData("C", "C", true)]
		[InlineData("P", "P", false)]
		[InlineData("X", "X", false)]
		[InlineData("R", "R", false)]
		public void Only_a_final_or_corrected_result_is_filed(string astm, string hl7, bool filed)
		{
			Assert.Equal(hl7, HospitalAstm.Status(astm));
			Assert.Equal(filed, HospitalHl7.Files(new HospitalHl7Obx("X", "X", "1", null, HospitalAstm.Status(astm))));
		}

		[Fact]
		public void Two_specimens_in_one_message_are_two_orders_each_with_its_own_results_and_id()
		{
			const string two = "H|\\^&|MSG-77||BS-240^1.0\rP|1\rO|1|LAB-000020||^^^GLU\rR|1|^^^GLU|5.4|mmol/L|3.9-6.1|N||F\rP|2\rO|1|LAB-000021||^^^CREA\rR|1|^^^CREA|88|umol/L||N||F\rL|1|N\r";
			var (m, why) = HospitalAstm.Parse(two);
			Assert.Null(why);
			Assert.Equal("BS-240", m!.Device);
			Assert.Equal(new[] { "LAB-000020", "LAB-000021" }, m.Orders.Select(o => o.Specimen));
			Assert.Equal(new[] { "GLU", "CREA" }, m.Orders.Select(o => o.Results.Single().Code));
			var a = HospitalHl7.ParseOru(HospitalAstm.ToHl7(m, 0, Now)).Message!;
			var b = HospitalHl7.ParseOru(HospitalAstm.ToHl7(m, 1, Now)).Message!;
			Assert.Equal(("MSG-77-1", "LAB-000020", "GLU"), (a.MessageId, a.Placer, a.Results.Single().Code));
			Assert.Equal(("MSG-77-2", "LAB-000021", "CREA"), (b.MessageId, b.Placer, b.Results.Single().Code));
		}

		[Fact]
		public void The_senders_own_separators_and_escapes_are_honoured_and_nothing_breaks_the_hl7()
		{
			// a sender may choose other separators in its header; an escaped component separator is a character of the value
			const string odd = "H!@#$!!!LIS-X\rO!1!LAB-000030\rR!1!###K!4.1!mmol/L!3.5$S$5.1!N!!F\rL!1\r";
			var (m, why) = HospitalAstm.Parse(odd);
			Assert.Null(why);
			var r = m!.Orders.Single().Results.Single();
			Assert.Equal(("K", "4.1", "3.5#5.1"), (r.Code, r.Value, r.Range));
			const string pipes = "H|\\^&|||A|B\rO|1|LAB-1\rR|1|^^^NOTE|a&F&b&S&c|||N||F\rL|1\r";
			var hl7 = HospitalAstm.ToHl7(HospitalAstm.Parse(pipes).Message!, 0, Now);
			var oru = HospitalHl7.ParseOru(hl7).Message!;
			Assert.Equal("abc", oru.Results.Single().Value);   // HL7's separators inside a value are dropped, not passed on
		}

		[Theory]
		[InlineData("", "This is not an ASTM message (no header record)")]
		[InlineData("MSH|^~\\&|X\r", "This is not an ASTM message (no header record)")]
		[InlineData("H|\\^&\rP|1\rL|1\r", "The message names no order (O record)")]
		[InlineData("H|\\^&\rR|1|^^^GLU|5|mmol/L\rL|1\r", "An order names no specimen (O-3 or O-4)")]
		[InlineData("H|\\^&\rO|1|LAB-1\rL|1\r", "The message holds no results (R records)")]
		public void A_message_that_cannot_be_filed_says_why(string raw, string refusal)
		{
			var (m, why) = HospitalAstm.Parse(raw);
			Assert.Null(m);
			Assert.Equal(refusal, why);
		}

		[Fact]
		public void A_pasted_message_is_known_as_astm_with_or_without_its_frames()
		{
			Assert.True(HospitalAstm.Looks(Cbc));
			Assert.False(HospitalAstm.Looks("MSH|^~\\&|SUDOSCAN|x\rOBR|1|NF-000001\r"));
			Assert.False(HospitalAstm.Looks("Hello"));
			var framed = Encoding.Latin1.GetString(HospitalAstm.Frames(Cbc).SelectMany(f => f).ToArray());
			Assert.True(HospitalAstm.Looks(framed));
			Assert.Equal(Cbc, HospitalAstm.Unframe(framed));
			Assert.Equal("LAB-000016", HospitalAstm.Parse(framed).Message!.Orders.Single().Specimen);
		}

		[Fact]
		public void A_port_speaks_hl7_unless_it_is_set_to_astm_and_any_other_protocol_is_skipped()
		{
			HospitalMllpListenerOptions L(int port, string? protocol) => new() { Port = port, Interface = "COBAS-1", Key = "k", Protocol = protocol! };
			var (ok, skipped) = HospitalMllp.Validate(new[] { L(2575, null), L(2576, "astm"), L(2577, "HL7"), L(2578, "FTP") });
			Assert.Equal(new[] { 2575, 2576, 2577 }, ok.Select(o => o.Port));
			Assert.Equal(new[] { false, true, false }, ok.Select(HospitalMllp.IsAstm));
			Assert.Contains("port 2578: protocol 'FTP' is not HL7, ASTM or POCT1A", skipped);
			Assert.Equal("HL7", new HospitalMllpListenerOptions().Protocol);
		}

		[Theory]
		[InlineData("10*9/L", "x10⁹/L", true)]
		[InlineData("10^9/L", "x10⁹/L", true)]
		[InlineData("10E9/L", "×10⁹/L", true)]
		[InlineData("10*12/L", "x10¹²/L", true)]
		[InlineData("umol/L", "µmol/L", true)]
		[InlineData("mcg/L", "μg/l", true)]
		[InlineData("10*3/uL", "x10⁹/L", false)]   // the same count in other units is still another unit: the analyte's unit decides
		[InlineData("10*9/L", "x10¹²/L", false)]
		[InlineData("mg/dL", "mmol/L", false)]
		[InlineData("g/dL", "g/L", false)]
		[InlineData("%", "%", true)]
		public void A_unit_is_the_same_however_either_hand_writes_its_power_or_its_micro(string device, string analyte, bool same) =>
			Assert.Equal(same, HospitalLabDeviceRules.SameUnit(device, analyte));

		[Fact]
		public void A_unit_the_laboratory_writes_with_a_superscript_crosses_the_line_whole_and_latin1_bytes_are_read_as_latin1()
		{
			const string msg = "H|\\^&|||XN-350\rO|1|LAB-000016\rR|1|^^^WBC|6.5|x10⁹/L||N||F\rL|1\r";
			var (_, got) = Send(new HospitalAstmReceiver(), Session(msg), 5);
			Assert.Equal(msg, Assert.Single(got));
			Assert.Equal("x10⁹/L", HospitalAstm.Parse(got[0]).Message!.Orders.Single().Results.Single().Units);
			var latin = Encoding.Latin1.GetBytes("R|1|^^^ALB|40|g/L\rR|2|^^^B12|300|µmol/L\r");
			Assert.Equal("R|1|^^^ALB|40|g/L\rR|2|^^^B12|300|µmol/L\r", HospitalAstm.Decode(latin));
		}

		[Fact]
		public void The_channel_matches_its_slice()
		{
			Assert.True(HospitalInterfaceChannel.Astm.Length <= 5);   // Channel nvarchar(5)
			var s = HospitalSliceParity.Slice("hospital_astm_channel.sql");
			Assert.Contains("CHECK (Channel IN (''HTTPS'',''MLLP'',''SIM'',''ASTM''))", s);
			Assert.Contains("THROW 52751", s);
			var i = new HospitalInterface { ID = 5, CompanyId = 1, Code = "XN-350" };
			Assert.Equal(new[] { "ASTM", "SIM", "MLLP", "HTTPS" },
				new[] { HospitalInterfaceChannel.Astm, HospitalInterfaceChannel.Simulated, HospitalInterfaceChannel.Mllp, HospitalInterfaceChannel.Https }
					.Select(c => HospitalInterfaceHealthRules.LogRow(i, c, "1", "AA", null, Now).Channel));
		}
	}
}
