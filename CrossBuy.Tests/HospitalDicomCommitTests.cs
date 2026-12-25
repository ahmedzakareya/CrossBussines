using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using FellowOakDicom;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	/// p115 (SQL-166): a machine asks whether its pictures are kept (DICOM Storage Commitment). Database-free: the rules,
	/// the file proof on real DICOM bytes, the store port on an OS-chosen loopback port with a stub recorder, and the
	/// source pins that keep every query in the bound company.
	public class HospitalDicomCommitTests
	{
		const string Own = "CROSSBUSINESS", Ct = "CT-ROOM-1";
		const string CtClass = "1.2.840.10008.5.1.4.1.1.2";   // CT Image Storage

		static (string, string) Pic(string instance, string cls = CtClass) => (cls, instance);

		// ---- the rules ----

		[Fact]
		public void The_action_must_be_the_push_models_one_action_on_its_well_known_instance()
		{
			Assert.Null(HospitalDicomCommitRules.Asked("1.2.840.10008.1.20.1.1", 1));
			Assert.Equal(DicomStatus.NoSuchObjectInstance.Code, HospitalDicomCommitRules.Asked("1.2.3", 1)!.Status.Code);
			Assert.Equal(DicomStatus.NoSuchObjectInstance.Code, HospitalDicomCommitRules.Asked(null, 1)!.Status.Code);
			Assert.Equal(DicomStatus.NoSuchActionType.Code, HospitalDicomCommitRules.Asked("1.2.840.10008.1.20.1.1", 2)!.Status.Code);
			Assert.Equal(DicomUID.StorageCommitmentPushModelInstance.UID, HospitalDicomCommitRules.Instance);
			Assert.True(HospitalDicomStoreRules.Accepts(DicomUID.StorageCommitmentPushModel));
		}

		[Fact]
		public void A_question_needs_a_transaction_and_pictures_with_real_UIDs_and_at_most_500_of_them()
		{
			HospitalCommitAsk Ask(string? tx, int n, string? step = null) => new(tx, Enumerable.Range(1, n).Select(i => Pic("1.2.3." + i)).ToList(), step);
			Assert.Null(HospitalDicomCommitRules.Refusal(Ask("1.2.9", 1)));
			Assert.Null(HospitalDicomCommitRules.Refusal(Ask("1.2.9", 500, "1.2.8")));
			Assert.Equal((DicomStatus.MissingAttribute.Code, HospitalDicomCommitRules.NoTransaction), Code(HospitalDicomCommitRules.Refusal(Ask(null, 1))));
			Assert.Equal((DicomStatus.MissingAttribute.Code, HospitalDicomCommitRules.NoPictures), Code(HospitalDicomCommitRules.Refusal(Ask("1.2.9", 0))));
			// the limit: N-ACTION 0x0213 Resource limitation, with a reason a radiographer can act on
			Assert.Equal(((ushort)0x0213, HospitalDicomCommitRules.TooMany), Code(HospitalDicomCommitRules.Refusal(Ask("1.2.9", 501))));
			// counted as asked: one picture named 501 times is still too many
			Assert.Equal((ushort)0x0213, HospitalDicomCommitRules.Refusal(new HospitalCommitAsk("1.2.9", Enumerable.Repeat(Pic("1.2.3.1"), 501).ToList(), null))!.Status.Code);
			Assert.Equal((DicomStatus.InvalidAttributeValue.Code, HospitalDicomCommitRules.NotUid), Code(HospitalDicomCommitRules.Refusal(new HospitalCommitAsk("1.2.9", new[] { Pic("1.2.x") }, null))));
			Assert.Equal(DicomStatus.InvalidAttributeValue.Code, HospitalDicomCommitRules.Refusal(new HospitalCommitAsk("1.2.9", new[] { Pic("1.2.3", "") }, null))!.Status.Code);
			Assert.Equal(DicomStatus.InvalidAttributeValue.Code, HospitalDicomCommitRules.Refusal(new HospitalCommitAsk(new string('1', 65), new[] { Pic("1.2.3") }, null))!.Status.Code);
			Assert.Equal(DicomStatus.InvalidAttributeValue.Code, HospitalDicomCommitRules.Refusal(Ask("1.2.9", 1, "1..2"))!.Status.Code);
			Assert.Equal(500, HospitalDicomCommitRules.Cap);
		}

		static (ushort, string?) Code(HospitalMppsOutcome? o) => (o!.Status.Code, o.Error);

		[Fact]
		public void UIDs_are_digit_groups_of_at_most_64_characters_and_a_picture_is_recorded_once()
		{
			Assert.True(HospitalDicomCommitRules.IsUid("1.2.840.10008.5.1.4.1.1.2"));
			foreach (var bad in new[] { null, "", ".1", "1.", "1..2", "1.2a", " 1.2", new string('1', 65) }) Assert.False(HospitalDicomCommitRules.IsUid(bad), bad ?? "null");
			Assert.True(HospitalDicomCommitRules.IsUid(new string('1', 64)));
			var d = HospitalDicomCommitRules.Distinct(new[] { Pic("1.1"), Pic("1.2"), Pic("1.1", "1.9") });
			Assert.Equal(new[] { Pic("1.1"), Pic("1.2") }, d);
		}

		[Fact]
		public void A_request_is_read_as_the_standard_writes_it()
		{
			var ds = Request("1.2.826.0.1.3680043.115.9", new[] { Pic("1.2.826.0.1.3680043.115.1"), Pic("1.2.826.0.1.3680043.115.2", "1.2.840.10008.5.1.4.1.1.1") }, "1.2.826.0.1.3680043.114.16.2");
			var a = HospitalDicomCommitRules.Read(ds);
			Assert.Equal("1.2.826.0.1.3680043.115.9", a.TransactionUid);
			Assert.Equal(new[] { Pic("1.2.826.0.1.3680043.115.1"), Pic("1.2.826.0.1.3680043.115.2", "1.2.840.10008.5.1.4.1.1.1") }, a.Pictures);
			Assert.Equal("1.2.826.0.1.3680043.114.16.2", a.StepUid);
			var none = HospitalDicomCommitRules.Read(null);
			Assert.Null(none.TransactionUid); Assert.Empty(none.Pictures); Assert.Null(none.StepUid);
			Assert.Null(HospitalDicomCommitRules.Read(new DicomDataset { { DicomTag.TransactionUID, "1.2" } }).StepUid);
		}

		[Fact]
		public void The_reasons_fit_their_column_and_tell_the_machine_the_standards_failure_reason()
		{
			Assert.All(HospitalDicomCommitRules.Why.All, w => Assert.InRange(w.Length, 1, 16));   // FailReason nvarchar(16)
			Assert.Equal(HospitalDicomCommitRules.Why.All.Count, HospitalDicomCommitRules.Why.All.Distinct().Count());
			Assert.Equal((ushort)0x0112, HospitalDicomCommitRules.FailureReason(HospitalDicomCommitRules.Why.NotHere));   // no such object instance
			Assert.Equal((ushort)0x0112, HospitalDicomCommitRules.FailureReason(HospitalDicomCommitRules.Why.OtherOrder));
			Assert.Equal((ushort)0x0119, HospitalDicomCommitRules.FailureReason(HospitalDicomCommitRules.Why.Class));     // class / instance conflict
			foreach (var w in new[] { HospitalDicomCommitRules.Why.NoFile, HospitalDicomCommitRules.Why.Size, HospitalDicomCommitRules.Why.Hash, HospitalDicomCommitRules.Why.Header })
				Assert.Equal((ushort)0x0110, HospitalDicomCommitRules.FailureReason(w));                                    // processing failure
			Assert.True(HospitalDicomCommitRules.Control("1.2.3").Length <= 60);
			Assert.True(HospitalDicomCommitRules.Control(new string('1', 64)).Length <= 60);
		}

		// ---- the proof on real bytes ----

		static byte[] Picture(string instance, string cls = CtClass)
		{
			HospitalDicomSetup.Ensure();
			var ds = new DicomDataset
			{
				{ DicomTag.SOPClassUID, cls }, { DicomTag.SOPInstanceUID, instance }, { DicomTag.PatientID, "MRN-1" },
				{ DicomTag.StudyInstanceUID, "1.2.826.0.1.3680043.115.100" }, { DicomTag.SeriesInstanceUID, "1.2.826.0.1.3680043.115.101" },
				{ DicomTag.Modality, "CT" }, { DicomTag.InstanceNumber, 1 },
			};
			var ms = new MemoryStream();
			new DicomFile(ds).Save(ms);
			return ms.ToArray();
		}

		[Fact]
		public void A_picture_is_kept_only_when_its_bytes_size_and_hash_are_the_ones_filed()
		{
			const string I = "1.2.826.0.1.3680043.115.1";
			var b = Picture(I);
			var sha = HospitalRadImageRules.Sha256(b);
			Assert.Matches("^[0-9a-f]{64}$", sha);   // the form CK_HospitalRadImages_Sha256 allows
			Assert.Null(HospitalDicomCommitRules.Proof(b, b.Length, b.Length, sha, CtClass, I));
			Assert.Null(HospitalDicomCommitRules.Proof(b, null, b.Length, sha, CtClass, I));                                         // a picture not yet moved: no version size
			Assert.Equal(HospitalDicomCommitRules.Why.NoFile, HospitalDicomCommitRules.Proof(null, b.Length, b.Length, sha, CtClass, I));
			Assert.Equal(HospitalDicomCommitRules.Why.Size, HospitalDicomCommitRules.Proof(b, b.Length + 1, b.Length, sha, CtClass, I)); // the version says otherwise
			Assert.Equal(HospitalDicomCommitRules.Why.Size, HospitalDicomCommitRules.Proof(b, b.Length, b.Length - 1, sha, CtClass, I)); // the row says otherwise
			var flipped = (byte[])b.Clone(); flipped[^1] ^= 0x01;                                                                       // one bit of the body, the header intact
			Assert.Equal(HospitalDicomCommitRules.Why.Hash, HospitalDicomCommitRules.Proof(flipped, b.Length, b.Length, sha, CtClass, I));
			Assert.Equal(HospitalDicomCommitRules.Why.Header, HospitalDicomCommitRules.Proof(b, b.Length, b.Length, sha, CtClass, "1.2.826.0.1.3680043.115.2"));
			Assert.Equal(HospitalDicomCommitRules.Why.Class, HospitalDicomCommitRules.Proof(b, b.Length, b.Length, sha, "1.2.840.10008.5.1.4.1.1.1", I));
		}

		[Fact]
		public void A_picture_filed_before_the_hash_is_proved_by_its_header_and_only_then()
		{
			const string I = "1.2.826.0.1.3680043.115.3";
			var b = Picture(I);
			Assert.Null(HospitalDicomCommitRules.Proof(b, b.Length, b.Length, null, CtClass, I));
			Assert.Equal(HospitalDicomCommitRules.Why.Header, HospitalDicomCommitRules.Proof(b, b.Length, b.Length, null, CtClass, "1.2.826.0.1.3680043.115.4"));
			var junk = new byte[b.Length];
			Assert.Equal(HospitalDicomCommitRules.Why.Header, HospitalDicomCommitRules.Proof(junk, b.Length, b.Length, null, CtClass, I));
			// a hashed picture is never let off with the header alone
			Assert.Equal(HospitalDicomCommitRules.Why.Hash, HospitalDicomCommitRules.Proof(b, b.Length, b.Length, HospitalRadImageRules.Sha256(junk), CtClass, I));
		}

		// ---- the store port ----

		sealed class Stub
		{
			public readonly ConcurrentQueue<(string Ae, HospitalCommitAsk Ask)> Calls = new();
			public Task<HospitalMppsOutcome> Commit(HospitalDicomStoreDevice d, DicomDataset? ds, CancellationToken ct)
			{
				var a = HospitalDicomCommitRules.Read(ds);
				Calls.Enqueue((d.CallingAe, a));
				return Task.FromResult(HospitalDicomCommitRules.Refusal(a) ?? HospitalMppsOutcome.Success);
			}
			public Task<HospitalDicomStoreOutcome> File(HospitalDicomStoreDevice d, DicomFile f, CancellationToken ct) => Task.FromResult(new HospitalDicomStoreOutcome(true, null));
		}

		// an OS-chosen (ephemeral) loopback port, never the application's store port or the device test receiver's 2576
		static int FreePort()
		{
			var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
			Assert.NotEqual(2576, p); Assert.NotEqual(11113, p);
			return p;
		}

		static async Task<IDicomServer> Listen(int port, Stub stub, bool commit = true)
		{
			HospitalDicomSetup.Ensure();
			var o = HospitalDicomStoreRules.Validate(new HospitalDicomStoreOptions
			{
				Port = port, Bind = "127.0.0.1", AeTitle = Own, Devices = new() { new() { CallingAe = Ct, Interface = "PACS-SIM-CT", Key = "k" } },
			}).Ok!;
			var server = DicomServerFactory.Create<HospitalDicomStoreScp>("127.0.0.1", port, userState: new HospitalDicomStoreState(o, stub.File, NullLogger.Instance, null, commit ? stub.Commit : null));
			for (var i = 0; i < 50 && !server.IsListening; i++) await Task.Delay(100);
			Assert.True(server.IsListening);
			return server;
		}

		static DicomDataset Request(string tx, IEnumerable<(string Cls, string Inst)> pictures, string? step = null)
		{
			var ds = new DicomDataset { { DicomTag.TransactionUID, tx } };
			ds.Add(new DicomSequence(DicomTag.ReferencedSOPSequence, pictures.Select(p => new DicomDataset { { DicomTag.ReferencedSOPClassUID, p.Cls }, { DicomTag.ReferencedSOPInstanceUID, p.Inst } }).ToArray()));
			if (step != null) ds.Add(new DicomSequence(DicomTag.ReferencedPerformedProcedureStepSequence, new DicomDataset { { DicomTag.ReferencedSOPClassUID, DicomUID.ModalityPerformedProcedureStep.UID }, { DicomTag.ReferencedSOPInstanceUID, step } }));
			return ds;
		}

		static DicomNActionRequest Ask(DicomDataset ds, string instance = HospitalDicomCommitRules.Instance, ushort action = 1) =>
			new(DicomUID.StorageCommitmentPushModel, new DicomUID(instance, "commit", DicomUidType.SOPInstance), action) { Dataset = ds };

		static async Task<List<(ushort Code, string? Comment)>> SendAs(int port, string callingAe, params DicomRequest[] requests)
		{
			var answers = new List<(ushort, string?)>();
			var client = DicomClientFactory.Create("127.0.0.1", port, false, callingAe, Own);
			foreach (var rq in requests)
			{
				var i = answers.Count;
				lock (answers) answers.Add((0xFFFF, null));
				if (rq is DicomNActionRequest a) a.OnResponseReceived = (_, rs) => { lock (answers) answers[i] = (rs.Status.Code, rs.Command.GetSingleValueOrDefault<string?>(DicomTag.ErrorComment, null)); };
				await client.AddRequestAsync(rq);
			}
			await client.SendAsync();
			return answers;
		}

		[Fact]
		public async Task A_device_asks_and_is_answered_asked_while_a_wrong_instance_action_or_too_many_pictures_are_refused()
		{
			var port = FreePort(); var stub = new Stub();
			using var server = await Listen(port, stub);
			var many = Enumerable.Range(1, 501).Select(i => Pic("1.2.826.0.1.3680043.115.5." + i)).ToList();
			var a = await SendAs(port, Ct,
				Ask(Request("1.2.826.0.1.3680043.115.9", new[] { Pic("1.2.826.0.1.3680043.115.1") })),
				Ask(Request("1.2.826.0.1.3680043.115.10", new[] { Pic("1.2.826.0.1.3680043.115.1") }), instance: "1.2.3"),
				Ask(Request("1.2.826.0.1.3680043.115.11", new[] { Pic("1.2.826.0.1.3680043.115.1") }), action: 2),
				Ask(Request("1.2.826.0.1.3680043.115.12", many)));
			Assert.Equal(new (ushort, string?)[]
			{
				(0x0000, null),
				(0x0112, HospitalDicomCommitRules.WrongInstance),
				(0x0123, HospitalDicomCommitRules.WrongAction),
				(0x0213, HospitalDicomCommitRules.TooMany),
			}, a);
			// the wrong instance and the wrong action never reach the recorder; the cap is the recorder's own answer (it keeps it as Refused)
			var calls = stub.Calls.ToList();
			Assert.Equal(2, calls.Count);
			Assert.All(calls, c => Assert.Equal(Ct, c.Ae));
			Assert.Equal("1.2.826.0.1.3680043.115.9", calls[0].Ask.TransactionUid);
			Assert.Equal(501, calls[1].Ask.Pictures.Count);
		}

		[Fact]
		public async Task A_port_with_no_recorder_refuses_and_an_unknown_machine_is_refused_before_any_question()
		{
			var port = FreePort(); var stub = new Stub();
			using (var server = await Listen(port, stub, commit: false))
			{
				var a = Assert.Single(await SendAs(port, Ct, Ask(Request("1.2.826.0.1.3680043.115.20", new[] { Pic("1.2.826.0.1.3680043.115.1") }))));
				Assert.Equal(((ushort)0x0110, HospitalDicomMppsRules.Clip(HospitalDicomCommitRules.NotOpen, 64)!.TrimEnd()), a);
			}
			var port2 = FreePort();
			using var server2 = await Listen(port2, stub);
			var unknown = await Assert.ThrowsAsync<DicomAssociationRejectedException>(() =>
				SendAs(port2, "CT-ROOM-9", Ask(Request("1.2.826.0.1.3680043.115.21", new[] { Pic("1.2.826.0.1.3680043.115.1") }))));
			Assert.Equal(DicomRejectReason.CallingAENotRecognized, unknown.RejectReason);
			Assert.Empty(stub.Calls);
		}

		// ---- the source pins ----

		static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy", "sql"))) return d.FullName;
			throw new InvalidOperationException("the repository root was not found");
		}

		static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel));

		[Fact]
		public void Every_query_on_the_questions_names_the_company()
		{
			// no query filter covers hospital tables: each statement that reads or writes a question or its pictures names CompanyId itself
			var found = 0;
			foreach (var f in Directory.GetFiles(Path.Combine(Root(), "CrossBuy"), "*.cs", SearchOption.AllDirectories))
			{
				if (f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;
				var src = File.ReadAllText(f);
				foreach (Match m in Regex.Matches(src, @"Set<HospitalRadCommit(Request|Item)>\(\)"))
				{
					var end = src.IndexOf(';', m.Index);
					var statement = src[m.Index..end];
					found++;
					if (statement.Contains(".Add("))   // a new row is given the bound company: in the statement, or in the initializer of the variable it adds
					{
						var v = Regex.Match(statement, @"\.Add\((\w+)\)");
						if (v.Success) Assert.Matches($@"var {v.Groups[1].Value} = new HospitalRadCommit\w+\s*\{{\s*CompanyId = co,", src);
						else Assert.Contains("CompanyId = co", statement);
						continue;
					}
					Assert.True(Regex.IsMatch(statement, @"x\.CompanyId == co\b|x\.CompanyId == companyId\b"),
						Path.GetFileName(f) + ": a query on the commit tables does not name the company: " + statement.Trim());
				}
			}
			Assert.True(found >= 8, "the commit tables' queries were not found: " + found);
		}

		[Fact]
		public void A_picture_is_answered_only_from_its_own_company_and_order_and_the_file_is_read_by_the_stored_key()
		{
			var s = Src("CrossBuy/BL/Hospital/HospitalDicomCommit.cs");
			Assert.Contains("where i.CompanyId == co && o.CompanyId == co && i.PriorStudyId == null && i.DicomSopInstanceUid != null && sops.Contains(i.DicomSopInstanceUid)", s);
			Assert.Contains("rq.RadOrderId is int on && img.RadOrderId != on ? HospitalDicomCommitRules.Why.OtherOrder", s);
			Assert.Contains(".Where(x => x.CompanyId == co && x.SopInstanceUid == a.StepUid)", s);   // the step's order: this company's step only
			Assert.Contains("HospitalRadImageService.StoredAsync(_db, img, ct)", s);
			// the stored file is the picture's own document on its own order of its own company
			var img = Src("CrossBuy/BL/Hospital/HospitalRadImageService.cs");
			Assert.Contains("where doc.Id == d && doc.CompanyID == img.CompanyId && doc.EntityType == EntityRegistry.HospitalRadOrder && doc.EntityId == img.RadOrderId", img);
			Assert.Contains("&& ver.CompanyID == img.CompanyId", img);
			// the device's company is bound (its key checked) before the request is even read; the cap is kept as Refused, then answered
			int open = s.IndexOf("HospitalInterfaceInbound.OpenWhyAsync(", StringComparison.Ordinal), read = s.IndexOf("HospitalDicomCommitRules.Read(ds)", StringComparison.Ordinal);
			Assert.True(open > 0 && open < read, "the request is read before the device's interface is opened");
			Assert.True(s.IndexOf("svc.RefuseAsync(", StringComparison.Ordinal) < s.IndexOf("svc.QueueAsync(", StringComparison.Ordinal));
			Assert.DoesNotContain("a.Pictures.Select(", s[s.IndexOf("public static class HospitalDicomCommitFiling", StringComparison.Ordinal)..]);   // the log line has counts, never UIDs
		}

		[Fact]
		public void The_shared_stored_file_lookup_returns_the_portal_what_it_returned_before()
		{
			// StoredAsync is the portal's old key lookup, shared: same document, same company, same order, same current version.
			// The one added condition, ver.CompanyID == img.CompanyId, holds for every real version: the File Manager makes a
			// version only in NewVersion, with its document's company, and reads one only under that same condition.
			var img = Src("CrossBuy/BL/Hospital/HospitalRadImageService.cs");
			int a = img.IndexOf("public static async Task<(StorageKey Key, long? Size)?> StoredAsync(", StringComparison.Ordinal);
			var stored = img[a..img.IndexOf("\n\t\t}", a, StringComparison.Ordinal)];
			Assert.Contains("join ver in db.Set<PlatformDocumentVersion>().AsNoTracking() on doc.CurrentVersionId equals ver.Id", stored);
			Assert.Contains("where doc.Id == d && doc.CompanyID == img.CompanyId && doc.EntityType == EntityRegistry.HospitalRadOrder && doc.EntityId == img.RadOrderId", stored);
			Assert.Contains("string? raw = img.StorageKey;", stored);   // a picture not yet moved still reads by its own key
			// the portal's read goes through it, and still only after the release and patient checks
			int p = img.IndexOf("public async Task<(Stream Content, string Type)?> OpenForPatientAsync(", StringComparison.Ordinal);
			var portal = img[p..img.IndexOf("\n\t\tpublic ", p + 10, StringComparison.Ordinal)];
			Assert.Contains("return released ? await ReadAsync(img, ct) : null;", portal);
			Assert.Contains("if (await StoredAsync(_db, img, ct) is not { } f) return null;", img);
			var docs = Src("CrossBuy/BL/Documents/PlatformDocumentService.cs");
			int n = docs.IndexOf("private static PlatformDocumentVersion NewVersion(", StringComparison.Ordinal);
			Assert.Contains("CompanyID = doc.CompanyID,", docs[n..docs.IndexOf("};", n, StringComparison.Ordinal)]);
			Assert.Equal(4, Regex.Matches(docs, @"Versions\.Add\(version\)").Count);
			Assert.Equal(4, Regex.Matches(docs, @"var version = NewVersion\(doc,").Count);
			Assert.Contains("Versions.AsNoTracking().Where(v => v.DocumentId == doc.Id && v.CompanyID == doc.CompanyID)", docs);
			Assert.Empty(Directory.GetFiles(Path.Combine(Root(), "CrossBuy"), "*.cs", SearchOption.AllDirectories)
				.Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && Regex.IsMatch(File.ReadAllText(f), @"new PlatformDocumentVersion\b")));
		}

		[Fact]
		public void The_hash_is_of_exactly_the_bytes_handed_to_the_file_manager_in_the_same_pass()
		{
			var s = Src("CrossBuy/BL/Hospital/HospitalRadImageService.cs");
			int a = s.IndexOf("public async Task<HospitalResult> UploadAsync(", StringComparison.Ordinal);
			var body = s[a..s.IndexOf("\n\t\tpublic ", a + 10, StringComparison.Ordinal)];
			int hash = body.IndexOf("var sha256 = HospitalRadImageRules.Sha256(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));", StringComparison.Ordinal);
			int handed = body.IndexOf("}, buffer, ct);", StringComparison.Ordinal);
			Assert.True(hash > 0 && handed > hash, "the hash is not taken from the buffer just before it is handed to the File Manager");
			Assert.DoesNotContain("buffer.Write", body[hash..handed]);    // nothing changes the bytes in between
			Assert.DoesNotContain("buffer.SetLength", body[hash..handed]);
			Assert.Contains("Sha256 = sha256,", body);
			Assert.Equal(1, Regex.Matches(s, @"new HospitalRadImage\b").Count);   // the one place a picture row is made, so every filing is hashed
			Assert.Equal(1, Regex.Matches(Src("CrossBuy/BL/Hospital/HospitalRadImageService.cs") + Src("CrossBuy/BL/Hospital/HospitalDicomRetrieve.cs") + Src("CrossBuy/BL/Hospital/HospitalImagingInbound.cs"), @"new HospitalRadImage\b").Count);
		}
		// ---- p115 B2: the answer ----

		static HospitalRadCommitItem Item(string inst, string? result, string? why = null) =>
			new() { SopClassUid = CtClass, SopInstanceUid = inst, Result = result, FailReason = why };

		[Fact]
		public void The_answer_lists_the_kept_pictures_and_each_one_not_kept_with_the_standards_reason()
		{
			var (all, a) = HospitalDicomCommitRules.Report("1.2.9", new[] { Item("1.1", HospitalRadCommitResult.Committed), Item("1.2", HospitalRadCommitResult.Committed) });
			Assert.Equal((ushort)1, all);   // every picture kept
			Assert.Equal("1.2.9", a.GetSingleValue<string>(DicomTag.TransactionUID));
			Assert.Equal(new[] { "1.1", "1.2" }, a.GetSequence(DicomTag.ReferencedSOPSequence).Items.Select(i => i.GetSingleValue<string>(DicomTag.ReferencedSOPInstanceUID)));
			Assert.False(a.Contains(DicomTag.FailedSOPSequence));
			var (some, b) = HospitalDicomCommitRules.Report("1.2.9", new[]
			{
				Item("1.1", HospitalRadCommitResult.Committed), Item("1.3", HospitalRadCommitResult.Failed, HospitalDicomCommitRules.Why.NotHere),
				Item("1.4", HospitalRadCommitResult.Failed, HospitalDicomCommitRules.Why.Hash), Item("1.5", null),
			});
			Assert.Equal((ushort)2, some);
			Assert.Single(b.GetSequence(DicomTag.ReferencedSOPSequence).Items);
			var failed = b.GetSequence(DicomTag.FailedSOPSequence).Items.Select(i => (i.GetSingleValue<string>(DicomTag.ReferencedSOPInstanceUID), i.GetSingleValue<ushort>(DicomTag.FailureReason), i.GetSingleValue<string>(DicomTag.ReferencedSOPClassUID))).ToList();
			Assert.Equal(new[] { ("1.3", (ushort)0x0112, CtClass), ("1.4", (ushort)0x0110, CtClass), ("1.5", (ushort)0x0110, CtClass) }, failed);   // never «kept» unless checked kept
			var (none, c) = HospitalDicomCommitRules.Report("1.2.9", new[] { Item("1.3", HospitalRadCommitResult.Failed, HospitalDicomCommitRules.Why.NotHere) });
			Assert.Equal((ushort)2, none);
			Assert.False(c.Contains(DicomTag.ReferencedSOPSequence));
		}

		[Fact]
		public void A_machine_that_cannot_be_reached_is_tried_again_on_the_schedule_and_an_answer_is_final()
		{
			var now = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
			var s = HospitalDicomRetrieveRules.RetrySchedule(null);   // p109's own schedule: 1, 5, 15 minutes
			Assert.Equal((HospitalRadCommitState.Sent, 2, (DateTime?)null, (string?)null), HospitalDicomCommitRules.AfterSend(true, null, 2, s, now));
			Assert.Equal((HospitalRadCommitState.Queued, 1, (DateTime?)now.AddMinutes(1), HospitalDicomCommitRules.Unreachable), HospitalDicomCommitRules.AfterSend(false, HospitalDicomCommitRules.Unreachable, 0, s, now));
			Assert.Equal((HospitalRadCommitState.Queued, 3, (DateTime?)now.AddMinutes(15), HospitalDicomCommitRules.Unreachable), HospitalDicomCommitRules.AfterSend(false, HospitalDicomCommitRules.Unreachable, 2, s, now));
			Assert.Equal((HospitalRadCommitState.Unreachable, 3, (DateTime?)null, HospitalDicomCommitRules.Unreachable), HospitalDicomCommitRules.AfterSend(false, HospitalDicomCommitRules.Unreachable, 3, s, now));
			Assert.Equal(HospitalRadCommitState.Queued, HospitalDicomCommitRules.AfterSend(false, HospitalDicomCommitRules.Crashed, 0, s, now).State);   // a crash backs off too
			var declined = string.Format(HospitalDicomCommitRules.Declined, "0x0110");
			foreach (var final in new[] { declined, HospitalDicomCommitRules.NoAddress, HospitalDicomCommitRules.NotConfigured, HospitalDicomCommitRules.NotOpen, HospitalDicomCommitRules.OtherCompany })
				Assert.Equal((HospitalRadCommitState.Unreachable, 0, (DateTime?)null, final), HospitalDicomCommitRules.AfterSend(false, final, 0, s, now));
			Assert.Equal(HospitalRadCommitState.Unreachable, HospitalDicomCommitRules.AfterSend(false, HospitalDicomCommitRules.Unreachable, 0, HospitalDicomRetrieveRules.RetrySchedule("none"), now).State);
			Assert.All(new[] { HospitalDicomCommitRules.NoAddress, HospitalDicomCommitRules.NotConfigured, HospitalDicomCommitRules.OtherCompany, HospitalDicomCommitRules.Unreachable, HospitalDicomCommitRules.Crashed, declined },
				m => Assert.True(m.Length <= 200, m));   // Refusal nvarchar(200)
		}

		[Fact]
		public void A_devices_answer_address_is_checked_when_the_port_opens()
		{
			HospitalDicomStoreOptions O(Action<HospitalDicomStoreDevice> set)
			{
				var d = new HospitalDicomStoreDevice { CallingAe = Ct, Interface = "PACS-SIM-CT", Key = "k" }; set(d);
				return new HospitalDicomStoreOptions { Port = 11113, AeTitle = Own, Devices = new() { d } };
			}
			Assert.NotNull(HospitalDicomStoreRules.Validate(O(d => { })).Ok);   // no address: allowed (the question is kept, never answered)
			var ok = HospitalDicomStoreRules.Validate(O(d => { d.CommitHost = " 127.0.0.1 "; d.CommitPort = 104; d.CommitAe = " CT-SCU "; })).Ok!;
			Assert.Equal(("127.0.0.1", 104, "CT-SCU"), (ok.Devices[0].CommitHost, ok.Devices[0].CommitPort, ok.Devices[0].CommitAe));
			Assert.NotNull(HospitalDicomStoreRules.Validate(O(d => { d.CommitHost = "ct-room-1.hospital.local"; d.CommitPort = 11112; })).Ok);
			foreach (var bad in new Action<HospitalDicomStoreDevice>[]
			{
				d => { d.CommitHost = "ct room"; d.CommitPort = 104; }, d => { d.CommitHost = "a/b"; d.CommitPort = 104; },
				d => { d.CommitHost = "127.0.0.1"; }, d => { d.CommitHost = "127.0.0.1"; d.CommitPort = 70000; },
				d => { d.CommitPort = 104; }, d => { d.CommitHost = "127.0.0.1"; d.CommitPort = 104; d.CommitAe = new string('A', 17); },
			})
				Assert.Null(HospitalDicomStoreRules.Validate(O(bad)).Ok);
		}

		/// A machine listening for the answer, as a modality does (its own port, OS-chosen).
		public sealed class FakeMachine : DicomService, IDicomServiceProvider, IDicomNServiceProvider
		{
			public static readonly ConcurrentQueue<(string CallingAe, string CalledAe, ushort EventType, DicomDataset Data)> Heard = new();
			public static ushort Answer = 0x0000;
			private DicomAssociation? _a;
			public FakeMachine(INetworkStream stream, System.Text.Encoding fallbackEncoding, Microsoft.Extensions.Logging.ILogger log, DicomServiceDependencies dependencies)
				: base(stream, fallbackEncoding, log, dependencies) { }
			public Task OnReceiveAssociationRequestAsync(DicomAssociation association)
			{
				_a = association;
				foreach (var pc in association.PresentationContexts)
					if (pc.AbstractSyntax == DicomUID.StorageCommitmentPushModel) pc.AcceptTransferSyntaxes(DicomTransferSyntax.ExplicitVRLittleEndian, DicomTransferSyntax.ImplicitVRLittleEndian);
					else pc.SetResult(DicomPresentationContextResult.RejectAbstractSyntaxNotSupported);
				return SendAssociationAcceptAsync(association);
			}
			public Task OnReceiveAssociationReleaseRequestAsync() => SendAssociationReleaseResponseAsync();
			public void OnReceiveAbort(DicomAbortSource source, DicomAbortReason reason) { }
			public void OnConnectionClosed(Exception exception) { }
			public Task<DicomNEventReportResponse> OnNEventReportRequestAsync(DicomNEventReportRequest request)
			{
				Heard.Enqueue((_a!.CallingAE, _a.CalledAE, request.EventTypeID, request.Dataset));
				return Task.FromResult(new DicomNEventReportResponse(request, Answer == 0 ? DicomStatus.Success : new DicomStatus(Answer.ToString("X4"), DicomState.Failure, "refused")));
			}
			public Task<DicomNActionResponse> OnNActionRequestAsync(DicomNActionRequest request) => Task.FromResult(new DicomNActionResponse(request, DicomStatus.NoSuchSOPClass));
			public Task<DicomNCreateResponse> OnNCreateRequestAsync(DicomNCreateRequest request) => Task.FromResult(new DicomNCreateResponse(request, DicomStatus.NoSuchSOPClass));
			public Task<DicomNDeleteResponse> OnNDeleteRequestAsync(DicomNDeleteRequest request) => Task.FromResult(new DicomNDeleteResponse(request, DicomStatus.NoSuchSOPClass));
			public Task<DicomNGetResponse> OnNGetRequestAsync(DicomNGetRequest request) => Task.FromResult(new DicomNGetResponse(request, DicomStatus.NoSuchSOPClass));
			public Task<DicomNSetResponse> OnNSetRequestAsync(DicomNSetRequest request) => Task.FromResult(new DicomNSetResponse(request, DicomStatus.NoSuchSOPClass));
		}

		[Fact]
		public async Task The_answer_reaches_the_machine_at_its_configured_address_and_its_refusal_or_silence_is_told_apart()
		{
			HospitalDicomSetup.Ensure();
			var port = FreePort();
			using var machine = DicomServerFactory.Create<FakeMachine>("127.0.0.1", port);
			for (var i = 0; i < 50 && !machine.IsListening; i++) await Task.Delay(100);
			Assert.True(machine.IsListening);
			while (FakeMachine.Heard.TryDequeue(out _)) { }
			var device = new HospitalDicomStoreDevice { CallingAe = Ct, Interface = "PACS-SIM-CT", Key = "k", CommitHost = "127.0.0.1", CommitPort = port, CommitAe = "CT-SCU" };
			var (ev, data) = HospitalDicomCommitRules.Report("1.2.826.0.1.3680043.115.9", new[] { Item("1.2.826.0.1.3680043.115.1", HospitalRadCommitResult.Committed), Item("1.2.826.0.1.3680043.115.2", HospitalRadCommitResult.Failed, HospitalDicomCommitRules.Why.Size) });
			FakeMachine.Answer = 0x0000;
			Assert.Null(await HospitalDicomCommitClient.SendAsync(device, Own, ev, data, CancellationToken.None));
			var heard = Assert.Single(FakeMachine.Heard);
			Assert.Equal((Own, "CT-SCU", (ushort)2), (heard.CallingAe, heard.CalledAe, heard.EventType));   // from the store port's AE to the machine's configured AE
			Assert.Equal("1.2.826.0.1.3680043.115.9", heard.Data.GetSingleValue<string>(DicomTag.TransactionUID));
			Assert.Equal((ushort)0x0110, heard.Data.GetSequence(DicomTag.FailedSOPSequence).Items[0].GetSingleValue<ushort>(DicomTag.FailureReason));
			FakeMachine.Answer = 0x0110;
			Assert.Equal(string.Format(HospitalDicomCommitRules.Declined, "0x0110"), await HospitalDicomCommitClient.SendAsync(device, Own, ev, data, CancellationToken.None));
			FakeMachine.Answer = 0x0000;
			// nobody listening: unreachable (tried again), not a refusal
			var closed = FreePort();
			Assert.Equal(HospitalDicomCommitRules.Unreachable, await HospitalDicomCommitClient.SendAsync(new HospitalDicomStoreDevice { CallingAe = Ct, Interface = "x", Key = "k", CommitHost = "127.0.0.1", CommitPort = closed }, Own, ev, data, CancellationToken.None));
			Assert.Equal(HospitalDicomCommitRules.NoAddress, await HospitalDicomCommitClient.SendAsync(new HospitalDicomStoreDevice { CallingAe = Ct, Interface = "x", Key = "k" }, Own, ev, data, CancellationToken.None));
		}

		[Fact]
		public void The_worker_is_a_singleton_holding_no_scoped_service_and_is_registered_where_the_gates_look()
		{
			var t = typeof(HospitalDicomCommitWorker);
			Assert.True(typeof(Microsoft.Extensions.Hosting.BackgroundService).IsAssignableFrom(t));
			var allowed = new[] { typeof(Microsoft.Extensions.DependencyInjection.IServiceScopeFactory), typeof(CrossBuy.BL.Platform.IWorkerGate),
				typeof(CrossBuy.BL.Platform.CertificationRuntimeState), typeof(Microsoft.Extensions.Logging.ILogger<HospitalDicomCommitWorker>),
				typeof(Microsoft.Extensions.Configuration.IConfiguration) };
			foreach (var c in t.GetConstructors())
				foreach (var prm in c.GetParameters()) Assert.Contains(prm.ParameterType, allowed);
			Assert.Contains("AddHostedService<CrossBuy.BL.Hospital.HospitalDicomCommitWorker>()", Src("CrossBuy/Program.cs"));
			var wiring = Src("CrossBuy.Tests/Stage1DiWiringTests.cs");
			Assert.Contains("AddHostedService<CrossBuy.BL.Hospital.HospitalDicomCommitWorker>()", wiring);
			Assert.Contains("+ HospitalDicomCommitWorker", wiring);
		}

		[Fact]
		public void The_worker_answers_only_due_questions_binds_each_ones_company_first_and_keeps_going_past_a_crash()
		{
			var s = Src("CrossBuy/BL/Hospital/HospitalDicomCommit.cs");
			string Body(string head) { int a = s.IndexOf(head, StringComparison.Ordinal); Assert.True(a >= 0, head); int b = s.IndexOf("\n\t\tprivate ", a + head.Length, StringComparison.Ordinal); return s[a..(b < 0 ? s.Length : b)]; }
			var run = Body("private async Task<int> RunCompanyAsync(");
			Assert.Contains("using (var scope = WorkerScope.ForCompany(_scopes, companyId))", run);
			// NextTryAt lives in the table, so a restart honours it: no retry storm
			Assert.Contains(".Where(x => x.CompanyId == companyId && x.State == HospitalRadCommitState.Queued && (x.NextTryAt == null || x.NextTryAt <= now) && answerable.Contains(x.CallingAe))", run);
			Assert.Contains(".Take(PerPass)", run);
			Assert.Equal(20, HospitalDicomCommitWorker.PerPass);
			Assert.Contains("catch (Exception ex)", run);
			Assert.Contains("await BackOffAsync(companyId, id, retry, stop);", run);
			var answer = Body("private async Task AnswerAsync(");
			int open = answer.IndexOf("HospitalInterfaceInbound.OpenWhyAsync(", StringComparison.Ordinal);
			int firstRead = answer.IndexOf("db.Set<HospitalRadCommitRequest>().AsNoTracking()", StringComparison.Ordinal);
			Assert.True(open > 0 && firstRead > open, "the question is read before its machine's interface binds the company");
			Assert.Contains("if (ctx.CompanyId != companyId)", answer);
			Assert.Contains("using var scope = _scopes.CreateScope();", answer);   // a scope of its own per question
			Assert.Contains("if (rq.CommittedCount == null)", answer);              // checked once; a later try only sends again
		}

		[Fact]
		public void With_no_answer_address_the_worker_touches_no_table_and_says_so_once_not_every_pass()
		{
			HospitalDicomStoreDevice D(string ae, string? host, int? port) => new() { CallingAe = ae, Interface = "PACS-SIM-CT", Key = "k", CommitHost = host, CommitPort = port };
			var o = new HospitalDicomStoreOptions { Port = 11113, AeTitle = Own, Devices = new() { D(Ct, null, null), D("MR-ROOM", "10.0.0.7", 104), D("US-ROOM", "10.0.0.8", null) } };
			Assert.Equal(new[] { "MR-ROOM" }, HospitalDicomCommitRules.Answerable(o));
			Assert.Empty(HospitalDicomCommitRules.Answerable(new HospitalDicomStoreOptions { Port = 11113, AeTitle = Own, Devices = new() { D(Ct, null, null) } }));
			var s = Src("CrossBuy/BL/Hospital/HospitalDicomCommit.cs");
			int a = s.IndexOf("protected override async Task ExecuteAsync(", s.IndexOf("class HospitalDicomCommitWorker", StringComparison.Ordinal), StringComparison.Ordinal);
			var exec = s[a..s.IndexOf("private async Task<int> RunCompanyAsync(", a, StringComparison.Ordinal)];
			int gate = exec.IndexOf("if (answerable.Length == 0)", StringComparison.Ordinal), scope = exec.IndexOf("_scopes.CreateScope()", StringComparison.Ordinal);
			Assert.True(gate > 0 && scope > gate, "the no-address check comes before any scope or query");
			Assert.Contains("if (told != \"none\")", exec);                       // told once, not every 10 s
			Assert.DoesNotContain("WorkerCompanyRunner.ForEachCompanyAsync(", exec);                  // its Information line would fire every pass
			Assert.Equal(3, Regex.Matches(exec, @"_log\.LogInformation\(").Count);   // certification (once), no address (once), answered (only when something was)
			Assert.Contains("if (answered > 0) _log.LogInformation(", exec);
		}

		[Fact]
		public void The_questions_fields_never_reach_the_connect_call()
		{
			var s = Src("CrossBuy/BL/Hospital/HospitalDicomCommit.cs");
			int a = s.IndexOf("public static class HospitalDicomCommitClient", StringComparison.Ordinal);
			var client = s[a..s.IndexOf("public sealed class HospitalDicomCommitWorker", a, StringComparison.Ordinal)];
			Assert.Contains("public static async Task<string?> SendAsync(HospitalDicomStoreDevice device, string ownAe, ushort eventType, DicomDataset data, CancellationToken ct)", client);
			Assert.Contains("if (device.CommitHost is not string host || device.CommitPort is not int port) return HospitalDicomCommitRules.NoAddress;", client);
			Assert.Contains("DicomClientFactory.Create(host, port, false, ownAe, device.CommitAe ?? device.CallingAe)", client);
			Assert.Equal(1, Regex.Matches(client, @"DicomClientFactory\.Create\(").Count);
			Assert.DoesNotContain("HospitalRadCommitRequest", client);
			Assert.DoesNotContain("data.Get", client);   // the address is never read out of the data set
			// the worker hands it the CONFIGURED device and the store port's own AE
			Assert.Contains("var device = HospitalDicomStoreRules.Device(store, ae);", s);
			Assert.Contains("HospitalDicomCommitClient.SendAsync(device, store.AeTitle, eventType, data, stop)", s);
			// the configured address is validated with the port, not on use
			var store = Src("CrossBuy/BL/Hospital/HospitalDicomStore.cs");
			Assert.Contains("Uri.CheckHostName(d.CommitHost) is UriHostNameType.Unknown or UriHostNameType.Basic", store);
		}

		// ---- p115 B3: the order card and «send the answer again» ----

		[Fact]
		public void A_kept_refusal_reads_as_a_key_and_a_machines_own_status_is_its_argument()
		{
			Assert.Equal((HospitalDicomCommitRules.Declined, (string?)"0x0110"), HospitalDicomCommitRules.Shown(string.Format(HospitalDicomCommitRules.Declined, "0x0110")));
			foreach (var k in new[] { HospitalDicomCommitRules.Unreachable, HospitalDicomCommitRules.NoAddress, HospitalDicomCommitRules.NotConfigured, HospitalDicomCommitRules.OtherCompany, HospitalDicomCommitRules.Crashed, HospitalDicomCommitRules.NotOpen, HospitalDicomCommitRules.TooMany })
				Assert.Equal((k, (string?)null), HospitalDicomCommitRules.Shown(k));
		}

		[Fact]
		public void Sending_again_is_only_for_an_undelivered_answer_on_this_order_of_this_company_to_a_machine_that_can_hear_it()
		{
			var s = Src("CrossBuy/BL/Hospital/HospitalDicomCommit.cs");
			int a = s.IndexOf("public async Task<HospitalResult> ResendAsync(", StringComparison.Ordinal);
			var body = s[a..s.IndexOf("public Task<List<HospitalRadCommitRequest>> OfOrderAsync(", a, StringComparison.Ordinal)];
			Assert.Contains(".FirstOrDefaultAsync(x => x.CompanyId == co && x.ID == requestId && x.RadOrderId == orderId, ct)", body);
			Assert.Contains("x => x.CompanyId == co && x.Code == device.Interface", body);   // the log line's interface, this company's
			int guard = body.IndexOf("if (rq.State != HospitalRadCommitState.Unreachable) return HospitalResult.Fail(HospitalDicomCommitRules.NotUndelivered);", StringComparison.Ordinal);
			int noAddress = body.IndexOf("if (device.CommitHost == null || device.CommitPort == null) return HospitalResult.Fail(HospitalDicomCommitRules.NoAddress);", StringComparison.Ordinal);
			int set = body.IndexOf("rq.State = HospitalRadCommitState.Queued; rq.Attempts = 0; rq.NextTryAt = null; rq.Refusal = null;", StringComparison.Ordinal);
			int log = body.IndexOf("_db.Add(HospitalInterfaceHealthRules.LogRow(", StringComparison.Ordinal);
			int save = body.IndexOf("await _db.SaveChangesAsync(ct);", StringComparison.Ordinal);
			Assert.True(guard > 0 && noAddress > guard && set > noAddress && log > set && save > log, "refuse first, then one save carrying the state and who asked");
			Assert.Equal(1, Regex.Matches(body, @"SaveChangesAsync\(").Count);
			Assert.DoesNotContain("CheckAsync", body);   // the pictures are not checked again
			Assert.DoesNotContain("Sop", HospitalDicomCommitRules.ResentLog);   // counts and who, never the UIDs
			Assert.Equal("Resend asked by employee 7: 4 picture(s), 3 kept, 1 not kept", string.Format(HospitalDicomCommitRules.ResentLog, 7, 4, 3, 1));
			var c = Src("CrossBuy/Controllers/HospitalController.Pacs.cs");
			Assert.Contains("[HttpPost(\"Radiology/{id:int}/Commit/{rq:int}/Resend\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Rad)]\n\t\t[HospitalRecord(HospitalRecordKind.RadOrder, \"id\")]\n\t\tpublic async Task<IActionResult> RadOrderCommitResend(int id, int rq, CancellationToken ct = default)", c.Replace("\r\n", "\n"));
			Assert.Contains(".ResendAsync(ctx, id, rq, store, ctx.EmployeeId, DateTime.UtcNow, ct)", c);
		}

		[Fact]
		public void The_order_card_shows_the_answer_and_offers_sending_again_only_where_it_can_help()
		{
			var v = Src("CrossBuy/Views/Hospital/RadOrder.cshtml");
			int a = v.IndexOf("<div class=\"card card-flush mb-5\" data-commit>", StringComparison.Ordinal);
			Assert.True(a > v.IndexOf("data-mpps>", StringComparison.Ordinal), "the card follows the machine's own report");
			var card = v[a..v.IndexOf("data-priors=", a, StringComparison.Ordinal)];
			int btn = card.IndexOf("data-step=\"Commit/@cq.ID/Resend\"", StringComparison.Ordinal);
			Assert.True(btn > card.IndexOf("@if (canRad && cq.State == HospitalRadCommitState.Unreachable)", StringComparison.Ordinal) && btn > 0);
			Assert.Contains("data-confirm=\"@T.GetString(\"Send the answer again to the machine {2} for the exam {1} of {0}?\", name, ", card);   // the themed confirm names the patient
			Assert.DoesNotContain("T[\"The system confirmed", card);   // formatted through GetString, never the indexer's .Value
			Assert.DoesNotContain("success", card);                    // no green
			Assert.Contains("ToString(\"HH:mm\", System.Globalization.CultureInfo.InvariantCulture)", card);
			var ar = Src("CrossBuy/Resources/HospitalResources.ar.resx");
			foreach (var k in new[] { "commit:Queued", "commit:Sent", "commit:Unreachable", "commit:Refused", HospitalDicomCommitRules.Retrying, HospitalDicomCommitRules.NotUndelivered,
				HospitalDicomCommitRules.Declined, HospitalDicomCommitRules.Unreachable, HospitalDicomCommitRules.NoAddress, HospitalDicomCommitRules.NotConfigured, HospitalDicomCommitRules.OtherCompany,
				HospitalDicomCommitRules.Crashed, HospitalDicomCommitRules.NotOpen, HospitalDicomCommitRules.TooMany, "Send the answer again" })
				foreach (var f in new[] { "", ".ar", ".en", ".fr" })
					Assert.Contains("<data name=\"" + System.Security.SecurityElement.Escape(k).Replace("&apos;", "'") + "\" xml:space=\"preserve\">", Src("CrossBuy/Resources/HospitalResources" + f + ".resx"));
			Assert.Contains("<value>أعد الإبلاغ</value>", ar);
			// a prefixed key («mpps:InProgress», «commit:Sent») never has itself as its value: the screen would show the key (p115 B3's English files once did)
			foreach (var f in new[] { "", ".ar", ".en", ".fr" })
			{
				var self = Regex.Matches(Src("CrossBuy/Resources/HospitalResources" + f + ".resx"), @"<data name=""([A-Za-z]+:[A-Za-z][^""]*)"" xml:space=""preserve"">\s*<value>([^<]*)</value>")
					.Where(m => m.Groups[1].Value == m.Groups[2].Value).Select(m => m.Groups[1].Value).ToList();
				Assert.True(self.Count == 0, "HospitalResources" + f + ".resx: " + string.Join(", ", self));
			}
		}
	}
}
