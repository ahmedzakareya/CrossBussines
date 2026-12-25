using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// p124 B2: an order waiting for an analyser that speaks HL7 goes out on its link as OML^O33, built from the same
	// answer an ASTM analyser gets; the analyser's ORL^O34 closes it, each refused test logged with its reason. What
	// must never happen: another company's patient or codes in the message, another analyser's codes, a name sent
	// when the interface does not send names, a refusal retried for ever, or an answer to no order filed as results.
	// ==========================================================================================
	public class HospitalHl7OrderTests
	{
		private static readonly DateTime Ward = new(2026, 12, 25, 23, 0, 0);

		private static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy", "sql"))) return d.FullName;
			throw new InvalidOperationException("the repository root was not found");
		}
		private static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");
		private static string Body(string src, string head)
		{
			int a = src.IndexOf(head, StringComparison.Ordinal);
			Assert.True(a >= 0, head);
			return src[a..src.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal)];
		}

		// two companies, both armed: the same accession, the same analyser name, each its own patient and codes
		private static HospitalAstmQueryAnswer Build(int co, bool sendsName = true)
		{
			var orders = new[]
			{
				new HospitalLabOrder { ID = 19, CompanyId = 1, AccessionNo = "LAB-000019", PatientId = 27, ServiceId = 11, Status = HospitalLabStatus.Received, Priority = HospitalLabPriority.Routine, CollectedAt = new DateTime(2026, 12, 25, 17, 3, 0, DateTimeKind.Utc) },
				new HospitalLabOrder { ID = 919, CompanyId = 2, AccessionNo = "LAB-000019", PatientId = 927, ServiceId = 911, Status = HospitalLabStatus.Received, Priority = HospitalLabPriority.Stat },
			};
			var patients = new[]
			{
				new HospitalPatient { ID = 27, CompanyId = 1, Mrn = "MRN-100027", NameEn = "Test Alpha", Sex = HospitalPatientSex.Female, BirthDate = new DateTime(1990, 5, 6) },
				new HospitalPatient { ID = 927, CompanyId = 2, Mrn = "MRN-B-900927", NameEn = "Other Beta", Sex = HospitalPatientSex.Male },
			};
			var analytes = new[]
			{
				new HospitalLabAnalyte { ID = 7, CompanyId = 1, ServiceId = 11, Code = "HBA1C", IsActive = true, SortOrder = 1 },
				new HospitalLabAnalyte { ID = 8, CompanyId = 1, ServiceId = 11, Code = "EAG", IsActive = true, SortOrder = 2 },
				new HospitalLabAnalyte { ID = 97, CompanyId = 2, ServiceId = 911, Code = "BHBA", IsActive = true, SortOrder = 1 },
			};
			var maps = new[]
			{
				new HospitalDeviceCodeMap { ID = 5, CompanyId = 1, Device = "XN-SIM", DeviceCode = "A1C-X", AnalyteId = 7 },
				new HospitalDeviceCodeMap { ID = 6, CompanyId = 1, Device = "XN-SIM", DeviceCode = "EAG^X", AnalyteId = 8 },
				new HospitalDeviceCodeMap { ID = 7, CompanyId = 1, Device = "COBAS-C311", DeviceCode = "OTHER-DEV", AnalyteId = 7 },   // another analyser: never sent to XN-SIM
				new HospitalDeviceCodeMap { ID = 95, CompanyId = 2, Device = "XN-SIM", DeviceCode = "B-CODE", AnalyteId = 97 },
			};
			var q = new HospitalAstmQueryRequest("XN-SIM", new[] { "LAB-000019" }, "D-1");
			return HospitalAstmQuery.Build(co, q, orders, patients, Array.Empty<int>(), analytes, Array.Empty<HospitalLabResult>(), maps, sendsName);
		}

		[Fact]
		public void The_order_goes_out_as_OML_O33_with_the_named_analysers_codes_only()
		{
			var a = Build(1);
			var oml = HospitalHl7.Oml(a.Orders.Single(), HospitalOrderDownload.MessageId(12), "XN-SIM", Ward);
			var seg = oml.Split('\r', StringSplitOptions.RemoveEmptyEntries);
			Assert.Equal("MSH|^~\\&|CROSSBUSINESS|HOSPITAL|XN-SIM||20261225230000||OML^O33^OML_O33|D-12|P|2.5.1", seg[0]);
			Assert.Equal("PID|1||MRN-100027^^^HOSPITAL^MR||Test Alpha||19900506|F", seg[1]);
			var spm = seg[2].Split('|');
			Assert.Equal("SPM", spm[0]); Assert.Equal("LAB-000019", spm[2]); Assert.Equal(18, spm.Length);
			Assert.Equal("20261225" + a.Orders[0].CollectedAt!.Value.ToString("HHmm") + "00", spm[17]);   // the ward's clock, as the ASTM answer has it
			Assert.Equal(new[] { "ORC|NW|LAB-000019", "TQ1|1||||||||R", "OBR|1|LAB-000019||A1C-X", "ORC|NW|LAB-000019", "TQ1|1||||||||R", "OBR|2|LAB-000019||EAG\\S\\X" }, seg[3..]);
			Assert.DoesNotContain("OTHER-DEV", oml, StringComparison.Ordinal);
			Assert.Equal(new[] { "A1C-X", "EAG^X" }, a.Orders[0].DeviceCodes);   // the codes the ORL's OBR^n refer to, in order
		}

		[Fact]
		public void Each_company_sends_its_own_patient_and_codes_and_never_the_others()
		{
			var one = HospitalHl7.Oml(Build(1).Orders.Single(), "D-1", "XN-SIM", Ward);
			var two = HospitalHl7.Oml(Build(2).Orders.Single(), "D-1", "XN-SIM", Ward);
			foreach (var leak in new[] { "MRN-B-900927", "Other Beta", "B-CODE" }) Assert.DoesNotContain(leak, one, StringComparison.Ordinal);
			foreach (var leak in new[] { "MRN-100027", "Test Alpha", "A1C-X", "EAG" }) Assert.DoesNotContain(leak, two, StringComparison.Ordinal);
			Assert.Contains("OBR|1|LAB-000019||B-CODE", two, StringComparison.Ordinal);
			Assert.Contains("TQ1|1||||||||S", two, StringComparison.Ordinal);   // company two's order is urgent
			Assert.Empty(Build(3).Orders);                                      // a third company: nothing at all
		}

		[Fact]
		public void The_name_goes_only_when_the_interface_sends_it()
		{
			var oml = HospitalHl7.Oml(Build(1, sendsName: false).Orders.Single(), "D-1", "XN-SIM", Ward);
			Assert.Contains("PID|1||MRN-100027^^^HOSPITAL^MR||||19900506|F", oml, StringComparison.Ordinal);
			Assert.DoesNotContain("Test Alpha", oml, StringComparison.Ordinal);
		}

		[Fact]
		public void The_analysers_answer_names_each_refused_test()
		{
			var codes = new[] { "A1C-X", "EAG^X" };
			const string msh = "MSH|^~\\&|XN-SIM|LAB|CROSSBUSINESS|HOSPITAL|20261225230005||ORL^O34^ORL_O34|R1|P|2.5.1\r";
			var aa = HospitalHl7.ParseOrl(msh + "MSA|AA|D-12\r", codes)!;
			Assert.Equal(("AA", "D-12"), (aa.Code, aa.Control)); Assert.Empty(aa.Refused);
			Assert.Equal("The analyser took the order", HospitalHl7.OrlLine(aa));
			// AE: a test refused by its OBR's place
			var ae = HospitalHl7.ParseOrl(msh + "MSA|AE|D-12\rERR||OBR^2|103^Table value not found^HL70357|E||||test not on this analyser\r", codes)!;
			Assert.Equal("AE", ae.Code); Assert.Equal(new[] { ("EAG^X", "test not on this analyser") }, ae.Refused);
			Assert.Equal("Refused by the analyser: EAG^X (test not on this analyser)", HospitalHl7.OrlLine(ae));
			// or by its ORC: UA unable to accept, with the OBR naming the test
			var ua = HospitalHl7.ParseOrl(msh + "MSA|AE|D-12\rPID|1||MRN-100027\rSPM|1|LAB-000019\rORC|UA|LAB-000019\rOBR|1|LAB-000019||A1C-X^HbA1c\rORC|OK|LAB-000019\rOBR|2|LAB-000019||EAG\\S\\X\r", codes)!;
			Assert.Equal(new[] { ("A1C-X", "unable to accept") }, ua.Refused);
			// AR naming no test: every test it was sent, with the analyser's words
			var ar = HospitalHl7.ParseOrl(msh + "MSA|AR|D-12|busy\r", codes)!;
			Assert.Equal(new[] { ("A1C-X", "busy"), ("EAG^X", "busy") }, ar.Refused);
			// an ERR pointing past the tests sent names nothing
			Assert.Empty(HospitalHl7.ParseOrl(msh + "MSA|AE|D-12\rERR||OBR^9|207|E\r", codes)!.Refused);
			// not an ORL^O34: not an answer to an order
			Assert.Null(HospitalHl7.ParseOrl("MSH|^~\\&|XN-SIM||||||ACK^R22|R1|P|2.5.1\rMSA|AA|D-12\r", codes));
			Assert.Null(HospitalHl7.ParseOrl("MSH|^~\\&|XN-SIM||||||ORL^O34|R1|P|2.5.1\r", codes));   // no MSA
			Assert.Null(HospitalHl7.ParseOrl("garbage", codes));
		}

		[Fact]
		public void The_link_sends_when_free_waits_for_the_answer_and_never_files_an_answer_as_results()
		{
			var l = Src("BL", "Hospital", "HospitalMllpListener.cs");
			var serve = Body(l, "private async Task ServeAsync(HospitalMllpListenerOptions l, TcpClient client, CancellationToken stop)");
			int send = serve.IndexOf("await stream.WriteAsync(HospitalMllp.Frame(text), stop);", StringComparison.Ordinal);
			Assert.True(serve.IndexOf("if (sent == null && DateTime.UtcNow >= pollAt)", StringComparison.Ordinal) is int free and > 0 && send > free, "one order at a time, only when none is waiting for its answer");
			Assert.Contains("DateTime.UtcNow.AddSeconds(HospitalHl7.OrlWaitSeconds)", serve, StringComparison.Ordinal);
			// the answer to our order is consumed before anything is filed; any other ORL is ignored, never answered
			int ours = serve.IndexOf("HospitalHl7.ParseOrl(m, a.Codes) is { } orl && orl.Control == a.Control", StringComparison.Ordinal);
			int stray = serve.IndexOf("if (HospitalHl7.ParseOrl(m, Array.Empty<string>()) != null)", StringComparison.Ordinal);
			int filed = serve.IndexOf("HospitalInterfaceInbound.MllpAsync(scope.ServiceProvider, l, m, stop)", StringComparison.Ordinal);
			Assert.True(ours > 0 && stray > ours && filed > stray, "an ORL never reaches the results path");
			// silence, and a link that goes with the order unanswered, count one try
			Assert.Contains("await HospitalInterfaceInbound.Hl7DownloadDoneAsync(scope.ServiceProvider, l, w.Id, null, stop);", serve, StringComparison.Ordinal);
			Assert.Contains("if (sent is { } lost && !stop.IsCancellationRequested)", l, StringComparison.Ordinal);
			// HL7 and ASTM share one outbox step and one closing step; the HL7 link logs on its own channel
			Assert.Contains("NextDownloadAsync(sp, l, HospitalInterfaceChannel.Mllp, ct)", l, StringComparison.Ordinal);
			Assert.Contains("NextDownloadAsync(sp, l, HospitalInterfaceChannel.Astm, ct)", l, StringComparison.Ordinal);
			Assert.Contains("DownloadDoneAsync(sp, l, outboxId, HospitalInterfaceChannel.Mllp, orl == null ? HospitalHl7.NoOrl : null, orl, ct)", l, StringComparison.Ordinal);
		}

		[Fact]
		public void A_refusal_closes_the_order_and_silence_counts_a_try()
		{
			var l = Src("BL", "Hospital", "HospitalMllpListener.cs");
			var done = Body(l, "private static async Task DownloadDoneAsync(");
			Assert.Contains("if (failed == null) HospitalOrderDownload.Done(row, DateTime.UtcNow, refused ? HospitalHl7.OrlLine(orl!) : null); else HospitalOrderDownload.Failed(row, failed);", done, StringComparison.Ordinal);
			Assert.Contains("else if (refused) await LoggedAsync(sp, i, channel, HospitalOrderDownload.MessageId(row.ID), orl!.Code, HospitalHl7.OrlLine(orl), ct);", done, StringComparison.Ordinal);
			Assert.Contains("r.ID == outboxId && r.CompanyId == co && r.InterfaceId == i.ID", done, StringComparison.Ordinal);
			// silence or a closed link is not a refusal: as ASTM, a try counted, the row kept waiting and sent again at the
			// next look, red only after MaxTries; only the analyser's AE or AR closes it
			Assert.Contains("DownloadDoneAsync(sp, l, outboxId, HospitalInterfaceChannel.Mllp, orl == null ? HospitalHl7.NoOrl : null, orl, ct)", l, StringComparison.Ordinal);
			var row = new HospitalInterfaceOutboxRow { ID = 1, CompanyId = 1, InterfaceId = 4, LabOrderId = 20, AccessionNo = "LAB-000020" };
			for (int k = 1; k < HospitalOrderDownload.MaxTries; k++)
			{
				HospitalOrderDownload.Failed(row, HospitalHl7.NoOrl);
				Assert.True(HospitalOrderDownload.Waiting(row), "after " + k + " silences the order still waits to be sent again");
				Assert.Null(row.SentAt);
			}
			HospitalOrderDownload.Failed(row, HospitalHl7.NoOrl);
			Assert.True(HospitalOrderDownload.Stuck(row)); Assert.Equal(HospitalHl7.NoOrl, row.LastError);
			// the next look takes any row still waiting, whatever its tries so far
			Assert.Contains("r.SentAt == null && r.Tries < max).OrderBy(r => r.ID)", l, StringComparison.Ordinal);
			// and the specimen trail reads the HL7 sends too: refused (AR) or unanswered shows as not taken
			var svc = Src("BL", "Hospital", "HospitalLabDeviceService.cs");
			Assert.Contains("(m.Channel == HospitalInterfaceChannel.Mllp && m.MessageId.StartsWith(HospitalOrderDownload.Prefix))", svc, StringComparison.Ordinal);
			Assert.Contains("next?.Detail is HospitalAstmQuery.LostText or HospitalHl7.NoOrl,", svc, StringComparison.Ordinal);
			Assert.Contains("HospitalHl7.RefusedCodes(next?.Detail)", svc, StringComparison.Ordinal);   // p124c: a refusal shows its tests, not «not taken»
		}
	}
}
