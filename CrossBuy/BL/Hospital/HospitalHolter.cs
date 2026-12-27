using System.Globalization;
using System.Text;
using CrossBuy.BL.Documents;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Documents;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL SQL-139 — THE HOLTER RECORDING (the device-linking study: ECG, Holter, Sudoscan). A doctor requests a
	// Holter (an ambulatory ECG of 24 hours or more) on Diagnostics > Cardiology. When the recorder is read, the Holter
	// analysis station sends its summary as HL7 v2 ORU^R01 on the ECG interface (CardioResults), naming the study in
	// OBR-2: how long it recorded, the beats, the slowest, mean and fastest rate, the ventricular and supraventricular
	// ectopic beats, the longest pause, the share in atrial fibrillation, its rhythm and statement — and, as stations do,
	// its full report as a PDF inside the message (an OBX of type ED, Base64).
	//   · the numbers are filed on the study as the DEVICE READING; the cardiologist still reads and signs the study;
	//   · the PDF is kept, as the station wrote it, on the patient's record (the File Manager), tagged with the study;
	//     staff may also attach a report the station saved as a file;
	//   · a pause of 3 seconds or more, or a slowest rate under 30, is a CRITICAL finding;
	//   · the remote exam room lists the reading, and the consultant abroad opens the report while the access is live.
	// ==========================================================================================
	public sealed record HospitalHolterReading(string? Field, decimal? Number, string? Problem);

	public static class HospitalHolterRules
	{
		public const long MaxBytes = 20 * 1024 * 1024;
		public const string ContentType = "application/pdf";
		public const string NotPdf = "This file is not a PDF";
		public const string TooLarge = "A Holter report is up to 20 MB";
		public const string NotHolter = "This study is not a Holter recording";
		public const string Reported = "This study is already reported";
		public const string NoMeasurement = "No Holter measurement in the message";
		public const string NoHolter = "No Holter recording is requested for this patient: request one first";
		/// The marker of a simulated report: a demonstration, never a patient's.
		public const string SimulatedTitle = "SIMULATED Holter report - demonstration, not a patient";

		public const string Prefix = "{\"hospital\":\"holter-report\",\"study\":";
		public static string Metadata(int studyId) => Prefix + studyId.ToString(CultureInfo.InvariantCulture) + "}";
		public static int? StudyOf(string? metadata) =>
			metadata != null && metadata.StartsWith(Prefix, StringComparison.Ordinal) && metadata.EndsWith('}')
			&& int.TryParse(metadata.AsSpan(Prefix.Length, metadata.Length - Prefix.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;

		/// Which summary value an OBX carries, by its code or its name as Holter stations write them.
		public static string? FieldOf(string code, string text)
		{
			bool Is(params string[] names) { var c = (code ?? "").Trim().ToUpperInvariant(); var t = (text ?? "").Trim().ToUpperInvariant(); return names.Contains(c) || names.Contains(t); }
			if (Is("HOURS", "DURATION", "RECORDING DURATION", "ANALYSED DURATION", "ANALYZED DURATION", "RECORDING TIME")) return "HOURS";
			if (Is("BEATS", "TOTAL BEATS", "QRS COUNT", "TOTAL QRS")) return "BEATS";
			if (Is("HR_MEAN", "MEAN HR", "AVERAGE HR", "AVG HR", "MEAN HEART RATE", "AVERAGE HEART RATE")) return "HR";
			if (Is("HR_MIN", "MIN HR", "MINIMUM HR", "MINIMUM HEART RATE", "SLOWEST HR")) return "HRMIN";
			if (Is("HR_MAX", "MAX HR", "MAXIMUM HR", "MAXIMUM HEART RATE", "FASTEST HR")) return "HRMAX";
			if (Is("VE", "VE BEATS", "VES", "PVC", "PVCS", "VENTRICULAR ECTOPICS", "VENTRICULAR ECTOPIC BEATS")) return "VE";
			if (Is("SVE", "SVE BEATS", "SVES", "PAC", "PACS", "SUPRAVENTRICULAR ECTOPICS", "SUPRAVENTRICULAR ECTOPIC BEATS")) return "SVE";
			if (Is("PAUSE", "LONGEST PAUSE", "LONGEST RR", "MAX RR")) return "PAUSE";
			if (Is("AF", "AF BURDEN", "AF %", "AFIB BURDEN", "ATRIAL FIBRILLATION BURDEN")) return "AF";
			if (Is("RHYTHM", "DOMINANT RHYTHM", "BASIC RHYTHM")) return "RHYTHM";
			if (Is("REPORT", "PDF", "FULL REPORT", "HOLTER REPORT")) return "REPORT";
			if (Is("INTERP", "INTERPRETATION", "CONCLUSION", "SUMMARY", "STATEMENT", "18844-1", "11524-6")) return "TEXT";
			return null;
		}

		private static readonly Dictionary<string, (decimal Lo, decimal Hi)> Ranges = new()
		{
			["HOURS"] = (1, 336), ["BEATS"] = (1000, 5_000_000), ["HR"] = (20, 250), ["HRMIN"] = (15, 250), ["HRMAX"] = (30, 300),
			["VE"] = (0, 1_000_000), ["SVE"] = (0, 1_000_000), ["PAUSE"] = (0, 60_000), ["AF"] = (0, 100),
		};

		/// One OBX as the import files it: the value in the study's own unit (hours, ms), or why it is not taken.
		public static HospitalHolterReading Read(HospitalHl7Obx o)
		{
			var f = FieldOf(o.Code, o.Text);
			if (f == null) return new(null, null, HospitalObxProblem.NotRecognised);
			if (!HospitalHl7.FilesReading(o)) return new(f, null, HospitalObxProblem.NotFinal);   // p141
			if (f is "TEXT" or "RHYTHM" or "REPORT") return new(f, null, null);
			if (!decimal.TryParse(o.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var v)) return new(f, null, HospitalObxProblem.OutOfRange);
			var u = (o.Units ?? "").Trim().ToLowerInvariant();
			if (f == "HOURS" && u is "min" or "minutes") v /= 60m;
			if (f == "HOURS" && u is "d" or "day" or "days") v *= 24m;
			if (f == "PAUSE" && u is "s" or "sec" or "seconds") v *= 1000m;
			v = Math.Round(v, 0, MidpointRounding.AwayFromZero);
			var (lo, hi) = Ranges[f];
			return v >= lo && v <= hi ? new(f, v, null) : new(f, null, HospitalObxProblem.OutOfRange);
		}

		/// The report a station puts inside its message: an encapsulated value (source^type^subtype^Base64^data) holding
		/// a PDF; null when the value is not one.
		public static byte[]? EmbeddedPdf(string? value)
		{
			if (string.IsNullOrEmpty(value)) return null;
			var c = value.Split('^');
			if (c.Length < 5 || !c[3].Trim().Equals("Base64", StringComparison.OrdinalIgnoreCase)) return null;
			try { var b = Convert.FromBase64String(c[4].Trim()); return IsPdf(b) ? b : null; }
			catch (FormatException) { return null; }
		}

		public static bool IsPdf(ReadOnlySpan<byte> b) => b.Length >= 5 && b[0] == (byte)'%' && b[1] == (byte)'P' && b[2] == (byte)'D' && b[3] == (byte)'F' && b[4] == (byte)'-';

		/// The critical findings of a Holter summary ("" when none): a pause of 3 seconds or more, a slowest rate under 30.
		public static string Critical(int? pauseMs, int? hrMin)
		{
			var why = new List<string>();
			if (pauseMs is >= 3000) why.Add("Pause>=3s");
			if (hrMin is < 30) why.Add("HR<30");
			return string.Join(";", why);
		}

		public const string NoHours = "Write how many hours the recording ran (1 to 336)";
		public const string NoRates = "Write the slowest, mean and fastest heart rate";
		public const string RatesOrder = "The slowest rate cannot be above the mean, nor the mean above the fastest";
		public const string OutOfRange = "A measurement is outside what a Holter recording can show";

		public static string? ReportRefusal(HospitalCardioReportInput i)
		{
			if (i.HolterHours is not (>= 1 and <= 336)) return NoHours;
			if (i.HeartRate is not (>= 20 and <= 250) || i.HrMin is not (>= 15 and <= 250) || i.HrMax is not (>= 30 and <= 300)) return NoRates;
			if (i.HrMin > i.HeartRate || i.HeartRate > i.HrMax) return RatesOrder;
			if (string.IsNullOrWhiteSpace(i.Rhythm)) return "Write the rhythm";
			if (i.BeatsTotal is < 1000 or > 5_000_000 || i.VeBeats is < 0 or > 1_000_000 || i.SveBeats is < 0 or > 1_000_000
				|| i.LongestPauseMs is < 0 or > 60_000 || i.AfBurdenPct is < 0 or > 100) return OutOfRange;
			return null;
		}

		/// A Holter summary in one line: "24 h · HR 48–71–132 · 98,412 beats · VE 214 · SVE 37 · pause 1.9 s · AF 0%".
		public static string Line(HospitalCardioStudy s)
		{
			var inv = CultureInfo.InvariantCulture; var parts = new List<string>();
			if (s.HolterHours is int h) parts.Add(h.ToString(inv) + " h");
			if (s.HeartRate != null || s.HrMin != null || s.HrMax != null) parts.Add("HR " + (s.HrMin?.ToString(inv) ?? "–") + "–" + (s.HeartRate?.ToString(inv) ?? "–") + "–" + (s.HrMax?.ToString(inv) ?? "–"));
			if (s.BeatsTotal is int b) parts.Add(b.ToString("#,0", inv) + " beats");
			if (s.VeBeats is int ve) parts.Add("VE " + ve.ToString("#,0", inv));
			if (s.SveBeats is int sve) parts.Add("SVE " + sve.ToString("#,0", inv));
			if (s.LongestPauseMs is int p) parts.Add("pause " + (p / 1000m).ToString("0.0", inv) + " s");
			if (s.AfBurdenPct is int af) parts.Add("AF " + af.ToString(inv) + "%");
			return string.Join(" · ", parts);
		}

		/// The measurements as the printed report says them.
		public static string ReportText(HospitalCardioStudy s, bool ar)
		{
			var inv = CultureInfo.InvariantCulture;
			string N(int? v) => v?.ToString("#,0", inv) ?? "—";
			var t = (ar ? $"مدة التسجيل {s.HolterHours} ساعة · النظم {s.Rhythm}" : $"Recorded {s.HolterHours} h · rhythm {s.Rhythm}")
				+ "\n" + (ar ? $"النبض: الأدنى {s.HrMin} · المتوسط {s.HeartRate} · الأعلى {s.HrMax}" : $"Rate: slowest {s.HrMin} · mean {s.HeartRate} · fastest {s.HrMax}")
				+ "\n" + (ar ? $"النبضات {N(s.BeatsTotal)} · بطينية زائدة {N(s.VeBeats)} · فوق بطينية زائدة {N(s.SveBeats)}" : $"Beats {N(s.BeatsTotal)} · ventricular ectopics {N(s.VeBeats)} · supraventricular ectopics {N(s.SveBeats)}");
			if (s.LongestPauseMs is int p) t += "\n" + (ar ? "أطول توقف " : "Longest pause ") + (p / 1000m).ToString("0.0", inv) + (ar ? " ث" : " s");
			if (s.AfBurdenPct is int af) t += (s.LongestPauseMs is null ? "\n" : " · ") + (ar ? $"الرجفان الأذيني {af}% من التسجيل" : $"atrial fibrillation {af}% of the recording");
			return t;
		}

		/// The simulated station's report: a one-page PDF, marked as a demonstration on its first line.
		public const int WrapAt = 84;   // Helvetica 11 pt across the 483 pt between the margins

		public static IEnumerable<string> Wrap(string line, int width)
		{
			if (line.Length <= width) { yield return line; yield break; }
			var cur = new StringBuilder();
			foreach (var w in line.Split(' '))
			{
				var word = w;
				while (word.Length > width) { if (cur.Length > 0) { yield return cur.ToString(); cur.Clear(); } yield return word[..width]; word = word[width..]; }
				if (cur.Length > 0 && cur.Length + 1 + word.Length > width) { yield return cur.ToString(); cur.Clear(); }
				if (cur.Length > 0) cur.Append(' ');
				cur.Append(word);
			}
			if (cur.Length > 0) yield return cur.ToString();
		}

		public static byte[] SimulatedPdf(string studyNo, string mrn, IReadOnlyList<string> lines, DateTime nowUtc)
		{
			var text = new List<string> { SimulatedTitle, "", "Study " + studyNo + "   File number " + mrn, "Analysed " + nowUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC", "" };
			foreach (var l in lines) text.AddRange(Wrap(l, WrapAt));   // the page is 595 pt wide: a long line is cut at a word, never off the page
			static string Esc(string s)
			{
				var a = new string(s.Select(ch => ch < 32 || ch > 126 ? '?' : ch).ToArray());   // the standard font is Latin only
				return a.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
			}
			var content = new StringBuilder("BT /F1 12 Tf 56 790 Td 16 TL\n");
			for (int i = 0; i < text.Count; i++) content.Append(i == 0 ? "/F1 14 Tf " : "").Append('(').Append(Esc(text[i])).Append(") Tj T*").Append(i == 0 ? " /F1 11 Tf" : "").Append('\n');
			content.Append("ET");
			var stream = content.ToString();
			var objs = new[]
			{
				"<< /Type /Catalog /Pages 2 0 R >>",
				"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
				"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
				"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
				"<< /Length " + Encoding.ASCII.GetByteCount(stream) + " >>\nstream\n" + stream + "\nendstream",
			};
			var pdf = new StringBuilder("%PDF-1.4\n"); var offsets = new List<int>();
			for (int i = 0; i < objs.Length; i++) { offsets.Add(Encoding.ASCII.GetByteCount(pdf.ToString())); pdf.Append(i + 1).Append(" 0 obj\n").Append(objs[i]).Append("\nendobj\n"); }
			int xref = Encoding.ASCII.GetByteCount(pdf.ToString());
			pdf.Append("xref\n0 ").Append(objs.Length + 1).Append("\n0000000000 65535 f \n");
			foreach (var o in offsets) pdf.Append(o.ToString("0000000000", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
			pdf.Append("trailer\n<< /Size ").Append(objs.Length + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
			return Encoding.ASCII.GetBytes(pdf.ToString());
		}
	}

	public sealed class HospitalHolterReportService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly IPlatformDocumentService _docs;
		private readonly IDocumentStorage _storage;
		public HospitalHolterReportService(CrossDbContext db, IHospitalAccessService access, IPlatformDocumentService docs, IDocumentStorage storage)
		{ _db = db; _access = access; _docs = docs; _storage = storage; }

		private static IQueryable<PlatformDocument> Docs(CrossDbContext db, int co) => db.Set<PlatformDocument>().AsNoTracking()
			.Where(d => d.CompanyID == co && d.EntityType == EntityRegistry.HospitalPatient && d.Status == "Active" && d.Metadata != null && d.Metadata.StartsWith(HospitalHolterRules.Prefix));

		/// The studies of these patients that have a Holter report on the record.
		public static async Task<HashSet<int>> ReportedAsync(CrossDbContext db, int co, IReadOnlyCollection<int> patientIds, CancellationToken ct = default)
		{
			if (patientIds.Count == 0) return new();
			var tags = await Docs(db, co).Where(d => patientIds.Contains((int)d.EntityId)).Select(d => d.Metadata).ToListAsync(ct);
			return tags.Select(HospitalHolterRules.StudyOf).OfType<int>().ToHashSet();
		}

		/// Keeps a Holter report (PDF) on the patient's record, tagged with its study: from the station's message or
		/// attached by a member of staff, checked with the rights of whoever sends it.
		public async Task<HospitalResult> FileAsync(BusinessContext ctx, int studyId, byte[] pdf, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Consult, null, ct)) return HospitalResult.Fail("forbidden");
			if (pdf.Length == 0 || pdf.Length > HospitalHolterRules.MaxBytes) return HospitalResult.Fail(HospitalHolterRules.TooLarge);
			if (!HospitalHolterRules.IsPdf(pdf)) return HospitalResult.Fail(HospitalHolterRules.NotPdf);
			var study = await _db.Set<HospitalCardioStudy>().AsNoTracking().FirstOrDefaultAsync(s => s.ID == studyId && s.CompanyId == ctx.CompanyId, ct);
			if (study == null) return HospitalResult.Fail("not_found");
			if (study.Kind != HospitalCardioKind.Holter) return HospitalResult.Fail(HospitalHolterRules.NotHolter);
			if (study.Status != HospitalCardioStatus.Requested) return HospitalResult.Fail(HospitalHolterRules.Reported);
			var r = await _docs.UploadAsync(new DocumentUploadRequest
			{
				EntityType = EntityRegistry.HospitalPatient, EntityId = study.PatientId, FileName = study.StudyNo + "-holter.pdf",
				ContentType = HospitalHolterRules.ContentType, Metadata = HospitalHolterRules.Metadata(study.ID), Reason = "Holter report: " + study.StudyNo,
			}, new MemoryStream(pdf), ct);
			if (!r.Ok) return HospitalResult.Fail(r.ReasonCode == DocumentAccessReasons.Allowed ? "The change could not be saved" : "forbidden");
			return HospitalResult.Success(study.ID);
		}

		private async Task<long?> DocOfAsync(int co, int studyId, int patientId, CancellationToken ct) =>
			await Docs(_db, co).Where(d => d.EntityId == patientId && d.Metadata == HospitalHolterRules.Metadata(studyId))
				.OrderByDescending(d => d.Id).Select(d => (long?)d.Id).FirstOrDefaultAsync(ct);

		/// A study's report for staff who may read the clinical record; null when there is none (or it is refused).
		public async Task<Stream?> OpenAsync(BusinessContext ctx, int studyId, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.ClinicalRead, null, ct)) return null;
			var pid = await _db.Set<HospitalCardioStudy>().AsNoTracking().Where(s => s.ID == studyId && s.CompanyId == ctx.CompanyId).Select(s => (int?)s.PatientId).FirstOrDefaultAsync(ct);
			if (pid is not int p || await DocOfAsync(ctx.CompanyId, studyId, p, ct) is not long doc) return null;
			var f = await _docs.OpenCurrentAsync(doc, ct);   // the platform authorises the reader on the patient's record
			return f?.Content;
		}

		/// A study's report in the remote exam room: only a study of the exam's own patient.
		public async Task<Stream?> RoomOpenAsync(HospitalExamRoom room, int studyId, CancellationToken ct = default)
		{
			int co = room.Session.CompanyId, pid = room.Grant.PatientId;
			if (!await _db.Set<HospitalCardioStudy>().AsNoTracking().AnyAsync(s => s.ID == studyId && s.CompanyId == co && s.PatientId == pid && s.Kind == HospitalCardioKind.Holter, ct)) return null;
			if (await DocOfAsync(co, studyId, pid, ct) is not long doc) return null;
			var vid = await _db.Set<PlatformDocument>().AsNoTracking().Where(d => d.Id == doc).Select(d => d.CurrentVersionId).FirstOrDefaultAsync(ct);
			var key = vid is long v ? await _db.Set<PlatformDocumentVersion>().AsNoTracking().Where(x => x.Id == v && x.CompanyID == co && x.DocumentId == doc).Select(x => x.StorageKey).FirstOrDefaultAsync(ct) : null;
			if (!StorageKey.TryParse(key, out var k)) return null;
			return await _storage.OpenReadAsync(k, ct);
		}
	}
}
