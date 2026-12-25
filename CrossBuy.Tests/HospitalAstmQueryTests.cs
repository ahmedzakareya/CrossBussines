using System.Text;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL p122 — an analyser asks for its orders (ASTM host query, SQL-172). What must never happen: a test sent
	// for a specimen not collected, or already resulted or verified; another company's order or patient told to the
	// analyser; a restricted patient's name sent; a refusal that tells the analyser WHY (unknown, foreign, locked); a
	// name or birth date in the log; a second copy of the ASTM framing; an answer lost without a word.
	// ==========================================================================================
	public class HospitalAstmQueryTests
	{
		private static readonly DateTime Now = new(2026, 12, 25, 10, 0, 0);
		private const string Dev = "SIM-CBC";

		private static string Query(string q3, string status = "O") => "H|\\^&|||" + Dev + "^1.0|||||||P|1\rQ|1|" + q3 + "||^^^ALL||||||||" + status + "\rL|1|N\r";

		private static HospitalPatient Pat(int id, int co = 1, string? nameEn = "Test Patient Alpha") =>
			new() { ID = id, CompanyId = co, Mrn = "MRN-1000" + id, Name = "مريض تجربة", NameEn = nameEn ?? "", BirthDate = new DateTime(1990, 5, 6), Sex = HospitalPatientSex.Female };

		private static HospitalLabOrder Ord(int id, string acc, string status, int co = 1, int patient = 40, string priority = HospitalLabPriority.Routine) =>
			new() { ID = id, CompanyId = co, AccessionNo = acc, PatientId = patient, ServiceId = 7, Status = status, Priority = priority, CollectedAt = new DateTime(2026, 12, 25, 9, 15, 0) };

		private static readonly HospitalLabAnalyte[] Analytes =
		{
			new() { ID = 1, CompanyId = 1, ServiceId = 7, Code = "HGB", SortOrder = 1, IsActive = true },
			new() { ID = 2, CompanyId = 1, ServiceId = 7, Code = "WBC", SortOrder = 2, IsActive = true },
			new() { ID = 3, CompanyId = 1, ServiceId = 7, Code = "PLT", SortOrder = 3, IsActive = true },
			new() { ID = 4, CompanyId = 1, ServiceId = 7, Code = "OLD", SortOrder = 4, IsActive = false },
			new() { ID = 11, CompanyId = 2, ServiceId = 7, Code = "HGB", SortOrder = 1, IsActive = true },
		};

		private static readonly HospitalDeviceCodeMap[] Maps =
		{
			new() { ID = 1, CompanyId = 1, Device = Dev, DeviceCode = "HB", AnalyteId = 1 },
			new() { ID = 2, CompanyId = 1, Device = Dev, DeviceCode = "WBC#", AnalyteId = 2 },
			new() { ID = 3, CompanyId = 1, Device = "OTHER-ANALYSER", DeviceCode = "PLTX", AnalyteId = 3 },   // another analyser's code: not this one's
			new() { ID = 4, CompanyId = 1, Device = Dev, DeviceCode = "OLD", AnalyteId = 4 },
			new() { ID = 9, CompanyId = 2, Device = Dev, DeviceCode = "HB2", AnalyteId = 11 },
		};

		private static HospitalAstmQueryAnswer Build(string acc, IEnumerable<HospitalLabOrder> orders, int co = 1, bool sendsName = true,
			IEnumerable<int>? restricted = null, IEnumerable<HospitalLabResult>? results = null, IEnumerable<HospitalPatient>? patients = null)
		{
			var q = HospitalAstmQuery.Parse(Query("^" + acc)).Request!;
			return HospitalAstmQuery.Build(co, q, orders, patients ?? new[] { Pat(40), Pat(40, 2) }, restricted ?? Array.Empty<int>(), Analytes,
				results ?? Array.Empty<HospitalLabResult>(), Maps, sendsName);
		}

		private static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy", "sql"))) return d.FullName;
			throw new InvalidOperationException("the repository root was not found");
		}
		private static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");

		// ---- reading the query ----

		[Fact]
		public void A_query_is_told_from_a_results_message_and_names_the_analyser_and_its_specimens()
		{
			var raw = Query("^LAB-000101\\^LAB-000102\\LAB-000103\\^LAB-000101");
			Assert.True(HospitalAstmQuery.Looks(raw));
			Assert.False(HospitalAstmQuery.Looks("H|\\^&|||SIM-CBC\rP|1\rO|1|LAB-000101||^^^HB\rR|1|^^^HB|13.2|g/dL||N||F\rL|1|N\r"));
			Assert.Null(HospitalAstm.Parse(raw).Message);   // the results reader still refuses a query: no order in it
			var q = HospitalAstmQuery.Parse(raw).Request!;
			Assert.Equal(Dev, q.Device);
			Assert.Equal(new[] { "LAB-000101", "LAB-000102", "LAB-000103" }, q.Specimens);   // patient^specimen, or the id alone; once each
			// framed as the analyser sends it, the same
			var framed = Encoding.Latin1.GetString(HospitalAstm.Frames(raw).SelectMany(f => f).ToArray());
			Assert.Equal(q.Specimens, HospitalAstmQuery.Parse(framed).Request!.Specimens);
		}

		[Fact]
		public void At_most_fifty_specimens_and_a_cancel_asks_for_nothing()
		{
			var many = string.Join("\\", Enumerable.Range(1, 70).Select(i => "^LAB-" + i.ToString("000000")));
			Assert.Equal(HospitalAstmQuery.MaxSpecimens, HospitalAstmQuery.Parse(Query(many)).Request!.Specimens.Count);
			Assert.Empty(HospitalAstmQuery.Parse(Query("^LAB-000101", "A")).Request!.Specimens);
			Assert.NotNull(HospitalAstmQuery.Parse("H|\\^&|||SIM\rL|1|N\r").Refusal);
			Assert.NotNull(HospitalAstmQuery.Parse("not astm").Refusal);
		}

		// ---- what is ordered ----

		[Theory]
		[InlineData(HospitalLabStatus.Collected, true)]
		[InlineData(HospitalLabStatus.Received, true)]
		[InlineData(HospitalLabStatus.Ordered, false)]
		[InlineData(HospitalLabStatus.Resulted, false)]
		[InlineData(HospitalLabStatus.Verified, false)]
		public void Only_a_specimen_in_the_laboratory_and_not_yet_resulted_is_ordered(string status, bool ordered)
		{
			var a = Build("LAB-000101", new[] { Ord(5, "LAB-000101", status) });
			Assert.Equal(ordered ? 1 : 0, a.Orders.Count);
		}

		[Fact]
		public void The_analysers_own_codes_are_sent_and_an_analyte_without_one_is_logged_not_mapped()
		{
			var a = Build("LAB-000101", new[] { Ord(5, "LAB-000101", HospitalLabStatus.Received) });
			var o = Assert.Single(a.Orders);
			Assert.Equal(new[] { "HB", "WBC#" }, o.DeviceCodes);    // PLT has another analyser's code only; OLD is inactive
			Assert.Equal("LAB-000101: sent HB, WBC#; not mapped: PLT", Assert.Single(a.Log));
		}

		[Fact]
		public void An_analyte_already_resulted_is_not_asked_again_and_nothing_left_is_no_information()
		{
			var one = new[] { new HospitalLabResult { CompanyId = 1, LabOrderId = 5, AnalyteId = 1, Value = 13.2m } };
			Assert.Equal(new[] { "WBC#" }, Build("LAB-000101", new[] { Ord(5, "LAB-000101", HospitalLabStatus.Received) }, results: one).Orders.Single().DeviceCodes);
			var both = one.Append(new HospitalLabResult { CompanyId = 1, LabOrderId = 5, AnalyteId = 2, TextValue = "see film" }).ToArray();
			var a = Build("LAB-000101", new[] { Ord(5, "LAB-000101", HospitalLabStatus.Received) }, results: both);
			Assert.Empty(a.Orders);
			Assert.Equal("LAB-000101: no information (nothing to ask; not mapped: PLT)", Assert.Single(a.Log));
			// an empty result row (a value cleared) does not count as resulted
			var blank = new[] { new HospitalLabResult { CompanyId = 1, LabOrderId = 5, AnalyteId = 1, TextValue = " " } };
			Assert.Equal(new[] { "HB", "WBC#" }, Build("LAB-000101", new[] { Ord(5, "LAB-000101", HospitalLabStatus.Received) }, results: blank).Orders.Single().DeviceCodes);
		}

		[Theory]
		[InlineData(HospitalLabPriority.Routine, "R")]
		[InlineData(HospitalLabPriority.Urgent, "S")]
		[InlineData(HospitalLabPriority.Stat, "S")]
		public void The_priority_is_routine_or_stat(string priority, string astm) =>
			Assert.Equal(astm, Build("LAB-000101", new[] { Ord(5, "LAB-000101", HospitalLabStatus.Collected, priority: priority) }).Orders.Single().Priority);

		// ---- the patient ----

		[Fact]
		public void The_name_is_sent_by_choice_never_for_a_restricted_file_and_the_number_sex_and_birth_date_always()
		{
			var o = new[] { Ord(5, "LAB-000101", HospitalLabStatus.Collected) };
			Assert.Equal("Test Patient Alpha", Build("LAB-000101", o).Orders.Single().Name);
			Assert.Equal("مريض تجربة", Build("LAB-000101", o, patients: new[] { Pat(40, nameEn: null) }).Orders.Single().Name);   // no English name: the one there is
			foreach (var x in new[] { Build("LAB-000101", o, sendsName: false), Build("LAB-000101", o, restricted: new[] { 40 }), Build("LAB-000101", o, sendsName: true, restricted: new[] { 40 }) })
			{
				var s = x.Orders.Single();
				Assert.Null(s.Name);
				Assert.Equal("MRN-100040", s.Mrn);
				Assert.Equal(new DateTime(1990, 5, 6), s.Birth);
				Assert.Equal(HospitalPatientSex.Female, s.Sex);
				Assert.DoesNotContain("Test Patient", HospitalAstmQuery.Answer(x.Orders, Now));
			}
		}

		[Fact]
		public void The_answer_puts_each_field_where_LIS2_A2_reads_it()
		{
			var a = Build("LAB-000101", new[] { Ord(5, "LAB-000101", HospitalLabStatus.Received, priority: HospitalLabPriority.Stat) },
				patients: new[] { Pat(40, nameEn: "Test | Patient ^ Alpha") });
			var rec = HospitalAstmQuery.Answer(a.Orders, Now).Split('\r', StringSplitOptions.RemoveEmptyEntries);
			Assert.Equal(4, rec.Length);
			Assert.StartsWith("H|\\^&|||CROSSBUSINESS|||||||P|LIS2-A2|20261225100000", rec[0]);
			var p = rec[1].Split('|');
			Assert.Equal(("P", "MRN-100040", "Test  Patient  Alpha", "19900506", "F"), (p[0], p[2], p[5], p[7], p[8]));   // a delimiter inside the name is dropped
			var o = rec[2].Split('|');
			// p122c: the collection is stored in UTC and told in the ward's time, the clock of H-14 (live, 16:19 UTC went out as 161924)
			var ward = HospitalNursingService.UtcToWard(new DateTime(2026, 12, 25, 9, 15, 0)).ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
			Assert.Equal(("O", "LAB-000101", "^^^HB\\^^^WBC#", "S", ward, "N", "O"), (o[0], o[2], o[4], o[5], o[7], o[11], o[25]));
			Assert.Contains("o.CollectedAt is DateTime c ? HospitalNursingService.UtcToWard(c) : null", Src("BL", "Hospital", "HospitalAstmQuery.cs"));
			Assert.Equal("L|1|N", rec[3]);
		}

		// ---- a refusal tells nothing ----

		[Fact]
		public void Unknown_foreign_locked_and_not_collected_get_the_same_bytes()
		{
			var answers = new[]
			{
				Build("LAB-000999", new[] { Ord(5, "LAB-000101", HospitalLabStatus.Received) }),            // unknown
				Build("LAB-000101", new[] { Ord(6, "LAB-000101", HospitalLabStatus.Received, co: 2) }),      // another company's
				Build("LAB-000101", new[] { Ord(5, "LAB-000101", HospitalLabStatus.Verified) }),            // locked
				Build("LAB-000101", new[] { Ord(5, "LAB-000101", HospitalLabStatus.Ordered) }),             // not collected
			};
			var bytes = answers.Select(a => Convert.ToHexString(HospitalAstm.Frames(HospitalAstmQuery.Answer(a.Orders, Now)).SelectMany(f => f).ToArray())).Distinct().ToList();
			Assert.Single(bytes);
			Assert.EndsWith("L|1|I\r", HospitalAstmQuery.Answer(answers[0].Orders, Now));
			// the reason is the log's only
			Assert.Equal(new[] { "no such order", "no such order", "resulted or verified", "not collected" }, answers.Select(a => a.Log.Single().Split('(')[1].TrimEnd(')')));
		}

		[Fact]
		public void Another_company_never_reaches_the_analyser_even_with_the_same_accession_and_patient_number()
		{
			// two armed tenants: company 1 and company 2 each have LAB-000101 for a patient 40, each its own analytes and map
			var orders = new[] { Ord(5, "LAB-000101", HospitalLabStatus.Ordered, co: 1), Ord(6, "LAB-000101", HospitalLabStatus.Received, co: 2) };
			var a = Build("LAB-000101", orders, co: 1);
			Assert.Empty(a.Orders);                                  // company 1's own is not collected; company 2's is never used
			var b = Build("LAB-000101", orders, co: 2);              // the detector is armed: company 2 sees its own
			Assert.Equal(new[] { "HB2" }, b.Orders.Single().DeviceCodes);   // and only its own map (company 1's HB, WBC# never)
			// a company-1 order whose patient row came from company 2 only: not answered
			Assert.Empty(Build("LAB-000101", new[] { Ord(5, "LAB-000101", HospitalLabStatus.Received) }, patients: new[] { Pat(40, 2) }).Orders);
		}

		// ---- the log ----

		[Fact]
		public void The_log_keeps_specimens_codes_and_outcomes_never_a_name_or_a_birth_date()
		{
			var q = HospitalAstmQuery.Parse(Query("^LAB-000101\\^LAB-000102")).Request!;
			var a = HospitalAstmQuery.Build(1, q, new[] { Ord(5, "LAB-000101", HospitalLabStatus.Received), Ord(7, "LAB-000102", HospitalLabStatus.Ordered, patient: 41) },
				new[] { Pat(40), Pat(41) }, Array.Empty<int>(), Analytes, Array.Empty<HospitalLabResult>(), Maps, true);
			var line = HospitalAstmQuery.LogLine(q, a);
			Assert.Equal("Asked 2: LAB-000101: sent HB, WBC#; not mapped: PLT; LAB-000102: no information (not collected)", line);
			Assert.Contains("Test Patient Alpha", HospitalAstmQuery.Answer(a.Orders, Now));   // armed: the answer does carry the name
			foreach (var secret in new[] { "Test Patient", "مريض", "19900506", "1990", "MRN-1000" }) Assert.DoesNotContain(secret, line);
			var many = HospitalAstmQuery.Parse(Query(string.Join("\\", Enumerable.Range(1, 50).Select(i => "^LAB-" + i.ToString("000000"))))).Request!;
			Assert.True(HospitalAstmQuery.LogLine(many, HospitalAstmQuery.Build(1, many, Array.Empty<HospitalLabOrder>(), Array.Empty<HospitalPatient>(), Array.Empty<int>(),
				Analytes, Array.Empty<HospitalLabResult>(), Maps, true)).Length <= 500);
		}

		// ---- the line ----

		private static List<byte> Run(HospitalAstmSender s, params byte[] replies)
		{
			var sent = new List<byte>(s.Start());
			foreach (var b in replies) sent.AddRange(s.Take(b));
			return sent;
		}

		[Fact]
		public void The_answer_goes_out_in_the_existing_frames_and_the_existing_receiver_reads_it_back()
		{
			var a = Build("LAB-000101", new[] { Ord(5, "LAB-000101", HospitalLabStatus.Received) });
			var text = HospitalAstmQuery.Answer(a.Orders, Now);
			var s = new HospitalAstmSender(text);
			var line = Run(s, Enumerable.Repeat(HospitalAstm.Ack, s.Frames + 1).ToArray());
			Assert.Equal(HospitalAstmSender.State.Done, s.Now);
			Assert.Equal(HospitalAstm.Enq, line[0]);
			Assert.Equal(HospitalAstm.Eot, line[^1]);
			var got = new List<string>();
			new HospitalAstmReceiver().Feed(line.ToArray(), got);
			Assert.Equal(text, Assert.Single(got));
			// one framing in the codebase: the sender takes HospitalAstm's frames; no second checksum
			var q = Src("BL", "Hospital", "HospitalAstmQuery.cs");
			Assert.Contains("_frames = HospitalAstm.Frames(message);", q);
			Assert.DoesNotContain("Checksum(", q);
		}

		[Fact]
		public void A_frame_refused_is_sent_again_six_tries_at_most_then_EOT()
		{
			var s = new HospitalAstmSender("H|\\^&|||CROSSBUSINESS\rL|1|I\r");
			Run(s, HospitalAstm.Ack);   // the line is ours, frame 1 out (try 1)
			var again = new List<byte>();
			for (int i = 0; i < 5; i++) again.AddRange(s.Take(HospitalAstm.Nak));   // tries 2..6: the same frame
			Assert.Equal(HospitalAstmSender.State.Sending, s.Now);
			Assert.Equal(HospitalAstm.Stx, again[0]);
			Assert.Equal(new[] { HospitalAstm.Eot }, s.Take(HospitalAstm.Nak));     // a 7th refusal: given up
			Assert.Equal(HospitalAstmSender.State.Failed, s.Now);
			Assert.Equal(6, HospitalAstmSender.MaxTries);
		}

		[Fact]
		public void Busy_contention_silence_and_a_stop_request_follow_LIS01_A2()
		{
			var busy = new HospitalAstmSender("H|\\^&\rL|1|I\r"); Run(busy, HospitalAstm.Nak);
			Assert.Equal(HospitalAstmSender.State.Busy, busy.Now);
			var both = new HospitalAstmSender("H|\\^&\rL|1|I\r"); Run(both, HospitalAstm.Enq);
			Assert.Equal(HospitalAstmSender.State.Contention, both.Now);   // the analyser goes first
			var quiet = new HospitalAstmSender("H|\\^&\rL|1|I\r"); Run(quiet, HospitalAstm.Ack);
			Assert.Equal(new[] { HospitalAstm.Eot }, quiet.TimedOut());
			Assert.Equal(HospitalAstmSender.State.Failed, quiet.Now);
			var stop = new HospitalAstmSender("H|\\^&\rL|1|I\r"); var line = Run(stop, HospitalAstm.Ack, HospitalAstm.Eot, HospitalAstm.Ack);
			Assert.Equal(HospitalAstmSender.State.Done, stop.Now);   // EOT in place of ACK counts as ACK
			Assert.Equal((15, 10, 20), (HospitalAstmSender.AnswerSeconds, HospitalAstmSender.BusySeconds, HospitalAstmSender.ContentionSeconds));
			Assert.Contains("§8.2.7.1", Src("BL", "Hospital", "HospitalAstmQuery.cs"));
		}

		[Fact]
		public void A_long_answer_goes_on_in_ETB_frames()
		{
			var orders = Enumerable.Range(1, 20).Select(i => new HospitalAstmQueryOrder("LAB-" + i.ToString("000000"), "MRN-1", null, null, "F", "R", null,
				Enumerable.Range(1, 40).Select(k => "T" + k).ToList())).ToList();
			var s = new HospitalAstmSender(HospitalAstmQuery.Answer(orders, Now));
			var line = Run(s, Enumerable.Repeat(HospitalAstm.Ack, s.Frames + 1).ToArray());
			Assert.Contains(HospitalAstm.Etb, line);
			var got = new List<string>(); new HospitalAstmReceiver().Feed(line.ToArray(), got);
			Assert.Single(got);
		}

		// ---- the reads ----

		[Fact]
		public void Every_read_is_the_interfaces_company_and_the_choice_and_the_log_are_wired()
		{
			var src = Src("BL", "Hospital", "HospitalMllpListener.cs");
			foreach (var pin in new[]
			{
				"db.HospitalLabOrders.AsNoTracking().Where(o => o.CompanyId == co && asked.Contains(o.AccessionNo))",
				"db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == co && pids.Contains(p.ID))",
				"Where(r => r.CompanyId == co && r.LiftedAt == null && pids.Contains(r.PatientId))",
				"db.HospitalLabAnalytes.AsNoTracking().Where(a => a.CompanyId == co && svcs.Contains(a.ServiceId) && a.IsActive)",
				"db.HospitalLabResults.AsNoTracking().Where(r => r.CompanyId == co && oids.Contains(r.LabOrderId))",
				"db.Set<HospitalDeviceCodeMap>().AsNoTracking().Where(m => m.CompanyId == co && m.Device == q.Device)",
				"HospitalAstmQuery.Build(co, q, orders, patients, restricted, analytes, results, maps, i.SendsPatientName != false)",
				"HospitalAstmQuery.LogLine(q, a)",
				"restricted = pids; }   // not installed: no name goes out",
				"if (HospitalAstmQuery.Looks(m))",
				"AstmAnswerLostAsync(scope.ServiceProvider, l, print, \"The analyser did not take the answer (no ACK)\", stop)",
			}) Assert.Contains(pin, src);
		}

		// ---- p122 B2: the order screen reads the log back; the analyser page lists codes missing ----

		[Fact]
		public void Each_specimen_reads_back_its_own_part_of_the_log_line()
		{
			var q = HospitalAstmQuery.Parse(Query("^LAB-000101\\^LAB-000102\\^LAB-00010")).Request!;
			var a = HospitalAstmQuery.Build(1, q, new[] { Ord(5, "LAB-000101", HospitalLabStatus.Received), Ord(7, "LAB-000102", HospitalLabStatus.Ordered, patient: 41) },
				new[] { Pat(40), Pat(41) }, Array.Empty<int>(), Analytes, Array.Empty<HospitalLabResult>(), Maps, true);
			var line = HospitalAstmQuery.LogLine(q, a);
			var one = HospitalAstmQuery.Segment(line, "LAB-000101")!.Value;
			Assert.Equal(new[] { "HB", "WBC#" }, one.Sent); Assert.Equal(new[] { "PLT" }, one.NotMapped); Assert.Null(one.Reason);
			var two = HospitalAstmQuery.Segment(line, "LAB-000102")!.Value;
			Assert.Empty(two.Sent); Assert.Empty(two.NotMapped); Assert.Equal(HospitalAstmQuery.NotCollected, two.Reason);
			var three = HospitalAstmQuery.Segment(line, "LAB-00010")!.Value;   // a shorter number is its own specimen, never the longer one's part
			Assert.Equal(HospitalAstmQuery.NoOrder, three.Reason);
			Assert.Null(HospitalAstmQuery.Segment(line, "LAB-0001"));
			Assert.Null(HospitalAstmQuery.Segment("Asked for no specimen", "LAB-000101"));
			Assert.Null(HospitalAstmQuery.Segment(null, "LAB-000101"));
			// nothing mapped at all: no information, and the codes it lacks are still named
			var n = HospitalAstmQuery.Segment("Asked 1: LAB-9: no information (nothing to ask; not mapped: PLT, K)", "LAB-9")!.Value;
			Assert.Equal(HospitalAstmQuery.NothingToAsk, n.Reason); Assert.Equal(new[] { "PLT", "K" }, n.NotMapped);
		}

		[Fact]
		public void Every_reason_the_log_writes_has_its_words_on_screen_in_all_four_languages()
		{
			var res = new[] { "", ".en", ".ar", ".fr" }.Select(s => Src("Resources", "HospitalResources" + s + ".resx")).ToArray();
			foreach (var key in HospitalAstmQuery.Reasons.Select(r => "aq:" + r).Concat(new[] { HospitalInterfaceService.NameOnlyLab, "Link its code", "Tests the analysers have no code for",
				"Patient name to the analyser", "is sent", "is not sent", "Sent to the analyser {0}", "The analyser {0} did not take the order", "The analyser {0} asked; nothing was sent" }))
				Assert.All(res, r => Assert.Contains("<data name=\"" + System.Net.WebUtility.HtmlEncode(key).Replace("&#39;", "'") + "\"", r));
			Assert.All(res, r => Assert.DoesNotContain("<data name=\"sent\"", r));
			// p122d: a name put into an Arabic sentence (an interface, an analyte) takes its own direction (FSI); LRI turned
			// «محلل الدم XN-350 (ASTM)» round on screen
			var ar = res[2];
			foreach (var key in new[] { "Sent to the analyser {0}", "The analyser {0} did not take the order", "The analyser {0} asked; nothing was sent",
				"The code of {0} on the analyser {1}", "Link the code {0} on {1} to {2}?" })
			{
				int i = ar.IndexOf("<data name=\"" + key + "\"", StringComparison.Ordinal); Assert.True(i >= 0, key);
				var v = ar.Substring(i, ar.IndexOf("</data>", i, StringComparison.Ordinal) - i);
				// ordinal: under the culture's comparison the isolates are ignorable, and any "{0}" would match either way
				Assert.Contains("\u2068{0}\u2069", v, StringComparison.Ordinal); Assert.DoesNotContain("\u2066{", v, StringComparison.Ordinal);
			}   // "Sent" exists: a key differing only by case is dropped
			// the reasons are the very words Build writes
			var src = Src("BL", "Hospital", "HospitalAstmQuery.cs");
			foreach (var pin in new[] { "\": no information (\" + NoOrder + \")\"", "(o.Status == HospitalLabStatus.Ordered ? NotCollected : Locked)", "\": no information (\" + NothingToAsk + miss + \")\"" })
				Assert.Contains(pin, src);
		}

		[Fact]
		public void The_lost_answer_the_listener_writes_is_the_one_the_order_screen_looks_for()
		{
			Assert.Contains("\"" + HospitalAstmQuery.LostText + "\"", Src("BL", "Hospital", "HospitalMllpListener.cs"));
			var svc = Src("BL", "Hospital", "HospitalLabDeviceService.cs");
			Assert.Contains("next?.Detail is HospitalAstmQuery.LostText or HospitalHl7.NoOrl", svc);   // p124 B2: an HL7 order unanswered reads the same
			Assert.Contains("where m.CompanyId == co && i.CompanyId == co && m.MessageId != null", svc);
			Assert.Contains("(m.Channel == HospitalInterfaceChannel.Astm && (m.MessageId.StartsWith(\"Q-\") || m.MessageId.StartsWith(HospitalOrderDownload.Prefix)))", svc);
			Assert.Contains("Where(m => m.CompanyId == co && m.ID > from && ids.Contains(m.MessageId))", svc);
			Assert.Contains("list.Reverse();   // p122d", svc);   // the trail reads oldest first (live: the lines ran newest first under it)
		}

		[Fact]
		public void An_analyser_lacks_a_code_only_in_a_test_it_has_codes_in_and_only_in_its_own_company()
		{
			var miss = HospitalLabDeviceRules.Missing(1, Maps, Analytes);
			// the analyser has HGB and WBC of test 7: PLT is missing (OLD is not active); OTHER-ANALYSER has PLT: HGB and WBC missing
			Assert.Equal(new[] { (Dev, "PLT"), ("OTHER-ANALYSER", "HGB"), ("OTHER-ANALYSER", "WBC") }.OrderBy(x => x.Item1, StringComparer.OrdinalIgnoreCase).ToArray(),
				miss.Select(m => (m.Device, m.Analyte.Code)).ToArray());
			Assert.All(miss, m => Assert.Equal(1, m.Analyte.CompanyId));
			// company 2 has HGB mapped and nothing else: nothing missing, and company 1's maps never count for it
			Assert.Empty(HospitalLabDeviceRules.Missing(2, Maps, Analytes));
			var two = Analytes.Append(new HospitalLabAnalyte { ID = 12, CompanyId = 2, ServiceId = 7, Code = "WBC", SortOrder = 2, IsActive = true }).ToArray();
			Assert.Equal(new[] { (Dev, "WBC") }, HospitalLabDeviceRules.Missing(2, Maps, two).Select(m => (m.Device, m.Analyte.Code)).ToArray());
			Assert.Empty(HospitalLabDeviceRules.Missing(1, Array.Empty<HospitalDeviceCodeMap>(), Analytes));
		}

		[Fact]
		public void The_name_choice_is_a_managed_post_on_a_laboratory_interface_and_the_screens_are_wired()
		{
			var svc = Src("BL", "Hospital", "HospitalInterfaceService.cs");
			Assert.Contains("if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail(\"forbidden\");\n\t\t\tvar i = await Interfaces(ctx.CompanyId).FirstOrDefaultAsync(x => x.ID == id, ct);", svc);
			Assert.Contains("if (i.Kind != HospitalInterfaceKind.LabResults) return HospitalResult.Fail(NameOnlyLab);", svc);
			var ctl = Src("Controllers", "HospitalController.Interfaces.cs");
			Assert.Contains("[HttpPost(\"Interfaces/{id:int}/PatientName\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]", ctl);
			Assert.Contains("ViewBag.AnalyserAsks = await DeviceSvc.AsksAsync(ctx, v.Order.AccessionNo, ct);", Src("Controllers", "HospitalController.Lab.cs"));
			Assert.Contains("ViewBag.MissingCodes = await DeviceSvc.MissingCodesAsync(ctx, ct);", Src("Controllers", "HospitalController.LabDevices.cs"));
			var ifv = Src("Views", "Hospital", "Interfaces.cshtml");
			Assert.Contains("data-if-pname=\"@i.ID\"", ifv); Assert.Contains("cbConfirm((on ? W.pnOff : W.pnOn)", ifv); Assert.Contains("'/PatientName', { sends: !on }", ifv);
			var lo = Src("Views", "Hospital", "LabOrder.cshtml");
			Assert.Contains("ViewBag.AnalyserAsks as IReadOnlyList<HospitalAstmAsk>", lo); Assert.Contains("@T[\"aq:\" + a.Reason]", lo);
			Assert.DoesNotContain("toastr", lo.Substring(lo.IndexOf("data-analyser-ask", StringComparison.Ordinal), 200));
			var ld = Src("Views", "Hospital", "LabDevices.cshtml");
			Assert.Contains("data-dv-link", ld); Assert.Contains("cbPrompt(W.linkAsk", ld); Assert.Contains("cbConfirm(W.linkSave", ld); Assert.Contains("<partial name=\"_HospitalPrompt\" />", ld);
		}

		[Fact]
		public void A_refused_results_message_leaves_the_order_as_it_was()
		{
			// p122d: live, an analyser's message whose only code was unknown (filed nothing, refused) marked collected order
			// LAB-000018 «Received»; the analyser's next query then answered it as in the laboratory
			Assert.False(HospitalLabDeviceRules.ReceivesSpecimen(HospitalLabStatus.Collected, 0));   // refused: nothing filed, nothing changes
			Assert.True(HospitalLabDeviceRules.ReceivesSpecimen(HospitalLabStatus.Collected, 1));    // a result filed: the specimen is in the lab
			foreach (var s in new[] { HospitalLabStatus.Ordered, HospitalLabStatus.Received, HospitalLabStatus.Resulted, HospitalLabStatus.Verified })
				Assert.False(HospitalLabDeviceRules.ReceivesSpecimen(s, 3));
			var svc = Src("BL", "Hospital", "HospitalLabDeviceService.cs");
			// the only receipt is inside «applied > 0», in the transaction that files the results, and a failure rolls both back
			Assert.Single(System.Text.RegularExpressions.Regex.Matches(svc, @"_lab\.ReceiveAsync\("));
			int filed = svc.IndexOf("if (applied > 0)", StringComparison.Ordinal), rec = svc.IndexOf("_lab.ReceiveAsync(", StringComparison.Ordinal),
				loop = svc.IndexOf("foreach (var o in msg.Results)", StringComparison.Ordinal);
			Assert.True(loop > 0 && loop < filed && filed < rec, "the specimen is received only after the codes are read and something is filed");
			var block = svc.Substring(filed, svc.IndexOf("Done(HospitalLabDeviceRules.Status(applied", filed, StringComparison.Ordinal) - filed);
			foreach (var pin in new[] { "await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))", "if (HospitalLabDeviceRules.ReceivesSpecimen(order!.Status, applied))",
				"if (failed == null) await tx.CommitAsync(); else await tx.RollbackAsync();", "_db.ChangeTracker.Clear(); Done(HospitalDeviceMessageStatus.Refused, 0, failed.Error)" })
				Assert.Contains(pin, block);
		}

		[Fact]
		public void The_slice_adds_one_nullable_bit_and_reads_it_back()
		{
			var s = HospitalSliceParity.Slice("hospital_astm_host_query.sql");
			Assert.Contains("ALTER TABLE dbo.HospitalInterfaces ADD SendsPatientName bit NULL;", s);
			Assert.Contains("THROW 53611", s); Assert.Contains("THROW 53612", s);
			Assert.All(s, ch => Assert.True(ch < 128, "the slice is ASCII"));
		}
	}
}
