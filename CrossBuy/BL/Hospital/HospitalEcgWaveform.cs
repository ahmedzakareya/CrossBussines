using System.Globalization;
using System.Text.RegularExpressions;
using CrossBuy.BL.Documents;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Documents;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using FellowOakDicom;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL — THE ECG TRACING IN DICOM (the device-linking study, phase 5). An ECG cart, or its management system,
	// exports each 12-lead ECG as a DICOM waveform object (12-Lead ECG / General ECG Waveform Storage). The tracing:
	//   · is filed on the requested ECG study it belongs to — the study named by the cart (AccessionNumber / StudyID), or
	//     the one a member of staff attaches it to; the file's patient (PatientID) must be the study's patient;
	//   · is kept as a document on the patient's record (the File Manager), tagged with the study, never in a table of
	//     its own: the file is the record, as the cart wrote it;
	//   · is drawn on ECG paper (25 mm/s, 10 mm/mV: four columns of three leads, and lead II as the rhythm strip) on
	//     Diagnostics > Cardiology and in the remote exam room, where the consultant abroad reads it too;
	//   · changes no measurement and no report: the cardiologist still reads and signs the study.
	// ==========================================================================================
	public sealed record HospitalEcgLead(string Name, short[] MicroVolts);
	public sealed record HospitalEcgTrace(double Hz, IReadOnlyList<HospitalEcgLead> Leads, string? Accession, string? PatientId, string? Device, bool Simulated);
	/// What the simulated ECG cart writes: the study it answers and the patient's rhythm.
	public sealed record HospitalEcgOrder(int CompanyId, string StudyNo, string Mrn, string? PatientName, int HeartRate);

	public static class HospitalEcgWaveformRules
	{
		public const long MaxBytes = 10 * 1024 * 1024;
		public const string ContentType = "application/dicom";
		public const string Maker = "SIMULATED";
		public const string Station = "SIMULATED-ECG";

		public const string NotDicom = "This file is not a DICOM file";
		public const string NotEcg = "This DICOM file holds no ECG tracing";
		public const string Unreadable = "The ECG tracing in this file could not be read";
		public const string TooLarge = "An ECG file is up to 10 MB";
		public const string NoStudy = "No requested ECG study has the number in this file";
		public const string NotAnEcg = "This study is not an ECG";
		public const string Reported = "This study is already reported";
		public const string OtherPatient = "This file is of another patient (file number {0})";
		public const string OtherStudy = "This file names another study ({0})";

		/// The two waveform classes that carry a resting ECG.
		public static readonly IReadOnlyList<string> SopClasses = new[] { "1.2.840.10008.5.1.4.1.1.9.1.1", "1.2.840.10008.5.1.4.1.1.9.1.2" };
		/// The twelve leads, in the order the paper shows them.
		public static readonly IReadOnlyList<string> Leads = new[] { "I", "II", "III", "aVR", "aVL", "aVF", "V1", "V2", "V3", "V4", "V5", "V6" };

		/// The document's tag on the patient (the platform takes a JSON object): the study it belongs to.
		public const string Prefix = "{\"hospital\":\"ecg-waveform\",\"study\":";
		public static string Metadata(int studyId) => Prefix + studyId.ToString(CultureInfo.InvariantCulture) + "}";
		public static int? StudyOf(string? metadata) =>
			metadata != null && metadata.StartsWith(Prefix, StringComparison.Ordinal) && metadata.EndsWith('}')
			&& int.TryParse(metadata.AsSpan(Prefix.Length, metadata.Length - Prefix.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;

		// a lead by its IEEE 11073 (MDC) code or its SCP-ECG code, when its meaning is not one of the twelve names
		private static readonly Dictionary<string, string> Codes = new(StringComparer.OrdinalIgnoreCase)
		{
			["131329"] = "I", ["131330"] = "II", ["131389"] = "III", ["131390"] = "aVR", ["131391"] = "aVL", ["131392"] = "aVF",
			["131331"] = "V1", ["131332"] = "V2", ["131333"] = "V3", ["131334"] = "V4", ["131335"] = "V5", ["131336"] = "V6",
			["5.6.3-9-1"] = "I", ["5.6.3-9-2"] = "II", ["5.6.3-9-61"] = "III", ["5.6.3-9-62"] = "aVR", ["5.6.3-9-63"] = "aVL", ["5.6.3-9-64"] = "aVF",
			["5.6.3-9-3"] = "V1", ["5.6.3-9-4"] = "V2", ["5.6.3-9-5"] = "V3", ["5.6.3-9-6"] = "V4", ["5.6.3-9-7"] = "V5", ["5.6.3-9-8"] = "V6",
		};
		private static readonly Regex LeadWord = new(@"^(?:lead\s*)?(I{1,3}|aV[RLF]|V[1-6])(?:\s*\(.*\))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		/// A channel's lead from its meaning ("Lead II", "aVR", "V5"), else its code; null when it is none of the twelve.
		public static string? LeadOf(string? meaning, string? code)
		{
			var m = LeadWord.Match((meaning ?? "").Trim());
			if (m.Success)
			{
				var w = m.Groups[1].Value;
				return Leads.FirstOrDefault(l => string.Equals(l, w, StringComparison.OrdinalIgnoreCase));
			}
			return code != null && Codes.TryGetValue(code.Trim(), out var c) ? c : null;
		}

		/// A value in µV from the channel's unit (µV, mV, V); null for any other unit.
		public static double? ToMicroVolts(string? unit) => (unit ?? "").Trim() switch
		{
			"uV" or "µV" or "UV" => 1, "mV" or "MV" => 1000, "V" => 1_000_000, _ => null,
		};

		/// The resting ECG in a DICOM file, or why it cannot be read.
		public static (HospitalEcgTrace? Trace, string? Refusal) Read(Stream content)
		{
			DicomDataset ds;
			try
			{
				var f = DicomFile.Open(content, FileReadOption.ReadAll);
				ds = f.Dataset;
			}
			catch (Exception e) when (e is DicomFileException or DicomDataException or IOException or EndOfStreamException) { return (null, NotDicom); }
			var sop = ds.GetSingleValueOrDefault<string?>(DicomTag.SOPClassUID, null);
			if (sop == null || !SopClasses.Contains(sop) || !ds.TryGetSequence(DicomTag.WaveformSequence, out var groups) || groups.Items.Count == 0) return (null, NotEcg);
			try
			{
				// the first multiplex group with at least one of the twelve leads (a rhythm or a median beat group may follow)
				foreach (var g in groups.Items)
				{
					int channels = g.GetSingleValueOrDefault(DicomTag.NumberOfWaveformChannels, (ushort)0);
					int samples = (int)g.GetSingleValueOrDefault(DicomTag.NumberOfWaveformSamples, 0u);
					double hz = g.GetSingleValueOrDefault(DicomTag.SamplingFrequency, 0d);
					int bits = g.GetSingleValueOrDefault(DicomTag.WaveformBitsAllocated, (ushort)0);
					string kind = g.GetSingleValueOrDefault(DicomTag.WaveformSampleInterpretation, "");
					if (channels is < 1 or > 16 || samples < 1 || hz is < 100 or > 2000 || samples / hz > 60 || bits != 16 || kind != "SS") continue;
					if (!g.TryGetSequence(DicomTag.ChannelDefinitionSequence, out var defs) || defs.Items.Count != channels) continue;
					var data = g.GetDicomItem<DicomElement>(DicomTag.WaveformData)?.Buffer?.Data;
					if (data == null || data.Length < channels * samples * 2) continue;
					var leads = new List<HospitalEcgLead>();
					for (int c = 0; c < channels; c++)
					{
						var d = defs.Items[c];
						string? meaning = null, code = null, unit = null;
						if (d.TryGetSequence(DicomTag.ChannelSourceSequence, out var src) && src.Items.Count > 0)
						{ meaning = src.Items[0].GetSingleValueOrDefault<string?>(DicomTag.CodeMeaning, null); code = src.Items[0].GetSingleValueOrDefault<string?>(DicomTag.CodeValue, null); }
						if (d.TryGetSequence(DicomTag.ChannelSensitivityUnitsSequence, out var us) && us.Items.Count > 0)
							unit = us.Items[0].GetSingleValueOrDefault<string?>(DicomTag.CodeValue, null);
						var lead = LeadOf(meaning, code);
						if (lead == null || leads.Any(l => l.Name == lead)) continue;
						if (ToMicroVolts(unit ?? "uV") is not double scale) continue;
						double sens = d.GetSingleValueOrDefault(DicomTag.ChannelSensitivity, 1d);
						double corr = d.GetSingleValueOrDefault(DicomTag.ChannelSensitivityCorrectionFactor, 1d);
						double baseline = d.GetSingleValueOrDefault(DicomTag.ChannelBaseline, 0d);
						var uv = new short[samples];
						for (int i = 0; i < samples; i++)
						{
							int at = (i * channels + c) * 2;
							short raw = (short)(data[at] | (data[at + 1] << 8));
							double v = (raw * sens * corr + baseline) * scale;
							uv[i] = (short)Math.Clamp(Math.Round(v), short.MinValue, short.MaxValue);
						}
						leads.Add(new HospitalEcgLead(lead, uv));
					}
					if (leads.Count == 0) continue;
					leads = leads.OrderBy(l => Leads.ToList().IndexOf(l.Name)).ToList();
					string? maker = ds.GetSingleValueOrDefault<string?>(DicomTag.Manufacturer, null);
					return (new HospitalEcgTrace(hz, leads,
						Clip(ds.GetSingleValueOrDefault<string?>(DicomTag.AccessionNumber, null)) ?? Clip(ds.GetSingleValueOrDefault<string?>(DicomTag.StudyID, null)),
						Clip(ds.GetSingleValueOrDefault<string?>(DicomTag.PatientID, null)),
						Clip(ds.GetSingleValueOrDefault<string?>(DicomTag.StationName, null)) ?? Clip(maker),
						string.Equals(maker, Maker, StringComparison.Ordinal)), null);
				}
				return (null, Unreadable);
			}
			catch (Exception e) when (e is DicomDataException or InvalidCastException or FormatException or IndexOutOfRangeException) { return (null, Unreadable); }
		}

		private static string? Clip(string? s) { s = s?.Trim(); return string.IsNullOrEmpty(s) ? null : s.Length <= 64 ? s : s[..64]; }

		/// Why this file cannot be filed on this study, or null. (The file's patient must be the study's; a number the
		/// file names must be the study's own.)
		public static string? FileRefusal(HospitalCardioStudy s, string patientMrn, HospitalEcgTrace t)
		{
			if (s.Kind != HospitalCardioKind.Ecg) return NotAnEcg;
			if (s.Status != HospitalCardioStatus.Requested) return Reported;
			if (t.PatientId != null && !string.Equals(t.PatientId, patientMrn, StringComparison.OrdinalIgnoreCase)) return OtherPatient;
			if (t.Accession != null && !string.Equals(t.Accession, s.StudyNo, StringComparison.OrdinalIgnoreCase)) return OtherStudy;
			return null;
		}

		/// The tracing as the paper draws it: at most 250 samples a second (all the ECG's detail), values in µV.
		public static object Json(HospitalEcgTrace t)
		{
			int step = Math.Max(1, (int)Math.Round(t.Hz / 250d));
			return new
			{
				hz = t.Hz / step,
				seconds = Math.Round(t.Leads[0].MicroVolts.Length / t.Hz, 2),
				device = t.Device, simulated = t.Simulated,
				leads = t.Leads.Select(l => new { name = l.Name, uv = l.MicroVolts.Where((_, i) => i % step == 0).ToArray() }),
			};
		}

		// ---------------------------------------------------------------- the simulated ECG cart's tracing
		private static double G(double t, double at, double w) { var x = (t - at) / w; return Math.Exp(-x * x); }

		/// One sinus beat at time t (s) into a cycle of rr seconds, as the waves of a lead with these weights (µV).
		private static double Beat(double t, double rr, double p, double q, double r, double s, double tw)
		{
			double tAt = 0.2 + 0.24 * Math.Sqrt(rr);   // the T wave follows the rate (QT shortens as the rate rises)
			return p * 150 * G(t, 0.09, 0.024) - q * 120 * G(t, 0.185, 0.008) + r * 1100 * G(t, 0.205, 0.011)
				- s * 350 * G(t, 0.228, 0.010) + tw * 320 * G(t, tAt, 0.052);
		}

		/// A ten-second 12-lead resting ECG at 500 samples a second: a normal sinus rhythm at the given rate, axis +60°,
		/// the limb leads made from I and II as Einthoven's and Goldberger's laws make them, the chest leads with the
		/// usual R-wave progression. Real DICOM (12-Lead ECG Waveform Storage), marked SIMULATED.
		public static byte[] Write(HospitalEcgOrder o, DateTime nowUtc, Random rng)
		{
			const double hz = 500; const int n = 5000; const double lsb = 2.5;   // µV a step
			double rr = 60d / Math.Clamp(o.HeartRate, 40, 150);
			double Cyc(int i) { double t = i / hz; return t % rr; }
			double Noise() => (rng.NextDouble() - 0.5) * 16;
			var I = new double[n]; var II = new double[n];
			var V = new double[6][]; for (int k = 0; k < 6; k++) V[k] = new double[n];
			double[] vr = { 0.15, 0.35, 0.6, 0.95, 1.05, 0.85 }, vs = { 1.6, 1.8, 1.1, 0.6, 0.25, 0.1 }, vt = { -0.3, 0.6, 0.9, 1.1, 1.0, 0.8 };
			for (int i = 0; i < n; i++)
			{
				double t = Cyc(i);
				I[i] = Beat(t, rr, 0.5, 0.3, 0.5, 0.3, 0.5) + Noise();
				II[i] = Beat(t, rr, 1, 1, 1, 0.4, 1) + Noise();
				for (int k = 0; k < 6; k++) V[k][i] = Beat(t, rr, 0.5, k < 2 ? 0 : 0.4, vr[k], vs[k], vt[k]) + Noise();
			}
			var lead = new Dictionary<string, double[]>
			{
				["I"] = I, ["II"] = II,
				["III"] = II.Select((v, i) => v - I[i]).ToArray(),
				["aVR"] = II.Select((v, i) => -(I[i] + v) / 2).ToArray(),
				["aVL"] = II.Select((v, i) => I[i] - v / 2).ToArray(),
				["aVF"] = II.Select((v, i) => v - I[i] / 2).ToArray(),
			};
			for (int k = 0; k < 6; k++) lead["V" + (k + 1)] = V[k];

			var ds = new DicomDataset(DicomTransferSyntax.ExplicitVRLittleEndian).NotValidated();
			string inv(DateTime d, string f) => d.ToString(f, CultureInfo.InvariantCulture);
			ds.Add(DicomTag.SpecificCharacterSet, "ISO_IR 192");
			ds.Add(DicomTag.SOPClassUID, DicomUID.TwelveLeadECGWaveformStorage);
			ds.Add(DicomTag.SOPInstanceUID, DicomUIDGenerator.GenerateDerivedFromUUID());
			ds.Add(DicomTag.StudyInstanceUID, HospitalDicomWorklistRules.StudyUid(o.CompanyId, o.StudyNo));
			ds.Add(DicomTag.SeriesInstanceUID, DicomUIDGenerator.GenerateDerivedFromUUID());
			ds.Add(DicomTag.Modality, "ECG");
			ds.Add(DicomTag.AccessionNumber, o.StudyNo.Length <= 16 ? o.StudyNo : o.StudyNo[..16]);
			ds.Add(DicomTag.StudyID, o.StudyNo.Length <= 16 ? o.StudyNo : o.StudyNo[..16]);
			ds.Add(DicomTag.PatientID, o.Mrn.Length <= 64 ? o.Mrn : o.Mrn[..64]);
			ds.Add(DicomTag.PatientName, o.PatientName ?? "");
			ds.Add(DicomTag.Manufacturer, Maker);
			ds.Add(DicomTag.StationName, Station);
			ds.Add(DicomTag.SeriesDescription, Maker + " 12-lead ECG - demonstration");
			ds.Add(DicomTag.StudyDate, inv(nowUtc, "yyyyMMdd")); ds.Add(DicomTag.StudyTime, inv(nowUtc, "HHmmss"));
			ds.Add(DicomTag.AcquisitionDateTime, inv(nowUtc, "yyyyMMddHHmmss"));
			ds.Add(DicomTag.SeriesNumber, "1"); ds.Add(DicomTag.InstanceNumber, "1");

			var defs = new List<DicomDataset>();
			var words = new ushort[n * Leads.Count];
			for (int c = 0; c < Leads.Count; c++)
			{
				var d = new DicomDataset().NotValidated();
				d.Add(DicomTag.ChannelSourceSequence, new DicomDataset().NotValidated()
					.Add(DicomTag.CodeValue, CodeOf(Leads[c])).Add(DicomTag.CodingSchemeDesignator, "MDC").Add(DicomTag.CodeMeaning, "Lead " + Leads[c]));
				d.Add(DicomTag.ChannelSensitivity, lsb.ToString(CultureInfo.InvariantCulture));
				d.Add(DicomTag.ChannelSensitivityUnitsSequence, new DicomDataset().NotValidated()
					.Add(DicomTag.CodeValue, "uV").Add(DicomTag.CodingSchemeDesignator, "UCUM").Add(DicomTag.CodeMeaning, "microvolt"));
				d.Add(DicomTag.ChannelSensitivityCorrectionFactor, "1");
				d.Add(DicomTag.ChannelBaseline, "0");
				d.Add(DicomTag.ChannelSampleSkew, "0");
				d.Add(DicomTag.WaveformBitsStored, (ushort)16);
				defs.Add(d);
				var v = lead[Leads[c]];
				for (int i = 0; i < n; i++) words[i * Leads.Count + c] = unchecked((ushort)(short)Math.Clamp(Math.Round(v[i] / lsb), short.MinValue, short.MaxValue));
			}
			var group = new DicomDataset().NotValidated();
			group.Add(DicomTag.MultiplexGroupTimeOffset, "0");
			group.Add(DicomTag.WaveformOriginality, "ORIGINAL");
			group.Add(DicomTag.NumberOfWaveformChannels, (ushort)Leads.Count);
			group.Add(DicomTag.NumberOfWaveformSamples, (uint)n);
			group.Add(DicomTag.SamplingFrequency, hz.ToString(CultureInfo.InvariantCulture));
			group.Add(DicomTag.MultiplexGroupLabel, "RHYTHM");
			group.Add(new DicomSequence(DicomTag.ChannelDefinitionSequence, defs.ToArray()));
			group.Add(DicomTag.WaveformBitsAllocated, (ushort)16);
			group.Add(DicomTag.WaveformSampleInterpretation, "SS");
			group.Add(new DicomOtherWord(DicomTag.WaveformData, words));
			ds.Add(new DicomSequence(DicomTag.WaveformSequence, group));
			using var ms = new MemoryStream();
			new DicomFile(ds).Save(ms);
			return ms.ToArray();
		}

		public static string CodeOf(string lead) => Codes.First(c => c.Value == lead && c.Key.Length == 6).Key;
	}

	public sealed class HospitalEcgWaveformService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly IPlatformDocumentService _docs;
		private readonly IDocumentStorage _storage;
		public HospitalEcgWaveformService(CrossDbContext db, IHospitalAccessService access, IPlatformDocumentService docs, IDocumentStorage storage)
		{ _db = db; _access = access; _docs = docs; _storage = storage; }

		private static IQueryable<PlatformDocument> Docs(CrossDbContext db, int co) => db.Set<PlatformDocument>().AsNoTracking()
			.Where(d => d.CompanyID == co && d.EntityType == EntityRegistry.HospitalPatient && d.Status == "Active" && d.Metadata != null && d.Metadata.StartsWith(HospitalEcgWaveformRules.Prefix));

		/// The studies of these patients that have a tracing (the newest file of a study is its tracing).
		public static async Task<HashSet<int>> TracedAsync(CrossDbContext db, int co, IReadOnlyCollection<int> patientIds, CancellationToken ct = default)
		{
			if (patientIds.Count == 0) return new();
			var tags = await Docs(db, co).Where(d => patientIds.Contains((int)d.EntityId)).Select(d => d.Metadata).ToListAsync(ct);
			return tags.Select(HospitalEcgWaveformRules.StudyOf).OfType<int>().ToHashSet();
		}

		/// Files a tracing: on this study (a member of staff attaching it) or on the study the file names (the cart).
		/// Checked with the rights of whoever sends it; the platform keeps the bytes on the patient's record.
		public async Task<HospitalResult> FileAsync(BusinessContext ctx, int? studyId, Stream content, long length, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Consult, null, ct)) return HospitalResult.Fail("forbidden");
			if (length <= 0 || length > HospitalEcgWaveformRules.MaxBytes) return HospitalResult.Fail(HospitalEcgWaveformRules.TooLarge);
			using var buffer = new MemoryStream();
			await content.CopyToAsync(buffer, ct);
			if (buffer.Length > HospitalEcgWaveformRules.MaxBytes) return HospitalResult.Fail(HospitalEcgWaveformRules.TooLarge);
			buffer.Position = 0;
			var (trace, why) = HospitalEcgWaveformRules.Read(buffer);
			if (trace == null) return HospitalResult.Fail(why!);
			var studies = _db.Set<HospitalCardioStudy>().AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId);
			var study = studyId is int id ? await studies.FirstOrDefaultAsync(s => s.ID == id, ct)
				: trace.Accession == null ? null : await studies.FirstOrDefaultAsync(s => s.StudyNo == trace.Accession, ct);
			if (study == null) return HospitalResult.Fail(studyId == null ? HospitalEcgWaveformRules.NoStudy : "not_found");
			var mrn = await _db.HospitalPatients.AsNoTracking().Where(p => p.ID == study.PatientId && p.CompanyId == ctx.CompanyId).Select(p => p.Mrn).FirstAsync(ct);
			if (HospitalEcgWaveformRules.FileRefusal(study, mrn, trace) is string no)
				return no == HospitalEcgWaveformRules.OtherPatient ? HospitalResult.Fail(no, trace.PatientId!)
					: no == HospitalEcgWaveformRules.OtherStudy ? HospitalResult.Fail(no, trace.Accession!) : HospitalResult.Fail(no);
			buffer.Position = 0;
			var r = await _docs.UploadAsync(new DocumentUploadRequest
			{
				EntityType = EntityRegistry.HospitalPatient, EntityId = study.PatientId, FileName = study.StudyNo + "-ecg.dcm",
				ContentType = HospitalEcgWaveformRules.ContentType, Metadata = HospitalEcgWaveformRules.Metadata(study.ID), Reason = "ECG tracing: " + study.StudyNo,
			}, buffer, ct);
			if (!r.Ok) return HospitalResult.Fail(r.ReasonCode == DocumentAccessReasons.Allowed ? "The change could not be saved" : "forbidden");
			return HospitalResult.Success(study.ID);
		}

		private async Task<long?> DocOfAsync(int co, int studyId, int patientId, CancellationToken ct) =>
			await Docs(_db, co).Where(d => d.EntityId == patientId && d.Metadata == HospitalEcgWaveformRules.Metadata(studyId))
				.OrderByDescending(d => d.Id).Select(d => (long?)d.Id).FirstOrDefaultAsync(ct);

		/// A study's tracing for staff who may read the clinical record; null when there is none (or it is refused).
		public async Task<HospitalEcgTrace?> TraceAsync(BusinessContext ctx, int studyId, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.ClinicalRead, null, ct)) return null;
			var pid = await _db.Set<HospitalCardioStudy>().AsNoTracking().Where(s => s.ID == studyId && s.CompanyId == ctx.CompanyId).Select(s => (int?)s.PatientId).FirstOrDefaultAsync(ct);
			if (pid is not int p || await DocOfAsync(ctx.CompanyId, studyId, p, ct) is not long doc) return null;
			var f = await _docs.OpenCurrentAsync(doc, ct);   // the platform authorises the reader on the patient's record
			if (f == null) return null;
			await using var s = f.Content;
			return Read(s);
		}

		/// A study's tracing in the remote exam room: only a study of the exam's own patient (an id in a URL never reaches
		/// another patient's file).
		public async Task<HospitalEcgTrace?> RoomTraceAsync(HospitalExamRoom room, int studyId, CancellationToken ct = default)
		{
			int co = room.Session.CompanyId, pid = room.Grant.PatientId;
			if (!await _db.Set<HospitalCardioStudy>().AsNoTracking().AnyAsync(s => s.ID == studyId && s.CompanyId == co && s.PatientId == pid, ct)) return null;
			if (await DocOfAsync(co, studyId, pid, ct) is not long doc) return null;
			var vid = await _db.Set<PlatformDocument>().AsNoTracking().Where(d => d.Id == doc).Select(d => d.CurrentVersionId).FirstOrDefaultAsync(ct);
			var key = vid is long v ? await _db.Set<PlatformDocumentVersion>().AsNoTracking().Where(x => x.Id == v && x.CompanyID == co && x.DocumentId == doc).Select(x => x.StorageKey).FirstOrDefaultAsync(ct) : null;
			if (!StorageKey.TryParse(key, out var k)) return null;
			await using var s = await _storage.OpenReadAsync(k, ct);
			return s == null ? null : Read(s);
		}

		private static HospitalEcgTrace? Read(Stream s)
		{
			using var ms = new MemoryStream();
			s.CopyTo(ms);
			ms.Position = 0;
			return HospitalEcgWaveformRules.Read(ms).Trace;
		}
	}
}
