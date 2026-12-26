using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// p124 B3: an analyser that speaks HL7 scans a tube and asks for its orders (IHE LAW LAB-27, QBP^Q11). It is told
	// at once (RSP^K11: OK or NF), then each order goes out as OML^O33, one after another. What must never happen:
	// another company's patient or codes in an answer, a refusal that says why (NF is the same bytes whatever the
	// reason), a name sent when the interface does not send names or for a restricted file, a name or birth date in
	// the log, an order sent twice while the first waits for its answer, a query filed as results, or one link's
	// slow answer holding up another link.
	// ==========================================================================================
	public class HospitalHl7QueryTests
	{
		private static readonly DateTime Now = new(2026, 12, 26, 2, 0, 0, DateTimeKind.Utc);
		private static readonly DateTime Ward = new(2026, 12, 26, 3, 0, 0);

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

		private static string Qbp(string qpd3, string type = "QBP^Q11^QBP_Q11", string qpd1 = "WOS^Work Order Step^IHE_LABTF", string tag = "T-77", string control = "C-501") =>
			"MSH|^~\\&|HL7-SIM|LAB|CROSSBUSINESS|HOSPITAL|20261226030000||" + type + "|" + control + "|P|2.5.1\r" +
			"QPD|" + qpd1 + "|" + tag + "|" + qpd3 + "\r" +
			"RCP|I||R\r";

		private static HospitalHl7.HospitalQbp Parsed(string raw)
		{
			var (q, _, _, _, why) = HospitalHl7.ParseQbp(raw);
			Assert.True(q != null, why);
			return q!;
		}

		// two companies, both armed: the same accessions, the same analyser name, each its own patients and codes
		private static HospitalAstmQueryAnswer Build(int co, IReadOnlyList<string> specimens, bool sendsName = true, int[]? restricted = null,
			string status = HospitalLabStatus.Received, bool resulted = false, bool dropFirstOrder = false)
		{
			var orders = new List<HospitalLabOrder>
			{
				new() { ID = 19, CompanyId = 1, AccessionNo = "LAB-000019", PatientId = 27, ServiceId = 11, Status = status, Priority = HospitalLabPriority.Routine, CollectedAt = new DateTime(2026, 12, 25, 17, 3, 0, DateTimeKind.Utc) },
				new() { ID = 20, CompanyId = 1, AccessionNo = "LAB-000020", PatientId = 27, ServiceId = 12, Status = HospitalLabStatus.Collected, Priority = HospitalLabPriority.Stat },
				new() { ID = 919, CompanyId = 2, AccessionNo = "LAB-000019", PatientId = 927, ServiceId = 911, Status = HospitalLabStatus.Received, Priority = HospitalLabPriority.Stat },
			};
			if (dropFirstOrder) orders.RemoveAt(0);
			var patients = new[]
			{
				new HospitalPatient { ID = 27, CompanyId = 1, Mrn = "MRN-100027", NameEn = "Test Alpha", Sex = HospitalPatientSex.Female, BirthDate = new DateTime(1990, 5, 6) },
				new HospitalPatient { ID = 927, CompanyId = 2, Mrn = "MRN-B-900927", NameEn = "Other Beta", Sex = HospitalPatientSex.Male, BirthDate = new DateTime(1971, 2, 3) },
			};
			var analytes = new[]
			{
				new HospitalLabAnalyte { ID = 7, CompanyId = 1, ServiceId = 11, Code = "HBA1C", IsActive = true, SortOrder = 1 },
				new HospitalLabAnalyte { ID = 8, CompanyId = 1, ServiceId = 11, Code = "EAG", IsActive = true, SortOrder = 2 },
				new HospitalLabAnalyte { ID = 9, CompanyId = 1, ServiceId = 12, Code = "K", IsActive = true, SortOrder = 1 },
				new HospitalLabAnalyte { ID = 97, CompanyId = 2, ServiceId = 911, Code = "BHBA", IsActive = true, SortOrder = 1 },
			};
			var maps = new[]
			{
				new HospitalDeviceCodeMap { ID = 5, CompanyId = 1, Device = "HL7-SIM", DeviceCode = "A1C-X", AnalyteId = 7 },
				new HospitalDeviceCodeMap { ID = 6, CompanyId = 1, Device = "HL7-SIM", DeviceCode = "EAG-X", AnalyteId = 8 },
				new HospitalDeviceCodeMap { ID = 8, CompanyId = 1, Device = "HL7-SIM", DeviceCode = "K-X", AnalyteId = 9 },
				new HospitalDeviceCodeMap { ID = 7, CompanyId = 1, Device = "OTHER-ANALYSER", DeviceCode = "OTHER-DEV", AnalyteId = 7 },   // another analyser: never sent to HL7-SIM
				new HospitalDeviceCodeMap { ID = 95, CompanyId = 2, Device = "HL7-SIM", DeviceCode = "B-CODE", AnalyteId = 97 },
			};
			var results = resulted
				? new[] { new HospitalLabResult { ID = 1, CompanyId = 1, LabOrderId = 19, AnalyteId = 7, Value = 5.4m }, new HospitalLabResult { ID = 2, CompanyId = 1, LabOrderId = 19, AnalyteId = 8, Value = 108m } }
				: Array.Empty<HospitalLabResult>();
			var q = new HospitalAstmQueryRequest("HL7-SIM", specimens, "FP");
			return HospitalAstmQuery.Build(co, q, orders, patients, restricted ?? Array.Empty<int>(), analytes, results, maps, sendsName);
		}

		private static readonly Func<string, IReadOnlyList<string>, bool> Nothing = (_, _) => false;

		[Fact]
		public void The_query_is_read_in_both_forms_with_its_tag_and_every_specimen()
		{
			foreach (var type in new[] { "QBP^Q11^QBP_Q11", "QBP^WOS^QBP_Q11" })
			{
				var raw = Qbp("LAB-000019&HOSPITAL^~^LAB-000020&ANALYSER~LAB-000019", type);
				Assert.True(HospitalHl7.IsQbp(raw));
				var q = Parsed(raw);
				Assert.Equal(("HL7-SIM", "C-501", "T-77", "WOS"), (q.Device, q.Control, q.Tag, q.QueryName));
				Assert.Equal(new[] { "LAB-000019", "LAB-000020" }, q.Request.Specimens);   // the placer's id, else the filler's; each once
				Assert.Equal(16, q.Request.Fingerprint.Length);
			}
			// QPD-1 empty is the same query; no MSH-3: the interface's own analyser is used (the listener fills it in)
			var bare = Parsed(Qbp("LAB-000019", qpd1: "").Replace("|HL7-SIM|", "||"));
			Assert.Equal(("", "WOS"), (bare.Device, bare.QueryName));
			// at most fifty specimens in one query
			var many = Parsed(Qbp(string.Join("~", Enumerable.Range(1, 80).Select(k => "LAB-" + k.ToString("D6")))));
			Assert.Equal(HospitalAstmQuery.MaxSpecimens, many.Request.Specimens.Count);
			// a results message is not a query
			Assert.False(HospitalHl7.IsQbp("MSH|^~\\&|HL7-SIM||||||ORU^R01|C1|P|2.5\r"));
			Assert.False(HospitalHl7.IsQbp("MSH|^~\\&|HL7-SIM||||||OUL^R22|C1|P|2.5.1\r"));
			Assert.False(HospitalHl7.IsQbp("not hl7"));
		}

		[Fact]
		public void A_query_that_cannot_be_read_is_answered_AE_and_says_nothing_else()
		{
			var cases = new[]
			{
				Qbp("LAB-000019", type: "QBP^Q22^QBP_Q21"),                                // another query
				Qbp("LAB-000019", control: ""),                                            // no control id
				"MSH|^~\\&|HL7-SIM|LAB|||20261226030000||QBP^Q11^QBP_Q11|C-501|P|2.5.1\rRCP|I\r",   // no QPD
				Qbp("LAB-000019", qpd1: "IHE_PCD^Other"),                                  // not Work Order Step
				Qbp("LAB-000019", tag: ""),                                                // no tag
				Qbp("^"),                                                                  // no specimen
			};
			foreach (var raw in cases)
			{
				var (q, dev, ctl, tag, why) = HospitalHl7.ParseQbp(raw);
				Assert.Null(q); Assert.False(string.IsNullOrEmpty(why));
				var rsp = HospitalHl7.Rsp(dev, ctl, tag, "AE", null, Now).Split('\r', StringSplitOptions.RemoveEmptyEntries);
				Assert.StartsWith("MSH|^~\\&|CROSSBUSINESS|HOSPITAL|", rsp[0]);
				Assert.Contains("||RSP^K11^RSP_K11|", rsp[0]);
				Assert.Equal("MSA|AR|" + ctl, rsp[1]);
				Assert.Equal("QAK|" + tag + "|AE|", rsp[2]);
				Assert.Equal(3, rsp.Length);   // nothing echoed, nothing about the records
			}
			var g = HospitalHl7.ParseQbp("garbage");
			Assert.Null(g.Query); Assert.Equal(("", "", ""), (g.Device, g.Control, g.Tag)); Assert.Equal("This is not an HL7 message (no MSH segment)", g.Refusal);
		}

		[Fact]
		public void An_order_found_is_answered_OK_with_the_query_echoed_then_sent_as_OML_with_its_own_control_id()
		{
			var raw = Qbp("LAB-000019~LAB-000020");
			var q = Parsed(raw);
			var a = Build(1, q.Request.Specimens);
			var (orders, log, qak) = HospitalHl7.QueryPlan(q, a, "Q-" + q.Request.Fingerprint, "HL7-SIM", Ward, Nothing, 50);
			Assert.Equal("OK", qak);
			var rsp = HospitalHl7.Rsp(q.Device, q.Control, q.Tag, qak, q, Now);
			Assert.Equal("MSH|^~\\&|CROSSBUSINESS|HOSPITAL|HL7-SIM||20261226020000||RSP^K11^RSP_K11|R-C-501|P|2.5.1\r" +
				"MSA|AA|C-501\r" +
				"QAK|T-77|OK|WOS^Work Order Step^IHE_LABTF\r" +
				"QPD|WOS^Work Order Step^IHE_LABTF|T-77|LAB-000019~LAB-000020\r", rsp);
			Assert.Equal(2, orders.Count);
			Assert.Equal(new[] { "Q-" + q.Request.Fingerprint + "-1", "Q-" + q.Request.Fingerprint + "-2" }, orders.Select(o => o.Control));
			Assert.Equal(new[] { "LAB-000019", "LAB-000020" }, orders.Select(o => o.Specimen));
			Assert.Equal(new[] { "A1C-X", "EAG-X" }, orders[0].Codes); Assert.Equal(new[] { "K-X" }, orders[1].Codes);
			Assert.Equal(HospitalHl7.Oml(a.Orders[0], orders[0].Control, "HL7-SIM", Ward), orders[0].Text);   // B2's message, one builder
			Assert.Contains("|OML^O33^OML_O33|" + orders[0].Control + "|", orders[0].Text);
			Assert.DoesNotContain("OTHER-DEV", string.Concat(orders.Select(o => o.Text)));
			Assert.Equal(new[] { "LAB-000019: sent A1C-X, EAG-X", "LAB-000020: sent K-X" }, log);
			// the ORL^O34 to each order is matched by its own control id
			var orl = HospitalHl7.ParseOrl("MSH|^~\\&|HL7-SIM|LAB|||20261226030005||ORL^O34^ORL_O34|R9|P|2.5.1\rMSA|AE|" + orders[1].Control + "\rERR||OBR^1|103|E||||no reagent\r", orders[1].Codes)!;
			Assert.Equal(orders[1].Control, orl.Control); Assert.Equal(new[] { ("K-X", "no reagent") }, orl.Refused);
		}

		[Fact]
		public void Every_refusal_is_the_same_NF_bytes_and_only_the_log_says_why()
		{
			var q = Parsed(Qbp("LAB-000019"));
			var answers = new (string Why, HospitalAstmQueryAnswer A)[]
			{
				(HospitalAstmQuery.NoOrder, Build(1, q.Request.Specimens, dropFirstOrder: true)),                       // no such order here
				(HospitalAstmQuery.NoOrder, Build(3, q.Request.Specimens)),                                             // another company's accession
				(HospitalAstmQuery.NotCollected, Build(1, q.Request.Specimens, status: HospitalLabStatus.Ordered)),
				(HospitalAstmQuery.Locked, Build(1, q.Request.Specimens, status: HospitalLabStatus.Verified)),
				(HospitalAstmQuery.NothingToAsk, Build(1, q.Request.Specimens, resulted: true)),
			};
			var bytes = new HashSet<string>();
			foreach (var (why, a) in answers)
			{
				var (orders, log, qak) = HospitalHl7.QueryPlan(q, a, "Q-" + q.Request.Fingerprint, "HL7-SIM", Ward, Nothing, 50);
				Assert.Empty(orders); Assert.Equal("NF", qak);
				Assert.Equal("LAB-000019: no information (" + why + ")", log.Single());
				var rsp = HospitalHl7.Rsp(q.Device, q.Control, q.Tag, qak, q, Now);
				foreach (var leak in new[] { why, "MRN", "Alpha", "Beta", "A1C", "B-CODE" }) Assert.DoesNotContain(leak, rsp, StringComparison.Ordinal);
				bytes.Add(rsp);
			}
			Assert.Single(bytes);
			Assert.Contains("QAK|T-77|NF|WOS^Work Order Step^IHE_LABTF\r", bytes.Single());
			Assert.Contains("MSA|AA|C-501\r", bytes.Single());
		}

		[Fact]
		public void Each_company_is_told_its_own_patient_and_codes_and_never_the_others()
		{
			var q = Parsed(Qbp("LAB-000019"));
			string One(int co) => string.Concat(HospitalHl7.QueryPlan(q, Build(co, q.Request.Specimens), "Q-X", "HL7-SIM", Ward, Nothing, 50).Orders.Select(o => o.Text));
			var one = One(1); var two = One(2);
			foreach (var leak in new[] { "MRN-B-900927", "Other Beta", "B-CODE", "19710203" }) Assert.DoesNotContain(leak, one, StringComparison.Ordinal);
			foreach (var leak in new[] { "MRN-100027", "Test Alpha", "A1C-X", "EAG-X", "19900506" }) Assert.DoesNotContain(leak, two, StringComparison.Ordinal);
			Assert.Contains("OBR|1|LAB-000019||B-CODE", two, StringComparison.Ordinal);
			Assert.Contains("TQ1|1||||||||S", two, StringComparison.Ordinal);
			Assert.Equal("", One(3));   // a third company: nothing at all
		}

		[Fact]
		public void The_name_goes_only_when_sent_and_never_for_a_restricted_file_and_never_to_the_log()
		{
			var q = Parsed(Qbp("LAB-000019"));
			string Text(HospitalAstmQueryAnswer a) => HospitalHl7.QueryPlan(q, a, "Q-X", "HL7-SIM", Ward, Nothing, 50).Orders.Single().Text;
			Assert.Contains("PID|1||MRN-100027^^^HOSPITAL^MR||Test Alpha||19900506|F", Text(Build(1, q.Request.Specimens)), StringComparison.Ordinal);
			Assert.Contains("PID|1||MRN-100027^^^HOSPITAL^MR||||19900506|F", Text(Build(1, q.Request.Specimens, sendsName: false)), StringComparison.Ordinal);
			Assert.Contains("PID|1||MRN-100027^^^HOSPITAL^MR||||19900506|F", Text(Build(1, q.Request.Specimens, restricted: new[] { 27 })), StringComparison.Ordinal);
			var a = Build(1, q.Request.Specimens);
			var (_, log, _) = HospitalHl7.QueryPlan(q, a, "Q-X", "HL7-SIM", Ward, Nothing, 50);
			var line = HospitalAstmQuery.LogLine(q.Request, a with { Log = log });
			foreach (var leak in new[] { "Test Alpha", "19900506", "1990", "MRN-100027" }) Assert.DoesNotContain(leak, line, StringComparison.Ordinal);
			Assert.Equal("Asked 1: LAB-000019: sent A1C-X, EAG-X", line);
		}

		[Fact]
		public void An_order_still_waiting_for_its_answer_is_not_sent_twice_and_the_link_holds_at_most_fifty()
		{
			var q = Parsed(Qbp("LAB-000019~LAB-000020"));
			var a = Build(1, q.Request.Specimens);
			// LAB-000019 with the same tests (in any order) is on its way: answered OK, not sent again, logged «already sent»
			Func<string, IReadOnlyList<string>, bool> waiting = (s, c) => s == "LAB-000019" && HospitalHl7.SameCodes(c, new[] { "EAG-X", "A1C-X" });
			var (orders, log, qak) = HospitalHl7.QueryPlan(q, a, "Q-X", "HL7-SIM", Ward, waiting, 50);
			Assert.Equal("OK", qak);
			Assert.Equal(new[] { "LAB-000020" }, orders.Select(o => o.Specimen));
			Assert.Equal("Q-X-1", orders[0].Control);
			Assert.Equal("LAB-000019: no information (" + HospitalAstmQuery.AlreadySent + ")", log[0]);
			// only that order waiting: still OK, nothing sent
			var (none, _, ok) = HospitalHl7.QueryPlan(Parsed(Qbp("LAB-000019")), Build(1, new[] { "LAB-000019" }), "Q-Y", "HL7-SIM", Ward, waiting, 50);
			Assert.Empty(none); Assert.Equal("OK", ok);
			// other tests for the same specimen are a new order
			Assert.False(HospitalHl7.SameCodes(new[] { "A1C-X" }, new[] { "A1C-X", "EAG-X" }));
			// room for one: the second is not queued, logged «link busy»
			var (one, busyLog, _) = HospitalHl7.QueryPlan(q, a, "Q-Z", "HL7-SIM", Ward, Nothing, 1);
			Assert.Single(one);
			Assert.Equal("LAB-000020: no information (" + HospitalAstmQuery.Busy + ")", busyLog[1]);
			var (zero, _, nf) = HospitalHl7.QueryPlan(q, a, "Q-Z", "HL7-SIM", Ward, Nothing, 0);
			Assert.Empty(zero); Assert.Equal("NF", nf);
			// the specimen trail reads both reasons back
			Assert.Equal(HospitalAstmQuery.AlreadySent, HospitalAstmQuery.Segment("Asked 2: " + string.Join("; ", log), "LAB-000019")!.Value.Reason);
			Assert.Equal(HospitalAstmQuery.Busy, HospitalAstmQuery.Segment("Asked 2: " + string.Join("; ", busyLog), "LAB-000020")!.Value.Reason);
			Assert.Equal(new[] { "A1C-X", "EAG-X" }, HospitalAstmQuery.Segment("Asked 2: " + string.Join("; ", busyLog), "LAB-000019")!.Value.Sent);
		}

		[Fact]
		public void A_query_is_answered_before_anything_is_filed_and_writes_no_outbox_row()
		{
			var l = Src("BL", "Hospital", "HospitalMllpListener.cs");
			var serve = Body(l, "private async Task ServeAsync(HospitalMllpListenerOptions l, TcpClient client, CancellationToken stop)");
			int ours = serve.IndexOf("HospitalHl7.ParseOrl(m, a.Codes) is { } orl && orl.Control == a.Control", StringComparison.Ordinal);
			int query = serve.IndexOf("if (HospitalHl7.IsQbp(m))", StringComparison.Ordinal);
			int filed = serve.IndexOf("HospitalInterfaceInbound.MllpAsync(scope.ServiceProvider, l, m, stop)", StringComparison.Ordinal);
			Assert.True(ours > 0 && query > ours && filed > query, "a query never reaches the results path");
			Assert.Contains("foreach (var o in more) asked.Enqueue((o.Control[..o.Control.LastIndexOf('-')], o));", serve, StringComparison.Ordinal);
			// the query's orders: no outbox row read or written, no retry; logged under the query's id, led by the specimen
			var ask = Body(l, "public static async Task<(string Answer, IReadOnlyList<HospitalHl7.HospitalQueryOml> Orders)> Hl7QueryAsync(");
			var done = Body(l, "public static async Task Hl7QueryOrderDoneAsync(");
			foreach (var b in new[] { ask, done }) { Assert.DoesNotContain("HospitalInterfaceOutboxRow", b, StringComparison.Ordinal); Assert.DoesNotContain("SaveChanges", b, StringComparison.Ordinal); }
			Assert.Contains("HospitalInterfaceKind.LabResults }", ask, StringComparison.Ordinal);
			Assert.Contains("CanAsync(ctx, HospitalActions.Lab, null, ct)", ask, StringComparison.Ordinal);
			Assert.Contains("var a = await BuildAsync(sp, i, r, ct);", ask, StringComparison.Ordinal);   // the one decision, the company's rows only
			Assert.Contains("specimen + \": \" + (orl == null ? HospitalHl7.NoOrl : HospitalHl7.OrlLine(orl))", done, StringComparison.Ordinal);
		}

		[Fact]
		public void Orders_go_out_one_at_a_time_and_a_slow_answer_holds_up_no_other_link()
		{
			var l = Src("BL", "Hospital", "HospitalMllpListener.cs");
			var serve = Body(l, "private async Task ServeAsync(HospitalMllpListenerOptions l, TcpClient client, CancellationToken stop)");
			// one order on the link at a time: the next goes only when none waits for its answer; a query's go before
			// an order waiting unasked
			int queued = serve.IndexOf("if (sent == null && asked.Count > 0)", StringComparison.Ordinal);
			int poll = serve.IndexOf("if (sent == null && DateTime.UtcNow >= pollAt)", StringComparison.Ordinal);
			Assert.True(queued > 0 && poll > queued);
			Assert.Contains("sent = (0, oml.Control, oml.Codes, DateTime.UtcNow.AddSeconds(HospitalHl7.OrlWaitSeconds), qid, oml.Specimen);", serve, StringComparison.Ordinal);
			Assert.Contains("HospitalAstmQuery.MaxSpecimens - asked.Count - (sent == null ? 0 : 1)", serve, StringComparison.Ordinal);
			// the wait for an ORL is the read's own timer, not a pause: the link goes on reading (and answering) meanwhile
			Assert.DoesNotContain("Task.Delay(", serve, StringComparison.Ordinal);
			Assert.DoesNotContain(".Wait(", serve, StringComparison.Ordinal);
			Assert.Contains("idle.CancelAfter(", serve, StringComparison.Ordinal);
			Assert.Contains("var next = sent is { } s0 ? s0.Until - now : asked.Count > 0 ? TimeSpan.Zero : pollAt - now;", serve, StringComparison.Ordinal);
			// each link is its own task: every connection accepted is served apart, every interface has its own listener
			var listen = Body(l, "private async Task ListenAsync(HospitalMllpListenerOptions l, CancellationToken stop)");
			Assert.Contains("_ = Task.Run(async () => { try { await ServeAsync(l, client, stop); }", listen, StringComparison.Ordinal);
			// silence, a refusal and a closed link close a query's order on its own path, never the outbox's
			Assert.Contains("if (w.Query != null) await HospitalInterfaceInbound.Hl7QueryOrderDoneAsync(scope.ServiceProvider, l, w.Query, w.Specimen!, null, stop);", serve, StringComparison.Ordinal);
			Assert.Contains("if (a.Query != null) await HospitalInterfaceInbound.Hl7QueryOrderDoneAsync(scope.ServiceProvider, l, a.Query, a.Specimen!, orl, stop);", serve, StringComparison.Ordinal);
			Assert.Contains("foreach (var (qid, oml) in asked) await HospitalInterfaceInbound.Hl7QueryOrderDoneAsync(scope.ServiceProvider, l, qid, oml.Specimen, null, CancellationToken.None);", l, StringComparison.Ordinal);
		}

		[Fact]
		public void The_specimen_trail_reads_a_query_on_the_HL7_link_and_each_orders_own_answer()
		{
			var svc = Src("BL", "Hospital", "HospitalLabDeviceService.cs");
			Assert.Contains("(m.Channel == HospitalInterfaceChannel.Mllp && m.MessageId.StartsWith(\"Q-\") && !m.Detail.StartsWith(key))", svc, StringComparison.Ordinal);
			Assert.Contains("(!byQuery || m.Detail?.StartsWith(key, StringComparison.Ordinal) == true)", svc, StringComparison.Ordinal);
			Assert.Contains("Detail = byQuery ? hit.Detail![key.Length..] : hit.Detail", svc, StringComparison.Ordinal);
			// an answer's line, led by the specimen, is not itself read as a query
			Assert.Null(HospitalAstmQuery.Segment("LAB-000019: " + HospitalHl7.NoOrl, "LAB-000019"));
			Assert.Null(HospitalAstmQuery.Segment("LAB-000019: Refused by the analyser: K-X (no reagent)", "LAB-000019"));
			Assert.Equal(new[] { "K-X" }, HospitalHl7.RefusedCodes("LAB-000020: Refused by the analyser: K-X (no reagent)"["LAB-000020: ".Length..]));
		}
	}
}
