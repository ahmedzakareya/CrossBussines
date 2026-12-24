using System.Globalization;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// SQL-137 — infusion pumps and ventilators, READ ONLY (the device-linking study: "we do not control the devices").
	//   · a pump or a ventilator, or its maker's gateway, sends what it is doing as HL7 v2 ORU^R01 (IHE PCD-01), each
	//     device in its own OBR group, each value by its IEEE 11073 (MDC) name in its unit;
	//   · the group is a pump or a ventilator by its OBR-4 (PUMP / INFUS / VENT) or, failing that, by the values it holds;
	//   · it is placed on a patient exactly as a monitor's set is (the bed in PV1-3 and/or the file number in PID-3, the
	//     same admission when both are named), else refused with why;
	//   · it is SHOWN as it came — on Inpatient > Pumps and ventilators and in the remote exam room — never charted, and
	//     no order of any kind goes back to the device: the acknowledgement says only that the message was read;
	//   · a value in a unit we do not read, or outside what such a device can show, is left out and named;
	//   · every message is kept as it came, once: the same device and control id again is a duplicate.
	// ==========================================================================================
	public sealed record HospitalTherapySet(string Kind, string? Drug, decimal? RateMlH, decimal? VolumeInfusedMl, decimal? VtbiMl, string? PumpState,
		string? VentMode, decimal? RespRate, decimal? TidalVolumeMl, decimal? PeepCmH2O, decimal? FiO2Pct, decimal? PeakCmH2O, IReadOnlyList<string> Left);
	public sealed record HospitalTherapyMessage(string Device, string MessageId, string? BedCode, string? Mrn, DateTime? TakenAt, IReadOnlyList<HospitalTherapySet> Sets);
	public sealed record HospitalTherapyRow(HospitalTherapyReading Reading, string? Patient, string? PatientEn, string? PatientMrn);

	public static class HospitalTherapyRules
	{
		public const string NoSets = "The message holds no infusion pump or ventilator reading";
		public const string NoneRead = "No infusion pump or ventilator value in the message could be read";

		// the parameter each MDC name stands for (the name may be the identifier or the text of OBX-3)
		private static readonly Dictionary<string, string> Codes = new(StringComparer.OrdinalIgnoreCase)
		{
			["MDC_FLOW_FLUID_PUMP"] = "RATE", ["157784"] = "RATE",
			["MDC_VOL_FLUID_DELIV"] = "VOL", ["MDC_VOL_FLUID_DELIV_TOTAL"] = "VOL",
			["MDC_VOL_FLUID_TBI"] = "VTBI", ["MDC_VOL_FLUID_TBI_REMAIN"] = "VTBI",
			["MDC_DRUG_NAME_TYPE"] = "DRUG",
			["MDC_PUMP_STAT"] = "STATE", ["MDC_PUMP_MODE"] = "STATE",
			["MDC_VENT_MODE"] = "MODE",
			["MDC_VENT_RESP_RATE"] = "RR", ["MDC_RESP_RATE"] = "RR",
			["MDC_VOL_AWAY_TIDAL"] = "VT", ["MDC_VENT_VOL_TIDAL"] = "VT", ["151980"] = "VT",
			["MDC_PRESS_AWAY_END_EXP_POS"] = "PEEP", ["MDC_VENT_PRESS_AWAY_END_EXP_POS"] = "PEEP", ["151976"] = "PEEP",
			["MDC_CONC_AWAY_O2_INSP"] = "FIO2", ["MDC_VENT_CONC_AWAY_O2_INSP"] = "FIO2",
			["MDC_PRESS_AWAY_INSP_PEAK"] = "PEAK", ["MDC_VENT_PRESS_AWAY_INSP_PEAK"] = "PEAK",
		};
		private static readonly HashSet<string> PumpParams = new() { "RATE", "VOL", "VTBI", "DRUG", "STATE" };
		private static readonly HashSet<string> VentParams = new() { "MODE", "RR", "VT", "PEEP", "FIO2", "PEAK" };

		/// The parameter an OBX names (by its identifier, else its text), or null.
		public static string? Parameter(string code, string text) =>
			Codes.TryGetValue(code.Trim(), out var p) ? p : Codes.TryGetValue(text.Trim(), out var q) ? q : null;

		private static string U(string? u) => (u ?? "").Trim().Replace(" ", "").ToLowerInvariant();
		/// A value in its own unit, as the screen shows it (mL/h, mL, /min, cmH2O, %), or null when the unit is not read.
		public static decimal? InUnit(string p, decimal v, string? unit) => p switch
		{
			"RATE" => U(unit) is "" or "ml/h" or "ml/hr" or "mlh-1" or "ml.h-1" or "mdc_dim_milli_l_per_hr" ? v : null,
			"VOL" or "VTBI" or "VT" => U(unit) is "" or "ml" or "mdc_dim_milli_l" ? v : U(unit) is "l" ? v * 1000m : null,
			"RR" => HospitalDeviceVitalRules.PerMinute(unit) || U(unit) is "mdc_dim_resp_per_min" ? v : null,
			"PEEP" or "PEAK" => U(unit) is "" or "cm[h2o]" or "cmh2o" or "mdc_dim_cm_h2o" ? v
				: U(unit) is "mbar" or "hpa" or "mdc_dim_milli_bar" ? Math.Round(v * 1.0197m, 1, MidpointRounding.AwayFromZero) : null,
			"FIO2" => U(unit) is "" or "%" or "mdc_dim_percent" ? v : null,
			_ => v,
		};
		/// What such a device can show; outside it the value is an artefact, left out and named.
		public static bool InRange(string p, decimal v) => p switch
		{
			"RATE" => v >= 0 && v <= 2000,
			"VOL" or "VTBI" => v >= 0 && v <= 100_000,
			"RR" => v >= 0 && v <= 80,
			"VT" => v >= 0 && v <= 3000,
			"PEEP" => v >= 0 && v <= 40,
			"FIO2" => v >= 21 && v <= 100,
			"PEAK" => v >= 0 && v <= 120,
			_ => true,
		};
		public static string Name(string p) => p switch
		{
			"RATE" => "Rate", "VOL" => "Volume infused", "VTBI" => "VTBI", "RR" => "RR", "VT" => "VT", "PEEP" => "PEEP", "FIO2" => "FiO2", "PEAK" => "Ppeak", _ => p,
		};

		/// Which device an OBR group is: by its OBR-4, else by the values it holds (null: neither).
		public static string? KindOf(string obr4, IEnumerable<string> parameters)
		{
			var t = obr4.ToUpperInvariant();
			if (t.Contains("VENT")) return HospitalTherapyDeviceKind.Ventilator;
			if (t.Contains("PUMP") || t.Contains("INFUS")) return HospitalTherapyDeviceKind.Pump;
			var ps = parameters.ToList();
			int pump = ps.Count(PumpParams.Contains), vent = ps.Count(VentParams.Contains);
			return pump == 0 && vent == 0 ? null : pump >= vent ? HospitalTherapyDeviceKind.Pump : HospitalTherapyDeviceKind.Ventilator;
		}

		private static string? Txt(string? s, int n) { s = s?.Trim(); return string.IsNullOrEmpty(s) ? null : s.Length <= n ? s : s[..n]; }

		/// The pumps' and ventilators' readings in a message, or why it cannot be read.
		public static (HospitalTherapyMessage? Message, string? Refusal) Parse(string? raw)
		{
			if (string.IsNullOrWhiteSpace(raw)) return (null, "The message is empty");
			var segs = raw.Trim('\uFEFF', '\u000B', '\u001C').Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimStart()).Where(s => s.Length > 0).ToList();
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
			string? mrn = null, bed = null; DateTime? when = null;

			// each OBR opens a device's group; OBX lines before any OBR form a group of their own
			var groups = new List<(string Obr4, List<string[]> Obx)>();
			foreach (var s in segs.Skip(1))
			{
				var f = s.Split(fs);
				string Fld(int n) => f.Length > n ? f[n] : "";
				switch (f[0])
				{
					case "PID": mrn ??= Comp(Fld(3), 1) is { Length: > 0 } x ? x : null; break;
					case "PV1": { var b = Comp(Fld(3), 3); bed ??= b.Length > 0 ? b : Comp(Fld(3), 1) is { Length: > 0 } y ? y : null; break; }
					case "OBR": groups.Add((Comp(Fld(4), 1) + " " + Comp(Fld(4), 2), new List<string[]>())); when ??= HospitalDeviceVitalRules.Time(Comp(Fld(7), 1)); break;
					case "OBX": if (groups.Count == 0) groups.Add(("", new List<string[]>())); groups[^1].Obx.Add(f); break;
				}
			}

			var sets = new List<HospitalTherapySet>();
			bool anyKnown = false;
			foreach (var (obr4, obx) in groups)
			{
				var num = new Dictionary<string, decimal>(); var txt = new Dictionary<string, string>(); var left = new List<string>(); var seen = new List<string>();
				foreach (var f in obx)
				{
					string Fld(int n) => f.Length > n ? f[n] : "";
					var p = Parameter(Comp(Fld(3), 1), Comp(Fld(3), 2));
					if (p == null) continue;
					var status = Fld(11).Trim().ToUpperInvariant();
					if (status is "X" or "D" or "W") continue;
					seen.Add(p); anyKnown = true;
					when ??= HospitalDeviceVitalRules.Time(Comp(Fld(14), 1));
					if (p is "DRUG" or "STATE" or "MODE")
					{
						// a coded value (CWE) is said by its text, else its code
						var v = Comp(Fld(5), 2) is { Length: > 0 } t2 ? t2 : Comp(Fld(5), 1);
						if (Txt(v, p == "DRUG" ? 100 : 30) is string tv && !txt.ContainsKey(p)) txt[p] = tv;
						continue;
					}
					// a unit sent by its MDC number (265266^MDC_DIM_MILLI_L_PER_HR^MDC) is read by its name
					string u1 = Comp(Fld(6), 1), units = u1.Length > 0 && u1.All(char.IsDigit) && Comp(Fld(6), 2).Length > 0 ? Comp(Fld(6), 2) : u1;
					if (!decimal.TryParse(Fld(5).Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var val)) continue;
					if (InUnit(p, val, units) is not decimal inUnit) { left.Add(HospitalDeviceVitalRules.Pack(HospitalDeviceVitalRules.LeftUnit, Name(p), units)); continue; }
					if (!InRange(p, inUnit)) { left.Add(HospitalDeviceVitalRules.Pack(HospitalDeviceVitalRules.LeftRange, Name(p), inUnit.ToString(CultureInfo.InvariantCulture))); continue; }
					if (!num.ContainsKey(p)) num[p] = inUnit;
				}
				var kind = KindOf(obr4, seen);
				if (kind == null) continue;
				decimal? N(string k, int d) => num.TryGetValue(k, out var x) ? Math.Round(x, d, MidpointRounding.AwayFromZero) : null;
				string? S(string k) => txt.TryGetValue(k, out var x) ? x : null;
				var set = kind == HospitalTherapyDeviceKind.Pump
					? new HospitalTherapySet(kind, S("DRUG"), N("RATE", 2), N("VOL", 1), N("VTBI", 1), S("STATE"), null, null, null, null, null, null, left)
					: new HospitalTherapySet(kind, null, null, null, null, null, S("MODE"), N("RR", 1), N("VT", 0), N("PEEP", 1), N("FIO2", 1), N("PEAK", 1), left);
				if (!Empty(set)) sets.Add(set);   // a group whose every value was left out reads as nothing
			}
			if (!anyKnown) return (null, NoSets);
			if (sets.Count == 0) return (null, NoneRead);
			return (new HospitalTherapyMessage(device, control, bed, mrn, when ?? HospitalDeviceVitalRules.Time(Msh(7)), sets), null);
		}

		public static bool Empty(HospitalTherapySet s) =>
			s.Drug == null && s.RateMlH == null && s.VolumeInfusedMl == null && s.VtbiMl == null && s.PumpState == null
			&& s.VentMode == null && s.RespRate == null && s.TidalVolumeMl == null && s.PeepCmH2O == null && s.FiO2Pct == null && s.PeakCmH2O == null;

		/// The HL7 acknowledgement: read and shown AA (AE when some values were left out, with which), the same message
		/// again AA, refused AR with why. It never carries an order for the device.
		public static (string Code, string? Text) Ack(string status, string? detail) => status switch
		{
			HospitalTherapyReadingStatus.Shown => string.IsNullOrEmpty(detail) ? ("AA", null) : ("AE", HospitalDeviceVitalRules.Plain(detail)),
			HospitalTherapyReadingStatus.Duplicate => ("AA", null),
			_ => ("AR", HospitalDeviceVitalRules.Plain(detail)),
		};

		private static string D(decimal v, string f) => v.ToString(f, CultureInfo.InvariantCulture);
		/// A reading in one line, by the abbreviations a bedside reads: "Noradrenaline · 6.50 mL/h · 42.0 mL infused · VTBI 50.0 mL · Infusing"
		/// or "SIMV · RR 16 · VT 480 mL · PEEP 6.0 cmH2O · FiO2 40% · Ppeak 22.0 cmH2O".
		public static string Line(HospitalTherapyReading r)
		{
			var parts = new List<string>();
			if (r.DeviceKind == HospitalTherapyDeviceKind.Pump)
			{
				if (r.Drug != null) parts.Add(r.Drug);
				if (r.RateMlH is decimal rate) parts.Add(D(rate, "0.##") + " mL/h");
				if (r.VolumeInfusedMl is decimal vol) parts.Add(D(vol, "0.0") + " mL infused");
				if (r.VtbiMl is decimal vtbi) parts.Add("VTBI " + D(vtbi, "0.0") + " mL");
				if (r.PumpState != null) parts.Add(r.PumpState);
			}
			else
			{
				if (r.VentMode != null) parts.Add(r.VentMode);
				if (r.RespRate is decimal rr) parts.Add("RR " + D(rr, "0.#"));
				if (r.TidalVolumeMl is decimal vt) parts.Add("VT " + D(vt, "0") + " mL");
				if (r.PeepCmH2O is decimal peep) parts.Add("PEEP " + D(peep, "0.#") + " cmH2O");
				if (r.FiO2Pct is decimal fio2) parts.Add("FiO2 " + D(fio2, "0.#") + "%");
				if (r.PeakCmH2O is decimal pk) parts.Add("Ppeak " + D(pk, "0.#") + " cmH2O");
			}
			return string.Join(" · ", parts);
		}
	}

	public sealed class HospitalTherapyDeviceService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly HospitalDeviceVitalService _vitals;
		public HospitalTherapyDeviceService(CrossDbContext db, IHospitalAccessService access, HospitalDeviceVitalService vitals) { _db = db; _access = access; _vitals = vitals; }

		private IQueryable<HospitalTherapyReading> Readings(BusinessContext ctx) => _db.Set<HospitalTherapyReading>().Where(x => x.CompanyId == ctx.CompanyId);
		private static string? Clip(string? s, int n) => string.IsNullOrEmpty(s) ? null : s.Length <= n ? s : s[..n];

		/// One message: each device's reading kept as it came, shown on the patient, or refused with why. The status and
		/// detail the acknowledgement is made from come back (a message with two devices: the first's, the details joined).
		public async Task<(HospitalResult Result, string Status, string? Detail)> ReceiveAsync(BusinessContext ctx, string? raw, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Admit, null, ct)) return (HospitalResult.Fail("forbidden"), HospitalTherapyReadingStatus.Refused, "forbidden");
			if (string.IsNullOrWhiteSpace(raw)) return (HospitalResult.Fail("The message is empty"), HospitalTherapyReadingStatus.Refused, "The message is empty");
			if (raw.Length > 200_000) return (HospitalResult.Fail("The message is too large"), HospitalTherapyReadingStatus.Refused, "The message is too large");
			var (msg, why) = HospitalTherapyRules.Parse(raw);
			int? adm = null, pat = null;
			string device = Clip(msg?.Device, 60) ?? "?", control = Clip(msg?.MessageId, 60) ?? "?";
			if (msg != null)
			{
				if (await Readings(ctx).AnyAsync(x => x.Device == device && x.MessageId == control && x.Status != HospitalTherapyReadingStatus.Duplicate, ct)) why = "duplicate";
				else if (msg.TakenAt is DateTime t && t > nowUtc.AddMinutes(5)) why = "The reading is dated in the future";
				else
				{
					var (a, p, who) = await _vitals.PlaceAsync(ctx, msg.BedCode, msg.Mrn, ct);
					if (who != null) why = who; else { adm = a; pat = p; }
				}
			}
			string status = why == "duplicate" ? HospitalTherapyReadingStatus.Duplicate : why != null ? HospitalTherapyReadingStatus.Refused : HospitalTherapyReadingStatus.Shown;
			var sets = msg?.Sets ?? Array.Empty<HospitalTherapySet>();
			var rows = new List<HospitalTherapyReading>();
			// every device's group is kept, each with the message's fate; a message that could not be read is kept once, as it came
			foreach (var s in sets.Count == 0 ? new HospitalTherapySet?[] { null } : sets.Cast<HospitalTherapySet?>())
			{
				var row = new HospitalTherapyReading
				{
					CompanyId = ctx.CompanyId, Device = device, MessageId = control, Raw = raw, ReceivedAt = nowUtc, ReceivedByEmployeeId = employeeId,
					DeviceKind = s?.Kind ?? HospitalTherapyDeviceKind.Pump, BedCode = Clip(msg?.BedCode, 30), Mrn = Clip(msg?.Mrn, 30), TakenAt = msg?.TakenAt,
					AdmissionId = adm, PatientId = pat, Status = status,
					Detail = status == HospitalTherapyReadingStatus.Refused ? Clip(why, 500) : status == HospitalTherapyReadingStatus.Shown && s != null && s.Left.Count > 0 ? Clip(string.Join("; ", s.Left), 500) : null,
				};
				if (s != null)
				{
					row.Drug = Clip(s.Drug, 100); row.RateMlH = s.RateMlH; row.VolumeInfusedMl = s.VolumeInfusedMl; row.VtbiMl = s.VtbiMl; row.PumpState = Clip(s.PumpState, 30);
					row.VentMode = Clip(s.VentMode, 30); row.RespRate = s.RespRate; row.TidalVolumeMl = s.TidalVolumeMl; row.PeepCmH2O = s.PeepCmH2O; row.FiO2Pct = s.FiO2Pct; row.PeakCmH2O = s.PeakCmH2O;
				}
				rows.Add(row);
			}
			_db.AddRange(rows);
			await _db.SaveChangesAsync(ct);
			var details = rows.Select(r => r.Detail).Where(d => !string.IsNullOrEmpty(d)).Distinct().ToList();
			return (HospitalResult.Success(rows[0].ID), status, details.Count == 0 ? null : string.Join("; ", details));
		}

		public async Task<(IReadOnlyList<HospitalTherapyRow> Rows, int Total, bool Ready)> ListAsync(BusinessContext ctx, string? q, string? kind, string? status, int page, int size, CancellationToken ct = default)
		{
			try
			{
				var query = from r in Readings(ctx).AsNoTracking()
							join p0 in _db.HospitalPatients.AsNoTracking() on r.PatientId equals p0.ID into pp
							from p in pp.DefaultIfEmpty()
							select new { r, p };
				// the incoming readings: a restricted file keeps its bed and number, found by its exact MRN, device, drug or bed
				var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
				var hidden = mask.Hidden;
				if (!string.IsNullOrWhiteSpace(kind)) query = query.Where(x => x.r.DeviceKind == kind);
				if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.r.Status == status);
				if (!string.IsNullOrWhiteSpace(q))
				{
					var t = q.Trim();
					query = query.Where(x => x.r.Device.Contains(t) || (x.r.BedCode != null && x.r.BedCode.Contains(t)) || (x.r.Drug != null && x.r.Drug.Contains(t))
						|| (x.r.Mrn != null && (hidden.Contains(x.r.PatientId ?? 0) ? x.r.Mrn == t : x.r.Mrn.Contains(t)))
						|| (x.p != null && (hidden.Contains(x.p.ID) ? x.p.Mrn == t : x.p.Name.Contains(t) || x.p.NameEn.Contains(t) || x.p.Mrn.Contains(t))));
				}
				int total = await query.CountAsync(ct);
				page = Math.Max(1, page);
				var rows = await query.OrderByDescending(x => x.r.ReceivedAt).ThenByDescending(x => x.r.ID).Skip((page - 1) * size).Take(size).ToListAsync(ct);
				return (rows.Select(x => new HospitalTherapyRow(x.r, x.p?.Name == null ? null : mask.Name(x.p.ID, x.p.Name), x.p?.NameEn == null ? null : mask.NameEn(x.p.ID, x.p.NameEn), x.p?.Mrn)).ToList(), total, true);
			}
			catch (Microsoft.Data.SqlClient.SqlException e) when (e.Number is 207 or 208) { return (Array.Empty<HospitalTherapyRow>(), 0, false); }
		}
	}
}
