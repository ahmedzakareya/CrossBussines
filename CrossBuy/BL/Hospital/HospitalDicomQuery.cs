using System.Globalization;
using CrossBuy.Models.Context.Hospital;
using FellowOakDicom;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using Microsoft.Extensions.Configuration;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// p102 — a patient's earlier studies at the hospital's own image archive (PACS). The archive is asked by DICOM C-FIND
	// (Study Root, STUDY level) with the patient's record number only, never a name; what it holds is listed on the
	// imaging order, newest first, and a study of the same kind inside the repeat window is pointed out before the scan.
	// Nothing is written and no picture is fetched: retrieving a study is a later step with its own filing.
	// ==========================================================================================
	public sealed class HospitalDicomQueryOptions
	{
		public string Host { get; set; } = "";
		public int Port { get; set; }
		/// The archive's AE title (the called AE).
		public string CalledAe { get; set; } = "";
		/// This system's AE title as the archive knows it.
		public string CallingAe { get; set; } = "CROSSBUSINESS";
		/// How long the archive has to answer, in seconds (1-10): a dead archive must not hold the page.
		public int TimeoutSec { get; set; } = HospitalDicomQueryRules.DefaultTimeoutSec;
		/// The repeat window in days (1-365): a study of the same kind this close before the order is pointed out.
		/// A configuration key for now; it becomes a hospital setting with its own column when a slice can carry it.
		public int RepeatDays { get; set; } = HospitalDicomQueryRules.DefaultRepeatDays;
	}

	/// One study the archive holds for the patient.
	public sealed record HospitalPriorStudy(string StudyUid, DateTime? Date, IReadOnlyList<string> Modalities, string? Description, string? Accession, int? Images);

	/// What asking came to: the studies, or the reason it could not be asked (a resx key and its arguments).
	public sealed record HospitalPriorsAnswer(bool Ok, string? Error, object[] Args, IReadOnlyList<HospitalPriorStudy> Studies)
	{
		public static HospitalPriorsAnswer Fail(string error, params object[] args) => new(false, error, args, Array.Empty<HospitalPriorStudy>());
	}

	public static class HospitalDicomQueryRules
	{
		public const int DefaultTimeoutSec = 8, MaxTimeoutSec = 10, DefaultRepeatDays = 30, MaxStudies = 50;
		public const string Section = "Hospital:Dicom:Query";
		public const string NotConfigured = "No image archive is set up to be asked";
		public const string NoMrn = "The patient has no record number to ask the archive by";
		public const string NoAnswer = "The image archive did not answer within {0} seconds";
		public const string Unreachable = "The image archive could not be reached";
		public const string Refused = "The image archive refused the question";

		/// The options, or null when the archive is not set (no section, or no host); a set but broken section is
		/// reported as skipped and also leaves the archive unasked.
		public static (HospitalDicomQueryOptions? Ok, string? Skipped) Read(IConfiguration? config)
		{
			var s = config?.GetSection(Section);
			if (s == null || !s.Exists()) return (null, null);
			var o = new HospitalDicomQueryOptions();
			s.Bind(o);
			return Validate(o);
		}

		public static (HospitalDicomQueryOptions? Ok, string? Skipped) Validate(HospitalDicomQueryOptions o)
		{
			o.Host = (o.Host ?? "").Trim();
			if (o.Host.Length == 0) return (null, null);
			if (o.Port is < 1 or > 65535) return (null, $"port {o.Port}: not a port");
			o.CalledAe = (o.CalledAe ?? "").Trim(); o.CallingAe = (o.CallingAe ?? "").Trim();
			if (!IsAe(o.CalledAe)) return (null, $"the archive's AE title '{o.CalledAe}' is not 1-16 characters");
			if (!IsAe(o.CallingAe)) return (null, $"the calling AE title '{o.CallingAe}' is not 1-16 characters");
			o.TimeoutSec = o.TimeoutSec is >= 1 and <= MaxTimeoutSec ? o.TimeoutSec : DefaultTimeoutSec;
			o.RepeatDays = o.RepeatDays is >= 1 and <= 365 ? o.RepeatDays : DefaultRepeatDays;
			return (o, null);
		}

		static bool IsAe(string ae) => ae.Length is >= 1 and <= 16 && ae.All(c => c >= 0x20 && c < 0x7F && c != '\\');

		/// The question: every study of this patient, by record number only, with the five things the card shows.
		public static DicomCFindRequest Request(string mrn)
		{
			var r = new DicomCFindRequest(DicomQueryRetrieveLevel.Study);
			r.Dataset.AddOrUpdate(DicomTag.PatientID, mrn.Trim());
			r.Dataset.AddOrUpdate(DicomTag.StudyInstanceUID, "");
			r.Dataset.AddOrUpdate(DicomTag.StudyDate, "");
			r.Dataset.AddOrUpdate(DicomTag.ModalitiesInStudy, "");
			r.Dataset.AddOrUpdate(DicomTag.StudyDescription, "");
			r.Dataset.AddOrUpdate(DicomTag.AccessionNumber, "");
			r.Dataset.AddOrUpdate(DicomTag.NumberOfStudyRelatedInstances, "");
			return r;
		}

		/// One answer as a study; null without a study UID.
		public static HospitalPriorStudy? Study(DicomDataset? ds)
		{
			var uid = ds?.GetSingleValueOrDefault<string?>(DicomTag.StudyInstanceUID, null)?.Trim();
			if (ds == null || string.IsNullOrEmpty(uid)) return null;
			string? S(DicomTag t) { var v = ds.GetSingleValueOrDefault<string?>(t, null)?.Trim(); return string.IsNullOrEmpty(v) ? null : v; }
			DateTime? date = DateTime.TryParseExact(S(DicomTag.StudyDate), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
			var mods = ds.TryGetValues<string>(DicomTag.ModalitiesInStudy, out var m) && m != null
				? m.Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList() : new List<string>();
			int? n = int.TryParse(S(DicomTag.NumberOfStudyRelatedInstances), NumberStyles.Integer, CultureInfo.InvariantCulture, out var k) && k >= 0 ? k : null;
			return new(uid, date, mods, S(DicomTag.StudyDescription), S(DicomTag.AccessionNumber), n);
		}

		/// The studies to show: one per study UID, not the order's own study, newest first, at most 50.
		public static IReadOnlyList<HospitalPriorStudy> Shown(IEnumerable<HospitalPriorStudy> studies, string? ownAccession) =>
			studies.GroupBy(s => s.StudyUid).Select(g => g.First())
				.Where(s => string.IsNullOrWhiteSpace(ownAccession) || !string.Equals(s.Accession, ownAccession.Trim(), StringComparison.OrdinalIgnoreCase))
				.OrderByDescending(s => s.Date ?? DateTime.MinValue).ThenBy(s => s.StudyUid, StringComparer.Ordinal).Take(MaxStudies).ToList();

		/// The DICOM modality codes an order's modality stands for (an X-ray arrives as CR, DX or DR).
		public static IReadOnlyList<string> DicomCodes(string? modality) => modality switch
		{
			HospitalRadModality.XRay => new[] { "CR", "DX", "DR" },
			null or "" => Array.Empty<string>(),
			_ => new[] { modality.ToUpperInvariant() },
		};

		/// A study of the order's own kind from the repeat window before the order's day up to that day.
		public static bool Repeat(HospitalPriorStudy s, string? modality, DateTime orderedDay, int repeatDays) =>
			s.Date is DateTime d && d.Date <= orderedDay.Date && d.Date >= orderedDay.Date.AddDays(-repeatDays)
				&& s.Modalities.Intersect(DicomCodes(modality), StringComparer.OrdinalIgnoreCase).Any();
	}

	/// Asking the archive. Fully asynchronous, cut off after the timeout whatever the archive does.
	public static class HospitalDicomQueryClient
	{
		public static async Task<HospitalPriorsAnswer> FindAsync(HospitalDicomQueryOptions o, string? mrn, CancellationToken ct)
		{
			if (string.IsNullOrWhiteSpace(mrn)) return HospitalPriorsAnswer.Fail(HospitalDicomQueryRules.NoMrn);
			HospitalDicomSetup.Ensure();
			var found = new List<HospitalPriorStudy>();
			DicomStatus? failed = null;
			var request = HospitalDicomQueryRules.Request(mrn);
			request.OnResponseReceived = (_, r) =>
			{
				if (r.Status == DicomStatus.Pending) { if (HospitalDicomQueryRules.Study(r.Dataset) is { } s) lock (found) found.Add(s); }
				else if (r.Status.State is DicomState.Failure or DicomState.Cancel) failed = r.Status;
			};
			var ms = o.TimeoutSec * 1000;
			using var cut = CancellationTokenSource.CreateLinkedTokenSource(ct);
			cut.CancelAfter(ms);
			try
			{
				var client = DicomClientFactory.Create(o.Host, o.Port, false, o.CallingAe, o.CalledAe);
				client.ClientOptions.AssociationRequestTimeoutInMs = ms;
				client.ClientOptions.AssociationReleaseTimeoutInMs = Math.Min(ms, 2000);
				client.ClientOptions.AssociationLingerTimeoutInMs = 0;
				client.ServiceOptions.RequestTimeout = TimeSpan.FromMilliseconds(ms);
				await client.AddRequestAsync(request);
				// the send itself is raced against the cut-off: a peer that accepts the connection and then says nothing
				// must not keep the page waiting either
				var send = client.SendAsync(cut.Token, DicomClientCancellationMode.ImmediatelyAbortAssociation);
				var done = await Task.WhenAny(send, Task.Delay(ms + 500, ct));
				if (done != send) { _ = send.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); return ct.IsCancellationRequested ? throw new OperationCanceledException(ct) : HospitalPriorsAnswer.Fail(HospitalDicomQueryRules.NoAnswer, o.TimeoutSec); }
				await send;
			}
			catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return HospitalPriorsAnswer.Fail(HospitalDicomQueryRules.NoAnswer, o.TimeoutSec); }
			catch (DicomAssociationRejectedException) { return HospitalPriorsAnswer.Fail(HospitalDicomQueryRules.Refused); }
			catch (Exception ex) when (ex is not OperationCanceledException) { return HospitalPriorsAnswer.Fail(HospitalDicomQueryRules.Unreachable); }
			if (cut.IsCancellationRequested && !ct.IsCancellationRequested && failed == null && found.Count == 0) return HospitalPriorsAnswer.Fail(HospitalDicomQueryRules.NoAnswer, o.TimeoutSec);
			if (failed != null) return HospitalPriorsAnswer.Fail(HospitalDicomQueryRules.Refused);
			lock (found) return new(true, null, Array.Empty<object>(), found.ToList());
		}
	}
}
