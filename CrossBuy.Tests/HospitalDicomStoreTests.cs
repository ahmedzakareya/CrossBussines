using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using FellowOakDicom;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// SQL-146: a scanner's pictures by DICOM C-STORE. DATABASE-FREE: the port runs for real on loopback with a real
	// fo-dicom sender, but the filing is a stub, so no database and no application services are touched.
	public class HospitalDicomStoreTests
	{
		const string Own = "CROSSBUSINESS", Ct = "CT-ROOM-1";

		static HospitalDicomStoreOptions Opts(int port = 11113, params HospitalDicomStoreDevice[] devices) => new()
		{
			Port = port, Bind = "127.0.0.1", AeTitle = Own,
			Devices = devices.Length > 0 ? devices.ToList() : new() { new() { CallingAe = Ct, Interface = "PACS-SIM-CT", Key = "k" } },
		};

		[Fact]
		public void A_port_with_no_device_does_not_open()
		{
			var (ok, skipped) = HospitalDicomStoreRules.Validate(new HospitalDicomStoreOptions { Port = 11113 });
			Assert.Null(ok);
			Assert.Contains("no device", skipped);
		}

		[Fact]
		public void Every_device_needs_its_own_AE_title_interface_and_key()
		{
			Assert.Contains("no interface or key", HospitalDicomStoreRules.Validate(Opts(11113, new HospitalDicomStoreDevice { CallingAe = "X", Interface = "I", Key = "" })).Skipped);
			Assert.Contains("not 1-16", HospitalDicomStoreRules.Validate(Opts(11113, new HospitalDicomStoreDevice { CallingAe = "AN-AE-TITLE-TOO-LONG", Interface = "I", Key = "k" })).Skipped);
			Assert.Contains("configured twice", HospitalDicomStoreRules.Validate(Opts(11113,
				new HospitalDicomStoreDevice { CallingAe = "US-1", Interface = "A", Key = "k" }, new HospitalDicomStoreDevice { CallingAe = "us-1 ", Interface = "B", Key = "k" })).Skipped);
			Assert.Contains("not a port", HospitalDicomStoreRules.Validate(Opts(0)).Skipped);
			Assert.NotNull(HospitalDicomStoreRules.Validate(Opts()).Ok);
		}

		[Fact]
		public void The_section_is_read_and_nothing_opens_without_it()
		{
			Assert.Equal((null, null), HospitalDicomStoreRules.Read(new ConfigurationBuilder().Build()));
			var c = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
			{
				["Hospital:Dicom:Store:Port"] = "11113",
				["Hospital:Dicom:Store:Devices:0:CallingAe"] = " CT-ROOM-1 ",
				["Hospital:Dicom:Store:Devices:0:Interface"] = "PACS-SIM-CT",
				["Hospital:Dicom:Store:Devices:0:Key"] = "k",
			}).Build();
			var (o, skipped) = HospitalDicomStoreRules.Read(c);
			Assert.Null(skipped);
			Assert.Equal(("127.0.0.1", "CROSSBUSINESS", 11113), (o!.Bind, o.AeTitle, o.Port));
			Assert.Equal("CT-ROOM-1", HospitalDicomStoreRules.Device(o, "ct-room-1")!.CallingAe);
			Assert.Null(HospitalDicomStoreRules.Device(o, "CT-ROOM-2"));
		}

		[Fact]
		public void Only_pictures_and_the_echo_are_taken()
		{
			Assert.True(HospitalDicomStoreRules.Accepts(DicomUID.CTImageStorage));
			Assert.True(HospitalDicomStoreRules.Accepts(DicomUID.DigitalXRayImageStorageForPresentation));
			Assert.True(HospitalDicomStoreRules.Accepts(DicomUID.Verification));
			Assert.False(HospitalDicomStoreRules.Accepts(DicomUID.ModalityWorklistInformationModelFind));
			Assert.False(HospitalDicomStoreRules.Accepts(DicomUID.StudyRootQueryRetrieveInformationModelMove));
		}

		[Fact]
		public void A_refusal_is_a_processing_failure_that_says_why_in_64_characters()
		{
			Assert.Equal((DicomStatus.Success, (string?)null), HospitalDicomStoreRules.Answer(new(true, null)));
			var (s, c) = HospitalDicomStoreRules.Answer(new(false, new string('x', 100)));
			Assert.Equal(0x0110, s.Code);
			Assert.Equal(64, c!.Length);
			Assert.Equal(HospitalDicomStoreRules.Failed, HospitalDicomStoreRules.Answer(new(false, null)).Comment);
		}

		[Fact]
		public void A_refused_caller_is_logged_once_a_minute()
		{
			var last = new ConcurrentDictionary<string, DateTime>();
			var t = new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
			Assert.True(HospitalDicomStoreRules.ShouldLog(last, "X", "127.0.0.1:5000", t));
			Assert.False(HospitalDicomStoreRules.ShouldLog(last, "X", "127.0.0.1:5000", t.AddSeconds(30)));
			Assert.True(HospitalDicomStoreRules.ShouldLog(last, "Y", "127.0.0.1:5000", t.AddSeconds(30)));
			Assert.True(HospitalDicomStoreRules.ShouldLog(last, "X", "127.0.0.1:5000", t.AddSeconds(61)));
		}

		// ---- the port for real: a stub that files each SOP Instance UID once and refuses one accession ----

		sealed class Stub
		{
			public readonly ConcurrentDictionary<string, int> Filed = new();
			public int Calls;
			public Task<HospitalDicomStoreOutcome> File(HospitalDicomStoreDevice d, DicomFile f, CancellationToken ct)
			{
				Interlocked.Increment(ref Calls);
				Assert.Equal(Ct, d.CallingAe);
				if (f.Dataset.GetSingleValueOrDefault<string?>(DicomTag.AccessionNumber, null) == "CLOSED-1")
					return Task.FromResult(new HospitalDicomStoreOutcome(false, HospitalImagingInboundRules.NoOrder));
				Filed.TryAdd(f.Dataset.GetString(DicomTag.SOPInstanceUID), 1);   // a resend is answered as filed
				return Task.FromResult(new HospitalDicomStoreOutcome(true, null));
			}
		}

		static int FreePort() { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }

		static async Task<IDicomServer> Start(int port, Stub stub)
		{
			HospitalDicomSetup.Ensure();
			var o = HospitalDicomStoreRules.Validate(Opts(port)).Ok!;
			var server = DicomServerFactory.Create<HospitalDicomStoreScp>("127.0.0.1", port, userState: new HospitalDicomStoreState(o, stub.File, NullLogger.Instance));
			for (var i = 0; i < 50 && !server.IsListening; i++) await Task.Delay(100);
			Assert.True(server.IsListening);
			return server;
		}

		static IReadOnlyList<DicomFile> Phantom(string accession, int count)
		{
			var study = HospitalSimulatedImagingRules.Study(new HospitalSimImagingOrder(1, accession, "CT", "MRN-SIM-1", "SIMULATED^PATIENT", "CT chest"), DateTime.UtcNow, new Random(7));
			return study.Take(count).Select(s => DicomFile.Open(new MemoryStream(s.Bytes))).ToList();
		}

		static async Task<List<(ushort Code, string? Comment)>> Send(int port, string callingAe, string calledAe, IEnumerable<DicomFile> files)
		{
			var answers = new List<(ushort, string?)>();
			var client = DicomClientFactory.Create("127.0.0.1", port, false, callingAe, calledAe);
			foreach (var f in files)
			{
				var rq = new DicomCStoreRequest(f);
				rq.OnResponseReceived = (_, rs) => { lock (answers) answers.Add((rs.Status.Code, rs.Command.GetSingleValueOrDefault<string?>(DicomTag.ErrorComment, null))); };
				await client.AddRequestAsync(rq);
			}
			await client.SendAsync();
			return answers;
		}

		[Fact]
		public async Task A_device_files_its_pictures_and_a_resend_is_answered_as_filed()
		{
			var port = FreePort(); var stub = new Stub();
			using var server = await Start(port, stub);
			var files = Phantom("RAD-SIM-1", 3);
			var first = await Send(port, Ct, Own, files);
			Assert.Equal(3, first.Count);
			Assert.All(first, a => Assert.Equal((ushort)0x0000, a.Code));
			var again = await Send(port, Ct, Own, files.Take(1));
			Assert.Equal((ushort)0x0000, Assert.Single(again).Code);
			Assert.Equal(4, stub.Calls);
			Assert.Equal(3, stub.Filed.Count);   // filed once: the resend filed nothing new
		}

		[Fact]
		public async Task A_refused_picture_answers_0x0110_with_the_reason()
		{
			var port = FreePort(); var stub = new Stub();
			using var server = await Start(port, stub);
			var a = Assert.Single(await Send(port, Ct, Own, Phantom("CLOSED-1", 1)));
			Assert.Equal((ushort)0x0110, a.Code);
			Assert.Equal(HospitalImagingInboundRules.NoOrder, a.Comment);
			Assert.Empty(stub.Filed);
		}

		[Fact]
		public async Task An_unknown_device_or_a_wrong_called_AE_is_refused_before_any_picture()
		{
			var port = FreePort(); var stub = new Stub();
			using var server = await Start(port, stub);
			var unknown = await Assert.ThrowsAsync<DicomAssociationRejectedException>(() => Send(port, "CT-ROOM-9", Own, Phantom("RAD-SIM-1", 1)));
			Assert.Equal(DicomRejectReason.CallingAENotRecognized, unknown.RejectReason);
			var called = await Assert.ThrowsAsync<DicomAssociationRejectedException>(() => Send(port, Ct, "OTHER-PACS", Phantom("RAD-SIM-1", 1)));
			Assert.Equal(DicomRejectReason.CalledAENotRecognized, called.RejectReason);
			Assert.Equal(0, stub.Calls);
		}

		// ---- the model, the slice and the log agree ----

		[Fact]
		public void The_SOP_column_and_its_unique_index_match_the_slice()
		{
			var s = HospitalSliceParity.Slice("hospital_dicom_store.sql");
			var e = HospitalSliceParity.Model(HospitalRadImagesModel.Configure).FindEntityType(typeof(HospitalRadImage))!;
			var p = e.FindProperty(nameof(HospitalRadImage.DicomSopInstanceUid))!;
			Assert.Equal((64, true), (p.GetMaxLength(), p.IsNullable));
			Assert.Contains("ADD DicomSopInstanceUid nvarchar(64) NULL;", s);
			var ix = e.GetIndexes().Single(i => i.GetDatabaseName() == "UX_HospitalRadImages_Company_Sop");
			Assert.True(ix.IsUnique);
			Assert.Equal(new[] { "CompanyId", "DicomSopInstanceUid" }, ix.Properties.Select(x => x.Name));
			Assert.Equal("[DicomSopInstanceUid] IS NOT NULL", ix.GetFilter());
			Assert.Contains("CREATE UNIQUE INDEX UX_HospitalRadImages_Company_Sop ON dbo.HospitalRadImages (CompanyId, DicomSopInstanceUid) WHERE DicomSopInstanceUid IS NOT NULL", s);
			Assert.Contains("QUOTED_IDENTIFIER ON", s);
		}

		[Fact]
		public void The_DICOM_channel_is_logged_and_the_slice_allows_it()
		{
			var s = HospitalSliceParity.Slice("hospital_dicom_store.sql");
			Assert.Contains("CHECK (Channel IN (''HTTPS'',''MLLP'',''SIM'',''ASTM'',''POCT'',''DICOM''))", s);
			Assert.True(HospitalInterfaceChannel.Dicom.Length <= 5);   // Channel is nvarchar(5)
			var row = HospitalInterfaceHealthRules.LogRow(new HospitalInterface { ID = 1, CompanyId = 1 }, HospitalInterfaceChannel.Dicom, "RAD-1 1.2.3", "AA", "Picture filed", DateTime.UtcNow);
			Assert.Equal("DICOM", row.Channel);
		}

		[Fact]
		public void The_header_keeps_the_SOP_instance_uid()
		{
			var f = Phantom("RAD-SIM-1", 1)[0];
			var ms = new MemoryStream(); f.Save(ms); ms.Position = 0;
			var h = HospitalRadImageRules.ReadHeader(ms)!;
			Assert.Equal(f.Dataset.GetString(DicomTag.SOPInstanceUID), h.SopInstanceUid);
		}
	}
}
