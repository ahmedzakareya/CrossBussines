using System.Text;
using System.Xml.Linq;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL SQL-132 — point-of-care devices that speak POCT1-A. What must never happen: a document cut across reads
	// taken in pieces, a quality-control reading filed on a patient, a test filed under a laboratory test that does not
	// read every one of its codes, a message the HL7 path cannot read, an acknowledgement the device cannot parse, or an
	// XML document that pulls in an outside entity.
	// ==========================================================================================
	public class HospitalPoctTests
	{
		private static readonly DateTime Now = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);

		private const string Hello =
			"<?xml version=\"1.0\" encoding=\"utf-8\"?><HEL.R01><HDR><HDR.message_type V=\"HEL.R01\"/><HDR.control_id V=\"1001\"/><HDR.version_id V=\"POCT1\"/>" +
			"<HDR.creation_dttm V=\"2026-12-23T11:58:00+03:00\"/></HDR><HEL><HEL.vendor_id V=\"ACME\"/></HEL><DEV><DEV.device_id V=\"GLU-METER-07\"/><DEV.model_id V=\"G7\"/></DEV></HEL.R01>";

		private const string Obs =
			"<OBS.R01><HDR><HDR.message_type V=\"OBS.R01\"/><HDR.control_id V=\"1003\"/><HDR.version_id V=\"POCT1\"/><HDR.creation_dttm V=\"2026-12-23T12:00:00+03:00\"/></HDR>" +
			"<SVC><SVC.role_cd V=\"OBS\"/><SVC.observation_dttm V=\"2026-12-23T11:55:00+03:00\"/>" +
			"<PT><PT.patient_id V=\"MRN-100003\"/><OBS><OBS.observation_id V=\"GLU\"/><OBS.value V=\"11.2\" U=\"mmol/L\"/><OBS.normal_lo-hi_limit V=\"3.9-7.8\"/><OBS.interpretation_cd V=\"H\"/></OBS></PT>" +
			"<OPR><OPR.operator_id V=\"N-0457\"/></OPR></SVC>" +
			"<SVC><SVC.role_cd V=\"LQC\"/><SVC.observation_dttm V=\"2026-12-23T07:00:00+03:00\"/><CTC><CTC.name V=\"Level 2\"/><OBS><OBS.observation_id V=\"GLU\"/><OBS.value V=\"6.1\" U=\"mmol/L\"/></OBS></CTC></SVC>" +
			"</OBS.R01>";

		[Fact]
		public void Documents_are_taken_whole_however_the_bytes_arrive()
		{
			var all = Encoding.UTF8.GetBytes("  " + Hello + "\r\n" + Obs + "<EOT.R01><HDR><HDR.message_type V=\"EOT.R01\"/><HDR.control_id V=\"1004\"/></HDR></EOT.R01>");
			var rx = new HospitalPoctReceiver(); var docs = new List<string>();
			rx.Feed(all, docs);
			Assert.Equal(new[] { "HEL.R01", "OBS.R01", "EOT.R01" }, docs.Select(d => HospitalPoct.Parse(d).Message!.Type));

			var slow = new HospitalPoctReceiver(); var one = new List<string>();
			foreach (var b in all) slow.Feed(new[] { b }, one);   // a byte at a time: no document taken early or twice
			Assert.Equal(docs, one);
			Assert.False(slow.Overflowed);
		}

		[Fact]
		public void A_letter_cut_between_reads_is_kept_whole()
		{
			string doc = "<DST.R01><HDR><HDR.message_type V=\"DST.R01\"/><HDR.control_id V=\"7\"/></HDR><DST><DST.status_dttm V=\"x\"/><NOTE V=\"µ-ميكرو\"/></DST></DST.R01>";
			var bytes = Encoding.UTF8.GetBytes(doc);
			int cut = Array.IndexOf(bytes, (byte)0xC2) + 1;   // inside the two bytes of µ
			var rx = new HospitalPoctReceiver(); var docs = new List<string>();
			rx.Feed(bytes.AsSpan(0, cut), docs); Assert.Empty(docs);
			rx.Feed(bytes.AsSpan(cut), docs);
			Assert.Equal(doc, docs.Single());
		}

		[Fact]
		public void A_document_that_never_closes_ends_the_conversation()
		{
			var rx = new HospitalPoctReceiver(); var docs = new List<string>();
			rx.Feed(Encoding.UTF8.GetBytes("<OBS.R01>"), docs);
			var filler = Encoding.UTF8.GetBytes(new string('x', 64 * 1024));
			for (int i = 0; i < 17 && !rx.Overflowed; i++) rx.Feed(filler, docs);
			Assert.True(rx.Overflowed); Assert.Empty(docs);
		}

		[Fact]
		public void An_observations_message_is_read_test_by_test()
		{
			var (m, why) = HospitalPoct.Parse(Obs);
			Assert.Null(why);
			Assert.Equal("OBS.R01", m!.Type); Assert.Equal("1003", m.ControlId);
			Assert.Equal(2, m.Tests.Count);
			var t = m.Tests[0];
			Assert.Equal("OBS", t.Role); Assert.Equal("MRN-100003", t.PatientId); Assert.Equal("N-0457", t.Operator);
			Assert.Equal(new DateTime(2026, 12, 23, 8, 55, 0, DateTimeKind.Utc), t.ObservedAt);
			Assert.Equal(new HospitalPoctObservation("GLU", "11.2", "mmol/L", "3.9-7.8", "H"), t.Observations.Single());
			Assert.Equal("LQC", m.Tests[1].Role);            // quality control: read, never a patient's
			Assert.Null(m.Tests[1].PatientId);
			Assert.Equal("GLU-METER-07", HospitalPoct.Parse(Hello).Message!.Device);
		}

		[Theory]
		[InlineData("MSH|^~\\&|X|Y", "This is not a POCT1-A message (the XML cannot be read)")]
		[InlineData("<OBS.R01><SVC/></OBS.R01>", "This is not a POCT1-A message (no header)")]
		[InlineData("<OBS.R01><HDR><HDR.message_type V=\"OBS.R01\"/></HDR><SVC><PT><PT.patient_id V=\"1\"/></PT></SVC></OBS.R01>", "The message holds no observations")]
		[InlineData("", "This is not a POCT1-A message")]
		public void What_cannot_be_read_says_why(string xml, string why) => Assert.Equal(why, HospitalPoct.Parse(xml).Error);

		[Fact]
		public void An_outside_entity_is_never_followed()
		{
			string xxe = "<?xml version=\"1.0\"?><!DOCTYPE r [<!ENTITY x SYSTEM \"file:///c:/windows/win.ini\">]><OBS.R01><HDR><HDR.control_id V=\"&x;\"/></HDR></OBS.R01>";
			Assert.Null(HospitalPoct.Parse(xxe).Message);
		}

		[Fact]
		public void Looks_tells_POCT1_A_from_HL7_and_ASTM()
		{
			Assert.True(HospitalPoct.Looks(Obs)); Assert.True(HospitalPoct.Looks("\r\n " + Hello));
			Assert.False(HospitalPoct.Looks("MSH|^~\\&|X")); Assert.False(HospitalPoct.Looks("H|\\^&|||XN")); Assert.False(HospitalPoct.Looks(null));
		}

		[Fact]
		public void Each_test_has_its_own_control_id()
		{
			var m = HospitalPoct.Parse(Obs).Message!;
			Assert.Equal(new[] { "1003-1", "1003-2" }, new[] { 0, 1 }.Select(k => HospitalPoct.ControlId(m, k)));
			var noId = m with { ControlId = "", Tests = new[] { m.Tests[0] } };
			string a = HospitalPoct.ControlId(noId, 0);
			Assert.StartsWith("POCT-", a); Assert.Equal(21, a.Length);
			Assert.Equal(a, HospitalPoct.ControlId(noId, 0));   // the same test sent again: the same id, so it is not filed twice
		}

		[Fact]
		public void The_laboratory_test_must_read_every_code_and_a_point_of_care_one_comes_first()
		{
			var tests = new (int, string, IReadOnlyCollection<string>)[]
			{
				(1, "LAB-FBS", new[] { "GLU" }),
				(2, "LAB-POCGLU", new[] { "glu" }),
				(3, "LAB-ABG", new[] { "PH", "PCO2", "PO2" }),
				(4, "LAB-KFT", new[] { "UREA", "CREA", "GLU", "NA" }),
			};
			Assert.Equal(2, HospitalPoct.PickService(tests, new[] { "GLU" }));
			Assert.Equal(1, HospitalPoct.PickService(tests.Where(t => t.Item1 != 2), new[] { "GLU" }));   // the smallest that reads it
			Assert.Equal(3, HospitalPoct.PickService(tests, new[] { "pH", "pCO2" }));
			Assert.Null(HospitalPoct.PickService(tests, new[] { "PH", "LAC" }));   // no test reads lactate: nothing is guessed
			Assert.Null(HospitalPoct.PickService(tests, Array.Empty<string>()));
		}

		[Fact]
		public void A_patient_test_becomes_the_result_message_the_laboratory_reads()
		{
			var m = HospitalPoct.Parse(Obs).Message!;
			string hl7 = HospitalPoct.ToHl7(m, 0, "GLU-METER-07", "LAB-000040", Now);
			var (oru, why) = HospitalHl7.ParseOru(hl7);
			Assert.Null(why);
			Assert.Equal("GLU-METER-07", oru!.Device); Assert.Equal("1003-1", oru.MessageId); Assert.Equal("LAB-000040", oru.Placer);
			var r = oru.Results.Single();
			Assert.Equal(("GLU", "11.2", "mmol/L", "F"), (r.Code, r.Value, r.Units, r.Status));
		}

		[Fact]
		public void The_acknowledgement_is_a_POCT1_A_document_the_device_can_read()
		{
			var ack = XDocument.Parse(HospitalPoct.AckFor("1003", "AE", "No patient has the file number <MRN & co>", "CB-2", Now)).Root!;
			Assert.Equal("ACK.R01", ack.Name.LocalName);
			Assert.Equal("ACK.R01", ack.Element("HDR")!.Element("HDR.message_type")!.Attribute("V")!.Value);
			Assert.Equal("CB-2", ack.Element("HDR")!.Element("HDR.control_id")!.Attribute("V")!.Value);
			Assert.Equal("AE", ack.Element("ACK")!.Element("ACK.type_cd")!.Attribute("V")!.Value);
			Assert.Equal("1003", ack.Element("ACK")!.Element("ACK.ack_control_id")!.Attribute("V")!.Value);
			Assert.Equal("No patient has the file number <MRN & co>", ack.Element("ACK")!.Element("ACK.note_txt")!.Attribute("V")!.Value);
			var end = XDocument.Parse(HospitalPoct.EndFor("CB-3", Now)).Root!;
			Assert.Equal("END.R01", end.Name.LocalName);
			Assert.Equal("NRM", end.Element("TRM")!.Element("TRM.reason_cd")!.Attribute("V")!.Value);
			Assert.Equal("1003", HospitalPoct.RawControlId("<OBS.R01><HDR><HDR.control_id V=\"1003\"/><broken"));
		}

		[Fact]
		public void A_port_may_speak_POCT1_A()
		{
			HospitalMllpListenerOptions L(int port, string? protocol) => new() { Port = port, Interface = "GLU-DOCK", Key = "k", Protocol = protocol! };
			var (ok, skipped) = HospitalMllp.Validate(new[] { L(2577, "poct1a"), L(2578, "POCT"), L(2579, "ASTM") });
			Assert.Equal(new[] { 2577, 2579 }, ok.Select(o => o.Port));
			Assert.Equal(new[] { "POCT1A", "ASTM" }, ok.Select(HospitalMllp.ProtocolOf));
			Assert.Equal("HL7", HospitalMllp.ProtocolOf(new HospitalMllpListenerOptions()));
			Assert.Contains("port 2578: protocol 'POCT' is not HL7, ASTM or POCT1A", skipped);
		}

		[Fact]
		public void The_channel_matches_its_slice()
		{
			Assert.True(HospitalInterfaceChannel.Poct.Length <= 5);   // Channel nvarchar(5)
			var s = HospitalSliceParity.Slice("hospital_poct_channel.sql");
			Assert.Contains("CHECK (Channel IN (''HTTPS'',''MLLP'',''SIM'',''ASTM'',''POCT''))", s);
			Assert.Contains("THROW 52770", s); Assert.Contains("THROW 52771", s);
			var i = new HospitalInterface { ID = 5, CompanyId = 1, Code = "GLU-DOCK" };
			Assert.Equal(new[] { "POCT", "ASTM", "SIM", "MLLP", "HTTPS" },
				new[] { HospitalInterfaceChannel.Poct, HospitalInterfaceChannel.Astm, HospitalInterfaceChannel.Simulated, HospitalInterfaceChannel.Mllp, HospitalInterfaceChannel.Https }
					.Select(c => HospitalInterfaceHealthRules.LogRow(i, c, "1", "AA", null, Now).Channel));
		}
	}
}
