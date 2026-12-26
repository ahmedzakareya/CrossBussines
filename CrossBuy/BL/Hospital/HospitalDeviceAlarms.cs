using System.Globalization;
using CrossBuy.BL.Platform;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL SQL-140 — DEVICE ALARMS (the device-linking evaluation's first gap, IHE ACM). A bedside monitor, or its
	// maker's gateway, reports an alarm as HL7 v2 ORU^R40 (IHE PCD-04) on the same monitor interface as its vital signs:
	//   · the alarm is placed on a patient by the bed and file number it names, exactly as a set of vital signs is
	//     (HospitalDeviceVitalService.PlaceAsync: both must be the same admission, else it reaches nobody and is refused);
	//   · it shows at once on the nursing station of the ward the patient's bed is in, until a nurse ACKNOWLEDGES it;
	//     the device's end of the alarm (phase "end", state "inactive") ends it, acknowledged or not — an alarm that
	//     ended unacknowledged stays on the station for an hour, for the nurse to see what happened;
	//   · an alarm of HIGH priority nobody acknowledged in 2 minutes (MEDIUM: 5) is sent to the patient's attending
	//     doctor, and in 5 (MEDIUM: 10) to the on-call doctor of that doctor's department (H68). A LOW alarm (a lead
	//     off, a battery) stays with the nurses. Each step is stamped only when someone was actually told: with nobody
	//     to tell it stays due and is tried again (the lab's lesson: the alarm most in need of chasing must not go quiet);
	//   · the same alarm again (device and alert id) changes nothing: devices repeat their messages.
	// Escalation runs on every read (the ward's alarm panel, and the alert poll every screen of the system makes) and, unless
	// the company turns it off (SQL-142), every 30 seconds from the background service, so an alarm is sent up the line even
	// when nobody is signed in. All of them claim each step in the database first, so a step is told once.
	// Nothing is ever sent back to the device: the acknowledgement on the screen is the hospital's, not the monitor's.
	// ==========================================================================================
	public sealed record HospitalAlarmMessage(string Device, string MessageId, string AlertId, string? BedCode, string? Mrn, DateTime? At,
		string Event, string? EventText, string? Parameter, decimal? Value, string? Unit, string Priority, string Kind, bool Ends);

	public sealed record HospitalDeviceAlarmRow(HospitalDeviceAlarm Alarm, string? Patient, string? PatientEn, string? PatientMrn, string? Photo, string? Bed,
		string? AcknowledgedBy, string? EscalatedTo, string? OnCallTo);

	public static class HospitalDeviceAlarmRules
	{
		/// Minutes before an unacknowledged alarm goes to the attending doctor, then to the on-call doctor; null: it does not.
		public static (int Attending, int OnCall)? Escalation(string priority) => priority switch
		{
			HospitalAlarmPriority.High => (2, 5),
			HospitalAlarmPriority.Medium => (5, 10),
			_ => null,
		};
		/// An alarm that ended without being acknowledged stays on the station this long.
		public const int EndedShownMinutes = 60;

		public const string Attending = "attending";
		public const string OnCall = "oncall";

		/// A message of alarms (ORU^R40), not of measurements: the monitor interface hands it here.
		public static bool IsAlarm(string? raw)
		{
			if (string.IsNullOrWhiteSpace(raw)) return false;
			var msh = raw.TrimStart('\uFEFF', '\u000B', ' ', '\r', '\n');
			if (!msh.StartsWith("MSH") || msh.Length < 8) return false;
			char fs = msh[3], cs = msh[4];
			int end = msh.IndexOfAny(new[] { '\r', '\n' }); if (end > 0) msh = msh[..end];
			var f = msh.Split(fs);
			var t = f.Length > 8 ? f[8].Split(cs) : Array.Empty<string>();
			return t.Length > 1 && t[0].Trim().Equals("ORU", StringComparison.OrdinalIgnoreCase) && t[1].Trim().Equals("R40", StringComparison.OrdinalIgnoreCase);
		}

		/// OBX-8 of the event: its priority (PH, PM, PL, PN) and its type (SP, ST), each optional.
		public static (string? Priority, string? Kind) Flags(string? field, char rs, char cs)
		{
			string? p = null, k = null;
			foreach (var tok in (field ?? "").Split(rs).SelectMany(r => r.Split(cs)).Select(x => x.Trim().ToUpperInvariant()))
			{
				p ??= tok switch { "PH" => HospitalAlarmPriority.High, "PM" => HospitalAlarmPriority.Medium, "PL" or "PN" => HospitalAlarmPriority.Low, _ => null };
				k ??= tok switch { "SP" => HospitalAlarmKind.Patient, "ST" => HospitalAlarmKind.Technical, _ => null };
			}
			return (p, k);
		}

		/// A device problem by its name, when the device does not say SP or ST.
		public static bool LooksTechnical(string ev)
		{
			var e = ev.ToUpperInvariant();
			return e.Contains("LEAD") || e.Contains("PROBE") || e.Contains("SENSOR") || e.Contains("DISCONN") || e.Contains("BATT") || e.Contains("EQUIP") || e.Contains("TECH");
		}

		static bool IsEvent(string s) => s.StartsWith("MDC_EVT_", StringComparison.OrdinalIgnoreCase);

		/// The alarm in a monitor's ORU^R40, or why it cannot be read.
		public static (HospitalAlarmMessage? Alarm, string? Refusal) Parse(string? raw)
		{
			if (string.IsNullOrWhiteSpace(raw)) return (null, "The message is empty");
			var segs = raw.Trim('\uFEFF', '\u000B', '\u001C').Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimStart()).Where(s => s.Length > 0).ToList();
			var msh = segs.FirstOrDefault();
			if (msh == null || !msh.StartsWith("MSH") || msh.Length < 8) return (null, "This is not an HL7 message (no MSH segment)");
			char fs = msh[3], cs = msh[4], rs = msh.Length > 5 ? msh[5] : '~';
			var m = msh.Split(fs);
			string Msh(int n) => m.Length > n - 1 ? m[n - 1] : "";
			string Comp(string field, int n) { var c = field.Split(cs); return c.Length > n - 1 ? c[n - 1].Trim() : ""; }
			if (!IsAlarm(msh)) return (null, "Only alarm messages (ORU^R40) are read here");
			string device = Comp(Msh(3), 1), control = Msh(10).Trim();
			if (device.Length == 0) return (null, "The message names no sending device (MSH-3)");
			if (control.Length == 0) return (null, "The message has no control id (MSH-10)");
			string? mrn = null, bed = null, alertId = null, ev = null, evText = null, param = null, unit = null, prio = null, kind = null;
			decimal? value = null; DateTime? at = null; bool ends = false;
			foreach (var s in segs.Skip(1))
			{
				var f = s.Split(fs);
				string Fld(int n) => f.Length > n ? f[n] : "";
				switch (f[0])
				{
					case "PID": mrn ??= Comp(Fld(3), 1) is { Length: > 0 } x ? x : null; break;
					case "PV1": { var b = Comp(Fld(3), 3); bed ??= b.Length > 0 ? b : Comp(Fld(3), 1) is { Length: > 0 } y ? y : null; break; }
					case "OBR":
						alertId ??= Comp(Fld(3), 1) is { Length: > 0 } a ? a : Comp(Fld(2), 1) is { Length: > 0 } a2 ? a2 : null;
						at ??= HospitalDeviceVitalRules.Time(Comp(Fld(7), 1));
						break;
					case "OBX":
					{
						string c1 = Comp(Fld(3), 1), c2 = Comp(Fld(3), 2), val = Fld(5).Split(rs)[0].Trim();
						string name = IsEvent(c2) || c2.StartsWith("MDC_ATTR_", StringComparison.OrdinalIgnoreCase) ? c2 : c1;
						if (IsEvent(name))
						{
							if (ev != null) break;   // one alarm a message: the first event
							// IHE PCD-04 names the event in OBX-5 under a generic OBX-3 (MDC_EVT_ALARM): the specific one wins
							ev = (new[] { Comp(val, 2), Comp(val, 1) }.FirstOrDefault(IsEvent) ?? name).ToUpperInvariant();
							var txt = Comp(val, 2) is { Length: > 0 } t2 ? t2 : Comp(val, 1);
							if (txt.Length > 0 && !decimal.TryParse(txt, NumberStyles.Number, CultureInfo.InvariantCulture, out _) && !IsEvent(txt)) evText = txt;
							var (p, k) = Flags(Fld(8), rs, cs); prio ??= p; kind ??= k;
							at ??= HospitalDeviceVitalRules.Time(Comp(Fld(14), 1));
							break;
						}
						switch (name.ToUpperInvariant())
						{
							case "MDC_ATTR_EVENT_PHASE": if (Comp(val, 1).Equals("end", StringComparison.OrdinalIgnoreCase)) ends = true; break;
							case "MDC_ATTR_ALARM_STATE": if (Comp(val, 1).Equals("inactive", StringComparison.OrdinalIgnoreCase)) ends = true; break;
							case "MDC_ATTR_ALARM_PRIORITY": prio ??= Flags(val, rs, cs).Priority; break;
							case "MDC_ATTR_ALERT_TYPE": kind ??= Flags(val, rs, cs).Kind; break;
							default:
								if (param == null && HospitalDeviceVitalRules.Parameter(c1, c2) is string pp
									&& decimal.TryParse(Comp(val, 1), NumberStyles.Number, CultureInfo.InvariantCulture, out var v))
								{ param = pp == "PR" ? "HR" : pp is "SBP" or "DBP" ? "BP" : pp; value = v; unit = HospitalDeviceVitalRules.Unit(Fld(6), cs); }   // p126 C2: an IEEE unit as UCUM
								break;
						}
						break;
					}
				}
			}
			if (ev == null) return (null, "The message names no alarm (an MDC_EVT_ event)");
			kind ??= LooksTechnical(ev) ? HospitalAlarmKind.Technical : HospitalAlarmKind.Patient;
			prio ??= kind == HospitalAlarmKind.Technical ? HospitalAlarmPriority.Low : HospitalAlarmPriority.Medium;
			return (new HospitalAlarmMessage(device, control, alertId ?? control, bed, mrn, at ?? HospitalDeviceVitalRules.Time(Msh(7)), ev, evText, param, value, unit, prio, kind, ends), null);
		}

		/// What the screen calls the event: a resource key and the measurement it is about ("{0} above its limit"), or the
		/// device's own text when the event is not one the system names.
		public static (string Key, string? Arg) Label(string ev, string? text, string? parameter) => ev.ToUpperInvariant() switch
		{
			"MDC_EVT_HI" or "MDC_EVT_HI_GT_LIM" => ("alarm:high", parameter),
			"MDC_EVT_LO" or "MDC_EVT_LO_LT_LIM" => ("alarm:low", parameter),
			"MDC_EVT_ECG_ASYSTOLE" => ("alarm:asystole", null),
			"MDC_EVT_ECG_V_FIB" or "MDC_EVT_ECG_V_FIB_TACHY" => ("alarm:vfib", null),
			"MDC_EVT_ECG_V_TACHY" or "MDC_EVT_ECG_V_TACH" => ("alarm:vtach", null),
			"MDC_EVT_APNEA" => ("alarm:apnoea", null),
			"MDC_EVT_DESAT" => ("alarm:desat", null),
			"MDC_EVT_LEAD_DISCONN" or "MDC_EVT_ECG_LEAD_OFF" => ("alarm:lead", null),
			"MDC_EVT_PROBE_DISCONN" or "MDC_EVT_SENSOR_DISCONN" => ("alarm:probe", null),
			"MDC_EVT_BATT_LO" => ("alarm:battery", null),
			_ => ("alarm:other", text ?? ev),
		};

		/// The escalation steps due now: the attending doctor, then the on-call doctor. Only an active alarm nobody acknowledged.
		public static IReadOnlyList<string> Due(HospitalDeviceAlarm a, DateTime nowUtc)
		{
			var list = new List<string>();
			if (a.Status != HospitalDeviceAlarmStatus.Active || a.AcknowledgedAt != null || Escalation(a.Priority) is not { } w) return list;
			var waited = nowUtc - a.ReceivedAt;
			if (a.EscalatedAt == null && waited >= TimeSpan.FromMinutes(w.Attending)) list.Add(Attending);
			if (a.OnCallAt == null && waited >= TimeSpan.FromMinutes(w.OnCall)) list.Add(OnCall);
			return list;
		}

		/// sg33 on the device side: a step has been due for over a minute (the sweep runs every 30 seconds) and neither was
		/// claimed - no attending doctor and no on-call doctor took it, so it reached no one (the lists show it in red).
		public static bool NobodyToTell(HospitalDeviceAlarm a, DateTime nowUtc) =>
			a.EscalatedAt == null && a.OnCallAt == null && Due(a, nowUtc.AddMinutes(-1)).Count > 0;

		/// sg33: the attending step was passed with no attending doctor and the on-call doctor was told straight away.
		public static bool WentStraightToOnCall(HospitalDeviceAlarm a) => a.EscalatedAt != null && a.EscalatedToEmployeeId == null && a.OnCallEmployeeId != null;

		/// Why this alarm cannot be acknowledged, or null.
		public static string? AckRefusal(HospitalDeviceAlarm? a)
		{
			if (a == null) return "not_found";
			if (a.Status == HospitalDeviceAlarmStatus.Refused) return "This alarm reached no patient: there is nothing to acknowledge";
			if (a.AcknowledgedAt != null) return "This alarm was already acknowledged";
			return null;
		}

		/// The HL7 acknowledgement to the device: read (AA), or refused (AR) with why. It never says a nurse saw it.
		public static (string Code, string? Text) Ack(string status, string? detail) =>
			status == HospitalDeviceAlarmStatus.Refused ? ("AR", HospitalDeviceVitalRules.Plain(detail)) : ("AA", null);
	}

	public sealed class HospitalDeviceAlarmService
	{
		public const string NoTable = "The device alarms table is not created yet (hospital_device_alarms.sql).";
		public const string NotificationType = "hospital_device_alarm";
		public const string NoSettingsTable = "The alarm settings table is not created yet (hospital_device_alarm_settings.sql).";
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly HospitalDeviceVitalService _vitals;
		private readonly INotificationService _notify;
		public HospitalDeviceAlarmService(CrossDbContext db, IHospitalAccessService access, HospitalDeviceVitalService vitals, INotificationService notify)
		{ _db = db; _access = access; _vitals = vitals; _notify = notify; }

		private IQueryable<HospitalDeviceAlarm> Alarms(BusinessContext ctx) => _db.Set<HospitalDeviceAlarm>().Where(x => x.CompanyId == ctx.CompanyId);
		private static string? Clip(string? s, int n) => string.IsNullOrEmpty(s) ? null : s.Length <= n ? s : s[..n];
		private static bool Missing(Exception e) => e is Microsoft.Data.SqlClient.SqlException s && s.Number is 207 or 208;

		/// The ward a patient's current bed is in.
		private async Task<int?> WardOfAsync(BusinessContext ctx, int admissionId, CancellationToken ct) =>
			await (from s in _db.HospitalBedStays.AsNoTracking()
				   join r in _db.HospitalRooms.AsNoTracking() on s.RoomId equals r.ID
				   where s.CompanyId == ctx.CompanyId && s.AdmissionId == admissionId && s.EndedAt == null
				   select (int?)r.WardId).FirstOrDefaultAsync(ct);

		/// One alarm message: a new alarm on a patient's ward, the end of one already shown, the same one again (nothing
		/// changes), or refused with why. The row's id, its status and the reason the device is told.
		public async Task<(HospitalResult Result, string Status, string? Detail)> ReceiveAsync(BusinessContext ctx, string? raw, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Admit, null, ct)) return (HospitalResult.Fail("forbidden"), "", null);
			if (string.IsNullOrWhiteSpace(raw)) return (HospitalResult.Fail("The message is empty"), "", null);
			if (raw.Length > 200_000) return (HospitalResult.Fail("The message is too large"), "", null);
			var (m, why) = HospitalDeviceAlarmRules.Parse(raw);
			if (m != null)
			{
				string dev = Clip(m.Device, 60)!, aid = Clip(m.AlertId, 60)!;
				var known = await Alarms(ctx).Where(x => x.Device == dev && x.AlertId == aid && x.Status != HospitalDeviceAlarmStatus.Refused).OrderByDescending(x => x.ID).FirstOrDefaultAsync(ct);
				if (known != null)
				{
					// the end of an alarm already shown; the same alarm again changes nothing
					if (m.Ends && known.Status == HospitalDeviceAlarmStatus.Active)
					{
						known.Status = HospitalDeviceAlarmStatus.Ended;
						known.EndedAt = m.At is DateTime e && e <= nowUtc.AddMinutes(5) ? e : nowUtc;
						await _db.SaveChangesAsync(ct);
					}
					return (HospitalResult.Success(known.ID), known.Status, null);
				}
				if (m.At is DateTime t && t > nowUtc.AddMinutes(5)) why = "The alarm is dated in the future";
			}
			var row = new HospitalDeviceAlarm
			{
				CompanyId = ctx.CompanyId, Raw = raw, ReceivedAt = nowUtc, ReceivedByEmployeeId = employeeId, Device = Clip(m?.Device, 60) ?? "?", MessageId = Clip(m?.MessageId, 60) ?? "?",
				AlertId = Clip(m?.AlertId, 60) ?? "?", BedCode = Clip(m?.BedCode, 30), Mrn = Clip(m?.Mrn, 30), Event = Clip(m?.Event, 60) ?? "?", EventText = Clip(m?.EventText, 100),
				Parameter = m?.Parameter, Value = m?.Value is decimal v && Math.Abs(v) < 10_000_000m ? Math.Round(v, 2) : null, Unit = Clip(m?.Unit, 20),
				Priority = m?.Priority ?? HospitalAlarmPriority.Medium, Kind = m?.Kind ?? HospitalAlarmKind.Patient, StartedAt = m?.At ?? nowUtc,
			};
			if (m != null && why == null)
			{
				var (adm, pat, who) = await _vitals.PlaceAsync(ctx, m.BedCode, m.Mrn, ct);
				if (who != null) why = who;
				else { row.AdmissionId = adm; row.PatientId = pat; row.WardId = await WardOfAsync(ctx, adm!.Value, ct); }
			}
			if (why != null) { row.Status = HospitalDeviceAlarmStatus.Refused; row.Detail = Clip(why, 500); }
			else if (m!.Ends) { row.Status = HospitalDeviceAlarmStatus.Ended; row.EndedAt = nowUtc; }   // an end whose start never came: shown, already ended
			else row.Status = HospitalDeviceAlarmStatus.Active;
			_db.Add(row);
			await _db.SaveChangesAsync(ct);
			return (HospitalResult.Success(row.ID), row.Status, row.Detail);
		}

		private async Task<IReadOnlyList<HospitalDeviceAlarmRow>> RowsAsync(BusinessContext ctx, List<HospitalDeviceAlarm> list, CancellationToken ct)
		{
			var pids = list.Select(a => a.PatientId).OfType<int>().Distinct().ToList();
			var patients = await _db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && pids.Contains(p.ID))
				.Select(p => new { p.ID, p.Name, p.NameEn, p.Mrn, p.PhotoPath }).ToDictionaryAsync(p => p.ID, ct);
			var eids = list.SelectMany(a => new[] { a.AcknowledgedByEmployeeId, a.EscalatedToEmployeeId, a.OnCallEmployeeId }).OfType<int>().Distinct().ToList();
			var people = await _db.Employee.AsNoTracking().Where(e => eids.Contains(e.ID) && e.EmpCompanyID == ctx.CompanyId)
				.Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToDictionaryAsync(e => e.ID, e => DisplayName.Of(e.FullName ?? "", e.FullNameEn), ct);
			string? N(int? id) => id is int i && people.TryGetValue(i, out var n) ? n : null;
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);   // the alarm board and log: a restricted file keeps its bed and number
			return list.Select(a =>
			{
				var p = a.PatientId is int pid && patients.TryGetValue(pid, out var x) ? x : null;
				return new HospitalDeviceAlarmRow(a, p?.Name == null ? null : mask.Name(a.PatientId, p.Name), p?.NameEn == null ? null : mask.NameEn(a.PatientId, p.NameEn), p?.Mrn, mask.Detail(a.PatientId, p?.PhotoPath), a.BedCode, N(a.AcknowledgedByEmployeeId), N(a.EscalatedToEmployeeId), N(a.OnCallEmployeeId));
			}).ToList();
		}

		/// What a ward's nursing station shows: the alarms nobody acknowledged yet, those acknowledged within the hour, and those
		/// that ended unacknowledged within the hour —
		/// unacknowledged first, the highest priority first, the newest first. Null: the table is not created.
		public async Task<IReadOnlyList<HospitalDeviceAlarmRow>?> WardAsync(BusinessContext ctx, int wardId, DateTime nowUtc, CancellationToken ct = default)
		{
			try
			{
				var since = nowUtc.AddMinutes(-HospitalDeviceAlarmRules.EndedShownMinutes);
				// an acknowledged alarm leaves the station an hour after the acknowledgement, even when its device never ends it
				var list = await Alarms(ctx).AsNoTracking().Where(a => a.WardId == wardId && a.Status != HospitalDeviceAlarmStatus.Refused
						&& ((a.Status == HospitalDeviceAlarmStatus.Active && a.AcknowledgedAt == null) || a.AcknowledgedAt >= since
							|| (a.Status == HospitalDeviceAlarmStatus.Ended && a.AcknowledgedAt == null && a.EndedAt >= since)))
					.OrderByDescending(a => a.ID).Take(100).ToListAsync(ct);
				int Rank(string p) => p == HospitalAlarmPriority.High ? 0 : p == HospitalAlarmPriority.Medium ? 1 : 2;
				list = list.OrderBy(a => a.AcknowledgedAt != null).ThenBy(a => a.Status != HospitalDeviceAlarmStatus.Active).ThenBy(a => Rank(a.Priority)).ThenByDescending(a => a.ReceivedAt).ToList();
				return await RowsAsync(ctx, list, ct);
			}
			catch (Exception e) when (Missing(e)) { return null; }
		}

		/// Every alarm the devices sent, newest first: searched by patient, file number, bed or device.
		public async Task<(IReadOnlyList<HospitalDeviceAlarmRow> Rows, int Total, bool Ready)> ListAsync(BusinessContext ctx, string? q, string? status, string? priority, int page, int size, CancellationToken ct = default)
		{
			try
			{
				var x = Alarms(ctx).AsNoTracking();
				if (!string.IsNullOrEmpty(status)) x = x.Where(a => a.Status == status);
				if (!string.IsNullOrEmpty(priority)) x = x.Where(a => a.Priority == priority);
				if (!string.IsNullOrWhiteSpace(q))
				{
					var s = q.Trim();
					// a restricted file: found by its exact MRN, its bed or the device; never by its name
					var hidden = (await HospitalNameMask.ForAsync(_db, _access, ctx, ct)).Hidden;
					var pids = _db.HospitalPatients.Where(p => p.CompanyId == ctx.CompanyId && (hidden.Contains(p.ID) ? p.Mrn == s : p.Name.Contains(s) || (p.NameEn != null && p.NameEn.Contains(s)) || p.Mrn.Contains(s))).Select(p => p.ID);
					x = x.Where(a => (a.PatientId != null && pids.Contains(a.PatientId.Value)) || (a.Mrn != null && (hidden.Contains(a.PatientId ?? 0) ? a.Mrn == s : a.Mrn.Contains(s))) || (a.BedCode != null && a.BedCode.Contains(s)) || a.Device.Contains(s));
				}
				int total = await x.CountAsync(ct);
				var list = await x.OrderByDescending(a => a.ID).Skip((Math.Max(1, page) - 1) * size).Take(size).ToListAsync(ct);
				return (await RowsAsync(ctx, list, ct), total, true);
			}
			catch (Exception e) when (Missing(e)) { return (Array.Empty<HospitalDeviceAlarmRow>(), 0, false); }
		}

		/// A nurse acknowledges an alarm: it stops being escalated. The device keeps its own alarm until it ends it.
		public async Task<HospitalResult> AcknowledgeAsync(BusinessContext ctx, int id, string? note, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Admit, null, ct)) return HospitalResult.Fail("forbidden");
			var a = await Alarms(ctx).FirstOrDefaultAsync(x => x.ID == id, ct);
			if (HospitalDeviceAlarmRules.AckRefusal(a) is string why) return HospitalResult.Fail(why);
			a!.AcknowledgedAt = nowUtc; a.AcknowledgedByEmployeeId = employeeId; a.AckNote = Clip(note?.Trim(), 300);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateConcurrencyException) { return HospitalResult.Fail("This alarm was already acknowledged"); }
			return HospitalResult.Success(a.ID);
		}

		/// Whether the background service sends this company's alarms up the line: no row (or no table yet) is the default, on.
		public static async Task<bool> BackgroundOnAsync(CrossDbContext db, int companyId, CancellationToken ct)
		{
			try { return await db.Set<HospitalDeviceAlarmSettings>().AsNoTracking().Where(s => s.CompanyId == companyId).Select(s => (bool?)s.BackgroundEscalation).FirstOrDefaultAsync(ct) ?? true; }
			catch (Exception e) when (Missing(e)) { return true; }
		}

		/// The setting as the alarms screen shows it: on or off, and whether it can be saved here (the table exists).
		public async Task<(bool On, bool Ready)> SettingsAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			try { return (await _db.Set<HospitalDeviceAlarmSettings>().AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId).Select(s => (bool?)s.BackgroundEscalation).FirstOrDefaultAsync(ct) ?? true, true); }
			catch (Exception e) when (Missing(e)) { return (true, false); }
		}

		/// Turns the background escalation on or off for the company (the hospital's managers).
		public async Task<HospitalResult> SaveSettingsAsync(BusinessContext ctx, bool on, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			try
			{
				var row = await _db.Set<HospitalDeviceAlarmSettings>().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId, ct);
				if (row == null) _db.Add(row = new HospitalDeviceAlarmSettings { CompanyId = ctx.CompanyId });
				row.BackgroundEscalation = on; row.UpdatedAt = nowUtc; row.UpdatedByEmployeeId = employeeId;
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success();
			}
			catch (Exception e) when (Missing(e)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(NoSettingsTable); }
		}

		/// Sends the alarms nobody acknowledged in time up the line: the attending doctor, then the on-call doctor. Idempotent;
		/// run on every read. A step is stamped only when there is someone to tell (with nobody it is tried again), and the
		/// stamp is claimed atomically before the notification goes, so two reads at the same moment tell once.
		/// Returns how many steps this call told (the background service logs them; the screens ignore it).
		public async Task<int> MaintainAsync(BusinessContext ctx, DateTime nowUtc, DateTime wardTime, CancellationToken ct = default)
		{
			int told = 0;
			List<HospitalDeviceAlarm> open;
			try
			{
				var oldest = nowUtc.AddMinutes(-2);
				var aside = HospitalEscalationBackoff.Shared.SetAside("alarm", ctx.CompanyId, nowUtc);   // sg33: oldest first, no starving
				open = await Alarms(ctx).AsNoTracking().Where(a => a.Status == HospitalDeviceAlarmStatus.Active && a.AcknowledgedAt == null && a.Priority != HospitalAlarmPriority.Low
					&& (a.EscalatedAt == null || a.OnCallAt == null) && a.ReceivedAt <= oldest && !aside.Contains(a.ID)).OrderBy(a => a.ReceivedAt).ThenBy(a => a.ID).Take(50).ToListAsync(ct);
			}
			catch (Exception e) when (Missing(e)) { return 0; }
			foreach (var a in open)
			{
				var due = HospitalDeviceAlarmRules.Due(a, nowUtc);
				if (due.Count == 0) continue;
				var adm = await _db.HospitalAdmissions.AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId && x.ID == a.AdmissionId).Select(x => new { x.AttendingEmployeeId, x.PatientId }).FirstOrDefaultAsync(ct);
				var p = await _db.HospitalPatients.AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId && x.ID == a.PatientId).Select(x => new { x.Name, x.NameEn, x.Mrn }).FirstOrDefaultAsync(ct);
				if (adm == null || p == null) continue;
				int minutes = (int)Math.Floor((nowUtc - a.ReceivedAt).TotalMinutes);
				// called only after this read's claim landed (one row updated): the claim is the one gate, so a step is told once
				async Task Tell(int to, string level)
				{
					told++;
					var key = $"hosp-device-alarm:{a.ID}:{level}";
					string pAr = a.Priority == HospitalAlarmPriority.High ? "عالية" : "متوسطة";
					string what = a.EventText ?? a.Event;
					await _notify.NotifyAsync(to,
						"إنذار جهاز لم تُقرّ به التمريض: " + p.Name, "Device alarm not acknowledged: " + DisplayName.Of(p.NameEn ?? "", p.Name),
						$"السرير {a.BedCode ?? "—"} · {p.Mrn} · أولوية {pAr} · منذ {minutes} دقيقة · {what}",
						$"Bed {a.BedCode ?? "—"} · {p.Mrn} · {a.Priority} priority · {minutes} min · {what}",
						NotificationType, a.ID, a.WardId is int w ? $"/Hospital/Nursing?ward={w}" : "/Hospital/Wards/Alarms", ctx.CompanyId, null,
						priority: "Critical", category: "hospital", dedupKey: key, icon: "ki-notification-bing");
				}
				// each step is CLAIMED in the database before anyone is told: the ward panel and the alert poll run at once,
				// and both used to find the alarm due and send it twice; only the read whose claim lands tells
				// sg32/sg33: who is told comes from the shared chain (HospitalEscalationChain), the same plan the early-warning
				// response uses - the attending, then the first on-call shift of their department with a signed-in doctor;
				// with no attending doctor, straight to the on-call doctor of the company's fallback department
				bool attDue = due.Contains(HospitalDeviceAlarmRules.Attending), ocDue = due.Contains(HospitalDeviceAlarmRules.OnCall);
				int? onCall = ocDue || adm.AttendingEmployeeId == null ? await HospitalEscalationChain.OnCallAsync(_db, ctx.CompanyId, adm.AttendingEmployeeId, wardTime, ct) : null;
				var plan = HospitalEscalationChain.Plan(attDue, ocDue, adm.AttendingEmployeeId, onCall);
				// sg33: a step that found no one is set aside until something changes, so it cannot starve newer alarms
				if (HospitalEscalationChain.Waits(plan, ocDue)) HospitalEscalationBackoff.Shared.Waiting("alarm", ctx.CompanyId, a.ID, nowUtc);
				else HospitalEscalationBackoff.Shared.Done("alarm", ctx.CompanyId, a.ID);
				if (plan.TellAttending is int doc
					&& await Alarms(ctx).Where(x => x.ID == a.ID && x.EscalatedAt == null && x.AcknowledgedAt == null)
						.ExecuteUpdateAsync(u => u.SetProperty(x => x.EscalatedAt, nowUtc).SetProperty(x => x.EscalatedToEmployeeId, doc), ct) == 1)
					await Tell(doc, HospitalDeviceAlarmRules.Attending);
				// the on-call claim also closes a skipped attending step (no attending: EscalatedTo stays empty)
				if (plan.TellOnCall is int oc
					&& await Alarms(ctx).Where(x => x.ID == a.ID && x.OnCallAt == null && x.AcknowledgedAt == null)
						.ExecuteUpdateAsync(u => u.SetProperty(x => x.OnCallAt, nowUtc).SetProperty(x => x.OnCallEmployeeId, oc)
							.SetProperty(x => x.EscalatedAt, x => x.EscalatedAt ?? nowUtc), ct) == 1)
					await Tell(oc, HospitalDeviceAlarmRules.OnCall);
			}
			return told;
		}
	}
	/// SQL-142 — sends unacknowledged device alarms up the line every 30 seconds, for each company that has not turned it
	/// off, so an alarm reaches the doctor even when nobody is signed in to read the nursing station. It is a singleton:
	/// it takes only the scope factory and makes one scope per company, bound to that company as a worker (a device path
	/// must bind a context). It shares MaintainAsync with the screens, whose atomic claim keeps a step from being told twice.
	public sealed class HospitalDeviceAlarmEscalatorService : BackgroundService
	{
		private readonly IServiceScopeFactory _scopes;
		private readonly IWorkerGate _gate;
		private readonly CertificationRuntimeState _certification;
		private readonly IConfiguration? _config;
		private readonly ILogger<HospitalDeviceAlarmEscalatorService> _log;

		public HospitalDeviceAlarmEscalatorService(IServiceScopeFactory scopes, IWorkerGate gate, CertificationRuntimeState certification, ILogger<HospitalDeviceAlarmEscalatorService> log, IConfiguration? config = null)
		{ _scopes = scopes; _gate = gate; _certification = certification; _log = log; _config = config; }

		protected override async Task ExecuteAsync(CancellationToken stop)
		{
			if (_certification.BackgroundWritersSuppressed) { _log.LogInformation("Hospital alarm escalator is suppressed: this host is a certification runtime."); return; }
			int seconds = Math.Max(15, _config?.GetValue<int?>("Hospital:Alarms:EscalateSeconds") ?? 30);
			try { await Task.Delay(TimeSpan.FromSeconds(25), stop); } catch (TaskCanceledException) { return; }
			if (!await _gate.WaitUntilAllowedAsync(nameof(HospitalDeviceAlarmEscalatorService), stop)) return;
			using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));
			do
			{
				if (!await _gate.IsStillAllowedAsync(nameof(HospitalDeviceAlarmEscalatorService), stop))
				{
					if (!await _gate.WaitUntilAllowedAsync(nameof(HospitalDeviceAlarmEscalatorService), stop)) return;
				}
				try
				{
					using var root = _scopes.CreateScope();
					await WorkerCompanyRunner.ForEachCompanyAsync(root.ServiceProvider.GetRequiredService<IWorkerCompanyScope>(), _log, nameof(HospitalDeviceAlarmEscalatorService),
						async companyId => await RunCompanyAsync(companyId, stop), stop);
				}
				catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
				catch (Exception ex) { _log.LogError(ex, "Hospital alarm escalator: the run failed."); }
			}
			while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false));
		}

		private async Task RunCompanyAsync(int companyId, CancellationToken stop)
		{
			using var scope = WorkerScope.ForCompany(_scopes, companyId);
			var sp = scope.ServiceProvider;
			var ctx = sp.GetRequiredService<IBusinessContextFactory>().ForWorker(companyId);
			// each sweep in its own try: a failure of one is logged with the company and never stops the other
			try
			{
				if (await HospitalDeviceAlarmService.BackgroundOnAsync(sp.GetRequiredService<CrossDbContext>(), companyId, stop))
				{
					var obs = ActivatorUtilities.CreateInstance<HospitalObservationService>(sp);
					var vitals = ActivatorUtilities.CreateInstance<HospitalDeviceVitalService>(sp, obs);
					var svc = ActivatorUtilities.CreateInstance<HospitalDeviceAlarmService>(sp, vitals);
					int told = await svc.MaintainAsync(ctx, DateTime.UtcNow, DateTime.Now, stop);
					if (told > 0) _log.LogInformation("Hospital alarm escalator: company {CompanyId} - {Count} unacknowledged alarm step(s) sent to the doctors.", companyId, told);
				}
			}
			catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
			catch (Exception ex) { _log.LogError(ex, "Hospital alarm escalator: the alarm sweep failed for company {CompanyId}.", companyId); }
			// sg32: the early-warning response rides on this loop - its own switch (HospitalEwsSettings.TrackResponse,
			// default off) and its own try, so neither sweep can stop the other
			try
			{
				int sent = await ActivatorUtilities.CreateInstance<HospitalEwsResponseService>(sp).MaintainAsync(ctx, DateTime.UtcNow, DateTime.Now, stop);
				if (sent > 0) _log.LogInformation("Hospital alarm escalator: company {CompanyId} - {Count} unanswered early-warning step(s) sent to the doctors.", companyId, sent);
			}
			catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
			catch (Exception ex) { _log.LogError(ex, "Hospital alarm escalator: the early-warning sweep failed for company {CompanyId}.", companyId); }
		}
	}
}
