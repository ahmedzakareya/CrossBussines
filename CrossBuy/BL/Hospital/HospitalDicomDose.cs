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
	// HOSPITAL — THE MACHINE'S OWN RADIATION DOSE REPORT (p117, SQL-167). A CT or X-ray machine sends a DICOM X-Ray
	// Radiation Dose SR (SOP class 1.2.840.10008.5.1.4.1.1.88.67) to the store port with its pictures. It fills the
	// order's dose that H243 keeps (HospitalRadDoses), instead of a person typing it from the console:
	//   · the order is found by the one path the pictures take (HospitalImagingInbound.OrderForAsync);
	//   · the report itself is kept in the File Manager under the order, its SHA-256 taken from the same bytes;
	//   · only UCUM units that are exact powers of ten of what H243 keeps are read; anything else is refused, never guessed;
	//   · a report that cannot be applied is still KEPT and the machine is answered Success (we hold its object: a failure
	//     would make it send for ever); the refusal stays on the order for a person to see.
	// A second report for one order (rule a): the same SOP again is a resend (nothing changes); a report naming the kept one
	// as its predecessor (0040,A360) is an amendment and replaces it; any other is kept and NOT applied - the rows keep no
	// irradiation event UIDs, so two reports cannot be proven not to overlap, and adding them could double a dose.
	// A machine report replacing a person's entry (rule b): the interface log line, saved with the row, keeps the old values,
	// who entered them and when.
	// ==========================================================================================

	/// What a dose report says, in H243's units: CTDIvol mGy, DLP mGy·cm, DAP Gy·cm², dose at the reference point mGy.
	public sealed record HospitalRdsr(bool Ct, decimal? CtdiVol, decimal? Dlp, bool DlpSummed, decimal? Dap, decimal? DoseRpMgy, int? FluoroSeconds,
		int EventCount, string Region, string? MachineRegion);

	public static class HospitalDoseMove
	{
		public const string Fill = "Fill";               // no values yet: the report's become the order's dose
		public const string ReplaceManual = "Replace";   // a person's entry gives way to the machine's (its values go to the log)
		public const string Amend = "Amend";             // the machine corrected its own report (predecessor named)
		public const string Resend = "Resend";           // this very report again: nothing changes
		public const string NotApplied = "NotApplied";   // kept in the File Manager; the order's values do not change
	}

	public static class HospitalDicomDoseRules
	{
		public const string SopClass = "1.2.840.10008.5.1.4.1.1.88.67";   // X-Ray Radiation Dose SR Storage
		public const string Metadata = "{\"hospital\":\"rad-dose\"}";
		public const int MaxEvents = 2000;
		private const int MaxItems = 200_000;   // every content item walked, all levels: a report cannot make the reader work without end
		private const int MaxDepth = 24;

		public const string NoSop = "The dose report has no SOP Instance UID";
		public const string NoTables = "The machine dose columns are not installed yet (hospital_rad_dose_machine.sql)";
		public const string FiledElsewhere = "This dose report is already filed on another order";
		public const string NoIonising = "This exam uses no ionising radiation";
		public const string NotDose = "This is not a CT or projection X-ray dose report";
		public const string WrongKind = "A {0} dose report does not fit a {1} order";
		public const string NoUnit = "A dose value has no UCUM unit";
		public const string UnknownUnit = "A dose value is in a unit that is not read ({0})";
		public const string Unreadable = "A dose value cannot be read as a number";
		public const string Negative = "A dose value is negative";
		public const string TooMany = "The report has more than 2000 irradiation events";
		public const string TooBig = "The report is too large or too deeply nested to read";
		public const string Disagree = "The report's {0} total disagrees with the sum of its events";
		public const string NoDlp = "The CT dose report gives no DLP";
		public const string NoDap = "The X-ray dose report gives no dose-area product total";
		public const string Another = "Another dose report arrived for this order and was not applied; the first is kept";

		// UCUM codes read, and the exact power of ten to H243's unit. Nothing else (no minutes, no rads) is converted.
		public static readonly IReadOnlyDictionary<string, decimal> DoseMgy = new Dictionary<string, decimal>(StringComparer.Ordinal) { ["mGy"] = 1m, ["Gy"] = 1000m, ["uGy"] = 0.001m };
		public static readonly IReadOnlyDictionary<string, decimal> DlpMgyCm = new Dictionary<string, decimal>(StringComparer.Ordinal) { ["mGy.cm"] = 1m, ["Gy.cm"] = 1000m, ["mGy.mm"] = 0.1m };
		public static readonly IReadOnlyDictionary<string, decimal> DapGyCm2 = new Dictionary<string, decimal>(StringComparer.Ordinal)
		{
			["Gy.m2"] = 10000m, ["mGy.m2"] = 10m, ["uGy.m2"] = 0.01m, ["Gy.cm2"] = 1m, ["dGy.cm2"] = 0.1m, ["cGy.cm2"] = 0.01m, ["mGy.cm2"] = 0.001m, ["uGy.cm2"] = 0.000001m,
		};
		public static readonly IReadOnlyDictionary<string, decimal> Seconds = new Dictionary<string, decimal>(StringComparer.Ordinal) { ["s"] = 1m, ["ms"] = 0.001m };

		/// The target regions a machine names (SNOMED CT, and the older SNOMED-RT codes DICOM still allows) that are one of
		/// H243's regions. Any other is kept as the machine said it, and the order shows «choose the region».
		public static readonly IReadOnlyDictionary<string, string> RegionCodes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
		{
			["69536005"] = "Head", ["12738006"] = "Head", ["T-D1100"] = "Head",
			["45048000"] = "Neck", ["T-D1600"] = "Neck",
			["51185008"] = "Chest", ["T-D3000"] = "Chest",
			["818981001"] = "AbdPelvis", ["T-D4000"] = "AbdPelvis", ["816092008"] = "AbdPelvis", ["T-D6000"] = "AbdPelvis",
			["416775004"] = "ChestAbdPelvis",
			["421060004"] = "Spine",
		};

		// DICOM concept codes (DCM)
		private const string CtAccumulated = "113811", CtDlpTotal = "113813", CtAcquisition = "113819", CtdiVolCode = "113830", DlpCode = "113838";
		private const string XrAccumulated = "113702", DapTotal = "113722", DoseRpTotal = "113725", FluoroTime = "113730", XrEvent = "113706", EventDap = "122130";
		private const string TargetRegion = "123014";
		private const string AcquisitionPlane = "113764";   // p126 C2: Plane A 113620, Plane B 113621, single plane 113622

		private sealed record Item(DicomDataset Ds, string? Code, string? Parent);

		/// Reads a dose report: what it says in H243's units, or why it is refused (never both).
		public static (HospitalRdsr? Report, string? Refusal) Read(DicomDataset ds)
		{
			var items = new List<Item>();
			if (!Walk(ds, null, 0, items)) return (null, TooBig);
			string? template = ds.TryGetSequence(DicomTag.ContentTemplateSequence, out var ts) && ts.Items.Count > 0
				? ts.Items[0].GetSingleValueOrDefault<string?>(DicomTag.TemplateIdentifier, null)?.Trim() : null;
			bool ct = template == "10011" || (template != "10001" && items.Any(i => i.Code == CtAccumulated));
			bool xr = !ct && (template == "10001" || items.Any(i => i.Code == XrAccumulated));
			if (!ct && !xr) return (null, NotDose);

			var events = items.Where(i => i.Code == (ct ? CtAcquisition : XrEvent)).ToList();
			if (events.Count > MaxEvents) return (null, TooMany);

			if (ct)
			{
				var (total, e1) = Num(items.FirstOrDefault(i => i.Code == CtDlpTotal), DlpMgyCm);
				if (e1 != null) return (null, e1);
				var dlps = new List<decimal?>(); var ctdis = new List<decimal>();
				foreach (var ev in events)
				{
					var under = Under(ev.Ds);
					var (d, e2) = Num(under.FirstOrDefault(i => i.Code == DlpCode), DlpMgyCm);
					var (c, e3) = Num(under.FirstOrDefault(i => i.Code == CtdiVolCode), DoseMgy);
					if ((e2 ?? e3) is string e) return (null, e);
					dlps.Add(d); if (c is decimal cv) ctdis.Add(cv);
				}
				bool allEvents = dlps.Count > 0 && dlps.All(x => x != null);
				decimal? sum = allEvents ? dlps.Sum(x => x!.Value) : null;
				if (total is decimal t && sum is decimal s && !Agree(t, s)) return (null, string.Format(Disagree, "DLP"));
				decimal? dlp = total ?? sum;
				if (dlp == null) return (null, NoDlp);
				var (region, said) = Region(events, dlps);
				return (new HospitalRdsr(true, ctdis.Count > 0 ? Math.Round(ctdis.Max(), 2, MidpointRounding.AwayFromZero) : null,
					Math.Round(dlp.Value, 1, MidpointRounding.AwayFromZero), total == null, null, null, null, events.Count, region, said), null);
			}
			else
			{
				// p126 C2 (F3): a two-plane machine writes one Accumulated X-Ray Dose container a plane (TID 10002, its
				// Acquisition Plane 113764), each with its own totals, and names each event's plane. Each plane's DAP total
				// is checked against its own events (a wrong plane is still refused), then the planes are added up.
				var planes = items.Where(i => i.Code == XrAccumulated).ToList();
				var groups = planes.Count > 1
					? planes.Select(p => (Totals: Under(p.Ds), Plane: PlaneOf(p.Ds))).ToList()
					: new List<(List<Item> Totals, string? Plane)> { (items, null) };
				var sums = new List<(decimal? Dap, decimal? Rp, decimal? Fl, string? Plane)>();
				foreach (var (totals, plane) in groups)
				{
					var (pd, e1) = Num(totals.FirstOrDefault(i => i.Code == DapTotal), DapGyCm2);
					var (pr, e2) = Num(totals.FirstOrDefault(i => i.Code == DoseRpTotal), DoseMgy);
					var (pf, e3) = Num(totals.FirstOrDefault(i => i.Code == FluoroTime), Seconds);
					if ((e1 ?? e2 ?? e3) is string e) return (null, e);
					sums.Add((pd, pr, pf, plane));
				}
				var daps = new List<decimal?>();
				foreach (var ev in events)
				{
					var (d, e4) = Num(Under(ev.Ds).FirstOrDefault(i => i.Code == EventDap), DapGyCm2);
					if (e4 != null) return (null, e4);
					daps.Add(d);
				}
				if (sums.Any(x => x.Dap == null)) return (null, NoDap);
				foreach (var x in sums)
				{
					var mine = x.Plane == null ? daps : events.Select((ev, k) => (ev, k)).Where(y => PlaneOf(y.ev.Ds) == x.Plane).Select(y => daps[y.k]).ToList();
					if (mine.Count > 0 && mine.All(d => d != null) && !Agree(x.Dap!.Value, mine.Sum(d => d!.Value))) return (null, string.Format(Disagree, "DAP"));
				}
				decimal? dap = sums.Sum(x => x.Dap!.Value);
				decimal? rp = sums.Any(x => x.Rp != null) ? sums.Sum(x => x.Rp ?? 0m) : null;
				decimal? fl = sums.Any(x => x.Fl != null) ? sums.Sum(x => x.Fl ?? 0m) : null;
				var (region, said) = Region(events, daps);
				return (new HospitalRdsr(false, null, null, false, Math.Round(dap.Value, 2, MidpointRounding.AwayFromZero),
					rp is decimal r ? Math.Round(r, 2, MidpointRounding.AwayFromZero) : null, fl is decimal f ? (int)Math.Round(f, MidpointRounding.AwayFromZero) : null,
					events.Count, region, said), null);
			}
		}

		/// A total and the sum of its events agree within 2 % (and 1 unit): machines round each event.
		public static bool Agree(decimal total, decimal sum) => Math.Abs(total - sum) <= Math.Max(1m, Math.Abs(total) * 0.02m);

		/// The SOP Instance UIDs a report names as its predecessors (Predecessor Documents Sequence, any level below it).
		public static IReadOnlyCollection<string> Predecessors(DicomDataset ds)
		{
			var found = new HashSet<string>(StringComparer.Ordinal);
			if (ds.TryGetSequence(DicomTag.PredecessorDocumentsSequence, out var pre))
				foreach (var study in pre.Items)
					if (study.TryGetSequence(DicomTag.ReferencedSeriesSequence, out var series))
						foreach (var s in series.Items)
							if (s.TryGetSequence(DicomTag.ReferencedSOPSequence, out var sops))
								foreach (var r in sops.Items)
									if (r.GetSingleValueOrDefault<string?>(DicomTag.ReferencedSOPInstanceUID, null)?.Trim() is { Length: > 0 } uid) found.Add(uid);
			return found;
		}

		/// Rule (a) and (b): what a report does to the order's dose row. Exposed for the tests.
		public static string Decide(HospitalRadDose? row, string sop, IReadOnlyCollection<string> predecessors, bool readable)
		{
			if (row?.SopInstanceUid == sop) return HospitalDoseMove.Resend;
			if (row == null) return HospitalDoseMove.Fill;
			if (!readable) return HospitalDoseMove.NotApplied;
			if (row.Source == HospitalRadDoseSource.Manual) return HospitalDoseMove.ReplaceManual;
			if (row.CtdiVol == null && row.Dlp == null && row.Dap == null) return HospitalDoseMove.Fill;   // a refused-only row
			return row.SopInstanceUid != null && predecessors.Contains(row.SopInstanceUid) ? HospitalDoseMove.Amend : HospitalDoseMove.NotApplied;
		}

		/// The values a row held, for the log line that replaces them (rule b).
		public static string Describe(HospitalRadDose d)
		{
			static string V(decimal? x) => x is decimal v ? v.ToString(CultureInfo.InvariantCulture) : "—";
			return $"{d.Region}, CTDIvol {V(d.CtdiVol)}, DLP {V(d.Dlp)}, DAP {V(d.Dap)}";
		}

		public static string Clip(string? s, int max) => s == null ? "" : s.Length <= max ? s : s[..max];

		/// p117 B2: a kept refusal as the order shows it - the resource key (the English template) and the values it was
		/// filled with (a unit, a modality: codes, never translated). An unknown text is shown as it is.
		public static (string Key, string[] Args) Shown(string refusal)
		{
			foreach (var k in Templates)
			{
				if (!k.Contains('{')) { if (refusal == k) return (k, Array.Empty<string>()); continue; }
				var rx = "^" + System.Text.RegularExpressions.Regex.Escape(k).Replace("\\{0}", "(.+?)").Replace("\\{1}", "(.+?)") + "$";
				var m = System.Text.RegularExpressions.Regex.Match(refusal, rx);
				if (m.Success) return (k, m.Groups.Cast<System.Text.RegularExpressions.Group>().Skip(1).Select(g => g.Value).ToArray());
			}
			return (refusal, Array.Empty<string>());
		}

		/// Every refusal a kept report can carry: this reader's, and H243's own range checks it passes through.
		public static readonly IReadOnlyList<string> Templates = new[]
		{
			NotDose, WrongKind, NoUnit, UnknownUnit, Unreadable, Negative, TooMany, TooBig, Disagree, NoDlp, NoDap, Another,
			"Choose the body region", "A value is outside what can be measured", "A CT dose needs its DLP", NoIonising, "Enter at least one dose value",
		};

		private static bool Walk(DicomDataset ds, string? parent, int depth, List<Item> into)
		{
			if (depth > MaxDepth || !ds.TryGetSequence(DicomTag.ContentSequence, out var seq)) return depth <= MaxDepth;
			foreach (var it in seq.Items)
			{
				if (into.Count >= MaxItems) return false;
				var code = Code(it, DicomTag.ConceptNameCodeSequence);
				into.Add(new Item(it, code, parent));
				if (!Walk(it, code, depth + 1, into)) return false;
			}
			return true;
		}

		private static List<Item> Under(DicomDataset ds) { var l = new List<Item>(); Walk(ds, null, 0, l); return l; }

		/// The Acquisition Plane (113764) a container names directly, or null.
		private static string? PlaneOf(DicomDataset ds) =>
			ds.TryGetSequence(DicomTag.ContentSequence, out var seq)
				? seq.Items.Where(i => Code(i, DicomTag.ConceptNameCodeSequence) == AcquisitionPlane).Select(i => Code(i, DicomTag.ConceptCodeSequence)).FirstOrDefault()
				: null;

		private static string? Code(DicomDataset ds, DicomTag seqTag) =>
			ds.TryGetSequence(seqTag, out var s) && s.Items.Count > 0 ? s.Items[0].GetSingleValueOrDefault<string?>(DicomTag.CodeValue, null)?.Trim() : null;

		/// A NUM item's value in the wanted unit; (null, null) when the report has no such item or it holds no value.
		private static (decimal? Value, string? Refusal) Num(Item? item, IReadOnlyDictionary<string, decimal> units)
		{
			if (item == null || !item.Ds.TryGetSequence(DicomTag.MeasuredValueSequence, out var mv) || mv.Items.Count == 0) return (null, null);
			var m = mv.Items[0];
			// one value only: a NUM's Numeric Value with several (a backslash) is not a dose
			if (!m.TryGetString(DicomTag.NumericValue, out var text) || string.IsNullOrWhiteSpace(text)) return (null, null);
			text = text.Trim();
			if (text.Contains('\\')) return (null, Unreadable);
			if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return (null, Unreadable);
			if (!m.TryGetSequence(DicomTag.MeasurementUnitsCodeSequence, out var us) || us.Items.Count == 0) return (null, NoUnit);
			var scheme = us.Items[0].GetSingleValueOrDefault<string?>(DicomTag.CodingSchemeDesignator, null)?.Trim();
			var unit = us.Items[0].GetSingleValueOrDefault<string?>(DicomTag.CodeValue, null)?.Trim();
			if (scheme != "UCUM" || string.IsNullOrEmpty(unit)) return (null, NoUnit);
			if (!units.TryGetValue(unit, out var f)) return (null, string.Format(UnknownUnit, Clip(unit, 16)));
			if (v < 0) return (null, Negative);
			try { return (v * f, null); } catch (OverflowException) { return (null, Unreadable); }
		}

		/// The region of the event that gave the most dose (the first when none says): one of H243's, or Other and what the
		/// machine said.
		private static (string Region, string? Said) Region(List<Item> events, List<decimal?> doses)
		{
			int best = -1;
			for (int k = 0; k < events.Count; k++) if (doses[k] != null && (best < 0 || doses[k] > doses[best])) best = k;
			var order = best < 0 ? events : events.Skip(best).Take(1).Concat(events);
			foreach (var ev in order)
			{
				var tr = Under(ev.Ds).FirstOrDefault(i => i.Code == TargetRegion);
				if (tr == null || !tr.Ds.TryGetSequence(DicomTag.ConceptCodeSequence, out var cs) || cs.Items.Count == 0) continue;
				var code = cs.Items[0].GetSingleValueOrDefault<string?>(DicomTag.CodeValue, null)?.Trim();
				var meaning = cs.Items[0].GetSingleValueOrDefault<string?>(DicomTag.CodeMeaning, null)?.Trim();
				if (code != null && RegionCodes.TryGetValue(code, out var r)) return (r, null);
				return ("Other", Clip(string.IsNullOrEmpty(meaning) ? code : meaning + (code != null ? " (" + code + ")" : ""), 64));
			}
			return ("Other", null);
		}
	}

	/// p117: a dose report from the store port, filed on its order. The interface has been opened (company bound) by the caller.
	public static class HospitalRadDoseIntake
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
			if (sop == null || sop.Length > 64) return await Refuse(HospitalDicomDoseRules.NoSop);
			// the same right the person's own dose entry needs (RecordDoseAsync)
			if (!await sp.GetRequiredService<IHospitalAccessService>().CanAsync(ctx, HospitalActions.Rad, null, ct)) return await Refuse(HospitalImagingInboundRules.NoImagingRights);
			var acc = T(ds.GetSingleValueOrDefault<string?>(DicomTag.AccessionNumber, null));
			if (acc == null) return await Refuse(HospitalImagingInboundRules.NoAccession);
			var (order, refused) = await HospitalImagingInbound.OrderForAsync(sp, ctx, acc, T(ds.GetSingleValueOrDefault<string?>(DicomTag.PatientID, null)), acc, ct);
			if (order == null) return await Refuse(refused!);
			if (order.Modality is HospitalRadModality.MRI or HospitalRadModality.Ultrasound) return await Refuse(HospitalDicomDoseRules.NoIonising);

			var db = sp.GetRequiredService<CrossDbContext>();
			HospitalRadDose? row;
			try
			{
				var filed = await db.Set<HospitalRadDose>().AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId && x.SopInstanceUid == sop).Select(x => (int?)x.OrderId).FirstOrDefaultAsync(ct);
				if (filed is int on && on != order.Id) return await Refuse(HospitalDicomDoseRules.FiledElsewhere);
				row = await db.Set<HospitalRadDose>().FirstOrDefaultAsync(x => x.CompanyId == ctx.CompanyId && x.OrderId == order.Id, ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { db.ChangeTracker.Clear(); return await Refuse(HospitalDicomDoseRules.NoTables); }

			// read before anything is kept; a refusal of content is kept and shown, not thrown back at the machine
			var (report, why) = HospitalDicomDoseRules.Read(ds);
			if (report != null)
			{
				bool ctOrder = order.Modality == HospitalRadModality.CT;
				if (report.Ct != ctOrder) (report, why) = (null, string.Format(HospitalDicomDoseRules.WrongKind, report.Ct ? "CT" : "X-ray", order.Modality));
				else if (HospitalRadQualityRules.DoseRefusal(order.Modality, report.Region, report.CtdiVol, report.Dlp, report.Dap) is string range) (report, why) = (null, range);
			}
			var move = HospitalDicomDoseRules.Decide(row, sop, HospitalDicomDoseRules.Predecessors(ds), report != null);
			var nowUtc = DateTime.UtcNow;
			if (move == HospitalDoseMove.Resend)
			{
				await HospitalInterfaceInbound.LoggedAsync(sp, i, HospitalInterfaceChannel.Dicom, control, "AA", "Dose report already filed (sent again): nothing changed", ct);
				return new(true, null);
			}

			// the report is kept under the order, whatever is done with its values
			var buffer = new MemoryStream();
			await file.SaveAsync(buffer);
			if (buffer.Length > HospitalRadImageRules.DicomMaxBytes) return await Refuse("A file is up to 60 MB");
			var sha256 = HospitalRadImageRules.Sha256(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
			buffer.Position = 0;
			var doc = await sp.GetRequiredService<IPlatformDocumentService>().UploadAsync(new DocumentUploadRequest
			{
				EntityType = EntityRegistry.HospitalRadOrder, EntityId = order.Id, FileName = HospitalDicomDoseRules.Clip(sop, 190) + ".dcm",
				ContentType = HospitalRadImageRules.Dicom, Metadata = HospitalDicomDoseRules.Metadata, Reason = "Radiation dose report",
			}, buffer, ct);
			if (!doc.Ok) return await Refuse(doc.ReasonCode is "store_failed" ? "The change could not be saved" : HospitalImagingInboundRules.NoFileRights);

			var at = order.ScanStartedAt ?? order.ArrivedAt ?? nowUtc;
			string ack, detail;
			if (move == HospitalDoseMove.NotApplied)
			{
				var reason = report == null ? why! : HospitalDicomDoseRules.Another;
				row!.Refusal = HospitalDicomDoseRules.Clip(reason, 200); row.RefusedAt = nowUtc;
				(ack, detail) = ("AE", $"Dose report kept in the File Manager (document {doc.DocumentId}), not applied: {reason}");
			}
			else if (report == null)
			{
				// Fill with nothing readable: a refused-only row holds the report and its reason until a readable one comes
				db.Add(row = new HospitalRadDose { CompanyId = ctx.CompanyId, OrderId = order.Id, PatientId = order.PatientId, Region = "Other", At = at });
				Kept(row, callingAe, sop, doc.DocumentId, (int)buffer.Length, sha256);
				row.Refusal = HospitalDicomDoseRules.Clip(why, 200); row.RefusedAt = nowUtc;
				(ack, detail) = ("AE", $"Dose report kept in the File Manager (document {doc.DocumentId}), not applied: {why}");
			}
			else
			{
				string? before = row == null || move == HospitalDoseMove.Fill ? null : HospitalDicomDoseRules.Describe(row);
				var was = row == null ? null : new { row.Source, row.ByEmployeeId, row.At, row.SopInstanceUid, row.Region, row.MachineRegion };
				if (row == null) db.Add(row = new HospitalRadDose { CompanyId = ctx.CompanyId, OrderId = order.Id, PatientId = order.PatientId });
				// a region a person already chose for this machine's same body part is not taken back by its amended report
				var region = report.Region == "Other" && was is { Source: HospitalRadDoseSource.Machine } && was.Region != "Other" && was.MachineRegion == report.MachineRegion ? was.Region : report.Region;
				row.Region = region; row.CtdiVol = report.CtdiVol; row.Dlp = report.Dlp; row.Dap = report.Dap;
				row.EffectiveMsv = HospitalRadQualityRules.EffectiveMsv(region, report.Dlp); row.AboveReference = HospitalRadQualityRules.AboveReference(region, report.CtdiVol, report.Dlp);
				row.At = at; row.ByEmployeeId = null;
				Kept(row, callingAe, sop, doc.DocumentId, (int)buffer.Length, sha256);
				row.DlpSummed = report.Ct ? report.DlpSummed : null; row.EventCount = report.EventCount; row.DoseRpMgy = report.DoseRpMgy; row.FluoroSeconds = report.FluoroSeconds;
				row.MachineRegion = report.MachineRegion; row.Refusal = null; row.RefusedAt = null;
				var now = HospitalDicomDoseRules.Describe(row) + $", {report.EventCount} event(s)" + (row.DlpSummed == true ? ", DLP summed from the events" : "");
				detail = move switch
				{
					HospitalDoseMove.ReplaceManual => $"Machine dose filed: {now}. Replaced the manual dose by employee {was!.ByEmployeeId?.ToString(CultureInfo.InvariantCulture) ?? "—"} ({was.At.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}Z): {before}",
					HospitalDoseMove.Amend => $"Amended machine dose filed: {now}. It replaces report {was!.SopInstanceUid}: {before}",
					_ => $"Machine dose filed: {now}",
				};
				ack = "AA";
			}
			db.Add(HospitalInterfaceHealthRules.LogRow(i, HospitalInterfaceChannel.Dicom, control, ack, HospitalDicomDoseRules.Clip(detail, 500), nowUtc));
			try { await db.SaveChangesAsync(ct); }
			catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
			{
				// the same report on two associations at once: one row won; this one is the resend
				db.ChangeTracker.Clear();
				await HospitalInterfaceInbound.LoggedAsync(sp, i, HospitalInterfaceChannel.Dicom, control, "AA", "Dose report already filed (sent twice at once): nothing changed", ct);
			}
			return new(true, null);
		}

		private static void Kept(HospitalRadDose row, string callingAe, string sop, long documentId, int size, string sha256)
		{
			row.Source = HospitalRadDoseSource.Machine; row.CallingAe = HospitalDicomDoseRules.Clip(callingAe, 16); row.SopInstanceUid = sop;
			row.DocumentId = documentId; row.SizeBytes = size; row.Sha256 = sha256;
		}
	}
}
