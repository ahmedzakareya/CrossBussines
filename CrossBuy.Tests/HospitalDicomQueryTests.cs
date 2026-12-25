using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using FellowOakDicom;
using FellowOakDicom.Network;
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
		}

		public sealed class FakeArchiveScp : DicomService, IDicomServiceProvider, IDicomCFindProvider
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
	}
}
