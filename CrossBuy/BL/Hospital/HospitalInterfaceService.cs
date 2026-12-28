using System.Security.Cryptography;
using System.Text;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H215 — the live interface channel: machines talk to the hospital directly, over HTTPS.
	//   · LAB RESULTS: an analyser, or the middleware / interface engine in front of it (which also bridges MLLP),
	//     POSTs an HL7 v2 ORU^R01 and gets the HL7 acknowledgement back — AA accepted, AE error, AR rejected — with the
	//     message's own control id. The message goes through the SAME path as one received at the laboratory's screen
	//     (H198): kept as it came, a duplicate recognised, unknown codes reported, only final results filed.
	//   · IMAGING WORKLIST: a modality worklist broker GETs the scheduled imaging orders, each as its ORM^O01 (H199),
	//     optionally for one modality, and serves them to the machines as their DICOM worklist.
	// Each interface has its own key (random, shown once, stored only as its SHA-256), may do only its one kind of
	// thing, and ACTS FOR a named employee: every message is checked against that person's rights at that moment, so
	// switching the person's role off switches the machine off too. A key that is wrong, inactive or of the other kind
	// gets no answer beyond "refused".
	// ==========================================================================================
	public sealed class HospitalInterfaceInput
	{
		public string? Code { get; set; }
		public string? Name { get; set; }
		public string? Kind { get; set; }
		/// SQL-126: a simulated device for demonstrations.
		public bool IsSimulated { get; set; }
	}

	public sealed record HospitalInterfaceRow(HospitalInterface Interface, HospitalFace? ActsAs, HospitalInterfaceHealth? Health = null);

	/// Device linking (SQL-120): how a results interface is doing. Counts are since the ward's midnight; the last problem is
	/// the latest message that was not accepted whole (AE: partly read, AR: refused), with what the device was told.
	public sealed record HospitalInterfaceHealth(DateTime? LastAt, int Today, int TodayAccepted, int TodayPartial, int TodayRefused,
		DateTime? ProblemAt, string? ProblemAck, string? Problem, int? QuietAfterHours, string State);

	public sealed class HospitalInterfaceQuietInput { public int? Hours { get; set; } }
	public sealed class HospitalInterfaceNameInput { public bool Sends { get; set; } }   // p122 B2
	public sealed class HospitalInterfaceRenameInput { public string? Name { get; set; } }   // p124g
	public sealed class HospitalInterfaceOrdersInput { public string? Step { get; set; } public string? Device { get; set; } }   // p123 B2

	public static class HospitalInterfaceHealthState
	{
		public const string Off = "Off", Waiting = "Waiting", Silent = "Silent", Failing = "Failing", Working = "Working";
	}

	public static class HospitalInterfaceHealthRules
	{
		public const int MaxQuietHours = 720;

		/// p143: the kinds whose messages are logged, so the screen can say their health and keep their silence alarm: the
		/// results kinds, the pumps and ventilators, and imaging (DICOM and picture uploads; a worklist read is not logged).
		/// ClinicalRead is left out: another system reading the record logs nothing here.
		public static bool Watched(string? kind) =>
			HospitalHl7TesterRules.Takes(kind) || kind is HospitalInterfaceKind.TherapyDevices or HospitalInterfaceKind.ImagingWorklist;

		/// Off: switched off. Silent: the alarm is set and nothing came within it (or never). Waiting: nothing yet, no alarm.
		/// Failing: everything today was refused. Working: otherwise.
		public static string State(bool active, DateTime? lastAt, int? quietAfterHours, int today, int todayRefused, DateTime nowUtc) =>
			!active ? HospitalInterfaceHealthState.Off
			: quietAfterHours is int h && h > 0 && (lastAt == null || nowUtc - lastAt.Value > TimeSpan.FromHours(h)) ? HospitalInterfaceHealthState.Silent
			: lastAt == null ? HospitalInterfaceHealthState.Waiting
			: today > 0 && todayRefused == today ? HospitalInterfaceHealthState.Failing
			: HospitalInterfaceHealthState.Working;

		/// The start of the ward's day, in UTC.
		public static DateTime WardDayStartUtc(DateTime nowUtc)
		{
			var ward = HospitalNursingService.UtcToWard(nowUtc);
			return nowUtc - (ward - ward.Date);
		}

		/// 0 switches the alarm off; otherwise 1..720 hours.
		public static string? QuietRefusal(int? hours) =>
			hours is null or < 0 or > MaxQuietHours ? "Enter a number of hours from 0 to 720 (0 switches the alarm off)" : null;

		/// p139: the control id as the message log keeps it (its first 60 characters), or null when there is none; the resend
		/// check looks it up the same way.
		public static string? LoggedId(string? control) => string.IsNullOrEmpty(control) ? null : control.Length <= 60 ? control : control[..60];

		public static HospitalInterfaceMessage LogRow(HospitalInterface i, string channel, string? control, string ack, string? detail, DateTime nowUtc) => new()
		{
			CompanyId = i.CompanyId, InterfaceId = i.ID, ReceivedAt = nowUtc,
			// the channel the table allows (SQL-126 SIM, SQL-130 ASTM, SQL-132 POCT, SQL-146 DICOM); anything else is logged as HTTPS rather than refused
			Channel = channel is HospitalInterfaceChannel.Mllp or HospitalInterfaceChannel.Simulated or HospitalInterfaceChannel.Astm or HospitalInterfaceChannel.Poct or HospitalInterfaceChannel.Dicom ? channel : HospitalInterfaceChannel.Https,
			Ack = ack is "AA" or "AE" or "AR" ? ack : "AR",
			MessageId = LoggedId(control),
			Detail = string.IsNullOrEmpty(detail) ? null : detail.Length <= 500 ? detail : detail[..500],
		};
	}
	public sealed record HospitalWorklistItem(string Accession, string Mrn, string Patient, string Modality, string Exam, DateTime OrderedAt, string Priority, string Hl7,
		HospitalWorklistPregnancy? Pregnancy = null, HospitalWorklistSafety? Safety = null,
		DateTime? BirthDate = null, string? Sex = null, string? Referring = null);   // p149: return keys a modality fills its study with

	public static class HospitalInterfaceRules
	{
		public static string NewKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
		public static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();

		public static string? Refusal(HospitalInterfaceInput i)
		{
			var c = i.Code?.Trim() ?? "";
			if (c.Length < 2 || c.Length > 30 || !c.All(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_')) return "Write a code of letters, digits and dashes";
			if (string.IsNullOrWhiteSpace(i.Name) || i.Name.Trim().Length > 100) return "Write the interface's name";
			return string.IsNullOrEmpty(i.Kind) || !HospitalInterfaceKind.All.Contains(i.Kind) ? "Choose what the interface does" : null;
		}

		/// The HL7 acknowledgement for a received message: AA accepted (also a duplicate: nothing more to do), AE when
		/// it was read but some results could not be filed, AR when it was refused.
		public static string Ack(string? controlId, string code, string? text, DateTime nowUtc)
		{
			static string Esc(string? s) => (s ?? "").Replace("\\", "\\E\\").Replace("|", "\\F\\").Replace("^", "\\S\\").Replace("&", "\\T\\").Replace("~", "\\R\\").Replace("\r", " ").Replace("\n", " ");
			string ts = nowUtc.ToString("yyyyMMddHHmmss");
			var msh = "MSH|^~\\&|CROSSBUSINESS|HOSPITAL|||" + ts + "||ACK^R01^ACK|ACK" + nowUtc.ToString("yyyyMMddHHmmssfff") + "|P|2.5";
			var msa = "MSA|" + code + "|" + Esc(controlId) + (string.IsNullOrEmpty(text) ? "" : "|" + Esc(text.Length > 80 ? text[..80] : text));
			return msh + "\r" + msa + "\r";
		}

		/// p147: the acknowledgement addressed back to its sender: MSH-5/MSH-6 take the message's MSH-3/MSH-4, and MSH-12 its
		/// version (2.3 to 2.8). The sending fields are copied only when the message uses the standard delimiters ^~\&, so a
		/// component never changes meaning. Anything but an ACK (an RSP to a query, say) is returned as it was.
		public static readonly string[] Versions = { "2.3", "2.3.1", "2.4", "2.5", "2.5.1", "2.6", "2.7", "2.7.1", "2.8", "2.8.1", "2.8.2" };

		public static string AddressTo(string ack, string? raw)
		{
			static string[]? Msh(string? s)
			{
				var m = (s ?? "").Replace("\r\n", "\r").Replace('\n', '\r').Split('\r').Select(x => x.Trim('\v', ' ', '\t')).FirstOrDefault(x => x.StartsWith("MSH", StringComparison.Ordinal));
				return m == null || m.Length < 8 || m[3] != '|' ? null : m.Split('|');
			}
			var a = Msh(ack); var r = Msh(raw);
			if (a == null || r == null || a.Length < 12 || !a[8].StartsWith("ACK", StringComparison.Ordinal)) return ack;
			static string Clean(string v) => new string(v.Where(c => c >= ' ' && c != '|').Take(180).ToArray());
			if (r.Length > 1 && r[1].StartsWith("^~\\&", StringComparison.Ordinal))
			{
				if (r.Length > 2) a[4] = Clean(r[2]);   // MSH-5 receiving application = their MSH-3
				if (r.Length > 3) a[5] = Clean(r[3]);   // MSH-6 receiving facility = their MSH-4
			}
			if (r.Length > 11 && Versions.Contains(r[11].Split('^')[0].Trim())) a[11] = r[11].Split('^')[0].Trim();
			int at = ack.IndexOf("MSH", StringComparison.Ordinal), end = ack.IndexOf('\r', at);
			return ack[..at] + string.Join('|', a) + (end < 0 ? "" : ack[end..]);
		}

		public static string AckCode(string status) => status switch
		{
			HospitalDeviceMessageStatus.Accepted or HospitalDeviceMessageStatus.Duplicate => "AA",
			HospitalDeviceMessageStatus.Partial => "AE",
			_ => "AR",
		};

		/// MSH-10 of a raw message, for the acknowledgement of one that could not be read at all.
		public static string? ControlId(string? raw)
		{
			var msh = (raw ?? "").Replace("\r\n", "\r").Replace('\n', '\r').Split('\r').FirstOrDefault(s => s.TrimStart().StartsWith("MSH"))?.TrimStart();
			if (msh == null || msh.Length < 4) return null;
			var f = msh.Split(msh[3]);
			return f.Length > 9 ? f[9].Trim() : null;
		}
	}

	public sealed class HospitalInterfaceService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		public HospitalInterfaceService(CrossDbContext db, IHospitalAccessService access) { _db = db; _access = access; }

		private IQueryable<HospitalInterface> Interfaces(int companyId) => _db.Set<HospitalInterface>().Where(x => x.CompanyId == companyId);

		/// The interface a key opens, if it is active and of this kind and code (else null: refused, nothing said why).
		/// p123 B2: touch false reads without counting a use (an open link looking for orders to send is not the device speaking).
		public async Task<HospitalInterface?> ByKeyAsync(string? code, string? key, string kind, DateTime nowUtc, CancellationToken ct = default, bool touch = true)
		{
			if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(code) || key.Length > 200) return null;
			string h = HospitalInterfaceRules.Hash(key.Trim());
			var i = await _db.Set<HospitalInterface>().AsNoTracking().FirstOrDefaultAsync(x => x.KeyHash == h, ct);
			if (i == null || !i.IsActive || i.Kind != kind || !string.Equals(i.Code, code.Trim(), StringComparison.OrdinalIgnoreCase)) return null;
			if (touch) await _db.Set<HospitalInterface>().Where(x => x.ID == i.ID).ExecuteUpdateAsync(u => u.SetProperty(x => x.LastUsedAt, nowUtc).SetProperty(x => x.Uses, x => x.Uses + 1), ct);
			return i;
		}

		/// The scheduled imaging orders, oldest first, each as its ORM^O01 (for one modality when named).
		public async Task<IReadOnlyList<HospitalWorklistItem>> WorklistAsync(BusinessContext ctx, string? modality, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Rad, null, ct)) return Array.Empty<HospitalWorklistItem>();
			var q = from o in _db.HospitalRadOrders.AsNoTracking()
					join p in _db.HospitalPatients.AsNoTracking() on o.PatientId equals p.ID
					where o.CompanyId == ctx.CompanyId && p.CompanyId == ctx.CompanyId && (o.Status == HospitalRadStatus.Scheduled || o.Status == HospitalRadStatus.Arrived)
					select new { o, p };
			if (!string.IsNullOrWhiteSpace(modality)) q = q.Where(x => x.o.Modality == modality.Trim());
			var rows = await q.OrderBy(x => x.o.OrderedAt).Take(500).ToListAsync(ct);
			var settings = await _db.Set<HospitalPacsSettings>().AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId)
				.Select(s => new { s.ReceivingApp, s.WorklistSendsPregnancy, s.WorklistSendsSafety, s.WorklistVitalsDays }).FirstOrDefaultAsync(ct);
			var app = settings?.ReceivingApp;
			// p149: the ordering doctor's name, in English where recorded, for Referring Physician's Name
			var orderers = rows.Select(x => x.o.OrderedByEmployeeId).Where(i => i != null).Select(i => i!.Value).Distinct().ToList();
			var referring = orderers.Count == 0 ? new Dictionary<int, string>()
				: (await _db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == ctx.CompanyId && orderers.Contains(e.ID)).Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToListAsync(ct))
					.ToDictionary(e => e.ID, e => EmployeeNames.EnglishOf(e.FullName, e.FullNameEn));
			// p120 (SQL-170): only when the company chose it, and only for a patient recorded as female; her active pregnancy,
			// the latest when there are several, read in one query for the whole list. Active as the report's own lookup
			// (HospitalRadReportingService.ActivePregnancyAsync, sg71) reads it: Status Active and not ended; that lookup is
			// per patient and gives the due date, the worklist needs the whole list at once and the recorded LMP.
			var pregnancies = new Dictionary<int, HospitalPregnancy>();
			if (settings?.WorklistSendsPregnancy == true)
			{
				var women = rows.Where(x => x.p.Sex == HospitalPatientSex.Female).Select(x => x.p.ID).Distinct().ToList();
				if (women.Count > 0)
					pregnancies = (await _db.Set<HospitalPregnancy>().AsNoTracking()
						.Where(g => g.CompanyId == ctx.CompanyId && women.Contains(g.PatientId) && g.Status == HospitalPregnancyStatus.Active && g.EndedAt == null)
						.ToListAsync(ct))
						.GroupBy(g => g.PatientId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.ID).First());
			}
			// p121 (SQL-171): only when the company chose it; every listed patient's active allergy rows in one query (the list
			// built as the file builds it), the latest weight of the consultations' vitals through the nursing station's own
			// reader, and the latest height in one query; weight and height only within the window
			var safety = new Dictionary<int, HospitalWorklistSafety?>();
			if (settings?.WorklistSendsSafety == true && rows.Count > 0)
			{
				var ids = rows.Select(x => x.p.ID).Distinct().ToList();
				var since = nowUtc.AddDays(-HospitalDicomWorklistRules.VitalsDays(settings.WorklistVitalsDays));
				var allergyRows = await _db.Set<HospitalPatientAllergy>().AsNoTracking()
					.Where(a => a.CompanyId == ctx.CompanyId && ids.Contains(a.PatientId) && a.RemovedAt == null).OrderBy(a => a.ID).ToListAsync(ct);
				var weights = await HospitalFluidService.LatestWeightsAsync(_db, ctx.CompanyId, ids, ct);
				var heights = await _db.Set<HospitalEncounter>().AsNoTracking()
					.Where(e => e.CompanyId == ctx.CompanyId && ids.Contains(e.PatientId) && e.HeightCm != null && e.CreatedAt >= since)
					.Select(e => new HospitalEncounter { ID = e.ID, CompanyId = e.CompanyId, PatientId = e.PatientId, HeightCm = e.HeightCm, CreatedAt = e.CreatedAt }).ToListAsync(ct);
				safety = HospitalDicomWorklistRules.SafetyOf(ctx.CompanyId, rows.Select(x => x.p), allergyRows, weights, heights, since);
			}
			return rows.Select(x => new HospitalWorklistItem(x.o.AccessionNo, x.p.Mrn, string.IsNullOrWhiteSpace(x.p.NameEn) ? x.p.Name : x.p.NameEn, x.o.Modality,
				string.IsNullOrWhiteSpace(x.o.NameEn) ? x.o.Name : x.o.NameEn, x.o.OrderedAt, x.o.Priority, HospitalPacsRules.Orm(x.o, x.p, app, nowUtc),
				settings?.WorklistSendsPregnancy == true ? HospitalDicomWorklistRules.Pregnancy(x.p.Sex, pregnancies.GetValueOrDefault(x.p.ID)) : null,
				safety.GetValueOrDefault(x.p.ID),
				x.p.BirthDate, x.p.Sex, x.o.OrderedByEmployeeId is int by ? referring.GetValueOrDefault(by) : null)).ToList();
		}

		// ---- the administrator's list ----

		public async Task<(IReadOnlyList<HospitalInterfaceRow> Rows, int Total, bool Ready)> ListAsync(BusinessContext ctx, string? q, int page, int size, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return (Array.Empty<HospitalInterfaceRow>(), 0, true);
			try
			{
				var query = Interfaces(ctx.CompanyId).AsNoTracking();
				if (!string.IsNullOrWhiteSpace(q)) { var s = q.Trim(); query = query.Where(x => x.Code.Contains(s) || x.Name.Contains(s)); }
				int total = await query.CountAsync(ct);
				var rows = await query.OrderBy(x => x.Code).Skip((Math.Max(1, page) - 1) * size).Take(size).ToListAsync(ct);
				var faces = await HospitalFaces.OfEmployeesAsync(_db, ctx.CompanyId, rows.Select(r => (int?)r.ActsAsEmployeeId), ct);
				var health = await HealthAsync(ctx.CompanyId, rows.Where(r => HospitalInterfaceHealthRules.Watched(r.Kind)).ToList(), DateTime.UtcNow, ct);
				return (rows.Select(r => new HospitalInterfaceRow(r, faces.GetValueOrDefault(r.ActsAsEmployeeId), health.GetValueOrDefault(r.ID))).ToList(), total, true);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return (Array.Empty<HospitalInterfaceRow>(), 0, false); }
		}

		/// SQL-120: each watched interface's health (p143: also pumps and imaging) from its message log (none when the slice is not applied: the list
		/// still shows, without the health column's figures).
		private async Task<Dictionary<int, HospitalInterfaceHealth>> HealthAsync(int co, IReadOnlyList<HospitalInterface> rows, DateTime nowUtc, CancellationToken ct)
		{
			var res = new Dictionary<int, HospitalInterfaceHealth>();
			if (rows.Count == 0) return res;
			var ids = rows.Select(r => r.ID).ToList();
			var since = HospitalInterfaceHealthRules.WardDayStartUtc(nowUtc);
			try
			{
				var msgs = _db.Set<HospitalInterfaceMessage>().AsNoTracking().Where(m => m.CompanyId == co && ids.Contains(m.InterfaceId));
				var last = await msgs.GroupBy(m => m.InterfaceId).Select(g => new { Id = g.Key, At = g.Max(m => m.ReceivedAt) }).ToListAsync(ct);
				var today = await msgs.Where(m => m.ReceivedAt >= since).GroupBy(m => new { m.InterfaceId, m.Ack }).Select(g => new { g.Key.InterfaceId, g.Key.Ack, N = g.Count() }).ToListAsync(ct);
				var problems = new Dictionary<int, HospitalInterfaceMessage>();
				foreach (var id in ids)
				{
					var p = await msgs.Where(m => m.InterfaceId == id && m.Ack != "AA").OrderByDescending(m => m.ReceivedAt).ThenByDescending(m => m.ID).FirstOrDefaultAsync(ct);
					if (p != null) problems[id] = p;
				}
				var watch = await _db.Set<HospitalInterfaceWatch>().AsNoTracking().Where(w => w.CompanyId == co && ids.Contains(w.InterfaceId)).ToDictionaryAsync(w => w.InterfaceId, w => w.QuietAfterHours, ct);
				foreach (var r in rows)
				{
					DateTime? lastAt = last.FirstOrDefault(x => x.Id == r.ID)?.At;
					int N(string ack) => today.Where(x => x.InterfaceId == r.ID && x.Ack == ack).Sum(x => x.N);
					int aa = N("AA"), ae = N("AE"), ar = N("AR"), all = aa + ae + ar;
					int? quiet = watch.TryGetValue(r.ID, out var h) ? h : null;
					var p = problems.GetValueOrDefault(r.ID);
					res[r.ID] = new(lastAt, all, aa, ae, ar, p?.ReceivedAt, p?.Ack, p?.Detail, quiet,
						HospitalInterfaceHealthRules.State(r.IsActive, lastAt, quiet, all, ar, nowUtc));
				}
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { res.Clear(); }
			return res;
		}

		/// SQL-120: the hours after which this interface is flagged silent; 0 switches the alarm off.
		public async Task<HospitalResult> SetQuietAsync(BusinessContext ctx, int id, int? hours, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			if (HospitalInterfaceHealthRules.QuietRefusal(hours) is string why) return HospitalResult.Fail(why);
			var i = await Interfaces(ctx.CompanyId).AsNoTracking().FirstOrDefaultAsync(x => x.ID == id, ct);
			if (i == null || !HospitalInterfaceHealthRules.Watched(i.Kind)) return HospitalResult.Fail("not_found");
			var w = await _db.Set<HospitalInterfaceWatch>().FirstOrDefaultAsync(x => x.InterfaceId == id && x.CompanyId == ctx.CompanyId, ct);
			if (hours == 0) { if (w != null) _db.Remove(w); }
			else if (w == null) _db.Add(new HospitalInterfaceWatch { InterfaceId = id, CompanyId = ctx.CompanyId, QuietAfterHours = hours!.Value, UpdatedAt = nowUtc, UpdatedByEmployeeId = employeeId });
			else { w.QuietAfterHours = hours!.Value; w.UpdatedAt = nowUtc; w.UpdatedByEmployeeId = employeeId; }
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(id);
		}

		/// A new interface acting for the administrator who adds it; its key comes back ONCE.
		public async Task<(HospitalResult Result, string? Key)> CreateAsync(BusinessContext ctx, HospitalInterfaceInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct) || employeeId is not int me) return (HospitalResult.Fail("forbidden"), null);
			if ((HospitalInterfaceRules.Refusal(input) ?? HospitalDeviceSimulatorRules.CreateRefusal(input.IsSimulated, input.Kind)) is string why) return (HospitalResult.Fail(why), null);
			var code = input.Code!.Trim().ToUpperInvariant();
			if (await Interfaces(ctx.CompanyId).AnyAsync(x => x.Code == code, ct)) return (HospitalResult.Fail("This code is already used"), null);
			var key = HospitalInterfaceRules.NewKey();
			var i = new HospitalInterface
			{
				CompanyId = ctx.CompanyId, Code = code, Name = input.Name!.Trim(), Kind = input.Kind!, KeyHash = HospitalInterfaceRules.Hash(key), KeyHint = key[^4..],
				ActsAsEmployeeId = me, IsActive = true, CreatedAt = nowUtc, CreatedByEmployeeId = me, IsSimulated = input.IsSimulated,
			};
			_db.Add(i);
			await _db.SaveChangesAsync(ct);
			return (HospitalResult.Success(i.ID), key);
		}

		/// A new key (the old one stops at once); it comes back ONCE.
		public async Task<(HospitalResult Result, string? Key)> RotateAsync(BusinessContext ctx, int id, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return (HospitalResult.Fail("forbidden"), null);
			var i = await Interfaces(ctx.CompanyId).FirstOrDefaultAsync(x => x.ID == id, ct);
			if (i == null) return (HospitalResult.Fail("not_found"), null);
			var key = HospitalInterfaceRules.NewKey();
			i.KeyHash = HospitalInterfaceRules.Hash(key); i.KeyHint = key[^4..];
			await _db.SaveChangesAsync(ct);
			return (HospitalResult.Success(i.ID), key);
		}

		/// p122 B2 (SQL-172): whether an analyser asking for its orders is told the patient's name; a laboratory interface
		/// only (the one kind that answers an analyser). The file number, sex and birth date go whatever the choice.
		/// p124g: an interface's display name, and only that: its code (what a device sends and the listener matches), what it
		/// does and its key are never changed here. The same rule as when it is added (1 to 100 characters, trimmed); an
		/// unchanged name saves nothing. One dbo.SecurityAuditLog row (ControlChangeAudit, append-only) says who renamed it,
		/// from what to what; no reason is asked, since a name changes no behaviour.
		public const string RenameScope = "HospitalInterface";
		public async Task<HospitalResult> RenameAsync(BusinessContext ctx, int id, string? name, string? ip, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			var i = await Interfaces(ctx.CompanyId).FirstOrDefaultAsync(x => x.ID == id, ct);
			if (i == null) return HospitalResult.Fail("not_found");
			var n = name?.Trim() ?? "";
			if (n.Length == 0 || n.Length > 100) return HospitalResult.FailAt("name", "Write the interface's name");
			if (n == i.Name) return HospitalResult.Success(i.ID);
			var was = i.Name;
			i.Name = n;
			_db.SecurityAuditLog.Add(CrossBuy.BL.Platform.ControlChangeAudit.Entry(ctx.CompanyId, RenameScope, ctx.EmployeeId, null,
				new[] { new CrossBuy.BL.Platform.ControlChangeAudit.Change(i.Code + " name", was, n) }, null, ip));
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(i.ID);
		}

		public const string NameOnlyLab = "Only a laboratory interface answers an analyser";
		public async Task<HospitalResult> SetSendsNameAsync(BusinessContext ctx, int id, bool sends, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			var i = await Interfaces(ctx.CompanyId).FirstOrDefaultAsync(x => x.ID == id, ct);
			if (i == null) return HospitalResult.Fail("not_found");
			if (i.Kind != HospitalInterfaceKind.LabResults) return HospitalResult.Fail(NameOnlyLab);
			i.SendsPatientName = sends;
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(i.ID);
		}

		/// p123 B2 (SQL-173): whether, and at which step, this laboratory interface sends each order to its analyser unasked,
		/// and the analyser whose codes are sent (a name with codes on the analyser codes screen). Step empty: never.
		public async Task<HospitalResult> SetSendsOrdersAsync(BusinessContext ctx, int id, string? step, string? device, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			var i = await Interfaces(ctx.CompanyId).FirstOrDefaultAsync(x => x.ID == id, ct);
			if (i == null) return HospitalResult.Fail("not_found");
			if (i.Kind != HospitalInterfaceKind.LabResults) return HospitalResult.Fail(NameOnlyLab);
			step = string.IsNullOrWhiteSpace(step) ? null : step.Trim(); device = string.IsNullOrWhiteSpace(device) ? null : device.Trim();
			int co = ctx.CompanyId;
			var devices = step == null ? new List<string>() : await _db.Set<HospitalDeviceCodeMap>().AsNoTracking().Where(m => m.CompanyId == co).Select(m => m.Device).Distinct().ToListAsync(ct);
			if (HospitalOrderDownload.Refusal(step, device, devices) is string why) return HospitalResult.Fail(why);
			i.SendsOrdersOn = step;
			i.AnalyserDevice = step == null ? i.AnalyserDevice : devices.First(d => string.Equals(d, device, StringComparison.OrdinalIgnoreCase));   // as the codes screen spells it
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(i.ID);
		}

		/// p123 B2: per interface, the orders given up after HospitalOrderDownload.MaxTries and those still waiting.
		public async Task<Dictionary<int, (int Waiting, int Stuck)>> OutboxCountsAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			int co = ctx.CompanyId; int max = HospitalOrderDownload.MaxTries;
			try
			{
				var rows = await _db.Set<HospitalInterfaceOutboxRow>().AsNoTracking().Where(r => r.CompanyId == co && r.SentAt == null)
					.GroupBy(r => r.InterfaceId).Select(g => new { g.Key, W = g.Count(r => r.Tries < max), S = g.Count(r => r.Tries >= max) }).ToListAsync(ct);
				return rows.ToDictionary(x => x.Key, x => (x.W, x.S));
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return new(); }
		}

		public async Task<HospitalResult> ToggleAsync(BusinessContext ctx, int id, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			var i = await Interfaces(ctx.CompanyId).FirstOrDefaultAsync(x => x.ID == id, ct);
			if (i == null) return HospitalResult.Fail("not_found");
			i.IsActive = !i.IsActive;
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(i.ID);
		}
	}
}
