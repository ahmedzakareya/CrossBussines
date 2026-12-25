using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using FellowOakDicom;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Xunit;

namespace CrossBuy.Tests
{
	/// p102: the patient's earlier studies at the hospital's image archive. The rules, then a fake archive on 127.0.0.1
	/// (a port the system chose, closed in finally) that answers, refuses, is not there, or says nothing: the patient is
	/// asked for by record number only, and a dead archive costs the page its timeout and no more.
	public class HospitalDicomQueryTests
	{
		static HospitalDicomQueryOptions O(string host = "127.0.0.1", int port = 104, string called = "PACS", string calling = "CROSSBUSINESS", int timeout = 8, int days = 30) =>
			new() { Host = host, Port = port, CalledAe = called, CallingAe = calling, TimeoutSec = timeout, RepeatDays = days };

		[Fact]
		public void The_archive_is_asked_only_when_it_is_set_and_its_settings_hold()
		{
			Assert.Equal((null, null), HospitalDicomQueryRules.Validate(O(host: " ")));   // no host: not set, nothing to report
			Assert.NotNull(HospitalDicomQueryRules.Validate(O(port: 0)).Skipped);
			Assert.NotNull(HospitalDicomQueryRules.Validate(O(called: "")).Skipped);
			Assert.NotNull(HospitalDicomQueryRules.Validate(O(called: "SEVENTEEN-LETTERS")).Skipped);
			Assert.NotNull(HospitalDicomQueryRules.Validate(O(calling: "A\\B")).Skipped);
			// the timeout stays short whatever is written: 1-10 seconds, else 8; the repeat window 1-365 days, else 30
			Assert.Equal(8, HospitalDicomQueryRules.Validate(O(timeout: 60)).Ok!.TimeoutSec);
			Assert.Equal(8, HospitalDicomQueryRules.Validate(O(timeout: 0)).Ok!.TimeoutSec);
			Assert.Equal(3, HospitalDicomQueryRules.Validate(O(timeout: 3)).Ok!.TimeoutSec);
			Assert.Equal(30, HospitalDicomQueryRules.Validate(O(days: 0)).Ok!.RepeatDays);
			Assert.Equal(14, HospitalDicomQueryRules.Validate(O(days: 14)).Ok!.RepeatDays);
			// from the configuration: no section, an empty host, and a set one
			IConfiguration C(params (string, string)[] kv) => new ConfigurationBuilder().AddInMemoryCollection(kv.Select(x => new KeyValuePair<string, string?>(x.Item1, x.Item2))).Build();
			Assert.Null(HospitalDicomQueryRules.Read(C()).Ok);
			Assert.Null(HospitalDicomQueryRules.Read(C(("Hospital:Dicom:Query:Host", ""), ("Hospital:Dicom:Query:Port", "104"))).Ok);
			var o = HospitalDicomQueryRules.Read(C(("Hospital:Dicom:Query:Host", "10.0.0.5"), ("Hospital:Dicom:Query:Port", "4242"), ("Hospital:Dicom:Query:CalledAe", "ORTHANC"))).Ok!;
			Assert.Equal(("10.0.0.5", 4242, "ORTHANC", "CROSSBUSINESS", 8, 30), (o.Host, o.Port, o.CalledAe, o.CallingAe, o.TimeoutSec, o.RepeatDays));
		}

		[Fact]
		public void The_question_names_the_record_number_and_never_the_patient()
		{
			var r = HospitalDicomQueryRules.Request(" MRN-0003 ");
			Assert.Equal(DicomQueryRetrieveLevel.Study, r.Level);
			Assert.Equal("MRN-0003", r.Dataset.GetSingleValue<string>(DicomTag.PatientID));
			Assert.False(r.Dataset.Contains(DicomTag.PatientName));
			Assert.False(r.Dataset.Contains(DicomTag.PatientBirthDate));
			foreach (var t in new[] { DicomTag.StudyInstanceUID, DicomTag.StudyDate, DicomTag.ModalitiesInStudy, DicomTag.StudyDescription, DicomTag.AccessionNumber, DicomTag.NumberOfStudyRelatedInstances })
				Assert.True(r.Dataset.Contains(t));
		}

		static DicomDataset S(string uid, string date, string mods, string? acc = null, string? desc = null, string? n = null, string mrn = "MRN-0003")
		{
			// not validated: an archive's answer is taken as it comes (a broken date, a bad UID), and the reader copes
			var d = new DicomDataset().NotValidated();
			d.Add(DicomTag.PatientID, mrn); d.Add(DicomTag.StudyInstanceUID, uid); d.Add(DicomTag.StudyDate, date);
			d.Add(DicomTag.ModalitiesInStudy, mods.Split('\\'));
			if (acc != null) d.Add(DicomTag.AccessionNumber, acc);
			if (desc != null) d.Add(DicomTag.StudyDescription, desc);
			if (n != null) d.Add(DicomTag.NumberOfStudyRelatedInstances, n);
			return d;
		}

		[Fact]
		public void An_answer_reads_as_a_study_and_the_list_is_newest_first_without_the_order_itself()
		{
			var a = HospitalDicomQueryRules.Study(S("1.2.3", "20261213", "CT\\SR", "ACC-1", "CT chest", "212"))!;
			Assert.Equal(("1.2.3", new DateTime(2026, 12, 13), "CT,SR", "ACC-1", "CT chest", (int?)212), (a.StudyUid, a.Date, string.Join(",", a.Modalities), a.Accession, a.Description, a.Images));
			Assert.Null(HospitalDicomQueryRules.Study(S("", "20261213", "CT")));                          // no study UID: not a study
			var b = HospitalDicomQueryRules.Study(S("1.2.4", "not-a-date", "dx", n: "x"))!;
			Assert.Equal(((DateTime?)null, "DX", (int?)null), (b.Date, string.Join(",", b.Modalities), b.Images));

			var list = new[] { a, b, HospitalDicomQueryRules.Study(S("1.2.5", "20261220", "MR", "OWN"))!, HospitalDicomQueryRules.Study(S("1.2.6", "20250101", "US"))!, a };
			var shown = HospitalDicomQueryRules.Shown(list, " own ");
			Assert.Equal(new[] { "1.2.3", "1.2.6", "1.2.4" }, shown.Select(s => s.StudyUid));       // the order's own study out, one per UID, undated last
			var many = Enumerable.Range(1, 70).Select(i => HospitalDicomQueryRules.Study(S("9." + i, "20260101", "CT"))!);
			Assert.Equal(HospitalDicomQueryRules.MaxStudies, HospitalDicomQueryRules.Shown(many, null).Count);
		}

		[Fact]
		public void A_study_of_the_same_kind_inside_the_window_is_a_repeat()
		{
			var day = new DateTime(2026, 12, 25);
			HospitalPriorStudy P(string date, string mods) => HospitalDicomQueryRules.Study(S("u" + date + mods.Replace("\\", "-"), date, mods))!;
			Assert.True(HospitalDicomQueryRules.Repeat(P("20261213", "CT"), HospitalRadModality.CT, day, 30));
			Assert.True(HospitalDicomQueryRules.Repeat(P("20261125", "CT"), HospitalRadModality.CT, day, 30));    // the window's first day
			Assert.False(HospitalDicomQueryRules.Repeat(P("20261124", "CT"), HospitalRadModality.CT, day, 30));   // a day before it
			Assert.False(HospitalDicomQueryRules.Repeat(P("20261226", "CT"), HospitalRadModality.CT, day, 30));   // after the order's day
			Assert.False(HospitalDicomQueryRules.Repeat(P("20261213", "MR"), HospitalRadModality.CT, day, 30));   // another kind
			Assert.True(HospitalDicomQueryRules.Repeat(P("20261220", "DX"), HospitalRadModality.XRay, day, 30));  // an X-ray arrives as DX
			Assert.True(HospitalDicomQueryRules.Repeat(P("20261220", "CR\\SR"), HospitalRadModality.XRay, day, 7));
			Assert.False(HospitalDicomQueryRules.Repeat(P("20261210", "CR"), HospitalRadModality.XRay, day, 7));
			Assert.False(HospitalDicomQueryRules.Repeat(HospitalDicomQueryRules.Study(S("nd", "", "CT"))!, HospitalRadModality.CT, day, 30));   // undated
		}

		// ---- a fake archive on 127.0.0.1 ----

		public sealed class FakeArchive
		{
			public bool Reject;
			public int SilentMs;
			public List<DicomDataset> Studies = new();
			public List<DicomDataset> Asked = new();
			// p103: what a C-MOVE sends - so many pictures per study, to the store ports it knows by AE title
			public int PicturesPerStudy = 3;
			public string? PicturePatient;   // a picture naming another patient than its study (null: the study's own)
			public Dictionary<string, int> Destinations = new();
			public List<DicomDataset> MoveAsked = new();
		}

		public sealed class FakeStore
		{
			public int FailPicture = -1;   // the picture (0-based) the store refuses
			public List<(string Study, string Patient, string Sop)> Got = new();
		}

		public sealed class FakeStoreScp : DicomService, IDicomServiceProvider, IDicomCStoreProvider
		{
			public FakeStoreScp(INetworkStream stream, Encoding fallbackEncoding, ILogger log, DicomServiceDependencies dependencies) : base(stream, fallbackEncoding, log, dependencies) { }
			FakeStore St => (FakeStore)UserState;
			public Task OnReceiveAssociationRequestAsync(DicomAssociation association)
			{
				foreach (var pc in association.PresentationContexts) pc.AcceptTransferSyntaxes(DicomTransferSyntax.ExplicitVRLittleEndian, DicomTransferSyntax.ImplicitVRLittleEndian);
				return SendAssociationAcceptAsync(association);
			}
			public Task OnReceiveAssociationReleaseRequestAsync() => SendAssociationReleaseResponseAsync();
			public void OnReceiveAbort(DicomAbortSource source, DicomAbortReason reason) { }
			public void OnConnectionClosed(Exception exception) { }
			public Task<DicomCStoreResponse> OnCStoreRequestAsync(DicomCStoreRequest request)
			{
				var sop = request.Dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID);
				if (sop.EndsWith(".9." + St.FailPicture)) return Task.FromResult(new DicomCStoreResponse(request, DicomStatus.ProcessingFailure));
				lock (St.Got) St.Got.Add((request.Dataset.GetSingleValue<string>(DicomTag.StudyInstanceUID), request.Dataset.GetSingleValue<string>(DicomTag.PatientID), sop));
				return Task.FromResult(new DicomCStoreResponse(request, DicomStatus.Success));
			}
			public Task OnCStoreRequestExceptionAsync(string tempFileName, Exception e) => Task.CompletedTask;
		}

		public sealed class FakeArchiveScp : DicomService, IDicomServiceProvider, IDicomCFindProvider, IDicomCMoveProvider
		{
			public FakeArchiveScp(INetworkStream stream, Encoding fallbackEncoding, ILogger log, DicomServiceDependencies dependencies) : base(stream, fallbackEncoding, log, dependencies) { }
			FakeArchive A => (FakeArchive)UserState;
			public Task OnReceiveAssociationRequestAsync(DicomAssociation association)
			{
				if (A.Reject) return SendAssociationRejectAsync(DicomRejectResult.Permanent, DicomRejectSource.ServiceUser, DicomRejectReason.CallingAENotRecognized);
				foreach (var pc in association.PresentationContexts) pc.AcceptTransferSyntaxes(DicomTransferSyntax.ExplicitVRLittleEndian, DicomTransferSyntax.ImplicitVRLittleEndian);
				return SendAssociationAcceptAsync(association);
			}
			public Task OnReceiveAssociationReleaseRequestAsync() => SendAssociationReleaseResponseAsync();
			public void OnReceiveAbort(DicomAbortSource source, DicomAbortReason reason) { }
			public void OnConnectionClosed(Exception exception) { }
			public async IAsyncEnumerable<DicomCFindResponse> OnCFindRequestAsync(DicomCFindRequest request)
			{
				lock (A.Asked) A.Asked.Add(request.Dataset.Clone());
				if (A.SilentMs > 0) await Task.Delay(A.SilentMs);
				var id = request.Dataset.GetSingleValueOrDefault(DicomTag.PatientID, "");
				foreach (var s in A.Studies.Where(s => s.GetSingleValue<string>(DicomTag.PatientID) == id))
					yield return new DicomCFindResponse(request, DicomStatus.Pending) { Dataset = s };
				yield return new DicomCFindResponse(request, DicomStatus.Success);
			}

			/// p103: the study's pictures, sent to the store port the move names (as an archive does: a new association to it).
			public async IAsyncEnumerable<DicomCMoveResponse> OnCMoveRequestAsync(DicomCMoveRequest request)
			{
				lock (A.MoveAsked) A.MoveAsked.Add(request.Dataset.Clone());
				if (!A.Destinations.TryGetValue(request.DestinationAE, out var port))
				{
					yield return new DicomCMoveResponse(request, DicomStatus.QueryRetrieveMoveDestinationUnknown);
					yield break;
				}
				var uid = request.Dataset.GetSingleValueOrDefault(DicomTag.StudyInstanceUID, "");
				var study = A.Studies.FirstOrDefault(s => s.GetSingleValue<string>(DicomTag.StudyInstanceUID) == uid);
				int n = study == null ? 0 : A.PicturesPerStudy, done = 0, bad = 0;
				var pending = new DicomCMoveResponse(request, DicomStatus.Pending);
				pending.Command.AddOrUpdate(DicomTag.NumberOfRemainingSuboperations, (ushort)n).AddOrUpdate(DicomTag.NumberOfCompletedSuboperations, (ushort)0)
					.AddOrUpdate(DicomTag.NumberOfFailedSuboperations, (ushort)0).AddOrUpdate(DicomTag.NumberOfWarningSuboperations, (ushort)0);
				yield return pending;
				if (n > 0)
				{
					var client = DicomClientFactory.Create("127.0.0.1", port, false, "FAKEPACS", request.DestinationAE);
					for (int i = 0; i < n; i++)
					{
						var ds = new DicomDataset { { DicomTag.SOPClassUID, DicomUID.SecondaryCaptureImageStorage }, { DicomTag.SOPInstanceUID, uid + ".9." + i },
							{ DicomTag.StudyInstanceUID, uid }, { DicomTag.SeriesInstanceUID, uid + ".1" }, { DicomTag.PatientID, A.PicturePatient ?? study!.GetSingleValue<string>(DicomTag.PatientID) }, { DicomTag.Modality, "OT" } };
						var store = new DicomCStoreRequest(new DicomFile(ds));
						store.OnResponseReceived = (_, r) => { if (r.Status == DicomStatus.Success) Interlocked.Increment(ref done); else Interlocked.Increment(ref bad); };
						await client.AddRequestAsync(store);
					}
					await client.SendAsync();
				}
				var last = new DicomCMoveResponse(request, bad == 0 ? DicomStatus.Success : DicomStatus.QueryRetrieveSubOpsOneOrMoreFailures);
				last.Command.AddOrUpdate(DicomTag.NumberOfCompletedSuboperations, (ushort)done).AddOrUpdate(DicomTag.NumberOfFailedSuboperations, (ushort)bad)
					.AddOrUpdate(DicomTag.NumberOfWarningSuboperations, (ushort)0);
				yield return last;
			}
		}

		/// A port the system chooses on 127.0.0.1, given back at once.
		static int FreePort() { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); try { return ((IPEndPoint)l.LocalEndpoint).Port; } finally { l.Stop(); } }

		static async Task<T> WithArchive<T>(FakeArchive a, Func<int, Task<T>> run)
		{
			HospitalDicomSetup.Ensure();
			var port = FreePort();
			IDicomServer? server = null;
			try
			{
				server = DicomServerFactory.Create<FakeArchiveScp>("127.0.0.1", port, userState: a);
				return await run(port);
			}
			finally { server?.Dispose(); }
		}

		[Fact]
		public async Task The_archive_answers_with_this_patients_studies_asked_by_record_number_only()
		{
			var a = new FakeArchive { Studies = { S("1.1", "20261213", "CT", "ACC-9", "CT chest", "212"), S("1.2", "20260301", "CR", "ACC-8", "Chest X-ray", "2"), S("2.1", "20261201", "MR", mrn: "MRN-OTHER") } };
			var r = await WithArchive(a, port => HospitalDicomQueryClient.FindAsync(O(port: port, timeout: 5), "MRN-0003", CancellationToken.None));
			Assert.True(r.Ok, r.Error);
			Assert.Equal(new[] { "1.1", "1.2" }, r.Studies.Select(s => s.StudyUid).OrderBy(x => x));
			var asked = Assert.Single(a.Asked);
			Assert.Equal("MRN-0003", asked.GetSingleValue<string>(DicomTag.PatientID));
			Assert.False(asked.Contains(DicomTag.PatientName));
			// an empty answer is an answer, not a failure
			var none = await WithArchive(new FakeArchive(), port => HospitalDicomQueryClient.FindAsync(O(port: port, timeout: 5), "MRN-0003", CancellationToken.None));
			Assert.True(none.Ok); Assert.Empty(none.Studies);
		}

		[Fact]
		public async Task A_refusal_a_closed_port_a_silent_archive_and_no_record_number_each_say_why()
		{
			var refused = await WithArchive(new FakeArchive { Reject = true }, port => HospitalDicomQueryClient.FindAsync(O(port: port, timeout: 5), "MRN-0003", CancellationToken.None));
			Assert.Equal((false, HospitalDicomQueryRules.Refused), (refused.Ok, refused.Error));

			var watch = Stopwatch.StartNew();
			var closed = await HospitalDicomQueryClient.FindAsync(O(port: FreePort(), timeout: 2), "MRN-0003", CancellationToken.None);
			Assert.False(closed.Ok);
			Assert.Contains(closed.Error, new[] { HospitalDicomQueryRules.Unreachable, HospitalDicomQueryRules.NoAnswer });
			Assert.True(watch.Elapsed < TimeSpan.FromSeconds(6), watch.Elapsed.ToString());

			watch.Restart();
			var silent = await WithArchive(new FakeArchive { SilentMs = 8000, Studies = { S("1.1", "20261213", "CT") } }, port => HospitalDicomQueryClient.FindAsync(O(port: port, timeout: 1), "MRN-0003", CancellationToken.None));
			Assert.Equal((false, HospitalDicomQueryRules.NoAnswer, 1), (silent.Ok, silent.Error, (int)silent.Args[0]));
			Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), watch.Elapsed.ToString());   // the timeout and its half-second, not the archive's eight

			var noMrn = await HospitalDicomQueryClient.FindAsync(O(), " ", CancellationToken.None);
			Assert.Equal((false, HospitalDicomQueryRules.NoMrn), (noMrn.Ok, noMrn.Error));
		}

		// ================= p103: bringing an earlier study =================

		[Fact]
		public void The_move_names_the_study_and_the_store_port_and_nothing_of_the_patient()
		{
			var r = HospitalDicomRetrieveRules.Request("CBSTORE", " 1.2.3 ");
			Assert.Equal("CBSTORE", r.DestinationAE);
			Assert.Equal(DicomQueryRetrieveLevel.Study, r.Level);
			Assert.Equal("1.2.3", r.Dataset.GetSingleValue<string>(DicomTag.StudyInstanceUID));
			Assert.False(r.Dataset.Contains(DicomTag.PatientName));
			Assert.False(r.Dataset.Contains(DicomTag.PatientID));
		}

		[Fact]
		public void A_study_is_asked_for_from_an_open_order_with_a_store_port_and_its_outcome_is_read_plainly()
		{
			Assert.Equal(HospitalDicomRetrieveRules.Locked, HospitalDicomRetrieveRules.RequestRefusal(HospitalRadStatus.Signed, true));
			Assert.Equal(HospitalDicomRetrieveRules.NoStore, HospitalDicomRetrieveRules.RequestRefusal(HospitalRadStatus.Scanning, false));
			Assert.Null(HospitalDicomRetrieveRules.RequestRefusal(HospitalRadStatus.Scanning, true));
			Assert.Null(HospitalDicomRetrieveRules.RequestRefusal(HospitalRadStatus.Reporting, true));

			Assert.Equal((HospitalRadPriorStatus.Done, (string?)null), HospitalDicomRetrieveRules.Outcome(DicomStatus.Success, 3, 0));
			Assert.Equal((HospitalRadPriorStatus.Done, (string?)null), HospitalDicomRetrieveRules.Outcome(DicomStatus.QueryRetrieveSubOpsOneOrMoreFailures, 2, 1));   // some came: counted, not hidden
			Assert.Equal((HospitalRadPriorStatus.Failed, HospitalDicomRetrieveRules.ArchiveFailed), HospitalDicomRetrieveRules.Outcome(DicomStatus.QueryRetrieveSubOpsOneOrMoreFailures, 0, 3));
			Assert.Equal((HospitalRadPriorStatus.Failed, HospitalDicomRetrieveRules.ArchiveFailed), HospitalDicomRetrieveRules.Outcome(DicomStatus.QueryRetrieveMoveDestinationUnknown, 0, 0));
			Assert.Equal((HospitalRadPriorStatus.Failed, HospitalDicomRetrieveRules.ArchiveFailed), HospitalDicomRetrieveRules.Outcome(null, 0, 0));

			var now = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
			Assert.False(HospitalDicomRetrieveRules.Stale(null, now, 10));
			Assert.False(HospitalDicomRetrieveRules.Stale(now.AddMinutes(-10.5), now, 10));   // its time and a minute's grace
			Assert.True(HospitalDicomRetrieveRules.Stale(now.AddMinutes(-12), now, 10));

			Assert.Equal(new[] { 10, 10, 10, 5, 60 }, new int?[] { null, 0, 61, 5, 60 }.Select(HospitalDicomRetrieveRules.Minutes));
			Assert.Equal(30, HospitalDicomRetrieveRules.RepeatDays(null, 30));
			Assert.Equal(7, HospitalDicomRetrieveRules.RepeatDays(7, 30));     // the hospital's setting first
			Assert.Equal(14, HospitalDicomRetrieveRules.RepeatDays(0, 14));    // a setting out of range: the configured one
			Assert.Equal(30, HospitalDicomRetrieveRules.RepeatDays(400, 0));
		}

		[Fact]
		public void A_brought_picture_is_filed_only_on_its_own_patients_study()
		{
			Assert.Null(HospitalDicomRetrieveRules.FilingRefusal("MRN-0003", " mrn-0003 "));
			Assert.Equal(HospitalImagingInboundRules.OtherPatient, HospitalDicomRetrieveRules.FilingRefusal("MRN-0003", "MRN-0004"));
			Assert.Equal(HospitalDicomRetrieveRules.NoPatient, HospitalDicomRetrieveRules.FilingRefusal("MRN-0003", null));   // strict: nobody's is not ours

			var f = new DicomFile(new DicomDataset { { DicomTag.SOPClassUID, DicomUID.SecondaryCaptureImageStorage }, { DicomTag.SOPInstanceUID, "1.2.3.4" }, { DicomTag.StudyInstanceUID, "1.2.3" }, { DicomTag.PatientID, "MRN-0003" } });
			var ms = new MemoryStream(); f.Save(ms); ms.Position = 0;
			Assert.Equal("1.2.3", HospitalImagingInboundRules.StudyUid(ms));
			Assert.Null(HospitalImagingInboundRules.StudyUid(new MemoryStream(Encoding.ASCII.GetBytes("not a picture"))));
		}

		static async Task<T> WithArchiveAndStore<T>(FakeArchive a, FakeStore st, Func<int, Task<T>> run)
		{
			HospitalDicomSetup.Ensure();
			var storePort = FreePort();
			IDicomServer? store = null;
			try
			{
				store = DicomServerFactory.Create<FakeStoreScp>("127.0.0.1", storePort, userState: st);
				a.Destinations["CBSTORE"] = storePort;
				return await WithArchive(a, run);
			}
			finally { store?.Dispose(); }
		}

		static FakeArchive Holding() => new() { Studies = { S("1.1", "20261213", "CT", "ACC-9", "CT chest", "3") } };

		[Fact]
		public async Task The_archive_sends_the_study_to_the_store_port_and_the_counts_are_its_own()
		{
			var a = Holding(); var st = new FakeStore();
			var r = await WithArchiveAndStore(a, st, port => HospitalDicomRetrieveClient.MoveAsync(O(port: port, timeout: 5), "CBSTORE", "1.1", TimeSpan.FromSeconds(30), CancellationToken.None));
			Assert.Null(r.Error);
			Assert.Equal((3, 0, (int?)3), (r.Completed, r.Failed, r.Expected));
			Assert.Equal((HospitalRadPriorStatus.Done, (string?)null), HospitalDicomRetrieveRules.Outcome(r.Final, r.Completed, r.Failed));
			Assert.Equal(3, st.Got.Count);
			Assert.All(st.Got, g => Assert.Equal(("1.1", "MRN-0003"), (g.Study, g.Patient)));
			Assert.Equal("1.1", Assert.Single(a.MoveAsked).GetSingleValue<string>(DicomTag.StudyInstanceUID));

			// one picture the store refused: the study is brought, the failure counted
			var st2 = new FakeStore { FailPicture = 1 };
			var r2 = await WithArchiveAndStore(Holding(), st2, port => HospitalDicomRetrieveClient.MoveAsync(O(port: port, timeout: 5), "CBSTORE", "1.1", TimeSpan.FromSeconds(30), CancellationToken.None));
			Assert.Equal((2, 1), (r2.Completed, r2.Failed));
			Assert.Equal(HospitalRadPriorStatus.Done, HospitalDicomRetrieveRules.Outcome(r2.Final, r2.Completed, r2.Failed).Status);
		}

		[Fact]
		public async Task An_unknown_store_a_refusal_and_a_closed_port_each_fail_the_study()
		{
			var st = new FakeStore();
			var unknown = await WithArchiveAndStore(Holding(), st, port => HospitalDicomRetrieveClient.MoveAsync(O(port: port, timeout: 5), "NOWHERE", "1.1", TimeSpan.FromSeconds(30), CancellationToken.None));
			Assert.Equal((HospitalRadPriorStatus.Failed, HospitalDicomRetrieveRules.ArchiveFailed), HospitalDicomRetrieveRules.Outcome(unknown.Final, unknown.Completed, unknown.Failed));
			Assert.Empty(st.Got);

			var refused = await WithArchive(new FakeArchive { Reject = true }, port => HospitalDicomRetrieveClient.MoveAsync(O(port: port, timeout: 5), "CBSTORE", "1.1", TimeSpan.FromSeconds(30), CancellationToken.None));
			Assert.Equal(HospitalDicomQueryRules.Refused, refused.Error);

			var watch = Stopwatch.StartNew();
			var closed = await HospitalDicomRetrieveClient.MoveAsync(O(port: FreePort(), timeout: 2), "CBSTORE", "1.1", TimeSpan.FromSeconds(30), CancellationToken.None);
			Assert.Contains(closed.Error, new[] { HospitalDicomQueryRules.Unreachable, HospitalDicomRetrieveRules.Stalled });
			Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
		}

		// ---- p103 B2: no English on an Arabic page ----

		/// Every sentence the archive's question, the bringing and the repeat window can answer with (the card shows them,
		/// the worker stores them as keys) is in the four resource files, with the same placeholders, and in Arabic in .ar.
		[Fact]
		public void Every_refusal_of_the_archive_has_its_four_translations()
		{
			var sentences = new[] { typeof(HospitalDicomQueryRules), typeof(HospitalDicomRetrieveRules) }
				.SelectMany(t => t.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!))
				.Where(s => s != HospitalDicomQueryRules.Section)
				.Append(HospitalPacsRules.RepeatDaysRange).Append(HospitalImagingInboundRules.OtherPatient)
				// the card's own sentences that carry placeholders (filled in the page with .replace)
				.Concat(new[] { "Bring the study {1} from the image archive into the file of {0}?", "Being brought: {0} of {1}", "Pictures: {0}", "Not sent by the archive: {0}" }).Distinct().ToList();
			Assert.True(sentences.Count >= 16, sentences.Count.ToString());
			// the page fills exactly these placeholders: a translation that drops one would show «{1}»
			var page = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Hospital", "RadOrder.cshtml"));
			Assert.Contains("W.confirm.replace('{0}', function () { return W.who + ' (\\u2066' + W.mrn + '\\u2069)'; }).replace('{1}', function () { return what; })", page);
			Assert.Contains("esc(W.confirm).replace('{0}', function () { return esc(W.who)", page);   // the HTML form escapes what it inserts
			Assert.Contains(".replace('{1}', function () { return esc(what); })", page);
			var dir = Path.Combine(Root(), "CrossBuy", "Resources");
			foreach (var suffix in new[] { "", ".ar", ".en", ".fr" })
			{
				var values = System.Xml.Linq.XDocument.Load(Path.Combine(dir, "HospitalResources" + suffix + ".resx")).Root!.Elements("data")
					.ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
				foreach (var s in sentences)
				{
					Assert.True(values.TryGetValue(s, out var v) && v.Trim().Length > 0, $"HospitalResources{suffix}.resx has no «{s}»");
					foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(s, @"\{\d\}")) Assert.Contains(m.Value, v);
					if (suffix == ".ar") Assert.Matches(@"[\u0600-\u06FF]", v);
				}
			}
		}

		[Fact]
		public void The_repeat_window_is_empty_or_a_day_count_from_1_to_365()
		{
			Assert.Equal(((int?)null, (string?)null), HospitalPacsRules.ReadRepeatDays(" "));
			Assert.Equal(((int?)14, (string?)null), HospitalPacsRules.ReadRepeatDays(" 14 "));
			Assert.Equal(((int?)7, (string?)null), HospitalPacsRules.ReadRepeatDays("٧"));   // Arabic-Indic digits
			Assert.Equal(((int?)365, (string?)null), HospitalPacsRules.ReadRepeatDays("365"));
			foreach (var bad in new[] { "0", "366", "-3", "1.5", "abc", "1e2" })
				Assert.Equal(((int?)null, HospitalPacsRules.RepeatDaysRange), HospitalPacsRules.ReadRepeatDays(bad));
		}

		// ---- p108: the record number never leaves for the archive without a line in the access log ----

		[Fact]
		public void Every_question_to_the_archive_leaves_a_line_in_the_patients_access_log_first()
		{
			Assert.Contains(HospitalAccessArea.Pacs, HospitalAccessArea.All);
			Assert.Contains(HospitalAccessArea.PacsBring, HospitalAccessArea.All);
			Assert.NotEqual(HospitalAccessArea.Pacs, HospitalAccessArea.PacsBring);   // a bring is its own act: the quiet time is per area
			Assert.All(HospitalAccessArea.All, a => Assert.InRange(a.Length, 1, 12));   // HospitalPatientAccessLogs.Area varchar(12)
			// a line the area check refuses (the slice behind the code) is told apart, so the trail can warn
			Assert.True(HospitalAccessTrailRules.AreaRefused(new InvalidOperationException("save failed", new Exception("The INSERT statement conflicted with the CHECK constraint \"CK_HospitalPatientAccessLogs_Area\"."))));
			Assert.False(HospitalAccessTrailRules.AreaRefused(new InvalidOperationException("save failed", new Exception("deadlock victim"))));
			// the slice's check allows every area the code writes, and its pre-check names the same list
			var sql = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "deploy", "sql", "hospital_pacs_trail.sql"));
			var check = System.Text.RegularExpressions.Regex.Match(sql, @"CHECK \(Area IS NULL OR Area IN \(([^)]*)\)\)").Groups[1].Value.Replace("''", "'");
			var pre = System.Text.RegularExpressions.Regex.Match(sql, @"Area NOT IN \(([^)]*)\)").Groups[1].Value;
			string[] List(string s) => s.Split(',').Select(x => x.Trim().Trim('\'')).OrderBy(x => x, StringComparer.Ordinal).ToArray();
			Assert.Equal(HospitalAccessArea.All.OrderBy(x => x, StringComparer.Ordinal), List(check));
			Assert.Equal(HospitalAccessArea.All.OrderBy(x => x, StringComparer.Ordinal), List(pre));
			// both ways out write the line before the archive is asked
			var ctl = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Controllers", "HospitalController.Pacs.cs"));
			int a = ctl.IndexOf("HospitalAccessArea.Pacs,", StringComparison.Ordinal), f = ctl.IndexOf("HospitalDicomQueryClient.FindAsync(o, v.Patient.Mrn", StringComparison.Ordinal);
			Assert.True(a > 0 && f > a, "the Priors action logs before it asks the archive");
			var svc = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Hospital", "HospitalDicomRetrieve.cs"));
			int b = svc.IndexOf("HospitalAccessArea.PacsBring,", StringComparison.Ordinal), g = svc.IndexOf("HospitalDicomQueryClient.FindAsync(archive, o.Mrn", StringComparison.Ordinal);
			Assert.True(b > 0 && g > b, "a bring logs before it asks the archive again");
			// the access-log screen names both areas in every language
			foreach (var suffix in new[] { "", ".ar", ".en", ".fr" })
			{
				var doc = System.Xml.Linq.XDocument.Load(Path.Combine(Root(), "CrossBuy", "Resources", "HospitalResources" + suffix + ".resx"));
				foreach (var area in HospitalAccessArea.All)
					Assert.True(doc.Root!.Elements("data").Any(d => (string?)d.Attribute("name") == "pala:" + area && ((string?)d.Element("value") ?? "").Trim().Length > 0), $"HospitalResources{suffix}.resx has no pala:{area}");
			}
		}

		// ---- p109: an archive that could not be reached is tried again, on a schedule that is a setting ----

		[Fact]
		public void The_retry_schedule_is_a_setting_with_1_5_15_minutes_by_default()
		{
			Assert.Equal(new[] { 1, 5, 15 }, HospitalDicomRetrieveRules.RetrySchedule(null));
			Assert.Equal(new[] { 1, 5, 15 }, HospitalDicomRetrieveRules.RetrySchedule(" "));
			Assert.Equal(new[] { 2, 10 }, HospitalDicomRetrieveRules.RetrySchedule(" 2, 10 "));
			Assert.Empty(HospitalDicomRetrieveRules.RetrySchedule("0"));
			Assert.Empty(HospitalDicomRetrieveRules.RetrySchedule("none"));
			foreach (var bad in new[] { "1,,5", "1,0", "-1", "1,1441", "x", "1.5", "1,2,3,4,5,6,7,8,9,10,11" })
				Assert.Equal(new[] { 1, 5, 15 }, HospitalDicomRetrieveRules.RetrySchedule(bad));
			Assert.Equal("Hospital:Dicom:Query:RetryMinutes", HospitalDicomRetrieveRules.RetryKey);
			Assert.Equal(10, HospitalDicomRetrieveRules.RetrySchedule(string.Join(",", Enumerable.Repeat(1440, 10))).Count);
			Assert.True(HospitalDicomRetrieveRules.MaxRetries <= 50);   // CK_HospitalRadPriorStudies_Attempts
		}

		[Fact]
		public void Only_an_archive_that_could_not_be_reached_is_tried_again_and_only_while_tries_are_left()
		{
			var now = new DateTime(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc);
			var s = new[] { 1, 5, 15 };
			Assert.Equal((HospitalRadPriorStatus.Requested, (byte)1, (DateTime?)now.AddMinutes(1)), HospitalDicomRetrieveRules.AfterRun(HospitalRadPriorStatus.Failed, HospitalDicomQueryRules.Unreachable, 0, s, now));
			Assert.Equal((HospitalRadPriorStatus.Requested, (byte)3, (DateTime?)now.AddMinutes(15)), HospitalDicomRetrieveRules.AfterRun(HospitalRadPriorStatus.Failed, HospitalDicomQueryRules.Unreachable, 2, s, now));
			Assert.Equal((HospitalRadPriorStatus.Failed, (byte)3, (DateTime?)null), HospitalDicomRetrieveRules.AfterRun(HospitalRadPriorStatus.Failed, HospitalDicomQueryRules.Unreachable, 3, s, now));
			Assert.Equal((HospitalRadPriorStatus.Failed, (byte)0, (DateTime?)null), HospitalDicomRetrieveRules.AfterRun(HospitalRadPriorStatus.Failed, HospitalDicomQueryRules.Unreachable, 0, Array.Empty<int>(), now));
			foreach (var answer in new[] { HospitalDicomQueryRules.Refused, HospitalDicomRetrieveRules.ArchiveFailed, HospitalDicomRetrieveRules.Stalled, HospitalDicomRetrieveRules.NotHeld })
				Assert.Equal((HospitalRadPriorStatus.Failed, (byte)0, (DateTime?)null), HospitalDicomRetrieveRules.AfterRun(HospitalRadPriorStatus.Failed, answer, 0, s, now));
			Assert.Equal((HospitalRadPriorStatus.Done, (byte)1, (DateTime?)null), HospitalDicomRetrieveRules.AfterRun(HospitalRadPriorStatus.Done, null, 1, s, now));
			// the worker: bounded, ordered reads; a waiting study is not taken before it is due; a person asking again starts over
			var src = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "BL", "Hospital", "HospitalDicomRetrieve.cs"));
			Assert.Contains("x.Status == HospitalRadPriorStatus.Retrieving).OrderBy(x => x.ID).Take(20).ToListAsync(stop)", src);
			Assert.Contains("x.Status == HospitalRadPriorStatus.Requested && (x.NextTryAt == null || x.NextTryAt <= now))", src);
			Assert.Contains(".OrderBy(x => x.RequestedAt).ThenBy(x => x.ID).FirstOrDefaultAsync(stop)", src);
			Assert.Contains("row.Attempts = 0; row.NextTryAt = null;", src);
			Assert.Contains("(b.retry || W.asked)", File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Hospital", "RadOrder.cshtml")));
			// p111: the card keeps watching a study waiting for its next try past that try (the default waits add up to 21 minutes)
			var card = File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Views", "Hospital", "RadOrder.cshtml"));
			Assert.Contains("if (b.retryAtMs) pollUntil = Math.max(pollUntil, b.retryAtMs + 15 * 60 * 1000);", card);
			// ...but never forever: two hours from the page's opening is the hard bound, whatever the schedule says
			Assert.Contains("var pollCap = Date.now() + 2 * 60 * 60 * 1000;", card);
			Assert.Contains("if (Date.now() > Math.min(pollUntil, pollCap)) { clearInterval(polling); polling = null; return; }", card);
			Assert.Contains("if (document.hidden) return;", card);   // a background tab asks nothing
			Assert.Contains("retryAtMs = s.Status == CrossBuy.Models.Context.Hospital.HospitalRadPriorStatus.Requested && s.NextTryAt is DateTime due", File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Controllers", "HospitalController.Pacs.cs")));
			// the retry time is isolated (LRI…PDI) so «hh:mm» never flips inside the Arabic sentence
			Assert.Contains("\"\\u2066\" + HospitalNursingService.UtcToWard(at).ToString(\"HH:mm\", System.Globalization.CultureInfo.InvariantCulture) + \"\\u2069\"", File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Controllers", "HospitalController.Pacs.cs")));
		}

		// ---- p103: every reader of the pictures, pinned ----

		static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root");
		}

		/// The files that query the pictures table. A new one must decide whether an earlier study's pictures (PriorStudyId)
		/// may be shown there - the portal, the dental chart and a remote consultation must never show them as the order's.
		static readonly string[] Readers =
		{
			"CrossBuy/BL/Hospital/HospitalConsultSessionService.cs", "CrossBuy/BL/Hospital/HospitalDentalCasesService.Ceph.cs",
			"CrossBuy/BL/Hospital/HospitalDicomCommit.cs",   // p115: a machine's Storage Commitment - its own company's pictures, never an earlier study's
			"CrossBuy/BL/Hospital/HospitalDicomRetrieve.cs",   // p103 B2: the earlier studies' own pictures, and only those
			"CrossBuy/BL/Hospital/HospitalImagingInbound.cs", "CrossBuy/BL/Hospital/HospitalRadImageService.cs", "CrossBuy/BL/Hospital/HospitalRecordPatients.cs",
			"CrossBuy/BL/Platform/Ai/Pages/RadiologyPage.cs",   // p116: the assistant counts one order's own pictures (behind the order's record gate), never an earlier study's
		};

		[Fact]
		public void Every_reader_of_the_pictures_is_pinned_and_the_patient_facing_ones_leave_out_earlier_studies()
		{
			var root = Root();
			var found = Directory.EnumerateFiles(Path.Combine(root, "CrossBuy"), "*.*", SearchOption.AllDirectories)
				.Where(f => f.EndsWith(".cs") || f.EndsWith(".cshtml"))
				.Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
				.Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), @"Set<HospitalRadImage>|HospitalRadImages\.|FROM\s+dbo\.HospitalRadImages"))
				.Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).OrderBy(x => x, StringComparer.Ordinal).ToArray();
			Assert.Equal(Readers.OrderBy(x => x, StringComparer.Ordinal), found);

			string Text(string rel) => File.ReadAllText(Path.Combine(root, rel));
			Assert.Contains("img.PriorStudyId == null", Text(Readers[0]));
			Assert.Contains("i.PriorStudyId == null", Text(Readers[1]));
			var svc = Text("CrossBuy/BL/Hospital/HospitalRadImageService.cs");
			string Body(string head) { int a = svc.IndexOf(head, StringComparison.Ordinal); Assert.True(a >= 0, head); int b = svc.IndexOf("\n\t\tpublic ", a + head.Length, StringComparison.Ordinal); return svc[a..(b < 0 ? svc.Length : b)]; }
			Assert.Contains("OwnImages(ctx)", Body("public async Task<Dictionary<int, IReadOnlyList<HospitalRadImageRow>>> OfOrdersAsync("));
			Assert.Contains("OwnImages(ctx)", Body("public async Task<(Stream Content, string Type)?> OpenForPatientAsync("));
			Assert.Contains("Where(i => i.PriorStudyId == null)", svc);
			Assert.Contains("i.PriorStudyId != null && ids.Contains(i.PriorStudyId.Value)", Text("CrossBuy/BL/Hospital/HospitalDicomRetrieve.cs"));
			Assert.Contains("i.CompanyId == co && o.CompanyId == co && i.PriorStudyId == null", Text("CrossBuy/BL/Hospital/HospitalDicomCommit.cs"));
			// the assistant: one count, of this company's order's own pictures, after the order screen's own gate
			var page = Text("CrossBuy/BL/Platform/Ai/Pages/RadiologyPage.cs");
			var reads = System.Text.RegularExpressions.Regex.Matches(page, @"Set<HospitalRadImage>\(\)[^;]*;").Select(m => m.Value).ToList();
			Assert.Equal(new[] { "Set<HospitalRadImage>().AsNoTracking().CountAsync(x => x.CompanyId == co && x.RadOrderId == id && x.PriorStudyId == null && x.DicomSopInstanceUid != null, ct);" }, reads);
			Assert.True(page.IndexOf("HospitalDocumentGate.OpensAsync(_sp, db, ctx, patientId, ct)", StringComparison.Ordinal) is int g && g > 0 && g < page.IndexOf("Set<HospitalRadImage>()", StringComparison.Ordinal), "the record gate comes before the count");
		}
	}
}
