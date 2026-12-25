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
	}
}
