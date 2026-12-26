using System.Globalization;
using System.Text.Json;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL SQL-124 — REMOTE EXAM SESSIONS: a live exam over our own video call, on a live consult grant (owner
	// 2026-12-22). The model file says what it is; here are its rules:
	//   · The treating doctor (`consult`) starts it from a LIVE grant whose consultant is active; a grant has at most one
	//     live session — starting again opens the same one.
	//   · The consultant joins only a session on a grant of their own that is still live; the hospital side may hold it
	//     open on any hospital computer with `consult` (the doctor's desk, or the device's own PC to share its screen).
	//   · The session ends when the doctor ends it, or BY ITSELF the moment the grant ends or is revoked: the next set-up
	//     message or poll finds it so, closes it and says so to both sides.
	//   · SQL-182 (p129): or BY ITSELF when nobody is in it. Each side's poll or message stamps LastActivityAt (at most
	//     once a minute; starting and joining stamp it too); a live session with no activity for the company's idle
	//     limit (Fee and access rules, 5 to 1440 minutes, 60 by default) ends with the reason 'idle'. Two closers: the next
	//     poll or message (SettleAsync: the whole rule, CloseReason - the grant's end first, then idle), and
	//     HospitalConsultIdleSweep every five minutes for a room both sides left (its idle half only: it writes 'idle' and
	//     nothing else). No charge effect: the fee sits on the grant (FeeOf), never on a session.
	//   · The server passes the set-up messages only (offer, answer, network candidates, which stream is which); a side
	//     reads only the other side's; a message is at most 20 000 characters.
	//   · While it is live both sides see the patient's results that reached the record since it began: monitor sets
	//     (waiting or charted), verified lab results, signed imaging reports.
	// ==========================================================================================
	public sealed record HospitalExamRoom(HospitalConsultSession Session, HospitalConsultGrant Grant, string Patient, string PatientEn, string Mrn, string? Photo,
		string Consultant, string? ConsultantEn, string? Country, string? Specialty);

	/// One result that reached the record during the session: a monitor set, a verified lab order, a signed imaging report.
	/// SQL-126: Simulated — sent by a simulated device (HospitalDeviceSimulator), shown as such wherever it appears.
	public sealed record HospitalExamFeedItem(string Kind, int Id, DateTime At, string Title, string TitleEn, string Text, string? TextEn, bool Critical, string? State, bool Simulated = false)
	{
		/// An ECG study whose tracing (DICOM) is on the record: the room draws it.
		public bool Trace { get; init; }
		/// SQL-139: a Holter study whose report (PDF) is on the record: the room opens it.
		public bool Report { get; init; }
	}

	public static class HospitalConsultSessionRules
	{
		/// An imaging study's pictures before its report: the modality and how many, in Arabic or English.
		public static string PicturesLine(string? modality, int n, bool en)
		{
			string m = string.IsNullOrWhiteSpace(modality) ? "" : modality.Trim() + " · ";
			if (en) return m + n + (n == 1 ? " picture" : " pictures");
			return m + (n == 1 ? "صورة واحدة" : n == 2 ? "صورتان" : n <= 10 ? n + " صور" : n + " صورة");
		}

		public const int MaxPayload = 20000;
		public const int MaxStreams = 8;
		public const string NoTables = "The remote exam tables are not created yet (hospital_consult_exam_sessions.sql)";
		public const string SessionEnded = "This exam session has ended";
		public const string AccessEnded = "The consultant's access to this patient has ended: share the patient again to hold an exam";
		public const string ConsultantStopped = "This consultant is stopped: restore them before an exam";
		public const string IdleEnded = "This exam ended by itself after no activity";
		/// The relay password handed to a browser lasts the length of a long exam, not a day.
		public static readonly TimeSpan RelayTtl = TimeSpan.FromHours(4);

		public static string? StartRefusal(HospitalConsultGrant? g, bool consultantActive, DateTime nowUtc) =>
			g == null ? "not_found"
			: !HospitalConsultRules.Live(g, nowUtc) ? AccessEnded
			: !consultantActive ? ConsultantStopped
			: null;

		public static string? JoinRefusal(HospitalConsultSession s, HospitalConsultGrant g, DateTime nowUtc) =>
			s.Status == HospitalConsultSessionStatus.Ended ? (s.EndReason == HospitalConsultSessionEnd.Idle ? IdleEnded : SessionEnded)
			: !HospitalConsultRules.Live(g, nowUtc) ? AccessEnded
			: null;

		/// A live session whose grant has ended under it: close it now (the next message or poll does).
		public static bool ShouldClose(HospitalConsultSession s, HospitalConsultGrant g, DateTime nowUtc) =>
			s.Status == HospitalConsultSessionStatus.Live && !HospitalConsultRules.Live(g, nowUtc);

		/// SQL-182: when the session last showed life: its last stamped activity, else the consultant's joining, else its
		/// start (a session from before the slice has no stamp).
		public static DateTime LastSeen(HospitalConsultSession s)
		{
			var at = s.StartedAt;
			if (s.ConsultantJoinedAt is DateTime j && j > at) at = j;
			if (s.LastActivityAt is DateTime a && a > at) at = a;
			return at;
		}

		/// The idle limit as saved, held to its range.
		public static int IdleLimit(int minutes) => Math.Clamp(minutes, HospitalConsultSessionIdle.MinMinutes, HospitalConsultSessionIdle.MaxMinutes);

		/// A live session nobody has been in for the idle limit.
		public static bool IsIdle(HospitalConsultSession s, DateTime nowUtc, int idleMinutes) =>
			s.Status == HospitalConsultSessionStatus.Live && nowUtc - LastSeen(s) >= TimeSpan.FromMinutes(IdleLimit(idleMinutes));

		/// Below the shortest limit there is no need to read the company's: such a session cannot be idle.
		public static bool MayBeIdle(HospitalConsultSession s, DateTime nowUtc) =>
			nowUtc - LastSeen(s) >= TimeSpan.FromMinutes(HospitalConsultSessionIdle.MinMinutes);

		/// THE close rule, for the next poll or message and for the sweep alike: why a live session must end now, or
		/// null. The grant ending comes first (it is the stronger reason, and the one the room already says).
		public static string? CloseReason(HospitalConsultSession s, HospitalConsultGrant g, DateTime nowUtc, int idleMinutes) =>
			s.Status != HospitalConsultSessionStatus.Live ? null
			: !HospitalConsultRules.Live(g, nowUtc) ? HospitalConsultSessionEnd.Access
			: IsIdle(s, nowUtc, idleMinutes) ? HospitalConsultSessionEnd.Idle
			: null;

		/// Activity is written at most once a minute, whatever the poll rate.
		public static bool ShouldStamp(HospitalConsultSession s, DateTime nowUtc) =>
			s.Status == HospitalConsultSessionStatus.Live && (s.LastActivityAt is not DateTime a || nowUtc - a >= HospitalConsultSessionIdle.StampEvery);

		/// What a side is told when its message or poll finds the session closed.
		public static string EndedMessage(bool wasEnded, string? reason) =>
			reason == HospitalConsultSessionEnd.Idle ? IdleEnded : wasEnded ? SessionEnded : AccessEnded;

		public static string? SignalRefusal(HospitalConsultSession s, HospitalConsultGrant g, string side, string? kind, string? payload, DateTime nowUtc)
		{
			if (JoinRefusal(s, g, nowUtc) is string why) return why;
			if (string.IsNullOrEmpty(kind) || !HospitalConsultSessionSignalKind.All.Contains(kind)) return "not_found";
			if ((payload?.Length ?? 0) > MaxPayload) return "The message is too long";
			// the hospital side alone names streams and offers; the consultant answers (no glare, and nobody abroad
			// can claim a stream is the device's) — bye is the doctor's End, never a message
			if (side == HospitalConsultSessionSide.Consultant && kind is HospitalConsultSessionSignalKind.Offer or HospitalConsultSessionSignalKind.Tracks) return "not_found";
			if (kind == HospitalConsultSessionSignalKind.Bye) return "not_found";
			if (kind == HospitalConsultSessionSignalKind.Tracks && TracksOf(payload) == null) return "not_found";
			// SQL-136: only the consultant asks for a snapshot (the hospital side takes its own), and only of a device's picture
			if (kind == HospitalConsultSessionSignalKind.Snap && (side != HospitalConsultSessionSide.Consultant || HospitalExamSnapshotRules.SourceOfAsk(payload) == null)) return "not_found";
			return null;
		}

		/// The hospital side's names for its streams: {"<stream id>":"camera|screen|device|steth"}; null when malformed.
		public static IReadOnlyDictionary<string, string>? TracksOf(string? payload)
		{
			if (string.IsNullOrWhiteSpace(payload)) return null;
			try
			{
				using var doc = JsonDocument.Parse(payload);
				if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
				var map = new Dictionary<string, string>(StringComparer.Ordinal);
				foreach (var p in doc.RootElement.EnumerateObject())
				{
					if (p.Name.Length is 0 or > 100 || p.Value.ValueKind != JsonValueKind.String) return null;
					var kind = p.Value.GetString()!;
					if (!HospitalExamSource.All.Contains(kind)) return null;
					map[p.Name] = kind;
				}
				return map.Count <= MaxStreams ? map : null;
			}
			catch (JsonException) { return null; }
		}

		public static string Other(string side) => side == HospitalConsultSessionSide.Doctor ? HospitalConsultSessionSide.Consultant : HospitalConsultSessionSide.Doctor;

		/// A monitor set in one line, by the universal abbreviations: "HR 88 · SpO2 97% · RR 16 · BP 120/80 · T 37.1 °C".
		public static string VitalsLine(HospitalDeviceVital v)
		{
			var inv = CultureInfo.InvariantCulture;
			var parts = new List<string>();
			if (v.HeartRate is int hr) parts.Add("HR " + hr.ToString(inv));
			if (v.SpO2 is int o2) parts.Add("SpO2 " + o2.ToString(inv) + "%");
			if (v.RespRate is int rr) parts.Add("RR " + rr.ToString(inv));
			if (v.SystolicBp is int sys) parts.Add("BP " + sys.ToString(inv) + "/" + (v.DiastolicBp?.ToString(inv) ?? "–"));
			if (v.TempC is decimal t) parts.Add("T " + t.ToString("0.0", inv) + " °C");
			return string.Join(" · ", parts);
		}

		/// An ECG's measurements in one line: "HR 72 · PR 160 ms · QRS 92 ms · QT 380 ms · QTc 412 ms · Axis 45°", then the
		/// device's statement (or the cardiologist's interpretation once reported).
		public static string EcgLine(HospitalCardioStudy s)
		{
			var inv = CultureInfo.InvariantCulture;
			var parts = new List<string>();
			if (s.HeartRate is int hr) parts.Add("HR " + hr.ToString(inv));
			if (s.PrMs is int pr) parts.Add("PR " + pr.ToString(inv) + " ms");
			if (s.QrsMs is int q) parts.Add("QRS " + q.ToString(inv) + " ms");
			if (s.QtMs is int qt) parts.Add("QT " + qt.ToString(inv) + " ms");
			if (s.QtcMs is int qtc) parts.Add("QTc " + qtc.ToString(inv) + " ms");
			if (s.Axis is int ax) parts.Add("Axis " + ax.ToString(inv) + "°");
			var said = s.Interpretation ?? s.DeviceInterpretation;
			return string.Join(" · ", parts) + (string.IsNullOrWhiteSpace(said) ? "" : (parts.Count > 0 ? " — " : "") + said.Trim());
		}

		/// A lab order's values in one line: "Hb 9.1 g/dL (L) · WBC 11.2 (H)"; the English or the Arabic analyte names.
		public static string LabLine(IEnumerable<HospitalLabResult> values, bool english)
		{
			var inv = CultureInfo.InvariantCulture;
			return string.Join(" · ", values.Select(r =>
			{
				string name = english ? (string.IsNullOrWhiteSpace(r.NameEn) ? r.Name : r.NameEn) : (string.IsNullOrWhiteSpace(r.Name) ? r.NameEn : r.Name);
				string val = r.Value is decimal d ? d.ToString("F" + Math.Clamp(r.Decimals, 0, 4), inv) : (r.TextValue ?? "");
				string unit = string.IsNullOrWhiteSpace(r.Unit) ? "" : " " + r.Unit;
				string flag = r.Flag == HospitalLabFlag.Normal ? "" : " (" + r.Flag + ")";
				return name + " " + val + unit + flag;
			}));
		}
	}

	public sealed class HospitalConsultSessionService
	{
		private readonly CrossDbContext _db;
		public HospitalConsultSessionService(CrossDbContext db) { _db = db; }

		private IQueryable<HospitalConsultSession> Sessions(int co) => _db.Set<HospitalConsultSession>().Where(x => x.CompanyId == co);
		private IQueryable<HospitalConsultGrant> Grants(int co) => _db.Set<HospitalConsultGrant>().Where(x => x.CompanyId == co);

		/// The tables exist (SQL-124 applied).
		public async Task<bool> ReadyAsync(int companyId, CancellationToken ct = default)
		{
			try { await Sessions(companyId).AsNoTracking().AnyAsync(ct); return true; }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return false; }
		}

		/// Starts the exam on a live grant, or opens the one already live on it.
		public async Task<HospitalResult> StartAsync(BusinessContext ctx, int grantId, int employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			int co = ctx.CompanyId;
			var g = await Grants(co).AsNoTracking().FirstOrDefaultAsync(x => x.ID == grantId, ct);
			bool active = g != null && await _db.Set<HospitalConsultant>().AsNoTracking().AnyAsync(c => c.CompanyId == co && c.ID == g.ConsultantId && c.IsActive, ct);
			if (HospitalConsultSessionRules.StartRefusal(g, active, nowUtc) is string why) return HospitalResult.Fail(why);
			var live = await Sessions(co).AsNoTracking().Where(s => s.GrantId == grantId && s.Status == HospitalConsultSessionStatus.Live).Select(s => (int?)s.ID).FirstOrDefaultAsync(ct);
			if (live is int open) { await StampAsync(co, open, nowUtc, ct); return HospitalResult.Success(open); }   // starting again is activity
			var s = new HospitalConsultSession { CompanyId = co, GrantId = grantId, Status = HospitalConsultSessionStatus.Live, StartedAt = nowUtc, StartedByEmployeeId = employeeId, LastActivityAt = nowUtc };
			_db.Add(s);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException)
			{
				// two doctors pressed Start together: the filtered unique index let one in — open that one
				_db.Entry(s).State = EntityState.Detached;
				var other = await Sessions(co).AsNoTracking().Where(x => x.GrantId == grantId && x.Status == HospitalConsultSessionStatus.Live).Select(x => (int?)x.ID).FirstOrDefaultAsync(ct);
				return other is int id ? HospitalResult.Success(id) : HospitalResult.Fail("not_found");
			}
			return HospitalResult.Success(s.ID);
		}

		public async Task<HospitalExamRoom?> RoomAsync(int companyId, int sessionId, CancellationToken ct = default)
		{
			var r = await (from s in Sessions(companyId).AsNoTracking()
						   join g in Grants(companyId).AsNoTracking() on s.GrantId equals g.ID
						   join p in _db.HospitalPatients.AsNoTracking() on g.PatientId equals p.ID
						   join c in _db.Set<HospitalConsultant>().AsNoTracking() on g.ConsultantId equals c.ID
						   where s.ID == sessionId && p.CompanyId == companyId && c.CompanyId == companyId
						   select new { s, g, p.Name, p.NameEn, p.Mrn, p.PhotoPath, C = c.Name, CEn = c.NameEn, c.Country, c.Specialty }).FirstOrDefaultAsync(ct);
			return r == null ? null : new HospitalExamRoom(r.s, r.g, r.Name, r.NameEn, r.Mrn, r.PhotoPath, r.C, r.CEn, r.Country, r.Specialty);
		}

		/// The consultant's view of a session: only on a grant of theirs (ended or not: the page then says it ended).
		public async Task<HospitalExamRoom?> ConsultantRoomAsync(HospitalConsultant me, int sessionId, CancellationToken ct = default)
		{
			var room = await RoomAsync(me.CompanyId, sessionId, ct);
			return room != null && room.Grant.ConsultantId == me.ID ? room : null;
		}

		/// The live session of each grant (for the shared-patients lists); empty before the slice.
		public async Task<Dictionary<int, int>> LiveByGrantAsync(int companyId, IReadOnlyCollection<int> grantIds, CancellationToken ct = default)
		{
			if (grantIds.Count == 0) return new();
			try
			{
				return await Sessions(companyId).AsNoTracking().Where(s => grantIds.Contains(s.GrantId) && s.Status == HospitalConsultSessionStatus.Live)
					.ToDictionaryAsync(s => s.GrantId, s => s.ID, ct);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return new(); }
		}

		/// The consultant opened the room: the first time is kept; every opening is activity (SQL-182).
		public async Task MarkConsultantJoinedAsync(int companyId, int sessionId, DateTime nowUtc, CancellationToken ct = default)
		{
			await Sessions(companyId).Where(s => s.ID == sessionId && s.ConsultantJoinedAt == null).ExecuteUpdateAsync(u => u.SetProperty(s => s.ConsultantJoinedAt, nowUtc), ct);
			await StampAsync(companyId, sessionId, nowUtc, ct);
		}

		/// SQL-182: the session showed life now (a live one only).
		private Task<int> StampAsync(int companyId, int sessionId, DateTime nowUtc, CancellationToken ct) =>
			Sessions(companyId).Where(s => s.ID == sessionId && s.Status == HospitalConsultSessionStatus.Live)
				.ExecuteUpdateAsync(u => u.SetProperty(s => s.LastActivityAt, (DateTime?)nowUtc), ct);

		/// The company's idle limit (Fee and access rules); the default when it never saved one.
		private async Task<int> IdleMinutesAsync(int companyId, CancellationToken ct) =>
			HospitalConsultSessionRules.IdleLimit(await _db.Set<HospitalConsultSetting>().AsNoTracking().Where(x => x.CompanyId == companyId)
				.Select(x => (int?)x.IdleMinutes).FirstOrDefaultAsync(ct) ?? HospitalConsultSessionIdle.DefaultMinutes);

		/// Ends a live session for a reason of the close rule. An idle close holds only while nobody stamped the session
		/// since it was read: a side that just polled keeps it open.
		private Task<int> CloseAsync(HospitalConsultSession s, string reason, DateTime nowUtc, CancellationToken ct)
		{
			var q = Sessions(s.CompanyId).Where(x => x.ID == s.ID && x.Status == HospitalConsultSessionStatus.Live);
			if (reason == HospitalConsultSessionEnd.Idle)
			{
				var seen = s.LastActivityAt;
				q = seen is DateTime at ? q.Where(x => x.LastActivityAt == at) : q.Where(x => x.LastActivityAt == null);
			}
			return q.ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, HospitalConsultSessionStatus.Ended).SetProperty(x => x.EndedAt, (DateTime?)nowUtc)
				.SetProperty(x => x.EndReason, reason), ct);
		}

		/// Closes a live session the close rule ends (its grant ended, or nobody was in it for the idle limit), else
		/// stamps its activity (at most once a minute); true when it is (now or already) ended.
		private async Task<bool> SettleAsync(HospitalExamRoom room, DateTime nowUtc, CancellationToken ct)
		{
			var s = room.Session;
			if (s.Status == HospitalConsultSessionStatus.Ended) return true;
			int idle = HospitalConsultSessionRules.MayBeIdle(s, nowUtc) ? await IdleMinutesAsync(s.CompanyId, ct) : HospitalConsultSessionIdle.MaxMinutes;
			if (HospitalConsultSessionRules.CloseReason(s, room.Grant, nowUtc, idle) is string why)
			{
				if (await CloseAsync(s, why, nowUtc, ct) == 1) { s.EndReason = why; return true; }
				// someone stamped or closed it meanwhile: what the table says now decides
				var now = await Sessions(s.CompanyId).AsNoTracking().Where(x => x.ID == s.ID).Select(x => new { x.Status, x.EndReason }).FirstOrDefaultAsync(ct);
				if (now == null || now.Status == HospitalConsultSessionStatus.Ended) { s.EndReason = now?.EndReason ?? why; return true; }
				return false;
			}
			if (HospitalConsultSessionRules.ShouldStamp(s, nowUtc)) { await StampAsync(s.CompanyId, s.ID, nowUtc, ct); s.LastActivityAt = nowUtc; }
			return false;
		}

		/// SQL-182, for HospitalConsultIdleSweep: ends, with the reason 'idle' and no other, every live session of ONE company
		/// that nobody was in for its idle limit (the idle half of the close rule; the grant's end stays with the next poll or
		/// message, as before). How many. No company, no read; before the slice (no column) it ends none. No charge: a session
		/// holds no money, the fee sits on the grant.
		public async Task<int> CloseStaleAsync(int companyId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (companyId <= 0) return 0;
			try
			{
				var live = await Sessions(companyId).AsNoTracking().Where(s => s.Status == HospitalConsultSessionStatus.Live).ToListAsync(ct);
				if (live.Count == 0) return 0;
				int idle = await IdleMinutesAsync(companyId, ct), n = 0;
				foreach (var s in live)
					if (HospitalConsultSessionRules.IsIdle(s, nowUtc, idle)) n += await CloseAsync(s, HospitalConsultSessionEnd.Idle, nowUtc, ct);
				return n;
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return 0; }
		}

		public async Task<HospitalResult> SignalAsync(HospitalExamRoom room, string side, string? kind, string? payload, DateTime nowUtc, CancellationToken ct = default)
		{
			bool wasEnded = room.Session.Status == HospitalConsultSessionStatus.Ended;
			if (await SettleAsync(room, nowUtc, ct)) return HospitalResult.Fail(HospitalConsultSessionRules.EndedMessage(wasEnded, room.Session.EndReason));
			if (HospitalConsultSessionRules.SignalRefusal(room.Session, room.Grant, side, kind, payload, nowUtc) is string why) return HospitalResult.Fail(why);
			_db.Add(new HospitalConsultSessionSignal { CompanyId = room.Session.CompanyId, SessionId = room.Session.ID, FromSide = side, Kind = kind!, Payload = payload, At = nowUtc });
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(room.Session.ID);
		}

		/// The other side's messages after the last one this side read, and whether the session is over.
		public async Task<(bool Ended, IReadOnlyList<HospitalConsultSessionSignal> Signals)> PollAsync(HospitalExamRoom room, string side, long after, DateTime nowUtc, CancellationToken ct = default)
		{
			bool ended = await SettleAsync(room, nowUtc, ct);
			string other = HospitalConsultSessionRules.Other(side);
			var list = await _db.Set<HospitalConsultSessionSignal>().AsNoTracking()
				.Where(s => s.CompanyId == room.Session.CompanyId && s.SessionId == room.Session.ID && s.FromSide == other && s.ID > after)
				.OrderBy(s => s.ID).Take(50).ToListAsync(ct);
			return (ended, list);
		}

		/// The doctor ends it for both sides.
		public async Task<HospitalResult> EndAsync(HospitalExamRoom room, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (room.Session.Status == HospitalConsultSessionStatus.Ended) return HospitalResult.Fail(HospitalConsultSessionRules.SessionEnded);
			_db.Add(new HospitalConsultSessionSignal { CompanyId = room.Session.CompanyId, SessionId = room.Session.ID, FromSide = HospitalConsultSessionSide.Doctor, Kind = HospitalConsultSessionSignalKind.Bye, At = nowUtc });
			await _db.SaveChangesAsync(ct);
			int n = await Sessions(room.Session.CompanyId).Where(s => s.ID == room.Session.ID && s.Status == HospitalConsultSessionStatus.Live)
				.ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, HospitalConsultSessionStatus.Ended).SetProperty(s => s.EndedAt, nowUtc)
					.SetProperty(s => s.EndedByEmployeeId, employeeId).SetProperty(s => s.EndReason, HospitalConsultSessionEnd.Doctor), ct);
			return n == 1 ? HospitalResult.Success(room.Session.ID) : HospitalResult.Fail(HospitalConsultSessionRules.SessionEnded);
		}

		/// What reached the patient's record since the session began, newest first (at most 30): monitor sets, verified
		/// lab orders, signed imaging reports — the same kinds of result the consultant's record shows.
		public async Task<IReadOnlyList<HospitalExamFeedItem>> FeedAsync(HospitalExamRoom room, CancellationToken ct = default)
		{
			int co = room.Session.CompanyId, pid = room.Grant.PatientId;
			DateTime since = room.Session.StartedAt;
			var items = new List<HospitalExamFeedItem>();

			var sets = await _db.Set<HospitalDeviceVital>().AsNoTracking()
				.Where(v => v.CompanyId == co && v.PatientId == pid && v.ReceivedAt >= since
					&& v.Status != HospitalDeviceVitalStatus.Refused && v.Status != HospitalDeviceVitalStatus.Duplicate).OrderByDescending(v => v.ReceivedAt).Take(20).ToListAsync(ct);
			items.AddRange(sets.Select(v => new HospitalExamFeedItem("vitals", v.ID, v.TakenAt ?? v.ReceivedAt, v.Device, v.Device,
				HospitalConsultSessionRules.VitalsLine(v), null, false, v.Status, HospitalDeviceSimulatorRules.IsSimulated(v.Device))));

			var labs = await _db.Set<HospitalLabOrder>().AsNoTracking()
				.Where(o => o.CompanyId == co && o.PatientId == pid
					&& ((o.Status == HospitalLabStatus.Verified && o.VerifiedAt >= since) || (o.Status == HospitalLabStatus.Resulted && o.ResultedAt >= since)))
				.OrderByDescending(o => o.VerifiedAt ?? o.ResultedAt).Take(20).ToListAsync(ct);
			var ids = labs.Select(o => o.ID).ToList();
			var values = ids.Count == 0 ? new List<HospitalLabResult>()
				: await _db.Set<HospitalLabResult>().AsNoTracking().Where(r => r.CompanyId == co && ids.Contains(r.LabOrderId)).OrderBy(r => r.SortOrder).ToListAsync(ct);
			var simLabs = ids.Count == 0 ? new List<int>()
				: await _db.Set<HospitalDeviceMessage>().AsNoTracking().Where(m => m.CompanyId == co && m.LabOrderId != null && ids.Contains(m.LabOrderId.Value) && m.Device.StartsWith(HospitalDeviceSimulatorRules.DevicePrefix))
					.Select(m => m.LabOrderId!.Value).Distinct().ToListAsync(ct);
			items.AddRange(labs.Select(o =>
			{
				var mine = values.Where(v => v.LabOrderId == o.ID).ToList();
				// results the analyser filed and the laboratory has not verified yet say so
				return new HospitalExamFeedItem("lab", o.ID, o.VerifiedAt ?? o.ResultedAt ?? o.OrderedAt, o.Name, o.NameEn,
					HospitalConsultSessionRules.LabLine(mine, false), HospitalConsultSessionRules.LabLine(mine, true), o.IsCritical,
					o.Status == HospitalLabStatus.Verified ? null : "lab-unverified", simLabs.Contains(o.ID));
			}));

			var imaging = await _db.Set<HospitalRadOrder>().AsNoTracking()
				.Where(o => o.CompanyId == co && o.PatientId == pid && o.Status == HospitalRadStatus.Signed && o.SignedAt >= since)
				.OrderByDescending(o => o.SignedAt).Take(20)
				.Select(o => new { o.ID, o.Name, o.NameEn, o.SignedAt, o.OrderedAt, o.Impression, o.ImpressionEn, o.IsCritical }).ToListAsync(ct);
			items.AddRange(imaging.Select(o => new HospitalExamFeedItem("imaging", o.ID, o.SignedAt ?? o.OrderedAt, o.Name, o.NameEn,
				o.Impression ?? "", o.ImpressionEn, o.IsCritical, null)));

			// the demonstration archive: a study whose pictures reached its order since the session began, before the
			// radiologist signs it (once signed it is the report above)
			try
			{
				var pictures = await (from img in _db.Set<HospitalRadImage>().AsNoTracking()
									  join o in _db.HospitalRadOrders.AsNoTracking() on img.RadOrderId equals o.ID
									  where img.CompanyId == co && o.CompanyId == co && o.PatientId == pid && img.UploadedAt >= since && o.Status != HospitalRadStatus.Signed && img.PriorStudyId == null
									  select new { o.ID, o.Name, o.NameEn, o.Modality, img.UploadedAt, img.FileName }).ToListAsync(ct);
				items.AddRange(pictures.GroupBy(x => x.ID).Take(10).Select(g =>
				{
					var f = g.First(); int n = g.Count();
					return new HospitalExamFeedItem("imaging", f.ID, g.Max(x => x.UploadedAt), f.Name, f.NameEn,
						HospitalConsultSessionRules.PicturesLine(f.Modality, n, false), HospitalConsultSessionRules.PicturesLine(f.Modality, n, true), false,
						"imaging-unreported", g.Any(x => HospitalSimulatedImagingRules.IsSimulatedFile(x.FileName)));
				}));
			}
			catch (Microsoft.Data.SqlClient.SqlException e) when (e.Number is 207 or 208) { }   // the pictures table is not created yet

			// SQL-137: what the patient's infusion pumps and ventilator say they are doing — read only, shown as sent
			try
			{
				var therapy = await _db.Set<HospitalTherapyReading>().AsNoTracking()
					.Where(r => r.CompanyId == co && r.PatientId == pid && r.ReceivedAt >= since && r.Status == HospitalTherapyReadingStatus.Shown)
					.OrderByDescending(r => r.ReceivedAt).Take(20).ToListAsync(ct);
				items.AddRange(therapy.Select(r => new HospitalExamFeedItem(r.DeviceKind == HospitalTherapyDeviceKind.Ventilator ? "vent" : "pump", r.ID, r.TakenAt ?? r.ReceivedAt, r.Device, r.Device,
					HospitalTherapyRules.Line(r), null, false, "read-only", HospitalDeviceSimulatorRules.IsSimulated(r.Device))));
			}
			catch (Microsoft.Data.SqlClient.SqlException e) when (e.Number is 207 or 208) { }   // SQL-137 is not applied yet

			// SQL-126: an ECG cart's measurements filed on a study, before and after the cardiologist reports it
			var ecgs = await _db.Set<HospitalCardioStudy>().AsNoTracking()
				.Where(s => s.CompanyId == co && s.PatientId == pid && s.Kind == HospitalCardioKind.Ecg && s.DeviceReadAt >= since)
				.OrderByDescending(s => s.DeviceReadAt).Take(10).ToListAsync(ct);
			var traced = ecgs.Count == 0 ? new HashSet<int>() : await HospitalEcgWaveformService.TracedAsync(_db, co, new[] { pid }, ct);
			items.AddRange(ecgs.Select(s => new HospitalExamFeedItem("ecg", s.ID, s.DeviceReadAt!.Value, s.StudyNo, s.StudyNo,
				HospitalConsultSessionRules.EcgLine(s), null, s.Critical, s.Status == HospitalCardioStatus.Reported ? null : "ecg-unreported",
				HospitalDeviceSimulatorRules.IsSimulated(s.DeviceName)) { Trace = traced.Contains(s.ID) }));

			// SQL-139: a Holter station's summary, before and after the cardiologist reports it, with its report (PDF)
			var holters = await _db.Set<HospitalCardioStudy>().AsNoTracking()
				.Where(s => s.CompanyId == co && s.PatientId == pid && s.Kind == HospitalCardioKind.Holter && s.DeviceReadAt >= since)
				.OrderByDescending(s => s.DeviceReadAt).Take(10).ToListAsync(ct);
			var reported = holters.Count == 0 ? new HashSet<int>() : await HospitalHolterReportService.ReportedAsync(_db, co, new[] { pid }, ct);
			items.AddRange(holters.Select(s => new HospitalExamFeedItem("holter", s.ID, s.DeviceReadAt!.Value, s.StudyNo, s.StudyNo,
				HospitalHolterRules.Line(s) + (string.IsNullOrWhiteSpace(s.Interpretation ?? s.DeviceInterpretation) ? "" : " — " + (s.Interpretation ?? s.DeviceInterpretation)), null,
				s.Critical, s.Status == HospitalCardioStatus.Reported ? null : "ecg-unreported", HospitalDeviceSimulatorRules.IsSimulated(s.DeviceName)) { Report = reported.Contains(s.ID) }));

			return items.OrderByDescending(i => i.At).Take(30).ToList();
		}
	}
}
