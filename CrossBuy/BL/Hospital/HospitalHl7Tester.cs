using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	/// One OBX line as an import would file it: the field it fills and the value, or why it is not taken.
	public sealed record HospitalObxReading(string? Field, decimal? Number, string? Problem);

	public sealed class HospitalHl7TestInput { public string? Raw { get; set; } }

	public static class HospitalObxProblem
	{
		public const string NotRecognised = "Not recognised";
		public const string OutOfRange = "Outside the device's range";
		public const string NotFinal = "Not a final result";
		public const string UnitDiffers = "The unit differs from the test's";
		public const string UnitNotRead = "The unit is not read";   // p148: a pump's or ventilator's value in a unit the import does not convert
	}

	/// A pasted line as read: the field it would fill (a reading code for nerve and ECG, the test's own name for a lab
	/// analyser) or the reason it would be passed over.
	public sealed record HospitalHl7TestLine(int No, string Code, string Text, string Value, string? Units, string Status, string? Field, string? FieldName, string? Problem);

	/// The whole message as read, nothing saved: who sent it, the test it names and whether that test can take it.
	public sealed record HospitalHl7Test(string? Refusal, string? Device, string? MessageId, string? OrderNo, string? OrderRefusal, IReadOnlyList<HospitalHl7TestLine> Lines)
	{
		public int Read => Lines.Count(l => l.Problem == null);
		public int NotRead => Lines.Count(l => l.Problem != null);
	}

	/// HOSPITAL device linking — the interface screen's message tester. The clinic pastes a device's real message and sees
	/// how each OBX line would be read, through the same per-line rule the import uses, without anything saved.
	public static class HospitalHl7TesterRules
	{
		public const int MaxLength = 20000;

		public static bool Takes(string? kind) =>
			kind is HospitalInterfaceKind.NerveResults or HospitalInterfaceKind.CardioResults or HospitalInterfaceKind.LabResults or HospitalInterfaceKind.VitalSigns
				or HospitalInterfaceKind.TherapyDevices;   // p148

		public static string? RawRefusal(string? raw) =>
			string.IsNullOrWhiteSpace(raw) ? "Paste the device's message" : raw.Length > MaxLength ? "The message is too long" : null;

		/// The lines of a nerve or ECG message, each read by its kind's own import rule.
		public static IReadOnlyList<HospitalHl7TestLine> Lines(string kind, IReadOnlyList<HospitalHl7Obx> results)
		{
			Func<HospitalHl7Obx, HospitalObxReading> read = kind == HospitalInterfaceKind.CardioResults ? HospitalEcgImportRules.Read : HospitalNerveRules.Read;
			return results.Select((o, i) => { var r = read(o); return new HospitalHl7TestLine(i + 1, o.Code, o.Text, o.Value, o.Units, o.Status, r.Field, null, r.Problem); }).ToList();
		}

		/// SQL-121: a monitor's lines, each read by the monitor rule; a value the set left out as no body can show it is
		/// outside the range (the oximeter's pulse stands aside when the ECG gives the heart rate: it is read, not used).
		public static IReadOnlyList<HospitalHl7TestLine> VitalLines(IReadOnlyList<HospitalHl7Obx> results, HospitalVitalSet? set)
		{
			bool Kept(string p) => set != null && p switch
			{
				"HR" or "PR" => set.HeartRate != null, "SPO2" => set.SpO2 != null, "RR" => set.RespRate != null,
				"SBP" => set.SystolicBp != null, "DBP" => set.DiastolicBp != null, _ => set.TempC != null,
			};
			return results.Select((o, i) =>
			{
				var (p, _, problem) = HospitalDeviceVitalRules.Read(o);
				if (p != null && problem == null && !Kept(p)) problem = HospitalObxProblem.OutOfRange;
				return new HospitalHl7TestLine(i + 1, o.Code, o.Text, o.Value, o.Units, o.Status, p == null ? null : HospitalDeviceVitalRules.Field(p), null, problem);
			}).ToList();
		}

		/// p148: a pump's or ventilator's lines, each read as the therapy import reads it (HospitalTherapyRules): the parameter it
		/// names, then its unit and the device's range; a cancelled, deleted or wrong line (X, D, W) is passed over.
		public static IReadOnlyList<HospitalHl7TestLine> TherapyLines(IReadOnlyList<HospitalHl7Obx> results) =>
			results.Select((o, i) =>
			{
				var p = HospitalTherapyRules.Parameter(o.Code, o.Text);
				string? problem = p == null ? HospitalObxProblem.NotRecognised : o.Status is "X" or "D" or "W" ? HospitalObxProblem.NotFinal : null;
				if (problem == null && p is not ("DRUG" or "STATE" or "MODE"))
					problem = !decimal.TryParse(o.Value, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v) ? HospitalObxProblem.NotRecognised
						: HospitalTherapyRules.InUnit(p!, v, o.Units) is not decimal u ? HospitalObxProblem.UnitNotRead
						: !HospitalTherapyRules.InRange(p!, u) ? HospitalObxProblem.OutOfRange : null;
				return new HospitalHl7TestLine(i + 1, o.Code, o.Text, o.Value, o.Units, o.Status, p, null, problem);
			}).ToList();

		/// A lab analyser's line, as the lab import decides it: a final result, a known test (by the device's code map or
		/// the test's own code), and the same unit.
		public static string? LabProblem(HospitalHl7Obx o, HospitalLabAnalyte? a) =>
			!HospitalHl7.Files(o) ? HospitalObxProblem.NotFinal
			: a == null ? HospitalObxProblem.NotRecognised
			: !HospitalLabDeviceRules.SameUnit(o.Units, a.Unit) ? HospitalObxProblem.UnitDiffers
			: null;
	}

	public sealed class HospitalHl7TesterService
	{
		private readonly CrossDbContext _db;
		public HospitalHl7TesterService(CrossDbContext db) { _db = db; }

		/// Reads a pasted message for one of the company's interfaces. Read-only: no row is written, no study is touched.
		public async Task<HospitalHl7Test?> TestAsync(BusinessContext ctx, int interfaceId, string? raw, bool arabic, CancellationToken ct = default)
		{
			var itf = await _db.Set<HospitalInterface>().AsNoTracking().FirstOrDefaultAsync(x => x.ID == interfaceId && x.CompanyId == ctx.CompanyId, ct);
			if (itf == null) return null;
			if (!HospitalHl7TesterRules.Takes(itf.Kind)) return new("This interface does not receive results", null, null, null, null, Array.Empty<HospitalHl7TestLine>());
			if (HospitalHl7TesterRules.RawRefusal(raw) is string empty) return new(empty, null, null, null, null, Array.Empty<HospitalHl7TestLine>());
			if (itf.Kind == HospitalInterfaceKind.VitalSigns) return await VitalsAsync(ctx.CompanyId, raw!, ct);
			if (itf.Kind == HospitalInterfaceKind.TherapyDevices) return await TherapyAsync(ctx.CompanyId, raw!, ct);
			if (itf.Kind == HospitalInterfaceKind.LabResults && HospitalPoct.Looks(raw)) return await PoctAsync(ctx.CompanyId, raw!, arabic, ct);
			if (itf.Kind == HospitalInterfaceKind.LabResults && HospitalAstm.Looks(raw))
			{
				// SQL-130: an analyser speaking ASTM — its first order read as the HL7 message the listener would file
				var (astm, astmWhy) = HospitalAstm.Parse(raw);
				if (astm == null) return new(astmWhy, null, null, null, null, Array.Empty<HospitalHl7TestLine>());
				raw = HospitalAstm.ToHl7(astm, 0, DateTime.UtcNow);
			}
			var (msg, why) = HospitalHl7.ParseOru(raw);
			if (msg == null) return new(why, null, null, null, null, Array.Empty<HospitalHl7TestLine>());
			int co = ctx.CompanyId;
			var nos = new[] { msg.Placer, msg.Filler }.Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).ToList();
			string? orderNo = msg.Placer ?? msg.Filler;

			if (itf.Kind == HospitalInterfaceKind.NerveResults)
			{
				var s = await _db.Set<HospitalNerveStudy>().AsNoTracking().Where(x => x.CompanyId == co && nos.Contains(x.StudyNo)).Select(x => new { x.StudyNo, x.Status }).FirstOrDefaultAsync(ct);
				string? refuse = s == null ? "No nerve function test has this number" : s.Status != HospitalNerveStatus.Requested ? "This test is already reported" : null;
				return new(null, msg.Device, msg.MessageId, s?.StudyNo ?? orderNo, refuse, HospitalHl7TesterRules.Lines(itf.Kind, msg.Results));
			}
			if (itf.Kind == HospitalInterfaceKind.CardioResults)
			{
				var s = await _db.Set<HospitalCardioStudy>().AsNoTracking().Where(x => x.CompanyId == co && nos.Contains(x.StudyNo)).Select(x => new { x.StudyNo, x.Kind, x.Status }).FirstOrDefaultAsync(ct);
				string? refuse = s == null ? "No ECG study has this number" : s.Kind != HospitalCardioKind.Ecg ? "This study is not an ECG" : s.Status != HospitalCardioStatus.Requested ? "This study is already reported" : null;
				return new(null, msg.Device, msg.MessageId, s?.StudyNo ?? orderNo, refuse, HospitalHl7TesterRules.Lines(itf.Kind, msg.Results));
			}

			// a lab analyser: the order's own tests when the message names one, else every active test of the lab
			var order = await _db.HospitalLabOrders.AsNoTracking().Where(o => o.CompanyId == co && nos.Contains(o.AccessionNo)).Select(o => new { o.AccessionNo, o.Status, o.ServiceId }).FirstOrDefaultAsync(ct);
			string? lab = order == null ? "No order has this accession number"
				: order.Status == HospitalLabStatus.Verified ? "This result is verified and locked"
				: order.Status == HospitalLabStatus.Ordered ? "The specimen was never collected" : null;
			var lines = await LabLinesAsync(co, msg, order?.ServiceId, arabic, ct);
			return new(null, msg.Device, msg.MessageId, order?.AccessionNo ?? orderNo, lab, lines);
		}

		// each result line against the laboratory's analytes (one test's when it is known, else every active one) and the device's code map
		private async Task<List<HospitalHl7TestLine>> LabLinesAsync(int co, HospitalHl7Oru msg, int? serviceId, bool arabic, CancellationToken ct)
		{
			var analytes = await _db.HospitalLabAnalytes.AsNoTracking().Where(a => a.CompanyId == co && a.IsActive && (serviceId == null || a.ServiceId == serviceId)).ToListAsync(ct);
			string device = (msg.Device ?? "").Length <= 60 ? msg.Device ?? "" : msg.Device![..60];   // the import keys the code map on the device name clipped to 60
			var maps = await _db.Set<HospitalDeviceCodeMap>().AsNoTracking().Where(m => m.CompanyId == co && m.Device == device).ToListAsync(ct);
			return msg.Results.Select((o, i) =>
			{
				var mapped = maps.FirstOrDefault(m => string.Equals(m.DeviceCode, o.Code, StringComparison.OrdinalIgnoreCase))?.AnalyteId;
				var a = analytes.FirstOrDefault(x => x.ID == mapped) ?? analytes.FirstOrDefault(x => string.Equals(x.Code, o.Code, StringComparison.OrdinalIgnoreCase));
				var problem = HospitalHl7TesterRules.LabProblem(o, a);
				return new HospitalHl7TestLine(i + 1, o.Code, o.Text, o.Value, o.Units, o.Status, a?.Code, a == null ? null : (arabic ? a.Name : a.NameEn), problem);
			}).ToList();
		}

		/// SQL-132: a bedside device's POCT1-A message — its first patient test: the patient, their stay and the laboratory
		/// test it would be ordered as (the listener's own rules), and how each observation would be read. Nothing is ordered.
		private async Task<HospitalHl7Test> PoctAsync(int co, string raw, bool arabic, CancellationToken ct)
		{
			var (m, why) = HospitalPoct.Parse(raw);
			if (m == null) return new(why, null, null, null, null, Array.Empty<HospitalHl7TestLine>());
			int k = m.Tests.Select((t, n) => (t, n)).Where(x => x.t.Role == HospitalPoct.PatientRole).Select(x => x.n).DefaultIfEmpty(-1).First();
			if (k < 0) return new(HospitalPoctFiling.NoPatientTest, null, null, null, null, Array.Empty<HospitalHl7TestLine>());
			string device = m.Device ?? "POCT"; if (device.Length > 60) device = device[..60];
			var t = m.Tests[k];
			var (target, key, args) = await HospitalPoctFiling.ResolveAsync(_db, co, t, device, ct);
			var (msg, _) = HospitalHl7.ParseOru(HospitalPoct.ToHl7(m, k, device, "POCT", DateTime.UtcNow));
			var lines = await LabLinesAsync(co, msg!, target?.ServiceId, arabic, ct);
			string? refusal = target == null ? HospitalDeviceVitalRules.Pack(key!, args) : null;
			return new(null, device, msg!.MessageId, target == null ? t.PatientId : $"{t.PatientId} → {target.ServiceCode}", refusal, lines);
		}

		/// A monitor's message: the patient it would be placed on (bed and file number, the same checks the receive path
		/// makes) and how each line is read. The refusal is packed with its values (HospitalDeviceVitalRules.Pack).
		private async Task<HospitalHl7Test> VitalsAsync(int co, string raw, CancellationToken ct)
		{
			var results = HospitalDeviceVitalRules.Results(raw);
			var (set, why) = HospitalDeviceVitalRules.Parse(raw.Trim('\uFEFF', '\u000B', '\u001C'));
			if (set == null && results.Count == 0) return new(why, null, null, null, null, Array.Empty<HospitalHl7TestLine>());
			var lines = HospitalHl7TesterRules.VitalLines(results, set);
			if (set == null) return new(null, null, null, null, why, lines);
			var (who, refuse) = await PlaceAsync(co, set.BedCode, set.Mrn, set.TakenAt, ct);
			return new(null, set.Device, set.MessageId, who, refuse, lines);
		}

		/// p148: a pump's or ventilator's message, read line by line as the therapy import reads it, and placed by bed and file
		/// number as a monitor's set is (the therapy import places it through the same rule).
		private async Task<HospitalHl7Test> TherapyAsync(int co, string raw, CancellationToken ct)
		{
			var results = HospitalDeviceVitalRules.Results(raw);
			var (msg, why) = HospitalTherapyRules.Parse(raw);
			if (msg == null && results.Count == 0) return new(why, null, null, null, null, Array.Empty<HospitalHl7TestLine>());
			var lines = HospitalHl7TesterRules.TherapyLines(results);
			if (msg == null) return new(null, null, null, null, why, lines);
			var (who, refuse) = await PlaceAsync(co, msg.BedCode, msg.Mrn, msg.TakenAt, ct);
			return new(null, msg.Device, msg.MessageId, who, refuse, lines);
		}

		// where a monitor's (or, p148, a pump's) message would be placed: by bed and file number, or why not
		private async Task<(string Who, string? Refuse)> PlaceAsync(int co, string? bedCode, string? mrn, DateTime? takenAt, CancellationToken ct)
		{
			int? bedAdm = null, mrnAdm = null; bool bedKnown = false, mrnKnown = false;
			if (bedCode != null)
			{
				var bed = await _db.HospitalBeds.AsNoTracking().Where(b => b.CompanyId == co && b.Code == bedCode).Select(b => (int?)b.ID).FirstOrDefaultAsync(ct);
				bedKnown = bed != null;
				if (bed != null)
					bedAdm = await (from s in _db.HospitalBedStays.AsNoTracking()
									join a in _db.HospitalAdmissions.AsNoTracking() on s.AdmissionId equals a.ID
									where s.CompanyId == co && s.BedId == bed && s.EndedAt == null && a.Status == HospitalAdmissionStatus.Active
									select (int?)a.ID).FirstOrDefaultAsync(ct);
			}
			if (mrn != null)
			{
				var pid = await _db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == co && p.Mrn == mrn).Select(p => (int?)p.ID).FirstOrDefaultAsync(ct);
				mrnKnown = pid != null;
				if (pid != null)
					mrnAdm = await _db.HospitalAdmissions.AsNoTracking().Where(a => a.CompanyId == co && a.PatientId == pid && a.Status == HospitalAdmissionStatus.Active).Select(a => (int?)a.ID).FirstOrDefaultAsync(ct);
			}
			string who = string.Join(" · ", new[] { bedCode, mrn }.Where(x => !string.IsNullOrEmpty(x)));
			string? refuse = HospitalDeviceVitalRules.WhoRefusal(bedCode, mrn, bedAdm, bedKnown, mrnAdm, mrnKnown) is string w
				? HospitalDeviceVitalRules.Pack(w, bedCode ?? "", mrn ?? "")
				: takenAt is DateTime t && t > DateTime.UtcNow.AddMinutes(5) ? "The reading is dated in the future" : null;
			return (who, refuse);
		}
	}
}
