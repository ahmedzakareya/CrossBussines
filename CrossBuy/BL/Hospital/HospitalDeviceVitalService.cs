using System.Globalization;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H201 — bedside monitors (HL7 v2 ORU^R01 vital signs). A monitor's numbers are NOT the patient's chart:
	//   · the set is placed on a patient by the BED the monitor names (PV1-3) and/or the FILE NUMBER (PID-3); when both
	//     are sent they must be the same admission, else nothing is placed (a monitor moved to another bed is the
	//     classic wrong-patient error); a bed with nobody in it, a patient not admitted, a set measured in the future,
	//     or a message with no vital sign is refused;
	//   · each value is read by its code — LOINC or the monitors' own IEEE 11073 (MDC) names — in its unit (°F becomes
	//     °C; any other unit, or a value outside what a body can show, is left out and named);
	//   · the set then WAITS for a nurse, who adds what no monitor measures (the level of consciousness, oxygen) and
	//     accepts it — charted through the same path as a set typed at the bedside (NEWS2, and the escalation task), at
	//     the time it was measured — or discards it as an artefact, with the reason. A set older than 12 hours is not
	//     charted: take a new one.
	//   · every message is kept as it came, once: the same device and control id again is a duplicate.
	// ==========================================================================================
	public sealed record HospitalVitalSet(string Device, string MessageId, string? BedCode, string? Mrn, DateTime? TakenAt,
		int? HeartRate, int? SpO2, int? RespRate, int? SystolicBp, int? DiastolicBp, decimal? TempC, IReadOnlyList<string> Left,
		int? EtCo2 = null, string? RoomCode = null);   // p125: end-tidal CO2; PV1-3's room component (a theatre)
	public sealed record HospitalDeviceVitalRow(HospitalDeviceVital Vital, string? Patient, string? PatientEn, string? PatientMrn, string? Bed, string? DecidedBy);

	public sealed class HospitalVitalAcceptInput
	{
		public string? Consciousness { get; set; }
		public bool OnOxygen { get; set; }
		public bool SpO2Scale2 { get; set; }
		public int? PainScore { get; set; }
		public string? Note { get; set; }
	}

	public static class HospitalDeviceVitalRules
	{
		public const int MaxAgeHours = 12;
		/// A detail is stored as its key and values (key, a tab, each value), so each screen says it in its reader's language.
		public static string Pack(string key, params object?[] args) => args.Length == 0 ? key : key + "\t" + string.Join("\t", args.Select(a => Convert.ToString(a, CultureInfo.InvariantCulture)));
		public static (string Key, string[] Args) Unpack(string packed) { var p = packed.Split('\t'); return (p[0], p[1..]); }
		public const string LeftUnit = "{0}: in {1}";
		public const string LeftRange = "{0}: {1} is out of range";

		private static readonly Dictionary<string, string> Codes = new(StringComparer.OrdinalIgnoreCase)
		{
			["8867-4"] = "HR", ["MDC_ECG_HEART_RATE"] = "HR", ["147842"] = "HR",
			["MDC_PULS_OXIM_PULS_RATE"] = "PR", ["MDC_PULS_RATE"] = "PR", ["149530"] = "PR",
			["59408-5"] = "SPO2", ["2708-6"] = "SPO2", ["MDC_PULS_OXIM_SAT_O2"] = "SPO2", ["150456"] = "SPO2",
			["9279-1"] = "RR", ["MDC_RESP_RATE"] = "RR", ["MDC_TTHOR_RESP_RATE"] = "RR", ["151562"] = "RR", ["151594"] = "RR",
			["8480-6"] = "SBP", ["MDC_PRESS_BLD_NONINV_SYS"] = "SBP", ["150021"] = "SBP",
			["8462-4"] = "DBP", ["MDC_PRESS_BLD_NONINV_DIA"] = "DBP", ["150022"] = "DBP",
			["8310-5"] = "TEMP", ["8331-1"] = "TEMP", ["MDC_TEMP"] = "TEMP", ["MDC_TEMP_BODY"] = "TEMP", ["150344"] = "TEMP", ["150364"] = "TEMP",
			["19889-5"] = "ETCO2", ["MDC_AWAY_CO2_ET"] = "ETCO2", ["151708"] = "ETCO2",   // p125: end-tidal CO2 (a pressure)
		};
		/// p125: end-tidal CO2 a body can show (mmHg); outside it, an artefact (the line disconnected, a probe in the air).
		public const int EtCo2Max = 100;

		/// The parameter an OBX names (by its identifier, else its text), or null.
		public static string? Parameter(string code, string text) =>
			Codes.TryGetValue(code.Trim(), out var p) ? p : Codes.TryGetValue(text.Trim(), out var q) ? q : null;

		private static string U(string? u) => (u ?? "").Trim().Replace(" ", "").ToLowerInvariant();
		public static bool PerMinute(string? u) => U(u) is "" or "/min" or "1/min" or "min-1" or "bpm" or "{beats}/min" or "{beat}/min" or "{breaths}/min" or "{breath}/min" or "{rpm}" or "/mn";
		public static bool Percent(string? u) => U(u) is "" or "%" or "{percent}";
		public static bool MmHg(string? u) => U(u) is "" or "mm[hg]" or "mmhg";
		/// p126 C2 (F1): a unit an IEEE 11073 monitor sends in OBX-6 (IHE PCD-01: «266016^MDC_DIM_MMHG^MDC»), as the
		/// UCUM the rules below read. The numeric codes are those the public IHE PCD TF-2 (Rev 9.0, Appendix E) writes;
		/// a unit known only by its name is matched by its name.
		private static readonly Dictionary<string, string> Ieee = new(StringComparer.OrdinalIgnoreCase)
		{
			["262688"] = "%", ["MDC_DIM_PERCENT"] = "%",
			["264864"] = "/min", ["MDC_DIM_BEAT_PER_MIN"] = "/min",
			["264928"] = "/min", ["MDC_DIM_RESP_PER_MIN"] = "/min",
			["266016"] = "mm[Hg]", ["MDC_DIM_MMHG"] = "mm[Hg]",
			["MDC_DIM_DEGC"] = "Cel", ["MDC_DIM_FAHR"] = "[degF]",
		};

		/// OBX-6 as one unit: an IEEE 11073 unit (by its code or its name) as UCUM; another IEEE code by its name (so a
		/// unit not read is named, never a bare number); else the first component as sent.
		public static string? Unit(string field, char cs)
		{
			var c = field.Split(cs);
			string c1 = c[0].Trim(), c2 = c.Length > 1 ? c[1].Trim() : "";
			if (Ieee.TryGetValue(c1, out var u) || Ieee.TryGetValue(c2, out u)) return u;
			if (c1.Length > 0 && c1.All(char.IsAsciiDigit) && c2.Length > 0) return c2;
			return c1.Length > 0 ? c1 : c2.Length > 0 ? c2 : null;
		}

		/// p125: a capnograph may report kilopascals.
		public static bool KPa(string? u) => U(u) is "kpa";
		/// °C as is; °F converted; null = a unit we do not read.
		public static decimal? Celsius(decimal v, string? u) => U(u) switch
		{
			"" or "cel" or "c" or "°c" or "degc" => v,
			"[degf]" or "f" or "°f" or "degf" => Math.Round((v - 32m) * 5m / 9m, 1, MidpointRounding.AwayFromZero),
			_ => null,
		};

		/// HL7 TS (yyyyMMddHHmm[ss][±zzzz]) to UTC; without an offset the time is the ward's (the server's local).
		public static DateTime? Time(string? ts)
		{
			if (string.IsNullOrWhiteSpace(ts)) return null;
			ts = ts.Trim();
			string offset = "";
			int sign = Math.Max(ts.IndexOf('+'), ts.IndexOf('-'));
			if (sign > 0) { offset = ts[sign..]; ts = ts[..sign]; }
			int dot = ts.IndexOf('.'); if (dot > 0) ts = ts[..dot];
			string[] fmts = { "yyyyMMddHHmmss", "yyyyMMddHHmm" };
			if (!DateTime.TryParseExact(ts, fmts, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) return null;
			if (offset.Length == 5 && int.TryParse(offset.AsSpan(1, 2), out var hh) && int.TryParse(offset.AsSpan(3, 2), out var mm))
				return DateTime.SpecifyKind(t - (offset[0] == '-' ? -1 : 1) * new TimeSpan(hh, mm, 0), DateTimeKind.Utc);
			return DateTime.SpecifyKind(t, DateTimeKind.Local).ToUniversalTime();
		}

		/// One result line as Parse reads it: the parameter it names and its value (temperature in °C), or why it is passed
		/// over — a code no monitor parameter has, a struck or deleted result, a value that is not a number, a unit not read.
		public static (string? P, decimal? Value, string? Problem) Read(HospitalHl7Obx o)
		{
			var p = Parameter(o.Code, o.Text);
			if (p == null) return (null, null, HospitalObxProblem.NotRecognised);
			if (o.Status is "X" or "D" or "W") return (p, null, HospitalObxProblem.NotFinal);
			if (!decimal.TryParse(o.Value.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var val)) return (p, null, HospitalObxProblem.NotRecognised);
			bool unitOk = p switch { "HR" or "PR" or "RR" => PerMinute(o.Units), "SPO2" => Percent(o.Units), "SBP" or "DBP" => MmHg(o.Units), "ETCO2" => MmHg(o.Units) || KPa(o.Units), _ => true };
			if (p == "TEMP") { if (Celsius(val, o.Units) is decimal c) val = c; else unitOk = false; }
			if (p == "ETCO2" && KPa(o.Units)) val = Math.Round(val * 7.50062m, 1, MidpointRounding.AwayFromZero);   // p125: kPa to mmHg
			return unitOk ? (p, val, null) : (p, null, HospitalObxProblem.UnitDiffers);
		}

		/// The result lines of a monitor's message as they came (no other check), for the interface screen's tester.
		public static IReadOnlyList<HospitalHl7Obx> Results(string? raw)
		{
			var list = new List<HospitalHl7Obx>();
			if (string.IsNullOrWhiteSpace(raw)) return list;
			var segs = raw.Trim('\uFEFF', '\u000B', '\u001C').Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimStart()).Where(s => s.Length > 0).ToList();
			var msh = segs.FirstOrDefault();
			if (msh == null || !msh.StartsWith("MSH") || msh.Length < 8) return list;
			char fs = msh[3], cs = msh[4];
			string Comp(string field, int n) { var c = field.Split(cs); return c.Length > n - 1 ? c[n - 1].Trim() : ""; }
			foreach (var s in segs.Skip(1))
			{
				var f = s.Split(fs);
				if (f[0] != "OBX") continue;
				string Fld(int n) => f.Length > n ? f[n] : "";
				list.Add(new HospitalHl7Obx(Comp(Fld(3), 1), Comp(Fld(3), 2), Fld(5).Trim(), Unit(Fld(6), cs), Fld(11).Trim().ToUpperInvariant()));
			}
			return list;
		}

		/// The field a parameter fills on the interface screen (the oximeter's pulse is not the ECG's PR interval).
		public static string Field(string p) => p == "PR" ? "PULSE" : p;

		/// A stored detail said in the reader's language: each packed reason translated, each value kept left-to-right.
		public static IEnumerable<string> Said(string? detail, Func<string, string> t)
		{
			if (string.IsNullOrEmpty(detail)) yield break;
			foreach (var part in detail.Split("; "))
			{
				var (k, a) = Unpack(part);
				yield return a.Length == 0 ? t(k) : string.Format(t(k), a.Select(x => (object)("\u2066" + x + "\u2069")).ToArray());
			}
		}

		/// A stored detail in plain English (each packed reason formatted), for an acknowledgement a machine reads.
		public static string? Plain(string? detail) =>
			string.IsNullOrEmpty(detail) ? null
			: string.Join("; ", detail.Split("; ").Select(d => { var (k, a) = Unpack(d); return a.Length == 0 ? k : string.Format(CultureInfo.InvariantCulture, k, a); }));

		/// The HL7 acknowledgement of a set as it was stored: waiting for a nurse AA (AE when some values were left out,
		/// with which), the same message again AA, refused AR with why.
		public static (string Code, string? Text) Ack(string status, string? detail) => status switch
		{
			HospitalDeviceVitalStatus.Pending => string.IsNullOrEmpty(detail) ? ("AA", null) : ("AE", Plain(detail)),
			HospitalDeviceVitalStatus.Duplicate => ("AA", null),
			_ => ("AR", Plain(detail)),
		};

		/// The vital signs in a monitor's message, or why it cannot be read.
		public static (HospitalVitalSet? Set, string? Refusal) Parse(string? raw)
		{
			if (string.IsNullOrWhiteSpace(raw)) return (null, "The message is empty");
			var segs = raw.Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimStart()).Where(s => s.Length > 0).ToList();
			var msh = segs.FirstOrDefault();
			if (msh == null || !msh.StartsWith("MSH") || msh.Length < 8) return (null, "This is not an HL7 message (no MSH segment)");
			char fs = msh[3], cs = msh[4];
			var m = msh.Split(fs);
			string Msh(int n) => m.Length > n - 1 ? m[n - 1] : "";
			string Comp(string field, int n) { var c = field.Split(cs); return c.Length > n - 1 ? c[n - 1].Trim() : ""; }
			string type = Comp(Msh(9), 1) + "^" + Comp(Msh(9), 2);
			if (!type.StartsWith("ORU^R01", StringComparison.OrdinalIgnoreCase)) return (null, "Only result messages (ORU^R01) are read");
			string device = Comp(Msh(3), 1), control = Msh(10).Trim();
			if (device.Length == 0) return (null, "The message names no sending device (MSH-3)");
			if (control.Length == 0) return (null, "The message has no control id (MSH-10)");
			string? mrn = null, bed = null, room = null; DateTime? when = null, obrWhen = null;
			var v = new Dictionary<string, decimal>(); var left = new List<string>();
			foreach (var s in segs.Skip(1))
			{
				var f = s.Split(fs);
				string Fld(int n) => f.Length > n ? f[n] : "";
				switch (f[0])
				{
					case "PID": mrn ??= Comp(Fld(3), 1) is { Length: > 0 } x ? x : null; break;
					case "PV1": { var b = Comp(Fld(3), 3); bed ??= b.Length > 0 ? b : Comp(Fld(3), 1) is { Length: > 0 } y ? y : null; room ??= Comp(Fld(3), 2) is { Length: > 0 } z ? z : null; break; }
					case "OBR": obrWhen ??= Time(Comp(Fld(7), 1)); break;
					case "OBX":
					{
						string units = Unit(Fld(6), cs) ?? "";
						var (p, val, problem) = Read(new HospitalHl7Obx(Comp(Fld(3), 1), Comp(Fld(3), 2), Fld(5), units, Fld(11).Trim().ToUpperInvariant()));
						if (p == null || problem is HospitalObxProblem.NotFinal or HospitalObxProblem.NotRecognised) break;
						when ??= Time(Comp(Fld(14), 1));
						if (problem == HospitalObxProblem.UnitDiffers) { left.Add(Pack(LeftUnit, Name(p), units)); break; }
						if (!v.ContainsKey(p)) v[p] = val!.Value;
						break;
					}
				}
			}
			// the ECG's rate is the heart rate; the oximeter's pulse only when there is no ECG
			if (!v.ContainsKey("HR") && v.TryGetValue("PR", out var pr)) v["HR"] = pr;
			int? I(string k) => v.TryGetValue(k, out var x) ? (int)Math.Round(x, MidpointRounding.AwayFromZero) : null;
			decimal? T() => v.TryGetValue("TEMP", out var x) ? Math.Round(x, 1, MidpointRounding.AwayFromZero) : null;
			int? hr = I("HR"), spo2 = I("SPO2"), rr = I("RR"), sbp = I("SBP"), dbp = I("DBP"), etco2 = I("ETCO2"); decimal? temp = T();
			if (etco2 is int e && (e < 0 || e > EtCo2Max)) { left.Add(Pack(LeftRange, Name("ETCO2"), e)); etco2 = null; }
			// a value no body can show is an artefact: left out, named (the same ranges as a set typed at the bedside)
			bool Bad(HospitalObservationInput i) => HospitalNews2Rules.Refusal(i) != null;
			if (hr is int h && Bad(new() { HeartRate = h })) { left.Add(Pack(LeftRange, Name("HR"), h)); hr = null; }
			if (spo2 is int o && Bad(new() { SpO2 = o })) { left.Add(Pack(LeftRange, Name("SPO2"), o)); spo2 = null; }
			if (rr is int r && Bad(new() { RespRate = r })) { left.Add(Pack(LeftRange, Name("RR"), r)); rr = null; }
			if (temp is decimal t && Bad(new() { TempC = t })) { left.Add(Pack(LeftRange, Name("TEMP"), t.ToString(CultureInfo.InvariantCulture))); temp = null; }
			if (sbp != null || dbp != null)
			{
				if (sbp == null || dbp == null || Bad(new() { SystolicBp = sbp, DiastolicBp = dbp }))
				{ left.Add(Pack(LeftRange, Name("BP"), (sbp?.ToString() ?? "?") + "/" + (dbp?.ToString() ?? "?"))); sbp = dbp = null; }
			}
			if (hr == null && spo2 == null && rr == null && sbp == null && temp == null && etco2 == null) return (null, left.Count > 0 ? "No vital sign in the message could be read" : "The message holds no vital signs");
			return (new HospitalVitalSet(device, control, bed, mrn, when ?? obrWhen ?? Time(Msh(7)), hr, spo2, rr, sbp, dbp, temp, left, etco2, room), null);
		}

		public static string Name(string p) => p switch { "HR" or "PR" => "HR", "SPO2" => "SpO2", "RR" => "RR", "SBP" or "DBP" or "BP" => "BP", "ETCO2" => "EtCO2", _ => "Temp" };

		/// Whom a set belongs to: (bed's admission, file number's admission) must agree when both are named.
		public static string? WhoRefusal(string? bed, string? mrn, int? bedAdmission, bool bedKnown, int? mrnAdmission, bool mrnKnown)
		{
			if (bed == null && mrn == null) return "The message names no bed (PV1-3) and no patient (PID-3)";
			if (bed != null && !bedKnown) return "No such bed: {0}";
			if (bed != null && bedAdmission == null) return "Nobody is in bed {0}";
			if (mrn != null && !mrnKnown) return "No patient has the file number {1}";
			if (mrn != null && mrnAdmission == null) return "The patient {1} is not admitted";
			if (bed != null && mrn != null && bedAdmission != mrnAdmission) return "The patient in bed {0} is not {1}: the monitor may have moved";
			return null;
		}

		/// Why a waiting set cannot be charted now, or null.
		public static string? AcceptRefusal(HospitalDeviceVital v, HospitalVitalAcceptInput i, DateTime nowUtc)
		{
			if (v.Status != HospitalDeviceVitalStatus.Pending) return "This reading was already decided";
			if (string.IsNullOrEmpty(i.Consciousness)) return "Choose the level of consciousness";
			if (v.TakenAt is DateTime t && nowUtc - t > TimeSpan.FromHours(MaxAgeHours)) return "A reading older than 12 hours is not charted: take a new set";
			return null;
		}
	}

	public sealed class HospitalDeviceVitalService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly HospitalObservationService _obs;
		public HospitalDeviceVitalService(CrossDbContext db, IHospitalAccessService access, HospitalObservationService obs) { _db = db; _access = access; _obs = obs; }

		private IQueryable<HospitalDeviceVital> Vitals(BusinessContext ctx) => _db.Set<HospitalDeviceVital>().Where(x => x.CompanyId == ctx.CompanyId);
		private static string? Clip(string? s, int n) => string.IsNullOrEmpty(s) ? null : s.Length <= n ? s : s[..n];
		/// p125: a theatre monitor's reading is decided on the operation's anaesthesia record only.
		public const string TheatreOnly = "This reading waits on the operation's anaesthesia record";

		/// One monitor message: kept as it came; placed on a patient and left waiting for a nurse, or refused with why.
		public async Task<HospitalResult> ReceiveAsync(BusinessContext ctx, string? raw, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Admit, null, ct)) return HospitalResult.Fail("forbidden");
			if (string.IsNullOrWhiteSpace(raw)) return HospitalResult.Fail("The message is empty");
			if (raw.Length > 200_000) return HospitalResult.Fail("The message is too large");
			var row = new HospitalDeviceVital { CompanyId = ctx.CompanyId, Raw = raw, ReceivedAt = nowUtc, ReceivedByEmployeeId = employeeId, Device = "?", MessageId = "?" };
			var (set, why) = HospitalDeviceVitalRules.Parse(raw);
			if (set != null)
			{
				row.Device = Clip(set.Device, 60)!; row.MessageId = Clip(set.MessageId, 60)!; row.BedCode = Clip(set.BedCode, 30); row.Mrn = Clip(set.Mrn, 30); row.TakenAt = set.TakenAt;
				row.HeartRate = set.HeartRate; row.SpO2 = set.SpO2; row.RespRate = set.RespRate; row.SystolicBp = set.SystolicBp; row.DiastolicBp = set.DiastolicBp; row.TempC = set.TempC; row.EtCo2 = set.EtCo2;
				if (await Vitals(ctx).AnyAsync(x => x.Device == row.Device && x.MessageId == row.MessageId && x.Status != HospitalDeviceVitalStatus.Duplicate, ct))
					why = "duplicate";
				else if (set.TakenAt is DateTime t && t > nowUtc.AddMinutes(5)) why = "The reading is dated in the future";
				else if (await TheatreAsync(ctx, set, ct) is { } th && (th.Case != null || th.Refusal != null))
				{
					// p125: a theatre's monitor: the operation's anaesthesia record, before any bed is asked
					if (th.Refusal != null) why = HospitalDeviceVitalRules.Pack(th.Refusal, HospitalTheatreMonitorRules.Room(set.RoomCode, set.BedCode) ?? "", set.Mrn ?? "", th.Case?.CaseNo ?? "");
					else { row.AdmissionId = th.Case!.AdmissionId; row.PatientId = th.Case.PatientId; row.AnaesthesiaId = th.Case.AnaesthesiaId; }
				}
				else
				{
					var (adm, pat, who) = await PlaceAsync(ctx, set.BedCode, set.Mrn, ct);
					if (who != null) why = who;
					else { row.AdmissionId = adm; row.PatientId = pat; }
				}
			}
			if (why == "duplicate") { row.Status = HospitalDeviceVitalStatus.Duplicate; row.Detail = null; }
			else if (why != null) { row.Status = HospitalDeviceVitalStatus.Refused; row.Detail = Clip(why, 500); }
			else { row.Status = HospitalDeviceVitalStatus.Pending; row.Detail = set!.Left.Count == 0 ? null : Clip(string.Join("; ", set.Left), 500); }
			_db.Add(row);
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(row.ID);
		}

		/// p125: the operation a monitor's reading belongs to, read for this company only (rooms, operations, patients and
		/// anaesthesia records each checked against it), decided by HospitalTheatreMonitorRules.Match.
		public async Task<(HospitalMonitorCase? Case, string? Refusal)> TheatreAsync(BusinessContext ctx, HospitalVitalSet set, CancellationToken ct = default)
		{
			int co = ctx.CompanyId;
			string? room = HospitalTheatreMonitorRules.Room(set.RoomCode, set.BedCode), mrn = string.IsNullOrWhiteSpace(set.Mrn) ? null : set.Mrn.Trim();
			if (room == null && mrn == null) return (null, null);
			var cases = await (from s in _db.Set<HospitalSurgery>().AsNoTracking()
							   join r in _db.HospitalRooms.AsNoTracking() on s.RoomId equals r.ID
							   join p in _db.HospitalPatients.AsNoTracking() on s.PatientId equals p.ID
							   from a in _db.Set<HospitalAnaesthesia>().AsNoTracking().Where(x => x.CompanyId == co && x.SurgeryId == s.ID).DefaultIfEmpty()
							   where s.CompanyId == co && r.CompanyId == co && p.CompanyId == co
								 && (room != null ? r.Number == room && r.Kind == HospitalRoomKinds.Theatre && s.Status == HospitalSurgeryStatus.InProgress
									: p.Mrn == mrn && (s.Status == HospitalSurgeryStatus.InProgress || (s.Status == HospitalSurgeryStatus.Done && a != null && a.PacuInAt != null && a.PacuOutAt == null)))
							   select new HospitalMonitorCase(s.ID, s.CompanyId, s.PatientId, s.AdmissionId, p.Mrn, r.Number, r.Kind, s.Status, s.StartedAt, s.CaseNo,
								   a == null ? null : (int?)a.ID, a == null ? null : a.PacuInAt, a == null ? null : a.PacuOutAt)).Take(10).ToListAsync(ct);
			return HospitalTheatreMonitorRules.Match(co, room, mrn, set.TakenAt is DateTime t ? HospitalNursingService.UtcToWard(t) : null, cases);
		}

		/// Whom a device's reading belongs to: the patient in the bed it names and/or with the file number it names (both
		/// must be the same admission), or why it is placed on nobody. Shared by the monitors and the pumps and ventilators.
		public async Task<(int? AdmissionId, int? PatientId, string? Refusal)> PlaceAsync(BusinessContext ctx, string? bedCode, string? mrn, CancellationToken ct = default)
		{
			int? bedAdm = null, mrnAdm = null; bool bedKnown = false, mrnKnown = false;
			if (bedCode != null)
			{
				var bed = await _db.HospitalBeds.AsNoTracking().Where(b => b.CompanyId == ctx.CompanyId && b.Code == bedCode).Select(b => (int?)b.ID).FirstOrDefaultAsync(ct);
				bedKnown = bed != null;
				if (bed != null)
					bedAdm = await (from s in _db.HospitalBedStays.AsNoTracking()
									join a in _db.HospitalAdmissions.AsNoTracking() on s.AdmissionId equals a.ID
									where s.CompanyId == ctx.CompanyId && s.BedId == bed && s.EndedAt == null && a.Status == HospitalAdmissionStatus.Active
									select (int?)a.ID).FirstOrDefaultAsync(ct);
			}
			if (mrn != null)
			{
				var pid = await _db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && p.Mrn == mrn).Select(p => (int?)p.ID).FirstOrDefaultAsync(ct);
				mrnKnown = pid != null;
				if (pid != null)
					mrnAdm = await _db.HospitalAdmissions.AsNoTracking().Where(a => a.CompanyId == ctx.CompanyId && a.PatientId == pid && a.Status == HospitalAdmissionStatus.Active).Select(a => (int?)a.ID).FirstOrDefaultAsync(ct);
			}
			var who = HospitalDeviceVitalRules.WhoRefusal(bedCode, mrn, bedAdm, bedKnown, mrnAdm, mrnKnown);
			if (who != null) return (null, null, HospitalDeviceVitalRules.Pack(who, bedCode ?? "", mrn ?? ""));
			int? admission = bedAdm ?? mrnAdm;
			var patient = await _db.HospitalAdmissions.AsNoTracking().Where(a => a.CompanyId == ctx.CompanyId && a.ID == admission).Select(a => (int?)a.PatientId).FirstOrDefaultAsync(ct);
			return (admission, patient, null);
		}

		/// The nurse charts a waiting set — with what no monitor measures — through the bedside path (NEWS2, escalation).
		public async Task<(HospitalResult Result, int? News2, string? Risk, bool Escalated)> AcceptAsync(BusinessContext ctx, int id, HospitalVitalAcceptInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Admit, null, ct)) return (HospitalResult.Fail("forbidden"), null, null, false);
			var v = await Vitals(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == id, ct);
			if (v == null || v.AdmissionId == null) return (HospitalResult.Fail("not_found"), null, null, false);
			if (v.AnaesthesiaId != null) return (HospitalResult.Fail(TheatreOnly), null, null, false);   // p125: the anaesthetist's, not the ward's
			if (HospitalDeviceVitalRules.AcceptRefusal(v, input ?? new(), nowUtc) is string why) return (HospitalResult.Fail(why), null, null, false);
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			// only the first decision lands
			int n = await Vitals(ctx).Where(x => x.ID == id && x.Status == HospitalDeviceVitalStatus.Pending).ExecuteUpdateAsync(u => u
				.SetProperty(x => x.Status, HospitalDeviceVitalStatus.Accepted).SetProperty(x => x.DecidedAt, nowUtc).SetProperty(x => x.DecidedByEmployeeId, employeeId), ct);
			if (n != 1) { await tx.RollbackAsync(); return (HospitalResult.Fail("This reading was already decided"), null, null, false); }
			var obs = new HospitalObservationInput
			{
				AdmissionId = v.AdmissionId.Value, HeartRate = v.HeartRate, SpO2 = v.SpO2, RespRate = v.RespRate, SystolicBp = v.SystolicBp, DiastolicBp = v.DiastolicBp, TempC = v.TempC,
				Consciousness = input!.Consciousness, OnOxygen = input.OnOxygen, SpO2Scale2 = input.SpO2Scale2, PainScore = input.PainScore,
				Note = Clip(string.IsNullOrWhiteSpace(input.Note) ? "HL7 · " + v.Device : input.Note.Trim() + " · HL7 · " + v.Device, 300),
			};
			var r = await _obs.RecordAsync(ctx, obs, employeeId, nowUtc, ct, v.TakenAt);
			if (!r.Result.Ok) { await tx.RollbackAsync(); return r; }
			await Vitals(ctx).Where(x => x.ID == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.ObservationId, r.Result.Id), ct);
			await tx.CommitAsync();
			return r;
		}

		/// An artefact — not charted, with the nurse's reason.
		public async Task<HospitalResult> DiscardAsync(BusinessContext ctx, int id, string? reason, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Admit, null, ct)) return HospitalResult.Fail("forbidden");
			if (string.IsNullOrWhiteSpace(reason)) return HospitalResult.Fail("Write why the reading is not charted");
			string why = Clip(reason.Trim(), 500)!;
			if (await Vitals(ctx).AnyAsync(x => x.ID == id && x.AnaesthesiaId != null, ct)) return HospitalResult.Fail(TheatreOnly);   // p125
			int n = await Vitals(ctx).Where(x => x.ID == id && x.Status == HospitalDeviceVitalStatus.Pending && x.AnaesthesiaId == null).ExecuteUpdateAsync(u => u
				.SetProperty(x => x.Status, HospitalDeviceVitalStatus.Discarded).SetProperty(x => x.Detail, why)
				.SetProperty(x => x.DecidedAt, nowUtc).SetProperty(x => x.DecidedByEmployeeId, employeeId), ct);
			return n == 1 ? HospitalResult.Success(id) : await Vitals(ctx).AnyAsync(x => x.ID == id, ct) ? HospitalResult.Fail("This reading was already decided") : HospitalResult.Fail("not_found");
		}

		public async Task<(IReadOnlyList<HospitalDeviceVitalRow> Rows, int Total, int Waiting, bool Ready)> ListAsync(BusinessContext ctx, string? q, string? status, int page, int size, CancellationToken ct = default)
		{
			try
			{
				var query = from v in Vitals(ctx).AsNoTracking()
							join p0 in _db.HospitalPatients.AsNoTracking() on v.PatientId equals p0.ID into pp
							from p in pp.DefaultIfEmpty()
							join e0 in _db.Employee.AsNoTracking() on v.DecidedByEmployeeId equals e0.ID into ee
							from e in ee.DefaultIfEmpty()
							select new { v, p, e };
				// the incoming readings: a restricted file keeps its bed and number, found by its exact MRN, bed or device
				var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
				var hidden = mask.Hidden;
				if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.v.Status == status);
				if (!string.IsNullOrWhiteSpace(q))
				{
					var t = q.Trim();
					query = query.Where(x => x.v.Device.Contains(t) || (x.v.BedCode != null && x.v.BedCode.Contains(t))
						|| (x.v.Mrn != null && (hidden.Contains(x.v.PatientId ?? 0) ? x.v.Mrn == t : x.v.Mrn.Contains(t)))
						|| (x.p != null && (hidden.Contains(x.p.ID) ? x.p.Mrn == t : x.p.Name.Contains(t) || x.p.NameEn.Contains(t) || x.p.Mrn.Contains(t))));
				}
				int total = await query.CountAsync(ct);
				int waiting = await Vitals(ctx).CountAsync(x => x.Status == HospitalDeviceVitalStatus.Pending && x.AnaesthesiaId == null, ct);   // p125: the theatre's wait on the anaesthetist
				page = Math.Max(1, page);
				var rows = await query.OrderByDescending(x => x.v.Status == HospitalDeviceVitalStatus.Pending).ThenByDescending(x => x.v.ReceivedAt).ThenByDescending(x => x.v.ID)
					.Skip((page - 1) * size).Take(size).ToListAsync(ct);
				return (rows.Select(x => new HospitalDeviceVitalRow(x.v, x.p?.Name == null ? null : mask.Name(x.p.ID, x.p.Name), x.p?.NameEn == null ? null : mask.NameEn(x.p.ID, x.p.NameEn), x.p?.Mrn, x.v.BedCode, x.e == null ? null : EmployeeNames.Of(x.e))).ToList(), total, waiting, true);
			}
			catch (Microsoft.Data.SqlClient.SqlException) { return (Array.Empty<HospitalDeviceVitalRow>(), 0, 0, false); }
		}
	}
}
