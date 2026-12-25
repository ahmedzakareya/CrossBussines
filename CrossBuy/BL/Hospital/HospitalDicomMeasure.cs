using System.Globalization;
using CrossBuy.BL.Documents;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using FellowOakDicom;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL — THE ULTRASOUND MACHINE'S OWN MEASUREMENTS (p118). An ultrasound machine sends, with its pictures, the
	// OB-GYN Ultrasound Procedure Report it writes itself (DICOM PS3.16 TID 5000, in a Comprehensive or Enhanced SR). It is
	// read into the imaging order's measurements, per fetus, instead of a person copying them from the console:
	//   · the order is found by the one path the pictures take (HospitalImagingInbound.OrderForAsync); an ultrasound order only;
	//   · the report itself is kept in the File Manager under the order, its SHA-256 taken from the same bytes;
	//   · only UCUM units that convert exactly are read; a value outside what a fetus can measure is refused, never clipped;
	//   · a report that cannot be applied is still KEPT, the machine is answered Success, and the refusal stays on the order.
	// A second report for one order (as the dose, p117): the same SOP again is a resend (nothing changes); a report naming
	// the applied one as its predecessor (0040,A360) replaces it; any other is kept and NOT applied.
	// The codes, as DICOM PS3.16 prints them (read 2026-12-25):
	//   CID 12005 Fetal Biometry Measurement: 11820-8 BPD, 11984-2 HC, 11979-2 AC, 11963-6 FL (in TID 5008 Biometry Groups)
	//   CID 12009 Early Gestation Biometry Measurement: 11957-8 Crown Rump Length (TID 5011)
	//   CID 12019 OB-GYN Fetus Summary: 11727-5 Estimated Weight, 11888-5 Composite Ultrasound Age (TID 5003, 125008)
	//   TID 1008 Subject Context, Fetus: 11951-1 Fetus ID or 121030 Subject ID (TEXT); 55281-0 or 11878-6 Number of Fetuses
	// The gestational age each Biometry Group derives from its own measurement (18185-9) is not read: the machine's
	// composite age (11888-5) is the one it reports for the fetus.
	// ==========================================================================================

	/// One measurement as read: the fetus it is of ("1" when the report has a single unnamed fetus), the measure
	/// (HospitalRadMeasure), and its value in the measure's unit (mm, g or days).
	public sealed record HospitalUsMeasureRead(string Fetus, string Measure, decimal Value);

	public sealed record HospitalUsReport(IReadOnlyList<HospitalUsMeasureRead> Measures, int FetusCount);

	public static class HospitalDicomMeasureRules
	{
		/// Enhanced SR and Comprehensive SR: the SOP classes an OB-GYN report travels in.
		public static readonly IReadOnlyList<string> SopClasses = new[] { "1.2.840.10008.5.1.4.1.1.88.22", "1.2.840.10008.5.1.4.1.1.88.33" };
		public const string Metadata = "{\"hospital\":\"rad-us-measure\"}";
		public const int MaxDepth = 24, MaxItems = 200_000, MaxFetuses = 8, FetusIdMax = 16;

		public const string NoSop = "The measurement report has no SOP Instance UID";
		public const string NoTables = "The ultrasound measurement tables are not installed yet (hospital_rad_us_measure.sql)";
		public const string FiledElsewhere = "This measurement report is already filed on another order";
		public const string NotUltrasound = "Measurements from an ultrasound report fit an ultrasound order only";
		public const string NotOb = "This is not an obstetric ultrasound report (TID 5000)";
		public const string NoUnit = "A measurement has no UCUM unit";
		public const string UnknownUnit = "A measurement is in a unit that is not read ({0})";
		public const string Unreadable = "A measurement cannot be read as a number";
		public const string OutOfRange = "The {0} of {1} is outside what a fetus can measure ({2} to {3} {4})";
		public const string Several = "The report gives several {0} values for fetus {1} and does not say which one it chose";
		public const string NoFetusId = "The report has more than one fetus and a measurement names none";
		public const string LongFetusId = "A fetus ID is longer than 16 characters";
		public const string TooManyFetuses = "The report has more than 8 fetuses";
		public const string NoMeasures = "The report gives none of the measurements read (BPD, HC, AC, FL, CRL, EFW, GA)";
		public const string TooBig = "The report is too large or too deeply nested to read";
		public const string Another = "Another measurement report arrived for this order and was not applied; the first is kept";

		/// The concept each measure is read from.
		public static readonly IReadOnlyDictionary<string, string> Codes = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["11820-8"] = HospitalRadMeasure.Bpd, ["11984-2"] = HospitalRadMeasure.Hc, ["11979-2"] = HospitalRadMeasure.Ac, ["11963-6"] = HospitalRadMeasure.Fl,
			["11957-8"] = HospitalRadMeasure.Crl, ["11727-5"] = HospitalRadMeasure.Efw, ["11888-5"] = HospitalRadMeasure.Ga,
		};
		private static readonly HashSet<string> FetusIdCodes = new(StringComparer.Ordinal) { "11951-1", "121030" };
		private static readonly HashSet<string> FetusCountCodes = new(StringComparer.Ordinal) { "55281-0", "11878-6" };
		private const string Derivation = "121401";

		public static readonly IReadOnlyDictionary<string, decimal> Mm = new Dictionary<string, decimal>(StringComparer.Ordinal) { ["mm"] = 1m, ["cm"] = 10m, ["m"] = 1000m };
		public static readonly IReadOnlyDictionary<string, decimal> Grams = new Dictionary<string, decimal>(StringComparer.Ordinal) { ["g"] = 1m, ["kg"] = 1000m };
		public static readonly IReadOnlyDictionary<string, decimal> Days = new Dictionary<string, decimal>(StringComparer.Ordinal) { ["d"] = 1m, ["wk"] = 7m };

		public static IReadOnlyDictionary<string, decimal> UnitsOf(string measure) =>
			measure == HospitalRadMeasure.Efw ? Grams : measure == HospitalRadMeasure.Ga ? Days : Mm;

		/// What a fetus can measure, in mm, g and days. A value outside is refused, never clipped: it is a unit or typing
		/// error, not a fetus. The bounds are an envelope set wider than the extremes of the published charts, so that a
		/// real fetus - a very small or very large one, or a hydrocephalic head - is never refused:
		///   BPD, HC, AC, FL: Hadlock FP et al., Radiology 1984;152:497-501 (12 to 42 weeks: BPD about 17-97 mm,
		///                    HC 68-352 mm, AC 56-382 mm, FL 7-80 mm);
		///   CRL:             Robinson HP, Fleming JEE, Br J Obstet Gynaecol 1975;82:702-710 (about 3-85 mm, 6 to 14 weeks);
		///   EFW:             Hadlock FP et al., Radiology 1991;181:129-133 (10 to 40 weeks, up to about 4.6 kg at the
		///                    90th centile; live births above 6 kg are recorded);
		///   GA:              4 to 45 weeks, the span of an ultrasound in pregnancy.
		/// The numbers are pinned in HospitalDicomMeasureTests.
		public static readonly IReadOnlyDictionary<string, (decimal Min, decimal Max)> Ranges = new Dictionary<string, (decimal, decimal)>(StringComparer.Ordinal)
		{
			[HospitalRadMeasure.Bpd] = (5m, 140m), [HospitalRadMeasure.Hc] = (20m, 500m), [HospitalRadMeasure.Ac] = (15m, 500m),
			[HospitalRadMeasure.Fl] = (2m, 100m), [HospitalRadMeasure.Crl] = (1m, 100m), [HospitalRadMeasure.Efw] = (5m, 8000m),
			[HospitalRadMeasure.Ga] = (28m, 315m),
		};

		public static string UnitOf(string measure) => measure == HospitalRadMeasure.Efw ? "g" : measure == HospitalRadMeasure.Ga ? "d" : "mm";

		/// Stored at the measure's own precision: a length to 0.1 mm, a weight to the gram, an age to the day.
		public static decimal Round(string measure, decimal v) =>
			measure is HospitalRadMeasure.Efw or HospitalRadMeasure.Ga ? Math.Round(v, 0, MidpointRounding.AwayFromZero)
				: Math.Round(v, 1, MidpointRounding.AwayFromZero) + 0.0m;   // 75 reads 75.0, as the column (decimal(9,1)) gives it back

		private sealed record Item(DicomDataset Ds, string? Code, string? Fetus);

		/// An OB-GYN Ultrasound Procedure Report in an Enhanced or Comprehensive SR: TID 5000 named, or its document title
		/// (125000, DCM). The store routes only these here; every other structured report is filed as before p118.
		public static bool IsOb(DicomDataset ds)
		{
			if (!SopClasses.Contains(ds.GetSingleValueOrDefault<string?>(DicomTag.SOPClassUID, null)?.Trim() ?? "")) return false;
			string? template = ds.TryGetSequence(DicomTag.ContentTemplateSequence, out var ts) && ts.Items.Count > 0
				? ts.Items[0].GetSingleValueOrDefault<string?>(DicomTag.TemplateIdentifier, null)?.Trim() : null;
			return template == "5000" || Code(ds, DicomTag.ConceptNameCodeSequence) == "125000";
		}

		/// Reads an OB-GYN report: its measurements per fetus, or why it is refused (never both).
		public static (HospitalUsReport? Report, string? Refusal) Read(DicomDataset ds)
		{
			string? template = ds.TryGetSequence(DicomTag.ContentTemplateSequence, out var ts) && ts.Items.Count > 0
				? ts.Items[0].GetSingleValueOrDefault<string?>(DicomTag.TemplateIdentifier, null)?.Trim() : null;
			if (template != "5000" && Code(ds, DicomTag.ConceptNameCodeSequence) != "125000") return (null, NotOb);
			var items = new List<Item>();
			var (ok, err) = Walk(ds, null, 0, items);
			if (err != null) return (null, err);
			if (!ok) return (null, TooBig);

			int stated = 0;
			foreach (var c in items.Where(i => i.Code != null && FetusCountCodes.Contains(i.Code)))
				if (c.Ds.TryGetSequence(DicomTag.MeasuredValueSequence, out var mv) && mv.Items.Count > 0
					&& decimal.TryParse(mv.Items[0].GetSingleValueOrDefault<string?>(DicomTag.NumericValue, null)?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
					&& n >= 0 && n <= 100)
					stated = Math.Max(stated, (int)n);

			var found = new List<(string? Fetus, string Measure, decimal Value, bool Chosen)>();
			foreach (var it in items)
			{
				if (it.Code == null || !Codes.TryGetValue(it.Code, out var measure)) continue;
				var (v, why) = Num(it.Ds, UnitsOf(measure));
				if (why != null) return (null, why);
				if (v == null) continue;
				found.Add((it.Fetus, measure, v.Value, Chosen(it.Ds)));
			}
			if (found.Count == 0) return (null, NoMeasures);

			var named = found.Where(f => f.Fetus != null).Select(f => f.Fetus!).Distinct(StringComparer.Ordinal).ToList();
			if (named.Count > MaxFetuses || stated > MaxFetuses) return (null, TooManyFetuses);
			bool several = named.Count > 1 || stated > 1;
			if (several && found.Any(f => f.Fetus == null)) return (null, NoFetusId);
			// one fetus named: an unnamed item is that fetus's, unless the named one already has that measure (then it may be
			// another fetus's, which cannot be told)
			if (named.Count == 1 && found.Any(f => f.Fetus == null && found.Any(n => n.Fetus != null && n.Measure == f.Measure))) return (null, NoFetusId);
			string single = named.Count == 1 ? named[0] : "1";

			var measures = new List<HospitalUsMeasureRead>();
			foreach (var g in found.GroupBy(f => (Fetus: f.Fetus ?? single, f.Measure)))
			{
				var vals = g.ToList();
				decimal v;
				if (vals.Count == 1) v = vals[0].Value;
				else if (vals.Count(x => x.Chosen) == 1) v = vals.Single(x => x.Chosen).Value;
				else if (vals.Select(x => Round(g.Key.Measure, x.Value)).Distinct().Count() == 1) v = vals[0].Value;
				else return (null, string.Format(Several, g.Key.Measure, g.Key.Fetus));
				var (min, max) = Ranges[g.Key.Measure];
				v = Round(g.Key.Measure, v);
				if (v < min || v > max)
					return (null, string.Format(OutOfRange, g.Key.Measure, g.Key.Fetus, min.ToString(CultureInfo.InvariantCulture), max.ToString(CultureInfo.InvariantCulture), UnitOf(g.Key.Measure)));
				measures.Add(new HospitalUsMeasureRead(g.Key.Fetus, g.Key.Measure, v));
			}
			int fetuses = Math.Max(stated, measures.Select(m => m.Fetus).Distinct(StringComparer.Ordinal).Count());
			return (new HospitalUsReport(measures.OrderBy(m => m.Fetus, StringComparer.Ordinal).ThenBy(m => HospitalRadMeasure.All.ToList().IndexOf(m.Measure)).ToList(), fetuses), null);
		}

		/// The SOP Instance UIDs a report names as its predecessors (the same reading as the dose report's).
		public static IReadOnlyCollection<string> Predecessors(DicomDataset ds) => HospitalDicomDoseRules.Predecessors(ds);

		/// What a report does to the order's measurements: the dose report's rule (a), on the applied report.
		public static string Decide(string? appliedSop, string sop, bool sameSopFiledHere, IReadOnlyCollection<string> predecessors, bool readable)
		{
			if (sameSopFiledHere) return HospitalDoseMove.Resend;
			if (!readable) return HospitalDoseMove.NotApplied;
			if (appliedSop == null) return HospitalDoseMove.Fill;
			return predecessors.Contains(appliedSop) ? HospitalDoseMove.Amend : HospitalDoseMove.NotApplied;
		}

		public static string Describe(IEnumerable<HospitalUsMeasureRead> ms) =>
			string.Join("; ", ms.GroupBy(m => m.Fetus).Select(g => "fetus " + g.Key + ": " +
				string.Join(", ", g.Select(m => m.Measure + " " + m.Value.ToString(CultureInfo.InvariantCulture) + " " + UnitOf(m.Measure)))));

		public static string Clip(string? s, int max) => HospitalDicomDoseRules.Clip(s, max);

		/// Collects every content item with the fetus it is of: a container whose own items carry a Fetus ID (or Subject ID)
		/// names the fetus of everything under it.
		private static (bool Ok, string? Refusal) Walk(DicomDataset ds, string? fetus, int depth, List<Item> into)
		{
			if (depth > MaxDepth) return (false, null);
			if (!ds.TryGetSequence(DicomTag.ContentSequence, out var seq)) return (true, null);
			foreach (var it in seq.Items)
			{
				var code = Code(it, DicomTag.ConceptNameCodeSequence);
				if (code == null || !FetusIdCodes.Contains(code)) continue;
				var id = it.GetSingleValueOrDefault<string?>(DicomTag.TextValue, null)?.Trim();
				if (string.IsNullOrEmpty(id)) continue;
				if (id.Length > FetusIdMax) return (false, LongFetusId);
				fetus = id;
			}
			foreach (var it in seq.Items)
			{
				if (into.Count >= MaxItems) return (false, null);
				into.Add(new Item(it, Code(it, DicomTag.ConceptNameCodeSequence), fetus));
				var (ok, why) = Walk(it, fetus, depth + 1, into);
				if (!ok || why != null) return (ok, why);
			}
			return (true, null);
		}

		private static string? Code(DicomDataset ds, DicomTag seqTag) =>
			ds.TryGetSequence(seqTag, out var s) && s.Items.Count > 0 ? s.Items[0].GetSingleValueOrDefault<string?>(DicomTag.CodeValue, null)?.Trim() : null;

		/// A value the machine marks with a Derivation (121401) is the one it chose among several of one measure.
		private static bool Chosen(DicomDataset ds)
		{
			if (!ds.TryGetSequence(DicomTag.ContentSequence, out var seq)) return false;
			return seq.Items.Any(i => Code(i, DicomTag.ConceptNameCodeSequence) == Derivation);
		}

		/// A NUM item's value in the measure's unit; (null, null) when it holds no value.
		private static (decimal? Value, string? Refusal) Num(DicomDataset item, IReadOnlyDictionary<string, decimal> units)
		{
			if (!item.TryGetSequence(DicomTag.MeasuredValueSequence, out var mv) || mv.Items.Count == 0) return (null, null);
			var m = mv.Items[0];
			if (!m.TryGetString(DicomTag.NumericValue, out var text) || string.IsNullOrWhiteSpace(text)) return (null, null);
			text = text.Trim();
			if (text.Contains('\\')) return (null, Unreadable);
			if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return (null, Unreadable);
			if (!m.TryGetSequence(DicomTag.MeasurementUnitsCodeSequence, out var us) || us.Items.Count == 0) return (null, NoUnit);
			var scheme = us.Items[0].GetSingleValueOrDefault<string?>(DicomTag.CodingSchemeDesignator, null)?.Trim();
			var unit = us.Items[0].GetSingleValueOrDefault<string?>(DicomTag.CodeValue, null)?.Trim();
			if (scheme != "UCUM" || string.IsNullOrEmpty(unit)) return (null, NoUnit);
			if (!units.TryGetValue(unit, out var f)) return (null, string.Format(UnknownUnit, Clip(unit, 16)));
			try { return (v * f, null); } catch (OverflowException) { return (null, Unreadable); }
		}
	}

	/// p118: an OB-GYN report from the store port, filed on its order. The interface has been opened (company bound) by the caller.
	public static class HospitalRadMeasureIntake
	{
		public static async Task<HospitalDicomStoreOutcome> FileAsync(IServiceProvider sp, HospitalInterface i, BusinessContext ctx, string callingAe, DicomFile file, CancellationToken ct)
		{
			var ds = file.Dataset;
			string control = HospitalDicomStoreRules.Control(ds);
			async Task<HospitalDicomStoreOutcome> Refuse(string why)
			{
				await HospitalInterfaceInbound.LoggedAsync(sp, i, HospitalInterfaceChannel.Dicom, control, "AR", why, ct);
				return new(false, why);
			}
			static string? T(string? s) { s = s?.Trim(); return string.IsNullOrEmpty(s) ? null : s; }
			var sop = T(ds.GetSingleValueOrDefault<string?>(DicomTag.SOPInstanceUID, null));
			if (sop == null || sop.Length > 64) return await Refuse(HospitalDicomMeasureRules.NoSop);
			// the same right a person's report on the order needs
			if (!await sp.GetRequiredService<IHospitalAccessService>().CanAsync(ctx, HospitalActions.Rad, null, ct)) return await Refuse(HospitalImagingInboundRules.NoImagingRights);
			var acc = T(ds.GetSingleValueOrDefault<string?>(DicomTag.AccessionNumber, null));
			if (acc == null) return await Refuse(HospitalImagingInboundRules.NoAccession);
			var (order, refused) = await HospitalImagingInbound.OrderForAsync(sp, ctx, acc, T(ds.GetSingleValueOrDefault<string?>(DicomTag.PatientID, null)), acc, ct);
			if (order == null) return await Refuse(refused!);
			if (order.Modality != HospitalRadModality.Ultrasound) return await Refuse(HospitalDicomMeasureRules.NotUltrasound);

			var db = sp.GetRequiredService<CrossDbContext>();
			HospitalRadMeasureReport? applied;
			try
			{
				var filed = await db.Set<HospitalRadMeasureReport>().AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId && x.SopInstanceUid == sop).Select(x => (int?)x.RadOrderId).FirstOrDefaultAsync(ct);
				if (filed is int on && on != order.Id) return await Refuse(HospitalDicomMeasureRules.FiledElsewhere);
				if (filed != null)
				{
					await HospitalInterfaceInbound.LoggedAsync(sp, i, HospitalInterfaceChannel.Dicom, control, "AA", "Measurement report already filed (sent again): nothing changed", ct);
					return new(true, null);
				}
				applied = await db.Set<HospitalRadMeasureReport>().FirstOrDefaultAsync(x => x.CompanyId == ctx.CompanyId && x.RadOrderId == order.Id && x.Applied, ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { db.ChangeTracker.Clear(); return await Refuse(HospitalDicomMeasureRules.NoTables); }

			// read before anything is kept; a refusal of content is kept and shown, not thrown back at the machine
			var (report, why) = HospitalDicomMeasureRules.Read(ds);
			var move = HospitalDicomMeasureRules.Decide(applied?.SopInstanceUid, sop, false, HospitalDicomMeasureRules.Predecessors(ds), report != null);

			var buffer = new MemoryStream();
			await file.SaveAsync(buffer);
			if (buffer.Length > HospitalRadImageRules.DicomMaxBytes) return await Refuse("A file is up to 60 MB");
			var sha256 = HospitalRadImageRules.Sha256(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
			buffer.Position = 0;
			var doc = await sp.GetRequiredService<IPlatformDocumentService>().UploadAsync(new DocumentUploadRequest
			{
				EntityType = EntityRegistry.HospitalRadOrder, EntityId = order.Id, FileName = HospitalDicomMeasureRules.Clip(sop, 190) + ".dcm",
				ContentType = HospitalRadImageRules.Dicom, Metadata = HospitalDicomMeasureRules.Metadata, Reason = "Ultrasound measurement report",
			}, buffer, ct);
			if (!doc.Ok) return await Refuse(doc.ReasonCode is "store_failed" ? "The change could not be saved" : HospitalImagingInboundRules.NoFileRights);

			var nowUtc = DateTime.UtcNow;
			var row = new HospitalRadMeasureReport
			{
				CompanyId = ctx.CompanyId, RadOrderId = order.Id, PatientId = order.PatientId, CallingAe = HospitalDicomMeasureRules.Clip(callingAe, 16),
				SopInstanceUid = sop, DocumentId = doc.DocumentId, SizeBytes = (int)buffer.Length, Sha256 = sha256, ReceivedAt = nowUtc,
				FetusCount = report?.FetusCount, MeasureCount = report?.Measures.Count ?? 0,
			};
			string ack, detail;
			if (move == HospitalDoseMove.NotApplied)
			{
				var reason = report == null ? why! : HospitalDicomMeasureRules.Another;
				row.Refusal = HospitalDicomMeasureRules.Clip(reason, 200);
				(ack, detail) = ("AE", $"Measurement report kept in the File Manager (document {doc.DocumentId}), not applied: {reason}");
			}
			else
			{
				row.Applied = true;
				row.ReplacesSop = move == HospitalDoseMove.Amend ? applied!.SopInstanceUid : null;
				var now = HospitalDicomMeasureRules.Describe(report!.Measures);
				detail = move == HospitalDoseMove.Amend ? $"Amended measurements filed: {now}. They replace report {applied!.SopInstanceUid}" : $"Measurements filed: {now}";
				ack = "AA";
			}

			await using var tx = await db.Database.BeginTransactionAsync(ct);
			try
			{
				if (move == HospitalDoseMove.Amend) { applied!.Applied = false; await db.SaveChangesAsync(ct); }   // one applied report per order (the filtered unique key)
				db.Add(row);
				await db.SaveChangesAsync(ct);
				if (row.Applied)
					foreach (var m in report!.Measures)
						db.Add(new HospitalRadMeasurement { CompanyId = ctx.CompanyId, ReportId = row.ID, RadOrderId = order.Id, SopInstanceUid = sop, Fetus = m.Fetus, Measure = m.Measure, Value = m.Value });
				db.Add(HospitalInterfaceHealthRules.LogRow(i, HospitalInterfaceChannel.Dicom, control, ack, HospitalDicomMeasureRules.Clip(detail, 500), nowUtc));
				await db.SaveChangesAsync(ct);
				await tx.CommitAsync(ct);
			}
			catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
			{
				// the same report on two associations at once (a resend), or two reports for one order at the same moment: one
				// won and this one changed nothing; its file stays in the File Manager
				await tx.RollbackAsync(ct);
				db.ChangeTracker.Clear();
				await HospitalInterfaceInbound.LoggedAsync(sp, i, HospitalInterfaceChannel.Dicom, control, "AE",
					$"Measurement report kept in the File Manager (document {doc.DocumentId}), not applied: another report for this order was filed at the same moment", ct);
			}
			return new(true, null);
		}
	}
}
