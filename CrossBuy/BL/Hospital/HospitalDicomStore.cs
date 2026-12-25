using System.Collections.Concurrent;
using System.Text;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Hospital;
using FellowOakDicom;
using FellowOakDicom.Network;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL SQL-146 — PICTURES A SCANNER SENDS OVER DICOM (C-STORE), the second review's item 9 (device linking).
	//
	// A CT, an X-ray room or an ultrasound that took a study from the worklist (H228) sends its pictures back by DICOM
	// C-STORE. This port receives them and files each one through EXACTLY the path the HTTPS device upload uses
	// (HospitalImagingInbound.FileAsync → the radiographer's own upload → the File Manager document on the imaging order),
	// so the two channels cannot differ:
	//   · the order is found by the file's accession number and must be OPEN; the file's patient must be the order's;
	//   · the same picture sent twice (its SOP Instance UID) is filed once: the second send is answered as filed.
	//
	// WHO IS SENDING. DICOM carries no credential, so every device is configured by its calling AE title WITH ITS OWN
	// ImagingWorklist interface and key (Hospital:Dicom:Store:Devices). The key is checked against the stored hash on every
	// picture: rotating it or switching the interface off on the screen cuts that one device at once, and the picture is
	// filed AS the employee that interface acts for, with that person's imaging rights checked each time (OpenAsync also
	// binds the interface's company to the request: a device has no session). A calling AE that is not configured is
	// refused at the association, and the refusal is logged with its address (at most once a minute per AE and address).
	// No device configured ⇒ no port opens. Loopback unless Bind is set.
	//
	// SQL-165 (p114): the same port, under the same device rule, takes the machine's report of the exam itself (DICOM
	// MPPS, N-CREATE / N-SET), recorded by HospitalDicomMpps.cs.
	//
	// WHAT IS ANSWERED. Success (0x0000) when the picture is filed or was already filed; a refusal (an order not open, another
	// patient, no accession, a file that is not an image) is a processing failure (0x0110) whose Error Comment says why, so the
	// modality's own log shows the reason. Each picture is written to the interface's message log (channel DICOM).
	// ==========================================================================================
	/// fo-dicom's services, set up once for the process: the worklist port and the store port both need them, and a second
	/// Build would replace what the first port already uses.
	public static class HospitalDicomSetup
	{
		private static int _done;
		public static void Ensure() { if (Interlocked.Exchange(ref _done, 1) == 0) new DicomSetupBuilder().RegisterServices(s => s.AddFellowOakDicom()).Build(); }
	}

	public sealed class HospitalDicomStoreDevice
	{
		public string CallingAe { get; set; } = "";
		public string Interface { get; set; } = "";
		public string Key { get; set; } = "";
		/// p114 B1b: the code of the imaging room the machine stands in (HospitalRadRooms.Code). Its own report of an exam
		/// moves an order only into THIS room; a machine with no room set never moves an order (the step is still kept).
		public string? Room { get; set; }
		/// p115 B2: where the machine hears the answer to its Storage Commitment question (an N-EVENT-REPORT on a new
		/// association we open): its host (an address or a host name) and port, and its AE title there (default: CallingAe).
		/// Read from the configuration ONLY - never from the question. No host: the question is kept, never answered.
		public string? CommitHost { get; set; }
		public int? CommitPort { get; set; }
		public string? CommitAe { get; set; }
	}

	public sealed class HospitalDicomStoreOptions
	{
		public int Port { get; set; }
		public string Bind { get; set; } = "127.0.0.1";
		public string AeTitle { get; set; } = "CROSSBUSINESS";
		public List<HospitalDicomStoreDevice> Devices { get; set; } = new();
	}

	/// What filing one picture came to: Ok (filed now or before), or the reason it was refused (an English sentence).
	public sealed record HospitalDicomStoreOutcome(bool Ok, string? Error);

	public static class HospitalDicomStoreRules
	{
		public const string NotOpen = "The device's interface is not open (wrong key, switched off, or not ImagingWorklist)";
		public const string Failed = "The picture could not be filed";

		public static (HospitalDicomStoreOptions? Ok, string? Skipped) Read(IConfiguration? config)
		{
			var s = config?.GetSection("Hospital:Dicom:Store");
			if (s == null || !s.Exists()) return (null, null);
			var o = new HospitalDicomStoreOptions();
			s.Bind(o);
			return Validate(o);
		}

		public static (HospitalDicomStoreOptions? Ok, string? Skipped) Validate(HospitalDicomStoreOptions o)
		{
			if (o.Port is < 1 or > 65535) return (null, $"port {o.Port}: not a port");
			if (!System.Net.IPAddress.TryParse(o.Bind, out _)) return (null, $"port {o.Port}: bind '{o.Bind}' is not an address");
			var ae = (o.AeTitle ?? "").Trim();
			if (!IsAe(ae)) return (null, $"port {o.Port}: AE title '{o.AeTitle}' is not 1-16 characters");
			o.AeTitle = ae;
			// fail closed: a store port with no device would take pictures from anyone, so it does not open
			if (o.Devices.Count == 0) return (null, $"port {o.Port}: no device is configured");
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var d in o.Devices)
			{
				d.CallingAe = (d.CallingAe ?? "").Trim();
				if (!IsAe(d.CallingAe)) return (null, $"port {o.Port}: a device's AE title '{d.CallingAe}' is not 1-16 characters");
				if (string.IsNullOrWhiteSpace(d.Interface) || string.IsNullOrWhiteSpace(d.Key)) return (null, $"port {o.Port}: device {d.CallingAe} has no interface or key");
				if (!seen.Add(d.CallingAe)) return (null, $"port {o.Port}: device {d.CallingAe} is configured twice");
				d.Room = string.IsNullOrWhiteSpace(d.Room) ? null : d.Room.Trim();
				if (d.Room is { Length: > 20 }) return (null, $"port {o.Port}: device {d.CallingAe}'s room code is longer than 20 characters");
				// p115 B2: the address the answer to a Storage Commitment question goes to
				d.CommitHost = string.IsNullOrWhiteSpace(d.CommitHost) ? null : d.CommitHost.Trim();
				d.CommitAe = string.IsNullOrWhiteSpace(d.CommitAe) ? null : d.CommitAe.Trim();
				if (d.CommitHost != null)
				{
					if (Uri.CheckHostName(d.CommitHost) is UriHostNameType.Unknown or UriHostNameType.Basic) return (null, $"port {o.Port}: device {d.CallingAe}'s commit host '{d.CommitHost}' is not an address or a host name");
					if (d.CommitPort is not (>= 1 and <= 65535)) return (null, $"port {o.Port}: device {d.CallingAe}'s commit port is not a port");
				}
				else if (d.CommitPort != null) return (null, $"port {o.Port}: device {d.CallingAe} has a commit port but no commit host");
				if (d.CommitAe != null && !IsAe(d.CommitAe)) return (null, $"port {o.Port}: device {d.CallingAe}'s commit AE title '{d.CommitAe}' is not 1-16 characters");
			}
			return (o, null);
		}

		static bool IsAe(string ae) => ae.Length is >= 1 and <= 16 && ae.All(c => c >= 0x20 && c < 0x7F && c != '\\');

		/// The configured device this calling AE title is, or null (refused).
		public static HospitalDicomStoreDevice? Device(HospitalDicomStoreOptions o, string? callingAe) =>
			o.Devices.FirstOrDefault(d => string.Equals(d.CallingAe, (callingAe ?? "").Trim(), StringComparison.OrdinalIgnoreCase));

		/// Pictures (a storage SOP class), p114 the machine's report of the exam (Modality Performed Procedure Step) and,
		/// p115, its question whether its pictures are kept (Storage Commitment Push Model); the verification echo is answered.
		public static bool Accepts(DicomUID abstractSyntax) =>
			abstractSyntax == DicomUID.Verification || abstractSyntax == DicomUID.ModalityPerformedProcedureStep
			|| abstractSyntax == DicomUID.StorageCommitmentPushModel
			|| abstractSyntax.StorageCategory != DicomStorageCategory.None;

		/// The C-STORE status for a filing outcome, and the Error Comment (a DICOM LO: at most 64 characters).
		public static (DicomStatus Status, string? Comment) Answer(HospitalDicomStoreOutcome r) =>
			r.Ok ? (DicomStatus.Success, null) : (DicomStatus.ProcessingFailure, Clip(r.Error ?? Failed, 64));

		/// The interface log's message id for one picture: its accession and SOP Instance UID, cut to the column (60).
		public static string Control(DicomDataset ds)
		{
			var acc = ds.GetSingleValueOrDefault<string?>(DicomTag.AccessionNumber, null)?.Trim();
			var sop = ds.GetSingleValueOrDefault<string?>(DicomTag.SOPInstanceUID, null)?.Trim() ?? "";
			return Clip(string.IsNullOrEmpty(acc) ? sop : acc + " " + sop, 60);
		}

		/// A refused association is logged at most once a minute for one calling AE and address, so a misconfigured
		/// modality retrying in a loop cannot flood the log.
		public static bool ShouldLog(ConcurrentDictionary<string, DateTime> last, string callingAe, string address, DateTime nowUtc)
		{
			var k = callingAe + "|" + address;
			if (last.TryGetValue(k, out var t) && nowUtc - t < TimeSpan.FromMinutes(1)) return false;
			last[k] = nowUtc;
			if (last.Count > 1000) foreach (var old in last.Where(x => nowUtc - x.Value >= TimeSpan.FromMinutes(1)).Select(x => x.Key).ToList()) last.TryRemove(old, out _);
			return true;
		}

		static string Clip(string s, int n) => s.Length > n ? s[..n] : s;
	}

	/// What every association shares: the port's options, how a picture is filed for a device (the application's path in
	/// production; a stub in a test), and the log.
	/// p114: Mpps records a step (create = N-CREATE, else N-SET; the step's SOP Instance UID; the message's data set);
	/// null: an MPPS message is refused.
	/// p115: Commit records a machine's Storage Commitment question (the N-ACTION's data set); null: it is refused.
	public sealed record HospitalDicomStoreState(HospitalDicomStoreOptions Options,
		Func<HospitalDicomStoreDevice, DicomFile, CancellationToken, Task<HospitalDicomStoreOutcome>> File, ILogger Log,
		Func<HospitalDicomStoreDevice, bool, string, DicomDataset?, CancellationToken, Task<HospitalMppsOutcome>>? Mpps = null,
		Func<HospitalDicomStoreDevice, DicomDataset?, CancellationToken, Task<HospitalMppsOutcome>>? Commit = null)
	{
		internal ConcurrentDictionary<string, DateTime> Refusals { get; } = new();
	}

	/// One association with a device.
	public sealed class HospitalDicomStoreScp : DicomService, IDicomServiceProvider, IDicomCStoreProvider, IDicomCEchoProvider, IDicomNServiceProvider
	{
		private static readonly DicomTransferSyntax[] Syntaxes =
		{
			DicomTransferSyntax.ExplicitVRLittleEndian, DicomTransferSyntax.ImplicitVRLittleEndian,
			DicomTransferSyntax.JPEGProcess1, DicomTransferSyntax.JPEGProcess14SV1, DicomTransferSyntax.JPEGLSLossless,
			DicomTransferSyntax.JPEG2000Lossless, DicomTransferSyntax.JPEG2000Lossy, DicomTransferSyntax.RLELossless,
		};
		private HospitalDicomStoreDevice? _device;

		public HospitalDicomStoreScp(INetworkStream stream, Encoding fallbackEncoding, ILogger log, DicomServiceDependencies dependencies)
			: base(stream, fallbackEncoding, log, dependencies) { }

		private HospitalDicomStoreState State => (HospitalDicomStoreState)UserState;

		public Task OnReceiveAssociationRequestAsync(DicomAssociation association)
		{
			var o = State.Options;
			var address = association.RemoteHost + ":" + association.RemotePort;
			if (!string.Equals(association.CalledAE?.Trim(), o.AeTitle, StringComparison.OrdinalIgnoreCase))
			{
				if (HospitalDicomStoreRules.ShouldLog(State.Refusals, "called:" + association.CalledAE, address, DateTime.UtcNow))
					State.Log.LogWarning("Hospital DICOM store: {Ae} at {Address} called AE {Called}, not this port's {Own}; refused.", association.CallingAE, address, association.CalledAE, o.AeTitle);
				return SendAssociationRejectAsync(DicomRejectResult.Permanent, DicomRejectSource.ServiceUser, DicomRejectReason.CalledAENotRecognized);
			}
			_device = HospitalDicomStoreRules.Device(o, association.CallingAE);
			if (_device == null)
			{
				if (HospitalDicomStoreRules.ShouldLog(State.Refusals, association.CallingAE ?? "", address, DateTime.UtcNow))
					State.Log.LogWarning("Hospital DICOM store: calling AE {Ae} at {Address} is not a configured device; refused.", association.CallingAE, address);
				return SendAssociationRejectAsync(DicomRejectResult.Permanent, DicomRejectSource.ServiceUser, DicomRejectReason.CallingAENotRecognized);
			}
			foreach (var pc in association.PresentationContexts)
			{
				if (HospitalDicomStoreRules.Accepts(pc.AbstractSyntax)) pc.AcceptTransferSyntaxes(Syntaxes);
				else pc.SetResult(DicomPresentationContextResult.RejectAbstractSyntaxNotSupported);
			}
			return SendAssociationAcceptAsync(association);
		}

		public Task OnReceiveAssociationReleaseRequestAsync() => SendAssociationReleaseResponseAsync();
		public void OnReceiveAbort(DicomAbortSource source, DicomAbortReason reason) { }
		public void OnConnectionClosed(Exception exception) { }
		public Task<DicomCEchoResponse> OnCEchoRequestAsync(DicomCEchoRequest request) => Task.FromResult(new DicomCEchoResponse(request, DicomStatus.Success));

		public async Task<DicomCStoreResponse> OnCStoreRequestAsync(DicomCStoreRequest request)
		{
			HospitalDicomStoreOutcome r;
			try { r = _device == null ? new(false, HospitalDicomStoreRules.NotOpen) : await State.File(_device, request.File ?? new DicomFile(request.Dataset), CancellationToken.None); }
			catch (Exception ex)
			{
				State.Log.LogError(ex, "Hospital DICOM store: a picture from {Ae} could not be filed.", _device?.CallingAe);
				r = new(false, HospitalDicomStoreRules.Failed);
			}
			var (status, comment) = HospitalDicomStoreRules.Answer(r);
			var response = new DicomCStoreResponse(request, status);
			if (comment != null) response.Command.AddOrUpdate(DicomTag.ErrorComment, comment);
			return response;
		}

		// ---- p114: the machine's report of the exam (MPPS) ----

		public async Task<DicomNCreateResponse> OnNCreateRequestAsync(DicomNCreateRequest request)
		{
			// the machine may leave the step's UID to the receiver (PS3.4 F.7.2.1): then one is made and returned
			var sop = request.SOPInstanceUID?.UID;
			bool made = string.IsNullOrWhiteSpace(sop);
			if (made) sop = DicomUIDGenerator.GenerateDerivedFromUUID().UID;
			var r = await Mpps(true, sop!, request.SOPClassUID, request.Dataset);
			var response = new DicomNCreateResponse(request, r.Status);
			if (made && r.Ok) response.Command.AddOrUpdate(DicomTag.AffectedSOPInstanceUID, sop!);
			if (r.Error != null) response.Command.AddOrUpdate(DicomTag.ErrorComment, HospitalDicomMppsRules.Clip(r.Error, 64)!);
			return response;
		}

		public async Task<DicomNSetResponse> OnNSetRequestAsync(DicomNSetRequest request)
		{
			var sop = request.SOPInstanceUID?.UID;
			var r = string.IsNullOrWhiteSpace(sop) ? new HospitalMppsOutcome(DicomStatus.NoSuchObjectInstance, HospitalDicomMppsRules.Unknown)
				: await Mpps(false, sop, request.SOPClassUID, request.Dataset);
			var response = new DicomNSetResponse(request, r.Status);
			if (r.Error != null) response.Command.AddOrUpdate(DicomTag.ErrorComment, HospitalDicomMppsRules.Clip(r.Error, 64)!);
			return response;
		}

		private async Task<HospitalMppsOutcome> Mpps(bool create, string sop, DicomUID? sopClass, DicomDataset? ds)
		{
			if (sopClass != DicomUID.ModalityPerformedProcedureStep) return new(DicomStatus.NoSuchSOPClass, null);
			if (_device == null || State.Mpps == null) return new(DicomStatus.ProcessingFailure, HospitalDicomMppsRules.NotOpen);
			try { return await State.Mpps(_device, create, sop, ds, CancellationToken.None); }
			catch (Exception ex)
			{
				State.Log.LogError(ex, "Hospital DICOM store: an exam step from {Ae} could not be recorded.", _device.CallingAe);
				return new(DicomStatus.ProcessingFailure, HospitalDicomMppsRules.Failed);
			}
		}

		// ---- p115: the machine asks whether its pictures are kept (Storage Commitment Push Model) ----

		public async Task<DicomNActionResponse> OnNActionRequestAsync(DicomNActionRequest request)
		{
			HospitalMppsOutcome r;
			if (request.SOPClassUID != DicomUID.StorageCommitmentPushModel) r = new(DicomStatus.NoSuchSOPClass, null);
			else if (HospitalDicomCommitRules.Asked(request.SOPInstanceUID?.UID, request.ActionTypeID) is { } wrong) r = wrong;
			else if (_device == null || State.Commit == null) r = new(DicomStatus.ProcessingFailure, HospitalDicomCommitRules.NotOpen);
			else
			{
				try { r = await State.Commit(_device, request.Dataset, CancellationToken.None); }
				catch (Exception ex)
				{
					State.Log.LogError(ex, "Hospital DICOM store: a storage commitment question from {Ae} could not be recorded.", _device.CallingAe);
					r = new(DicomStatus.ProcessingFailure, HospitalDicomCommitRules.Failed);
				}
			}
			var response = new DicomNActionResponse(request, r.Status);
			if (r.Error != null) response.Command.AddOrUpdate(DicomTag.ErrorComment, HospitalDicomMppsRules.Clip(r.Error, 64)!);
			return response;
		}

		public Task<DicomNDeleteResponse> OnNDeleteRequestAsync(DicomNDeleteRequest request) => Task.FromResult(new DicomNDeleteResponse(request, DicomStatus.NoSuchSOPClass));
		public Task<DicomNEventReportResponse> OnNEventReportRequestAsync(DicomNEventReportRequest request) => Task.FromResult(new DicomNEventReportResponse(request, DicomStatus.NoSuchSOPClass));
		public Task<DicomNGetResponse> OnNGetRequestAsync(DicomNGetRequest request) => Task.FromResult(new DicomNGetResponse(request, DicomStatus.NoSuchSOPClass));

		public Task OnCStoreRequestExceptionAsync(string tempFileName, Exception e)
		{
			State.Log.LogWarning(e, "Hospital DICOM store: a picture from {Ae} could not be received.", _device?.CallingAe);
			return Task.CompletedTask;
		}
	}

	/// How a picture is filed in the application: the device's own interface and key opened (and its company bound) for
	/// every picture, then the HTTPS upload's own path; each picture written to the interface's message log.
	public static class HospitalDicomStoreFiling
	{
		public static Func<HospitalDicomStoreDevice, DicomFile, CancellationToken, Task<HospitalDicomStoreOutcome>> For(IServiceScopeFactory scopes) =>
			async (device, file, ct) =>
			{
				using var scope = scopes.CreateScope();
				var sp = scope.ServiceProvider;
				var (open, why) = await HospitalInterfaceInbound.OpenWhyAsync(sp, device.Interface, device.Key, new[] { HospitalInterfaceKind.ImagingWorklist }, ct);
				if (open == null) return new(false, why ?? HospitalDicomStoreRules.NotOpen);
				// p117: the machine's radiation dose report fills the order's dose; it is not a picture
				if (string.Equals(file.Dataset.GetSingleValueOrDefault<string?>(DicomTag.SOPClassUID, null)?.Trim(), HospitalDicomDoseRules.SopClass, StringComparison.Ordinal))
					return await HospitalRadDoseIntake.FileAsync(sp, open.Value.I, open.Value.Ctx, device.CallingAe, file, ct);
				// p118: an ultrasound machine's OB-GYN report fills the order's measurements; any other structured report is filed
				// as it always was
				if (HospitalDicomMeasureRules.IsOb(file.Dataset))
					return await HospitalRadMeasureIntake.FileAsync(sp, open.Value.I, open.Value.Ctx, device.CallingAe, file, ct);
				var buffer = new MemoryStream();
				await file.SaveAsync(buffer);
				buffer.Position = 0;
				var sop = file.Dataset.GetSingleValueOrDefault<string?>(DicomTag.SOPInstanceUID, null)?.Trim();
				var (ok, _, image, error) = await HospitalImagingInbound.FileAsync(sp, open.Value.Ctx, null, (sop ?? "image") + ".dcm", buffer, DateTime.UtcNow, ct, mayFilePrior: true);
				await HospitalInterfaceInbound.LoggedAsync(sp, open.Value.I, HospitalInterfaceChannel.Dicom, HospitalDicomStoreRules.Control(file.Dataset),
					ok ? "AA" : "AR", ok ? "Picture filed" + (image is int id ? " (" + id + ")" : "") : error, ct);
				return new(ok, ok ? null : error);
			};
	}

	public sealed class HospitalDicomStoreService : BackgroundService
	{
		private readonly IServiceScopeFactory _scopes;
		private readonly IWorkerGate _gate;
		private readonly CertificationRuntimeState _certification;
		private readonly IConfiguration? _config;
		private readonly ILogger<HospitalDicomStoreService> _log;

		public HospitalDicomStoreService(IServiceScopeFactory scopes, IWorkerGate gate, CertificationRuntimeState certification, ILogger<HospitalDicomStoreService> log, IConfiguration? config = null)
		{ _scopes = scopes; _gate = gate; _certification = certification; _log = log; _config = config; }

		protected override async Task ExecuteAsync(CancellationToken stop)
		{
			var (o, skipped) = HospitalDicomStoreRules.Read(_config);
			if (skipped != null) _log.LogWarning("Hospital DICOM store skipped — {Reason}.", skipped);
			if (o == null) { _log.LogInformation("Hospital DICOM store: not configured (Hospital:Dicom:Store); no port is open."); return; }
			if (_certification.BackgroundWritersSuppressed) { _log.LogInformation("Hospital DICOM store is suppressed: this host is a certification runtime."); return; }
			if (!await _gate.WaitUntilAllowedAsync(nameof(HospitalDicomStoreService), stop)) return;
			HospitalDicomSetup.Ensure();
			IDicomServer? server = null;
			try
			{
				server = DicomServerFactory.Create<HospitalDicomStoreScp>(o.Bind, o.Port, userState: new HospitalDicomStoreState(o, HospitalDicomStoreFiling.For(_scopes), _log, HospitalDicomMppsFiling.For(_scopes), HospitalDicomCommitFiling.For(_scopes)));
				_log.LogInformation("Hospital DICOM store: AE {Ae} listening on {Bind}:{Port} for {Count} device(s).", o.AeTitle, o.Bind, o.Port, o.Devices.Count);
				await Task.Delay(Timeout.Infinite, stop);
			}
			catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
			catch (Exception ex) { _log.LogError(ex, "Hospital DICOM store: port {Port} on {Bind} could not be opened.", o.Port, o.Bind); }
			finally { server?.Dispose(); }
		}
	}
}
