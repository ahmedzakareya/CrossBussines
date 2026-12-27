using System.Reflection;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// p123 B2 (SQL-173): an analyser that never asks for its orders is sent each one unasked, at the step its interface
	// names (Collected or Received; never by default). What must never happen: an order of one company waiting for
	// another company's analyser, an order waiting without its step having been saved (or a step saved without its
	// order waiting), a name or birth date in the log, a row that waits forever unseen, one interface on two links, or a
	// lab order that can still be cancelled or rejected after it was sent with nothing to tell the analyser.
	// ==========================================================================================
	public class HospitalOrderDownloadTests
	{
		private static readonly DateTime Now = new(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);

		private static HospitalInterface Iface(int id, int co, string? step = HospitalOrderDownloadStep.Collected, bool active = true, string kind = HospitalInterfaceKind.LabResults) =>
			new() { ID = id, CompanyId = co, Code = "ASTM-" + id, Name = "Analyser " + id, Kind = kind, IsActive = active, SendsOrdersOn = step, AnalyserDevice = "SIM-CBC" };

		private static HospitalLabOrder Ord(int id = 18, int co = 1) => new() { ID = id, CompanyId = co, AccessionNo = "LAB-0000" + id, PatientId = 40, ServiceId = 7, Status = HospitalLabStatus.Collected };

		private static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy", "sql"))) return d.FullName;
			throw new InvalidOperationException("the repository root was not found");
		}
		private static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");

		[Fact]
		public void An_order_waits_only_for_its_own_companys_analysers_with_two_tenants_armed()
		{
			// both companies have an active laboratory interface sending at Collected: a rule that ignored the company would add B's
			var interfaces = new[] { Iface(1, co: 1), Iface(2, co: 2), Iface(3, co: 1) };
			var rows = HospitalOrderDownload.Rows(Ord(co: 1), HospitalOrderDownloadStep.Collected, interfaces, Array.Empty<HospitalInterfaceOutboxRow>(), Now);
			Assert.Equal(new[] { 1, 3 }, rows.Select(r => r.InterfaceId));
			Assert.All(rows, r => { Assert.Equal(1, r.CompanyId); Assert.Equal(18, r.LabOrderId); Assert.Equal("LAB-000018", r.AccessionNo); Assert.Null(r.SentAt); Assert.Equal(0, r.Tries); Assert.Equal(Now, r.CreatedAt); });
			var b = HospitalOrderDownload.Rows(Ord(id: 19, co: 2), HospitalOrderDownloadStep.Collected, interfaces, Array.Empty<HospitalInterfaceOutboxRow>(), Now);
			Assert.Equal(new[] { 2 }, b.Select(r => r.InterfaceId));
			Assert.Equal(2, Assert.Single(b).CompanyId);
		}

		[Fact]
		public void Nothing_waits_unless_the_interface_sends_at_this_step_is_on_and_reads_laboratory_results()
		{
			var none = Array.Empty<HospitalInterfaceOutboxRow>();
			Assert.Empty(HospitalOrderDownload.Rows(Ord(), HospitalOrderDownloadStep.Received, new[] { Iface(1, 1) }, none, Now));                       // sends at Collected
			Assert.Empty(HospitalOrderDownload.Rows(Ord(), HospitalOrderDownloadStep.Collected, new[] { Iface(1, 1, step: null) }, none, Now));          // the default: never
			Assert.Empty(HospitalOrderDownload.Rows(Ord(), HospitalOrderDownloadStep.Collected, new[] { Iface(1, 1, active: false) }, none, Now));      // switched off
			Assert.Empty(HospitalOrderDownload.Rows(Ord(), HospitalOrderDownloadStep.Collected, new[] { Iface(1, 1, kind: HospitalInterfaceKind.VitalSigns) }, none, Now));
			Assert.Empty(HospitalOrderDownload.Rows(Ord(), "Verified", new[] { Iface(1, 1, step: "Verified") }, none, Now));                            // not a step
			// already waiting for that interface: not twice (the filtered unique index would refuse it loudly)
			var waiting = new[] { new HospitalInterfaceOutboxRow { CompanyId = 1, InterfaceId = 1, LabOrderId = 18 } };
			Assert.Empty(HospitalOrderDownload.Rows(Ord(), HospitalOrderDownloadStep.Collected, new[] { Iface(1, 1) }, waiting, Now));
			// one already taken (SentAt): a new wait is allowed
			var taken = new[] { new HospitalInterfaceOutboxRow { CompanyId = 1, InterfaceId = 1, LabOrderId = 18, SentAt = Now } };
			Assert.Single(HospitalOrderDownload.Rows(Ord(), HospitalOrderDownloadStep.Collected, new[] { Iface(1, 1) }, taken, Now));
		}

		[Fact]
		public void A_row_is_tried_six_times_then_shows_red_and_is_closed_when_taken_or_when_nothing_is_left()
		{
			var r = new HospitalInterfaceOutboxRow();
			for (int k = 1; k < HospitalOrderDownload.MaxTries; k++) { HospitalOrderDownload.Failed(r, HospitalAstmQuery.LostText); Assert.True(HospitalOrderDownload.Waiting(r)); Assert.False(HospitalOrderDownload.Stuck(r)); }
			HospitalOrderDownload.Failed(r, HospitalAstmQuery.LostText);
			Assert.Equal(6, HospitalOrderDownload.MaxTries);
			Assert.False(HospitalOrderDownload.Waiting(r)); Assert.True(HospitalOrderDownload.Stuck(r));
			Assert.Equal(HospitalAstmQuery.LostText, r.LastError);
			HospitalOrderDownload.Failed(r, "again"); Assert.Equal(HospitalOrderDownload.MaxTries, r.Tries);   // never past the limit (CK Tries >= 0)
			var d = new HospitalInterfaceOutboxRow();
			HospitalOrderDownload.Done(d, Now, "LAB-000018: no information (nothing to ask)");
			Assert.Equal(Now, d.SentAt); Assert.False(HospitalOrderDownload.Waiting(d)); Assert.False(HospitalOrderDownload.Stuck(d));
			HospitalOrderDownload.Failed(d, new string('x', 300)); Assert.Equal(200, d.LastError!.Length);   // nvarchar(200)
		}

		[Fact]
		public void The_choice_needs_a_step_and_an_analyser_with_codes()
		{
			var devices = new[] { "SIM-CBC", "XN-SIM" };
			Assert.Null(HospitalOrderDownload.Refusal(null, null, devices));            // never: nothing else needed
			Assert.Null(HospitalOrderDownload.Refusal(HospitalOrderDownloadStep.Collected, "xn-sim", devices));
			Assert.Equal(HospitalOrderDownload.NeedsDevice, HospitalOrderDownload.Refusal(HospitalOrderDownloadStep.Received, " ", devices));
			Assert.Equal(HospitalOrderDownload.UnknownDevice, HospitalOrderDownload.Refusal(HospitalOrderDownloadStep.Received, "COBAS", devices));
			Assert.Equal(HospitalOrderDownload.UnknownStep, HospitalOrderDownload.Refusal("Verified", "XN-SIM", devices));
		}

		[Fact]
		public void The_log_line_of_an_order_sent_unasked_has_codes_only_and_the_trail_reads_it()
		{
			var a = new HospitalAstmQueryAnswer(new[] { new HospitalAstmQueryOrder("LAB-000018", "MRN-100027", "Test Patient Alpha", new DateTime(1990, 5, 6), "F", "R", null, new[] { "WBC#", "HB" }) },
				new[] { "LAB-000018: sent WBC#, HB; not mapped: PLT" });
			var line = HospitalOrderDownload.LogLine(a);
			Assert.Equal("Sent unasked: LAB-000018: sent WBC#, HB; not mapped: PLT", line);
			Assert.DoesNotContain("Test Patient Alpha", line, StringComparison.Ordinal);
			Assert.DoesNotContain("1990", line, StringComparison.Ordinal);
			var seg = HospitalAstmQuery.Segment(line, "LAB-000018")!.Value;
			Assert.Equal(new[] { "WBC#", "HB" }, seg.Sent); Assert.Equal(new[] { "PLT" }, seg.NotMapped); Assert.Null(seg.Reason);
			Assert.Equal("D-41", HospitalOrderDownload.MessageId(41));
			Assert.Equal(new[] { "Q-ABC" }, new[] { "Q-ABC", "D-41" }.Where(m => !m.StartsWith(HospitalOrderDownload.Prefix, StringComparison.Ordinal)));
		}

		[Fact]
		public void One_interface_is_never_both_listened_for_and_dialled_whatever_the_order()
		{
			HospitalMllpListenerOptions Listen() => new() { Port = 2576, Interface = "ASTM-XN-1", Key = "k", Protocol = "ASTM", Bind = "127.0.0.1" };
			HospitalMllpListenerOptions Dial() => new() { Mode = "Connect", Host = "127.0.0.1", Port = 2586, Interface = "astm-xn-1", Key = "k", Protocol = "ASTM" };
			var (ok1, sk1) = HospitalMllp.Validate(new[] { Listen(), Dial() });
			Assert.Single(ok1); Assert.False(HospitalMllp.IsConnect(ok1[0]));
			Assert.Contains(sk1, s => s.Contains("is both listened for and dialled", StringComparison.Ordinal));
			var (ok2, sk2) = HospitalMllp.Validate(new[] { Dial(), Listen() });
			Assert.Single(ok2); Assert.True(HospitalMllp.IsConnect(ok2[0]));
			Assert.Contains(sk2, s => s.Contains("is both listened for and dialled", StringComparison.Ordinal));
			// a different interface on each: both kept
			var other = Dial(); other.Interface = "ASTM-DIAL-SIM";
			Assert.Equal(2, HospitalMllp.Validate(new[] { Listen(), other }).Ok.Count);
			// the refusal is logged loudly (LogError), whichever of the two entries is dropped
			Assert.All(sk1.Concat(sk2), s => Assert.True(HospitalMllp.Loud(s), s));
			Assert.Contains("if (HospitalMllp.Loud(s)) _log.LogError(", Src("BL", "Hospital", "HospitalMllpListener.cs"), StringComparison.Ordinal);
		}

		[Fact]
		public void A_lab_order_is_cancellable_only_before_any_step_that_sends_it()
		{
			// the outbox has no cancel record: if an order could be cancelled once collected or received, an analyser would
			// keep an order the hospital dropped. Then the outbox needs a cancel record (ASTM O-12 'C') before this changes.
			foreach (var s in HospitalOrderDownloadStep.All)
				Assert.False(HospitalInpatientOrderRules.Cancellable(HospitalInpatientOrderKind.Lab, s), $"a lab order at {s} became cancellable: the outbox then needs a cancel record (ASTM O-12 'C') sent to every analyser it went to");
			Assert.True(HospitalInpatientOrderRules.Cancellable(HospitalInpatientOrderKind.Lab, HospitalLabStatus.Ordered));
		}

		[Fact]
		public void There_is_no_rejected_or_recollected_specimen_that_could_leave_a_stale_waiting_row()
		{
			// the statuses a lab order can take; a new one (Rejected, Recollect…) must close or redo its waiting rows first
			var statuses = typeof(HospitalLabStatus).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).OrderBy(s => s).ToArray();
			Assert.True(new[] { "Collected", "Ordered", "Received", "Resulted", "Verified" }.SequenceEqual(statuses),
				"a new lab status (" + string.Join(", ", statuses) + "): a rejected or recollected specimen must close the order's waiting outbox rows (HospitalInterfaceOutbox) or send the new specimen");
			// and no code moves an order back to Ordered or Collected once past it
			var lab = Src("BL", "Hospital", "HospitalLabService.cs") + Src("BL", "Hospital", "HospitalMicroService.cs");
			Assert.Equal(1, Regex.Matches(lab, @"Status = HospitalLabStatus\.Collected\b").Count);    // CollectAsync only
			Assert.DoesNotMatch(new Regex(@"\.Status = HospitalLabStatus\.Ordered\b"), lab);   // an order is created Ordered (an initializer), never set back to it
		}

		[Fact]
		public void The_order_waits_in_the_same_save_as_its_step_at_both_doors_only()
		{
			var s = Src("BL", "Hospital", "HospitalLabService.cs");
			string Body(string name) { int a = s.IndexOf("public async Task<HospitalResult> " + name + "(", StringComparison.Ordinal); int b = s.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal); Assert.True(a > 0 && b > a, name); return s[a..b]; }
			foreach (var (name, step) in new[] { ("CollectAsync", "Collected"), ("ReceiveAsync", "Received") })
			{
				var body = Body(name);
				int q = body.IndexOf("await QueueDownloadAsync(o, HospitalOrderDownloadStep." + step + ", nowUtc, ct);", StringComparison.Ordinal);
				int save = body.LastIndexOf("await _db.SaveChangesAsync(ct); return HospitalResult.Success(o.ID);", StringComparison.Ordinal);
				Assert.True(q > 0, name + " does not queue the order");
				Assert.True(save > q, name + ": the order must wait in the step's own save");
				Assert.Empty(Regex.Matches(body[q..save], "SaveChanges"));   // no save between them
			}
			// the helper adds and never saves; these are its only callers
			Assert.Equal(3, Regex.Matches(s, @"QueueDownloadAsync\(").Count);
			int h = s.IndexOf("private async Task QueueDownloadAsync(", StringComparison.Ordinal);
			Assert.DoesNotContain("SaveChanges", s[h..s.IndexOf("\n\t\t}\n", h, StringComparison.Ordinal)], StringComparison.Ordinal);
			// the step's status is the only one these doors move to (no other door sets Collected or Received forward)
			var bl = Directory.GetFiles(Path.Combine(Root(), "CrossBuy", "BL"), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar));
			// a result corrected after it was entered goes back from Resulted to Received (HospitalLabService, HospitalMicroService): not the
			// step, and deliberately not queued again (the specimen is not re-run on the analyser; a setting later if a lab asks)
			var setters = bl.SelectMany(f => File.ReadAllLines(f).Where(line => !line.Contains("== HospitalLabStatus.Resulted", StringComparison.Ordinal))
				.SelectMany(line => Regex.Matches(line, @"\.Status = HospitalLabStatus\.(Collected|Received);").Select(m => Path.GetFileName(f) + ":" + m.Groups[1].Value))).ToList();
			Assert.True(new[] { "HospitalLabService.cs:Collected", "HospitalLabService.cs:Received" }.SequenceEqual(setters.Distinct().OrderBy(x => x)),
				"another door sets Collected or Received (" + string.Join(", ", setters) + "): it must queue the order for the analysers as CollectAsync and ReceiveAsync do. " +
				"The Resulted -> Received rollback of a corrected result deliberately does NOT queue it again (a conscious choice: re-running the specimen on the analyser can become a setting if a laboratory asks)");
		}

		[Fact]
		public void The_outbox_is_mapped_as_its_slice_writes_it()
		{
			var model = HospitalSliceParity.Model(HospitalInterfaceModel.Configure);
			var s = HospitalSliceParity.Slice("hospital_astm_order_download.sql");
			HospitalSliceParity.NamesItsTable(model, s, typeof(HospitalInterfaceOutboxRow), "HospitalInterfaceOutbox");
			HospitalSliceParity.ColumnsMatch(model, s, typeof(HospitalInterfaceOutboxRow), "HospitalInterfaceOutbox");
			var et = model.FindEntityType(typeof(HospitalInterfaceOutboxRow))!;
			var fks = et.GetForeignKeys().ToList();
			Assert.Contains(fks, f => f.PrincipalEntityType.ClrType == typeof(HospitalInterface) && f.Properties.Single().Name == "InterfaceId" && f.DeleteBehavior == DeleteBehavior.Restrict);
			Assert.Contains(fks, f => f.PrincipalEntityType.ClrType == typeof(HospitalLabOrder) && f.Properties.Single().Name == "LabOrderId" && f.DeleteBehavior == DeleteBehavior.Restrict);
			Assert.Equal(2, fks.Count);   // no shadow key from a convention
			Assert.DoesNotContain(et.GetProperties(), p => p.IsShadowProperty());
			var ux = Assert.Single(et.GetIndexes(), i => i.IsUnique);
			Assert.Equal(new[] { "CompanyId", "InterfaceId", "LabOrderId" }, ux.Properties.Select(p => p.Name));
			Assert.Equal("[SentAt] IS NULL", ux.GetFilter());
			Assert.Contains("WHERE SentAt IS NULL", s, StringComparison.Ordinal);
			Assert.Contains("CK_HospitalInterfaces_SendsOrdersOn CHECK (SendsOrdersOn IS NULL OR SendsOrdersOn IN (''Collected'', ''Received''))", s, StringComparison.Ordinal);
			foreach (var st in HospitalOrderDownloadStep.All) Assert.Contains("''" + st + "''", s, StringComparison.Ordinal);
			Assert.DoesNotContain("TRIGGER", s, StringComparison.OrdinalIgnoreCase);
		}

		[Fact]
		public void The_listener_closes_each_send_and_polls_without_counting_a_use()
		{
			var l = Src("BL", "Hospital", "HospitalMllpListener.cs");
			Assert.Contains("AstmDownloadAsync(scope.ServiceProvider, l, stop)", l, StringComparison.Ordinal);
			Assert.Contains("AstmDownloadDoneAsync(scope.ServiceProvider, l, sent, outcome == HospitalAstmSender.State.Done, stop)", l, StringComparison.Ordinal);
			// every outbox read opens the interface without touching LastUsedAt (the silence alarm reads it): the order
			// download, its outcome, and (p124 B3) the outcome of an order an HL7 analyser asked for — three, each named
			Assert.Equal(3, Regex.Matches(l, @"new\[\] \{ HospitalInterfaceKind\.LabResults \}, ct, touch: false\)").Count);
			foreach (var method in new[] { "int OutboxId)> NextDownloadAsync(", "private static async Task DownloadDoneAsync(", "public static async Task Hl7QueryOrderDoneAsync(" })
			{
				int at = l.IndexOf(method, StringComparison.Ordinal);
				Assert.True(at > 0, method);
				int next = l.IndexOf("touch: false)", at, StringComparison.Ordinal), end = l.IndexOf("\n\t\t}", at, StringComparison.Ordinal);
				Assert.True(next > 0 && next < end, method + " opens its interface without touching it");
			}
			// every outbox read names the interface's company
			foreach (Match m in Regex.Matches(l, @"Set<HospitalInterfaceOutboxRow>\(\)[^;]*;"))
				Assert.Contains("CompanyId == co", m.Value, StringComparison.Ordinal);
		}
	}
}
