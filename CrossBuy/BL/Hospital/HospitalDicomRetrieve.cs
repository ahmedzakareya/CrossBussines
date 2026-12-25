using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using FellowOakDicom;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// p103 — an earlier study brought from the hospital's image archive (step B of p102). The order's card asks for one
	// of the studies the archive listed; the server asks the archive again and takes only a study it really holds for
	// this patient's record number (never what the page sent about it). A hosted worker then sends the archive a C-MOVE
	// naming the hospital's own DICOM store port as the destination, and the store port (SQL-146) files each picture
	// whose study is being brought - and whose patient is that study's patient - as an earlier study of the patient.
	// ==========================================================================================
	public static class HospitalDicomRetrieveRules
	{
		public const int DefaultMinutes = 10, MaxMinutes = 60;
		public const string NoStore = "The hospital's DICOM store port is not set, so the archive has nowhere to send the pictures";
		public const string NotHeld = "The image archive does not hold this study for this patient";
		public const string Locked = "A signed report's images are locked";   // the upload's own sentence (already translated)
		public const string ArchiveFailed = "The image archive could not send the study";
		public const string Stalled = "The archive did not finish sending the study within {0} minutes";
		public const string NoPatient = "This picture names no patient";
		/// p109: the card's line while a try is waiting: the ward time, the next try's number, the number of tries in all.
		public const string Retrying = "The image archive could not be reached; it will be tried again at {0} (try {1} of {2})";

		/// p109: Hospital:Dicom:Query:RetryMinutes - the minutes before each try again, comma separated ("1,5,15" when
		/// unset; "0" or "none": no try again). Each 1-1440, at most 10 of them; anything else reads as the default.
		public static readonly string RetryKey = HospitalDicomQueryRules.Section + ":RetryMinutes";
		public static readonly IReadOnlyList<int> DefaultRetry = new[] { 1, 5, 15 };
		public const int MaxRetries = 10, MaxRetryMinutes = 1440;

		public static IReadOnlyList<int> RetrySchedule(string? configured)
		{
			var t = (configured ?? "").Trim();
			if (t.Length == 0) return DefaultRetry;
			if (t == "0" || t.Equals("none", StringComparison.OrdinalIgnoreCase)) return Array.Empty<int>();
			var parts = t.Split(',', StringSplitOptions.TrimEntries);
			var list = new List<int>();
			foreach (var p in parts)
			{
				if (!int.TryParse(p, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var m) || m < 1 || m > MaxRetryMinutes) return DefaultRetry;
				list.Add(m);
			}
			return list.Count > MaxRetries ? DefaultRetry : list;
		}

		/// Only an archive that could not be reached is tried again: a refusal, a study it does not hold or a picture it
		/// could not send is an answer, and trying again would not change it.
		public static bool TriedAgain(string? error) => error == HospitalDicomQueryRules.Unreachable;

		/// What a run's outcome becomes: a study the archive could not be reached for waits for its next try while tries
		/// are left (Requested, the try counted, when it is due); otherwise the outcome stands and no try waits.
		public static (string Status, byte Attempts, DateTime? NextTryAt) AfterRun(string status, string? error, byte attempts, IReadOnlyList<int> schedule, DateTime nowUtc) =>
			status == HospitalRadPriorStatus.Failed && TriedAgain(error) && attempts < schedule.Count
				? (HospitalRadPriorStatus.Requested, (byte)(attempts + 1), nowUtc.AddMinutes(schedule[attempts]))
				: (status, attempts, null);

		/// How long one study may take, in minutes (1-60, else 10).
		public static int Minutes(int? configured) => configured is >= 1 and <= MaxMinutes ? configured.Value : DefaultMinutes;

		/// The repeat window in days: the hospital's setting (1-365), else the configured one (itself 30 when unset).
		public static int RepeatDays(int? setting, int configured) => setting is >= 1 and <= 365 ? setting.Value
			: configured is >= 1 and <= 365 ? configured : HospitalDicomQueryRules.DefaultRepeatDays;

		/// The C-MOVE: the whole study, to the hospital's store port.
		public static DicomCMoveRequest Request(string destinationAe, string studyUid) => new(destinationAe, studyUid.Trim());

		/// A study may be asked for from an order that is still open, by whoever may attach its pictures.
		public static string? RequestRefusal(string orderStatus, bool storeSet) =>
			orderStatus == HospitalRadStatus.Signed ? Locked : !storeSet ? NoStore : null;

		/// What the archive's last C-MOVE answer means: Done when it says success (failures are counted, not hidden);
		/// Failed with the reason otherwise.
		public static (string Status, string? Error) Outcome(DicomStatus? final, int completed, int failed)
		{
			if (final != null && final.State == DicomState.Success) return (HospitalRadPriorStatus.Done, null);
			if (final != null && final.State == DicomState.Warning && completed > 0) return (HospitalRadPriorStatus.Done, null);
			return (HospitalRadPriorStatus.Failed, ArchiveFailed);
		}

		/// A study still "Retrieving" past its time and a minute's grace never finished (a restart, a lost answer).
		public static bool Stale(DateTime? startedAt, DateTime nowUtc, int minutes) =>
			startedAt is DateTime s && s < nowUtc.AddMinutes(-minutes - 1);

		/// Why a picture is not filed on the earlier study of the patient with this record number, or null. Strict: a
		/// picture that names no patient is not taken as anyone's.
		public static string? FilingRefusal(string studyMrn, string? filePatient) =>
			filePatient == null ? NoPatient
				: !string.Equals(filePatient.Trim(), studyMrn, StringComparison.OrdinalIgnoreCase) ? HospitalImagingInboundRules.OtherPatient : null;

		/// The archive's counts on one C-MOVE answer (absent counts read as null).
		public static (int? Remaining, int? Completed, int? Failed, int? Warning) Counts(DicomDataset command)
		{
			int? N(DicomTag t) => command.Contains(t) ? command.GetSingleValueOrDefault<ushort>(t, 0) : null;
			return (N(DicomTag.NumberOfRemainingSuboperations), N(DicomTag.NumberOfCompletedSuboperations), N(DicomTag.NumberOfFailedSuboperations), N(DicomTag.NumberOfWarningSuboperations));
		}
	}

	/// p103 B2: a brought study and its pictures (id, file name, type).
	public sealed record HospitalBroughtStudy(HospitalRadPriorStudy Study, IReadOnlyList<(int Id, string FileName, string ContentType)> Pictures);

	/// What one C-MOVE came to.
	public sealed record HospitalRetrieveRun(DicomStatus? Final, int Completed, int Failed, int? Expected, string? Error);

	/// Sending the archive the C-MOVE. Fully asynchronous, cut off at the study's time whatever the archive does.
	public static class HospitalDicomRetrieveClient
	{
		public static async Task<HospitalRetrieveRun> MoveAsync(HospitalDicomQueryOptions o, string destinationAe, string studyUid, TimeSpan cap, CancellationToken ct)
		{
			HospitalDicomSetup.Ensure();
			DicomStatus? final = null; int completed = 0, failed = 0; int? expected = null;
			var request = HospitalDicomRetrieveRules.Request(destinationAe, studyUid);
			request.OnResponseReceived = (_, r) =>
			{
				var (rem, done, bad, _) = HospitalDicomRetrieveRules.Counts(r.Command);
				if (done is int d) completed = d;
				if (bad is int f) failed = f;
				if (rem is int left && done is int c && bad is int b) expected = Math.Max(expected ?? 0, left + c + b);
				if (r.Status.State != DicomState.Pending) final = r.Status;
			};
			using var cut = CancellationTokenSource.CreateLinkedTokenSource(ct);
			cut.CancelAfter(cap);
			try
			{
				var client = DicomClientFactory.Create(o.Host, o.Port, false, o.CallingAe, o.CalledAe);
				client.ClientOptions.AssociationRequestTimeoutInMs = o.TimeoutSec * 1000;
				client.ClientOptions.AssociationLingerTimeoutInMs = 0;
				client.ServiceOptions.RequestTimeout = cap;
				await client.AddRequestAsync(request);
				var send = client.SendAsync(cut.Token, DicomClientCancellationMode.ImmediatelyAbortAssociation);
				var done = await Task.WhenAny(send, Task.Delay(cap + TimeSpan.FromSeconds(5), ct));
				if (done != send) { _ = send.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); ct.ThrowIfCancellationRequested(); return new(null, completed, failed, expected, HospitalDicomRetrieveRules.Stalled); }
				await send;
			}
			catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(null, completed, failed, expected, HospitalDicomRetrieveRules.Stalled); }
			catch (DicomAssociationRejectedException) { return new(null, completed, failed, expected, HospitalDicomQueryRules.Refused); }
			catch (Exception ex) when (ex is not OperationCanceledException) { return new(null, completed, failed, expected, HospitalDicomQueryRules.Unreachable); }
			return new(final, completed, failed, expected, final == null ? HospitalDicomRetrieveRules.Stalled : null);
		}
	}

	/// Asking for an earlier study, from the order's card.
	public sealed class HospitalRadPriorService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		public HospitalRadPriorService(CrossDbContext db, IHospitalAccessService access) { _db = db; _access = access; }

		/// The study is asked for: refused on a signed order, without imaging rights, without a store port, or when the
		/// archive (asked again now) does not hold it for this patient. A study already asked for is answered with its row;
		/// one that failed is asked for again.
		public async Task<HospitalResult> RequestAsync(BusinessContext ctx, int orderId, string? studyUid, HospitalDicomQueryOptions? archive, string? storeAe, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Rad, null, ct) && !await _access.CanAsync(ctx, HospitalActions.RadReport, null, ct)) return HospitalResult.Fail("forbidden");
			var o = await (from r in _db.HospitalRadOrders.AsNoTracking()
						   join p in _db.HospitalPatients.AsNoTracking() on r.PatientId equals p.ID
						   where r.ID == orderId && r.CompanyId == ctx.CompanyId && p.CompanyId == ctx.CompanyId
						   select new { r.ID, r.Status, r.PatientId, p.Mrn }).FirstOrDefaultAsync(ct);
			if (o == null) return HospitalResult.Fail("not_found");
			if (archive == null) return HospitalResult.Fail(HospitalDicomQueryRules.NotConfigured);
			if (HospitalDicomRetrieveRules.RequestRefusal(o.Status, !string.IsNullOrWhiteSpace(storeAe)) is string why) return HospitalResult.Fail(why);
			var uid = (studyUid ?? "").Trim();
			// p108: the record number goes to the archive again, and a study may follow: a line in the access log first
			await HospitalAccessTrail.ReadAsync(_db, ctx.CompanyId, employeeId, HospitalAccessArea.PacsBring, o.PatientId, nowUtc, ct);
			// the archive is asked again: only a study it holds for this record number is brought, never the page's word
			var held = await HospitalDicomQueryClient.FindAsync(archive, o.Mrn, ct);
			if (!held.Ok) return HospitalResult.Fail(held.Error!, held.Args);
			var s = held.Studies.FirstOrDefault(x => x.StudyUid == uid);
			if (uid.Length == 0 || s == null) return HospitalResult.Fail(HospitalDicomRetrieveRules.NotHeld);
			var row = await _db.Set<HospitalRadPriorStudy>().FirstOrDefaultAsync(x => x.CompanyId == ctx.CompanyId && x.StudyUid == uid, ct);
			if (row != null)
			{
				if (row.PatientId != o.PatientId) return HospitalResult.Fail(HospitalDicomRetrieveRules.NotHeld);
				if (row.Status != HospitalRadPriorStatus.Failed) return HospitalResult.Success(row.ID);
				row.Status = HospitalRadPriorStatus.Requested; row.Error = null; row.StartedAt = null; row.FinishedAt = null; row.FailedCount = 0;
				row.Attempts = 0; row.NextTryAt = null;   // p109: asked again by a person: the tries start over
				row.RequestedAt = nowUtc; row.RequestedByEmployeeId = employeeId; row.RadOrderId = o.ID;
			}
			else
			{
				row = new HospitalRadPriorStudy
				{
					CompanyId = ctx.CompanyId, PatientId = o.PatientId, RadOrderId = o.ID, StudyUid = uid, Accession = Clip(s.Accession, 64), StudyDate = s.Date,
					Modalities = Clip(string.Join(",", s.Modalities), 64), Description = Clip(s.Description, 200), Expected = s.Images,
					Status = HospitalRadPriorStatus.Requested, RequestedAt = nowUtc, RequestedByEmployeeId = employeeId,
				};
				_db.Add(row);
			}
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
			{
				// asked twice at the same moment: the first one stands
				_db.ChangeTracker.Clear();
				var won = await _db.Set<HospitalRadPriorStudy>().AsNoTracking().FirstOrDefaultAsync(x => x.CompanyId == ctx.CompanyId && x.StudyUid == uid, ct);
				if (won == null) throw;   // CA2200: the original stack kept
				return HospitalResult.Success(won.ID);
			}
			return HospitalResult.Success(row.ID);
		}

		/// p103 B2: the patient's studies brought (or being brought), each with its pictures in their order.
		public async Task<IReadOnlyList<HospitalBroughtStudy>> OfPatientAsync(BusinessContext ctx, int patientId, CancellationToken ct = default)
		{
			try
			{
				int co = ctx.CompanyId;
				var rows = await _db.Set<HospitalRadPriorStudy>().AsNoTracking().Where(x => x.CompanyId == co && x.PatientId == patientId).ToListAsync(ct);
				if (rows.Count == 0) return Array.Empty<HospitalBroughtStudy>();
				var ids = rows.Select(r => r.ID).ToList();
				var pics = await _db.Set<HospitalRadImage>().AsNoTracking().Where(i => i.CompanyId == co && i.PriorStudyId != null && ids.Contains(i.PriorStudyId.Value))
					.OrderBy(i => i.DicomSeries).ThenBy(i => i.DicomInstance).ThenBy(i => i.ID)
					.Select(i => new { i.ID, i.PriorStudyId, i.FileName, i.ContentType }).ToListAsync(ct);
				return rows.Select(r => new HospitalBroughtStudy(r, pics.Where(p => p.PriorStudyId == r.ID).Select(p => (p.ID, p.FileName, p.ContentType)).ToList())).ToList();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return Array.Empty<HospitalBroughtStudy>(); }   // the slice is not applied here
		}

		private static string? Clip(string? s, int n) => string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(n, s.Trim().Length)];
	}

	/// The worker: every 10 seconds, for every company, the studies still "Retrieving" past their time are failed, then
	/// the oldest asked-for study is brought (one at a time). Nothing runs while the archive or the store port is not set.
	public sealed class HospitalDicomRetrieveService : BackgroundService
	{
		private readonly IServiceScopeFactory _scopes;
		private readonly IWorkerGate _gate;
		private readonly CertificationRuntimeState _certification;
		private readonly IConfiguration? _config;
		private readonly ILogger<HospitalDicomRetrieveService> _log;

		public HospitalDicomRetrieveService(IServiceScopeFactory scopes, IWorkerGate gate, CertificationRuntimeState certification, ILogger<HospitalDicomRetrieveService> log, IConfiguration? config = null)
		{ _scopes = scopes; _gate = gate; _certification = certification; _log = log; _config = config; }

		protected override async Task ExecuteAsync(CancellationToken stop)
		{
			if (_certification.BackgroundWritersSuppressed) { _log.LogInformation("Hospital DICOM retrieve is suppressed: this host is a certification runtime."); return; }
			try { await Task.Delay(TimeSpan.FromSeconds(30), stop); } catch (TaskCanceledException) { return; }
			if (!await _gate.WaitUntilAllowedAsync(nameof(HospitalDicomRetrieveService), stop)) return;
			using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
			bool told = false;
			do
			{
				if (!await _gate.IsStillAllowedAsync(nameof(HospitalDicomRetrieveService), stop))
				{
					if (!await _gate.WaitUntilAllowedAsync(nameof(HospitalDicomRetrieveService), stop)) return;
				}
				// the configuration is read each cycle: setting the archive needs no restart
				var (archive, _) = HospitalDicomQueryRules.Read(_config);
				var store = HospitalDicomStoreRules.Read(_config).Ok;
				if (archive == null || store == null)
				{
					if (!told) { _log.LogInformation("Hospital DICOM retrieve: the archive (Hospital:Dicom:Query) or the store port (Hospital:Dicom:Store) is not set; nothing is brought."); told = true; }
					continue;
				}
				told = false;
				int minutes = HospitalDicomRetrieveRules.Minutes(_config?.GetValue<int?>(HospitalDicomQueryRules.Section + ":RetrieveMinutes"));
				var retry = HospitalDicomRetrieveRules.RetrySchedule(_config?[HospitalDicomRetrieveRules.RetryKey]);
				try
				{
					using var root = _scopes.CreateScope();
					await WorkerCompanyRunner.ForEachCompanyAsync(root.ServiceProvider.GetRequiredService<IWorkerCompanyScope>(), _log, nameof(HospitalDicomRetrieveService),
						async companyId => await RunCompanyAsync(companyId, archive, store.AeTitle, minutes, retry, stop), stop);
				}
				catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
				catch (Exception ex) { _log.LogError(ex, "Hospital DICOM retrieve: the run failed."); }
			}
			while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false));
		}

		private async Task RunCompanyAsync(int companyId, HospitalDicomQueryOptions archive, string storeAe, int minutes, IReadOnlyList<int> retry, CancellationToken stop)
		{
			using var scope = WorkerScope.ForCompany(_scopes, companyId);
			var db = scope.ServiceProvider.GetRequiredService<CrossDbContext>();
			var studies = db.Set<HospitalRadPriorStudy>().Where(x => x.CompanyId == companyId);
			DateTime now = DateTime.UtcNow;
			List<HospitalRadPriorStudy> busy;
			try { busy = await studies.Where(x => x.Status == HospitalRadPriorStatus.Retrieving).OrderBy(x => x.ID).Take(20).ToListAsync(stop); }   // bounded: one runs at a time
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208) { return; }   // the slice is not applied here: nothing to bring
			foreach (var s in busy.Where(s => HospitalDicomRetrieveRules.Stale(s.StartedAt, now, minutes)))
			{
				s.Status = HospitalRadPriorStatus.Failed; s.Error = HospitalDicomRetrieveRules.Stalled; s.FinishedAt = now;   // the key: shown translated, with the minutes
				_log.LogWarning("Hospital DICOM retrieve: company {CompanyId} study {Id} did not finish in {Minutes} min; failed.", companyId, s.ID, minutes);
			}
			await db.SaveChangesAsync(stop);
			if (busy.Any(s => s.Status == HospitalRadPriorStatus.Retrieving)) return;   // one study at a time
			// p109: a study waiting for its next try is not taken before it is due
			var next = await studies.Where(x => x.Status == HospitalRadPriorStatus.Requested && (x.NextTryAt == null || x.NextTryAt <= now))
				.OrderBy(x => x.RequestedAt).ThenBy(x => x.ID).FirstOrDefaultAsync(stop);
			if (next == null) return;
			next.Status = HospitalRadPriorStatus.Retrieving; next.StartedAt = DateTime.UtcNow; next.Error = null;
			await db.SaveChangesAsync(stop);
			var run = await HospitalDicomRetrieveClient.MoveAsync(archive, storeAe, next.StudyUid, TimeSpan.FromMinutes(minutes), stop);
			var (outcome, error) = run.Error != null ? (HospitalRadPriorStatus.Failed, run.Error)
				: HospitalDicomRetrieveRules.Outcome(run.Final, run.Completed, run.Failed);
			var finished = DateTime.UtcNow;
			var (status, attempts, nextTry) = HospitalDicomRetrieveRules.AfterRun(outcome, error, next.Attempts, retry, finished);
			// the store port counted what it filed (Received) in its own scope: only the worker's columns are written here
			await studies.Where(x => x.ID == next.ID).ExecuteUpdateAsync(u => u
				.SetProperty(x => x.Status, status).SetProperty(x => x.Error, error).SetProperty(x => x.FinishedAt, nextTry == null ? finished : (DateTime?)null)
				.SetProperty(x => x.Attempts, attempts).SetProperty(x => x.NextTryAt, nextTry)
				.SetProperty(x => x.FailedCount, run.Failed).SetProperty(x => x.Expected, x => run.Expected ?? x.Expected), stop);
			_log.LogInformation("Hospital DICOM retrieve: company {CompanyId} study {Id} {Status} ({Completed} sent, {Failed} failed).", companyId, next.ID, status, run.Completed, run.Failed);
			if (nextTry != null) _log.LogWarning("Hospital DICOM retrieve: company {CompanyId} study {Id}: the archive could not be reached; try {Try} of {Of} at {At:u}.", companyId, next.ID, attempts + 1, retry.Count + 1, nextTry);
		}
	}
}
