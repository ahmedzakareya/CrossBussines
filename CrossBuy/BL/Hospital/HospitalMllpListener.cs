using System.Net;
using System.Net.Sockets;
using System.Text;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H227 — machines that speak MLLP talk to the hospital directly (owner-approved 2026-11-22).
	//
	// H215 opened an HTTPS channel; most analysers and ECG carts speak only HL7 over MLLP (a TCP stream, each message
	// framed <VT> … <FS><CR>). This listener receives those frames and files each one through EXACTLY the HTTPS path
	// (HospitalInterfaceInbound, shared with the controller), and answers each with its framed HL7 acknowledgement.
	//
	// WHO IS TALKING. MLLP carries no credential, so each port is configured with the interface it serves AND that
	// interface's key (Hospital:Mllp:Listeners). The key is checked against its stored SHA-256 on every message, so
	// rotating or switching the interface off on the screen cuts the machine off at once, and the message is filed AS
	// the employee the interface acts for, with that person's rights checked each time — the same as over HTTPS.
	//
	// WHERE IT LISTENS. Loopback unless a Bind address is configured, and only the AllowedClients addresses when that
	// list is given. No listener configured ⇒ nothing opens: registering the service changes nothing on its own.
	// Frames are capped at 1 MB; an idle connection is closed after 5 minutes; at most 16 connections at once.
	//
	// SQL-130: a port may speak ASTM instead ("Protocol": "ASTM"): the E1381 link (ENQ, numbered frames with their
	// checksum, EOT) and the E1394 records, for a laboratory analyser's interface only (HospitalAstm). Same key, same
	// allowed clients, same limits; the message log says ASTM.
	//
	// SQL-132: or POCT1-A ("Protocol": "POCT1A"): a point-of-care device's XML conversation (HospitalPoct) — each message
	// answered ACK.R01, END.R01 after its EOT.R01. Each patient test becomes a laboratory order on the patient's active
	// stay, collected at the bedside, filed through the laboratory's receive path; the message log says POCT.
	// ==========================================================================================
	public sealed class HospitalMllpListenerOptions
	{
		public int Port { get; set; }
		public string Bind { get; set; } = "127.0.0.1";
		public string Interface { get; set; } = "";
		public string Key { get; set; } = "";
		public List<string> AllowedClients { get; set; } = new();
		public string Protocol { get; set; } = HospitalMllp.Hl7;   // SQL-130: HL7 (framed by MLLP) or ASTM; SQL-132: POCT1A
	}

	public static class HospitalMllp
	{
		public const byte Start = 0x0B, End = 0x1C, Cr = 0x0D;
		public const int MaxFrame = 1_000_000;
		public const string Hl7 = "HL7", Astm = "ASTM", Poct = "POCT1A";
		public static bool IsPoct(HospitalMllpListenerOptions l) => string.Equals(l.Protocol?.Trim(), Poct, StringComparison.OrdinalIgnoreCase);
		public static string ProtocolOf(HospitalMllpListenerOptions l) => IsAstm(l) ? Astm : IsPoct(l) ? Poct : Hl7;

		public static bool IsAstm(HospitalMllpListenerOptions l) => string.Equals(l.Protocol?.Trim(), Astm, StringComparison.OrdinalIgnoreCase);

		/// The configured listeners that can open: a port, an interface and its key (the rest are reported and skipped).
		public static (List<HospitalMllpListenerOptions> Ok, List<string> Skipped) Read(IConfiguration? config)
		{
			var all = new List<HospitalMllpListenerOptions>();
			config?.GetSection("Hospital:Mllp:Listeners").Bind(all);
			return Validate(all);
		}

		public static (List<HospitalMllpListenerOptions> Ok, List<string> Skipped) Validate(IEnumerable<HospitalMllpListenerOptions> all)
		{
			var ok = new List<HospitalMllpListenerOptions>(); var skipped = new List<string>();
			foreach (var l in all)
			{
				if (l.Port is < 1 or > 65535) { skipped.Add($"port {l.Port}: not a port"); continue; }
				if (string.IsNullOrWhiteSpace(l.Interface) || string.IsNullOrWhiteSpace(l.Key)) { skipped.Add($"port {l.Port}: no interface or key"); continue; }
				if (!IPAddress.TryParse(l.Bind, out _)) { skipped.Add($"port {l.Port}: bind '{l.Bind}' is not an address"); continue; }
				if (ok.Any(o => o.Port == l.Port)) { skipped.Add($"port {l.Port}: configured twice"); continue; }
				if (!string.IsNullOrWhiteSpace(l.Protocol) && !IsAstm(l) && !IsPoct(l) && !string.Equals(l.Protocol.Trim(), Hl7, StringComparison.OrdinalIgnoreCase))
				{ skipped.Add($"port {l.Port}: protocol '{l.Protocol}' is not HL7, ASTM or POCT1A"); continue; }
				ok.Add(l);
			}
			return (ok, skipped);
		}

		/// Takes every complete frame out of the buffer (bytes before a start byte are line noise and dropped). Returns
		/// false when what is left is larger than a frame may be — the connection is then closed.
		public static bool TryTake(List<byte> buffer, List<string> messages)
		{
			while (true)
			{
				int s = buffer.IndexOf(Start);
				if (s < 0) { buffer.Clear(); return true; }
				if (s > 0) buffer.RemoveRange(0, s);
				int e = -1;
				for (int i = 1; i + 1 < buffer.Count; i++) if (buffer[i] == End && buffer[i + 1] == Cr) { e = i; break; }
				if (e < 0) return buffer.Count <= MaxFrame;
				messages.Add(Encoding.UTF8.GetString(buffer.GetRange(1, e - 1).ToArray()));
				buffer.RemoveRange(0, e + 2);
			}
		}

		public static byte[] Frame(string message)
		{
			var body = Encoding.UTF8.GetBytes(message);
			var b = new byte[body.Length + 3];
			b[0] = Start; body.CopyTo(b, 1); b[^2] = End; b[^1] = Cr;
			return b;
		}

		public static bool Allowed(HospitalMllpListenerOptions l, IPAddress? client)
		{
			if (l.AllowedClients.Count == 0) return true;
			if (client == null) return false;
			var c = client.IsIPv4MappedToIPv6 ? client.MapToIPv4() : client;
			return l.AllowedClients.Any(a => IPAddress.TryParse(a, out var x) && x.Equals(c));
		}
	}

	/// The one path an interface message is filed through, over HTTPS (HospitalInterfaceApiController) or MLLP.
	public static class HospitalInterfaceInbound
	{
		/// A device has no session: over MLLP or ASTM there is no request at all, over HTTPS no one signed in. The
		/// laboratory's steps record their business events through the scope's context, so with nothing bound every
		/// filed result failed (BusinessContextUnresolvedException). The employee the interface acts for is bound to the
		/// scope (kernel BindEmployeeAsync: active and of the interface's company, or nothing), so the File Manager and the
		/// event log see a real employee and check that person's rights. Binding only the company as a worker's left the
		/// File Manager with no employee: every device picture (HTTPS and DICOM) was refused. A scope that already
		/// resolves a context (a signed-in screen) keeps its own. Null: the employee may not act.
		public static async Task<BusinessContext?> BindAsync(IBusinessContextAccessor accessor, IBusinessContextFactory factory, int employeeId, int companyId, CancellationToken ct)
		{
			if (await accessor.TryGetCurrentAsync(ct) == null) return await factory.BindEmployeeAsync(employeeId, companyId, ct);
			var own = await factory.ForEmployeeAsync(employeeId, null, ct);
			return own != null && own.CompanyId == companyId ? own : null;
		}

		public const string EmployeeCannotAct = "The interface employee is inactive or not of its company";

		/// The interface a key opens for one of the given kinds, and the context of the employee it acts for (null: refused).
		public static async Task<(HospitalInterface I, BusinessContext Ctx)?> OpenAsync(IServiceProvider sp, string? code, string? key, IReadOnlyList<string> kinds, CancellationToken ct)
			=> (await OpenWhyAsync(sp, code, key, kinds, ct)).Open;

		/// As OpenAsync, with the reason when the key opened an interface whose employee may not act (Why null: no interface).
		public static async Task<((HospitalInterface I, BusinessContext Ctx)? Open, string? Why)> OpenWhyAsync(IServiceProvider sp, string? code, string? key, IReadOnlyList<string> kinds, CancellationToken ct)
		{
			var svc = ActivatorUtilities.CreateInstance<HospitalInterfaceService>(sp);
			foreach (var kind in kinds)
			{
				var i = await svc.ByKeyAsync(code, key, kind, DateTime.UtcNow, ct);
				if (i == null) continue;
				var ctx = await BindAsync(sp.GetRequiredService<IBusinessContextAccessor>(), sp.GetRequiredService<IBusinessContextFactory>(), i.ActsAsEmployeeId, i.CompanyId, ct);
				return ctx == null ? (null, EmployeeCannotAct) : ((i, ctx), null);
			}
			return (null, null);
		}

		/// An analyser's ORU^R01 through the laboratory's receive path; the HL7 acknowledgement back.
		public static async Task<string> LabAsync(IServiceProvider sp, HospitalInterface i, BusinessContext ctx, string raw, CancellationToken ct, string channel = HospitalInterfaceChannel.Https)
		{
			raw = Unframe(raw);
			var r = await ActivatorUtilities.CreateInstance<HospitalLabDeviceService>(sp).ReceiveAsync(ctx, raw, i.ActsAsEmployeeId, DateTime.UtcNow, ct);
			string control = HospitalInterfaceRules.ControlId(raw) ?? "";
			if (!r.Ok) return await LoggedAsync(sp, i, channel, control, "AR", r.Error, ct);
			var m = await sp.GetRequiredService<CrossDbContext>().Set<HospitalDeviceMessage>().AsNoTracking()
				.Where(x => x.ID == r.Id && x.CompanyId == i.CompanyId).Select(x => new { x.Status, x.Detail }).FirstOrDefaultAsync(ct);
			return await LoggedAsync(sp, i, channel, control, HospitalInterfaceRules.AckCode(m?.Status ?? ""), m?.Detail, ct);
		}

		/// An ECG cart's measurements filed on the requested study; the HL7 acknowledgement back.
		public static async Task<string> EcgAsync(IServiceProvider sp, HospitalInterface i, BusinessContext ctx, string raw, CancellationToken ct, string channel = HospitalInterfaceChannel.Https)
		{
			raw = Unframe(raw);
			var r = await ActivatorUtilities.CreateInstance<HospitalCardiologyService>(sp).ImportAsync(ctx, raw, DateTime.UtcNow, ct);
			if (r.Report != null && r.StudyId is int sid && r.Ack != "AR")
			{
				// SQL-139: the Holter station's report (PDF) inside the message, kept on the patient's record with its study
				var kept = await ActivatorUtilities.CreateInstance<HospitalHolterReportService>(sp).FileAsync(ctx, sid, r.Report, ct);
				if (!kept.Ok) r = r with { Ack = "AE", Detail = "The report was not kept: " + (kept.Error ?? "refused") };
			}
			return await LoggedAsync(sp, i, channel, HospitalInterfaceRules.ControlId(raw) ?? "", r.Ack, r.Detail, ct);
		}

		/// SQL-117: a nerve function device's readings filed on the requested test; the HL7 acknowledgement back.
		public static async Task<string> NerveAsync(IServiceProvider sp, HospitalInterface i, BusinessContext ctx, string raw, CancellationToken ct, string channel = HospitalInterfaceChannel.Https)
		{
			raw = Unframe(raw);
			var r = await ActivatorUtilities.CreateInstance<HospitalNerveService>(sp).ImportAsync(ctx, raw, DateTime.UtcNow, ct);
			return await LoggedAsync(sp, i, channel, HospitalInterfaceRules.ControlId(raw) ?? "", r.Ack, r.Detail, ct);
		}

		/// The monitors' service as the Monitors screen builds it: its observation service is not in the container, so it is
		/// made here and handed over (asking the container for it fails every message with a 500).
		public static HospitalDeviceVitalService DeviceVitals(IServiceProvider sp) =>
			ActivatorUtilities.CreateInstance<HospitalDeviceVitalService>(sp, ActivatorUtilities.CreateInstance<HospitalObservationService>(sp));

		/// SQL-121: a bedside monitor's set of vital signs, through the same receive path as one pasted on Inpatient > Bedside monitors
		/// (placed on the patient by bed and file number, then waiting for a nurse); the HL7 acknowledgement back.
		public static async Task<string> VitalsAsync(IServiceProvider sp, HospitalInterface i, BusinessContext ctx, string raw, CancellationToken ct, string channel = HospitalInterfaceChannel.Https)
		{
			raw = Unframe(raw);
			// phase 4c: a message of live waveforms goes to the live screens, not to the sets waiting for the nurse
			if (HospitalWaveRules.IsLive(raw)) return await HospitalWaveInbound.ReceiveAsync(sp, i, ctx, raw, ct, channel);
			// SQL-140: a monitor's alarm (ORU^R40, IHE PCD-04) goes to the ward's nursing station, not to the sets waiting for the nurse
			if (HospitalDeviceAlarmRules.IsAlarm(raw)) return await AlarmAsync(sp, i, ctx, raw, ct, channel);
			var r = await DeviceVitals(sp).ReceiveAsync(ctx, raw, i.ActsAsEmployeeId, DateTime.UtcNow, ct);
			string control = HospitalInterfaceRules.ControlId(raw) ?? "";
			if (!r.Ok) return await LoggedAsync(sp, i, channel, control, "AR", r.Error, ct);
			var v = await sp.GetRequiredService<CrossDbContext>().Set<HospitalDeviceVital>().AsNoTracking()
				.Where(x => x.ID == r.Id && x.CompanyId == i.CompanyId).Select(x => new { x.Status, x.Detail }).FirstOrDefaultAsync(ct);
			var (code, text) = HospitalDeviceVitalRules.Ack(v?.Status ?? "", v?.Detail);
			return await LoggedAsync(sp, i, channel, control, code, text, ct, v?.Detail);   // the monitor reads English; the log keeps the key and its values
		}

		/// SQL-140: the device alarms' service, with the monitors' placement (by bed and file number) handed over.
		public static HospitalDeviceAlarmService DeviceAlarms(IServiceProvider sp) => ActivatorUtilities.CreateInstance<HospitalDeviceAlarmService>(sp, DeviceVitals(sp));

		/// SQL-140: a monitor's alarm, placed on the patient and shown on the ward's nursing station; the HL7 acknowledgement says it
		/// was read (AA) or refused (AR) — never that a nurse saw it.
		public static async Task<string> AlarmAsync(IServiceProvider sp, HospitalInterface i, BusinessContext ctx, string raw, CancellationToken ct, string channel = HospitalInterfaceChannel.Https)
		{
			raw = Unframe(raw);
			string control = HospitalInterfaceRules.ControlId(raw) ?? "";
			try
			{
				var (r, status, detail) = await DeviceAlarms(sp).ReceiveAsync(ctx, raw, i.ActsAsEmployeeId, DateTime.UtcNow, ct);
				if (!r.Ok) return await LoggedAsync(sp, i, channel, control, "AR", r.Error, ct);
				var (code, text) = HospitalDeviceAlarmRules.Ack(status, detail);
				return await LoggedAsync(sp, i, channel, control, code, text, ct, detail);
			}
			catch (Microsoft.Data.SqlClient.SqlException e) when (e.Number is 207 or 208)
			{ return await LoggedAsync(sp, i, channel, control, "AR", "Alarms are not received yet: the hospital has not created their table", ct); }
		}

		/// SQL-137: an infusion pump's or a ventilator's reading, READ ONLY: shown on the patient (placed by bed and file
		/// number as a monitor's set is), never charted; the acknowledgement says only that it was read, never an order.
		public static async Task<string> TherapyAsync(IServiceProvider sp, HospitalInterface i, BusinessContext ctx, string raw, CancellationToken ct, string channel = HospitalInterfaceChannel.Https)
		{
			raw = Unframe(raw);
			var svc = ActivatorUtilities.CreateInstance<HospitalTherapyDeviceService>(sp, DeviceVitals(sp));
			var (r, status, detail) = await svc.ReceiveAsync(ctx, raw, i.ActsAsEmployeeId, DateTime.UtcNow, ct);
			string control = HospitalInterfaceRules.ControlId(raw) ?? "";
			if (!r.Ok) return await LoggedAsync(sp, i, channel, control, "AR", r.Error, ct);
			if (status == HospitalTherapyReadingStatus.Shown && HospitalTherapyRules.Parse(raw).Message?.Device is string device)
			{
				// SQL-141: a programme sent to this pump and still waiting is compared with what the pump now says it runs;
				// the comparison never changes the device's acknowledgement
				try { await ActivatorUtilities.CreateInstance<HospitalPumpProgramService>(sp).VerifyAsync(ctx, device.Length > 60 ? device[..60] : device, DateTime.UtcNow, ct); }
				catch (Exception ex) when (ex is not OperationCanceledException)
				{ sp.GetService<ILoggerFactory>()?.CreateLogger("HospitalPumpPrograms").LogWarning(ex, "Hospital interface {Interface}: the pump programme could not be compared.", i.Code); }
			}
			var (code, text) = HospitalTherapyRules.Ack(status, detail);
			return await LoggedAsync(sp, i, channel, control, code, text, ct, detail);   // the device reads English; the log keeps the key and its values
		}

		/// SQL-120: the acknowledgement, after one line in the interface's message log (what came, when, what it was told).
		/// The log never decides the answer: if it cannot be written (its slice not applied, the database busy) the device
		/// still gets its acknowledgement and the failure goes to the server log.
		public static async Task<string> LoggedAsync(IServiceProvider sp, HospitalInterface i, string channel, string control, string ack, string? detail, CancellationToken ct, string? said = null)
		{
			var nowUtc = DateTime.UtcNow;
			var db = sp.GetRequiredService<CrossDbContext>();
			var row = HospitalInterfaceHealthRules.LogRow(i, channel, control, ack, said ?? detail, nowUtc);   // the log keeps what the screen can say in its reader's language
			try
			{
				db.Add(row);
				await db.SaveChangesAsync(ct);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				db.Entry(row).State = EntityState.Detached;
				sp.GetService<ILoggerFactory>()?.CreateLogger("HospitalInterfaceLog").LogWarning(ex, "Hospital interface {Interface}: the message log line could not be written.", i.Code);
			}
			return HospitalInterfaceRules.Ack(control, ack, detail, nowUtc);
		}

		/// One MLLP message on a configured port: refused (AR, nothing filed) unless the key still opens the interface.
		public static async Task<string> MllpAsync(IServiceProvider sp, HospitalMllpListenerOptions l, string raw, CancellationToken ct)
		{
			var open = await OpenAsync(sp, l.Interface, l.Key, new[] { HospitalInterfaceKind.LabResults, HospitalInterfaceKind.CardioResults, HospitalInterfaceKind.NerveResults, HospitalInterfaceKind.VitalSigns, HospitalInterfaceKind.TherapyDevices }, ct);
			if (open == null) return HospitalInterfaceRules.Ack(HospitalInterfaceRules.ControlId(raw) ?? "", "AR", "refused", DateTime.UtcNow);
			var mllp = HospitalInterfaceChannel.Mllp;
			return open.Value.I.Kind == HospitalInterfaceKind.CardioResults ? await EcgAsync(sp, open.Value.I, open.Value.Ctx, raw, ct, mllp)
				: open.Value.I.Kind == HospitalInterfaceKind.NerveResults ? await NerveAsync(sp, open.Value.I, open.Value.Ctx, raw, ct, mllp)
				: open.Value.I.Kind == HospitalInterfaceKind.VitalSigns ? await VitalsAsync(sp, open.Value.I, open.Value.Ctx, raw, ct, mllp)
				: open.Value.I.Kind == HospitalInterfaceKind.TherapyDevices ? await TherapyAsync(sp, open.Value.I, open.Value.Ctx, raw, ct, mllp)
				: await LabAsync(sp, open.Value.I, open.Value.Ctx, raw, ct, mllp);
		}

		/// SQL-130: one ASTM message on a port configured for ASTM, for a laboratory analyser's interface only. Each order
		/// becomes the HL7 result message the laboratory reads and is filed through LabAsync on the channel ASTM; a message
		/// that cannot be read is logged with its reason. ASTM gets no answer about the content: the acknowledgements are
		/// returned for the listener's own log.
		public static async Task<IReadOnlyList<string>> AstmAsync(IServiceProvider sp, HospitalMllpListenerOptions l, string message, CancellationToken ct)
		{
			var open = await OpenAsync(sp, l.Interface, l.Key, new[] { HospitalInterfaceKind.LabResults }, ct);
			if (open == null) return new[] { "refused" };
			var (i, ctx) = open.Value;
			var (m, why) = HospitalAstm.Parse(message);
			if (m == null) return new[] { await LoggedAsync(sp, i, HospitalInterfaceChannel.Astm, "", "AR", why, ct) };
			var acks = new List<string>();
			for (int k = 0; k < m.Orders.Count; k++)
				acks.Add(await LabAsync(sp, i, ctx, HospitalAstm.ToHl7(m, k, DateTime.UtcNow), ct, HospitalInterfaceChannel.Astm));
			return acks;
		}

		/// SQL-132: one POCT1-A observations message (OBS.R01) on a port configured for POCT1A, for a laboratory interface
		/// only. Each patient test: the patient by file number, their active stay, the laboratory test that reads every
		/// observation code; ordered on the stay (and its bill), collected at the bedside with the reason written, its
		/// results filed through LabAsync on the channel POCT. A quality-control test is logged, not filed. The answer is
		/// the ACK.R01 code (AA all filed, AE some, AR none) and its note.
		public static async Task<(string Code, string? Note)> PoctAsync(IServiceProvider sp, HospitalMllpListenerOptions l, HospitalPoctMessage m, string? sessionDevice, CancellationToken ct)
		{
			var open = await OpenAsync(sp, l.Interface, l.Key, new[] { HospitalInterfaceKind.LabResults }, ct);
			if (open == null) return ("AR", "refused");
			var (i, ctx) = open.Value;
			var db = sp.GetRequiredService<CrossDbContext>();
			string device = Clip((m.Device ?? sessionDevice ?? "POCT").Trim(), 60);
			const string poct = HospitalInterfaceChannel.Poct;
			int filed = 0, refused = 0; string? note = null;
			for (int k = 0; k < m.Tests.Count; k++)
			{
				var t = m.Tests[k];
				string control = Clip(HospitalPoct.ControlId(m, k), 60);
				async Task Refuse(string key, params object[] args)
				{
					string why = args.Length == 0 ? key : string.Format(System.Globalization.CultureInfo.InvariantCulture, key, args);
					refused++; note ??= why;
					await LoggedAsync(sp, i, poct, control, "AR", why, ct, HospitalDeviceVitalRules.Pack(key, args));
				}
				if (t.Role != HospitalPoct.PatientRole)
				{
					filed++;
					await LoggedAsync(sp, i, poct, control, "AA", string.Format(HospitalPoctFiling.QualityControl, t.Role), ct, HospitalDeviceVitalRules.Pack(HospitalPoctFiling.QualityControl, t.Role));
					continue;
				}
				if (await db.Set<HospitalDeviceMessage>().AsNoTracking().AnyAsync(x => x.CompanyId == i.CompanyId && x.Device == device && x.MessageId == control
					&& x.Status != HospitalDeviceMessageStatus.Refused && x.Status != HospitalDeviceMessageStatus.Duplicate, ct))
				{ filed++; await LoggedAsync(sp, i, poct, control, "AA", "Already received: nothing changed", ct); continue; }
				var (target, key, args) = await HospitalPoctFiling.ResolveAsync(db, i.CompanyId, t, device, ct);
				if (target == null) { await Refuse(key!, args); continue; }
				string mrn = t.PatientId!.Trim();
				var adm = (int?)target.AdmissionId; var svc = (int?)target.ServiceId;

				var now = DateTime.UtcNow;
				var orders = ActivatorUtilities.CreateInstance<HospitalInpatientOrderService>(sp);
				var (placed, _) = await orders.OrderAsync(ctx, new HospitalInpatientOrderInput { AdmissionId = adm.Value, ServiceIds = new() { svc.Value }, Note = $"Point of care: {device}" }, i.ActsAsEmployeeId, now, ct);
				if (!placed.Ok) { await Refuse("The bedside test could not be ordered: {0}", placed.Error ?? ""); continue; }
				var made = await db.Set<HospitalInpatientOrder>().AsNoTracking().Where(o => o.CompanyId == i.CompanyId && o.AdmissionId == adm && o.ServiceId == svc && o.LabOrderId != null)
					.OrderByDescending(o => o.ID).Select(o => new { o.ID, LabOrderId = o.LabOrderId!.Value, o.AccessionNo }).FirstAsync(ct);
				var collect = await sp.GetRequiredService<HospitalLabService>().CollectAsync(ctx, made.LabOrderId, i.ActsAsEmployeeId, now, ct,
					scanOverride: $"Point of care: measured at the bedside by {device}" + (t.Operator != null ? $", operator {t.Operator}" : "") + $", patient {mrn} identified on the device");
				string? ack = null;
				if (collect.Ok) ack = await LabAsync(sp, i, ctx, HospitalPoct.ToHl7(m, k, device, made.AccessionNo, now), ct, poct);
				string code = ack == null ? "AR" : System.Text.RegularExpressions.Regex.Match(ack, @"MSA\|(A[AER])").Groups[1].Value;
				if (code == "AR" || code.Length == 0)
				{
					// not collected: nothing happened to it, it leaves the worklist and the bill. Collected but no result read: the
					// cancel is refused and the order stays in the laboratory's worklist for a person to see.
					await orders.CancelAsync(ctx, made.ID, "The point-of-care result was not filed", i.ActsAsEmployeeId, DateTime.UtcNow, ct);
					refused++; note ??= collect.Ok ? "The results could not be filed" : collect.Error;
					if (!collect.Ok) await LoggedAsync(sp, i, poct, control, "AR", collect.Error, ct);
					continue;
				}
				filed++;
				if (code == "AE") note ??= "Some results were not read";
			}
			string result = refused == 0 ? "AA" : filed == 0 ? "AR" : "AE";
			if (result == "AA" && note == "Some results were not read") result = "AE";
			return (result, note);
		}

		static string Clip(string s, int n) => s.Length > n ? s[..n] : s;

		/// An MLLP frame passed on as it came: its start and end bytes dropped.
		public static string Unframe(string raw) => raw.Trim('\v', '\x1c', '\r', '\n', ' ');
	}

	public sealed class HospitalMllpListenerService : BackgroundService
	{
		private readonly IServiceScopeFactory _scopes;
		private readonly IWorkerGate _gate;
		private readonly CertificationRuntimeState _certification;
		private readonly IConfiguration? _config;   // optional: no configuration means no listener
		private readonly ILogger<HospitalMllpListenerService> _log;
		private readonly SemaphoreSlim _connections = new(16);
		private static readonly TimeSpan Idle = TimeSpan.FromMinutes(5);

		public HospitalMllpListenerService(IServiceScopeFactory scopes, IWorkerGate gate, CertificationRuntimeState certification, ILogger<HospitalMllpListenerService> log, IConfiguration? config = null)
		{ _scopes = scopes; _gate = gate; _certification = certification; _config = config; _log = log; }

		protected override async Task ExecuteAsync(CancellationToken stop)
		{
			var (listeners, skipped) = HospitalMllp.Read(_config);
			foreach (var s in skipped) _log.LogWarning("Hospital MLLP listener skipped — {Reason}.", s);
			if (listeners.Count == 0) { _log.LogInformation("Hospital MLLP: no listener configured (Hospital:Mllp:Listeners); no port is open."); return; }
			if (_certification.BackgroundWritersSuppressed) { _log.LogInformation("Hospital MLLP is suppressed: this host is a certification runtime."); return; }
			if (!await _gate.WaitUntilAllowedAsync(nameof(HospitalMllpListenerService), stop)) return;
			await Task.WhenAll(listeners.Select(l => ListenAsync(l, stop)));
		}

		private async Task ListenAsync(HospitalMllpListenerOptions l, CancellationToken stop)
		{
			TcpListener tcp;
			try { tcp = new TcpListener(IPAddress.Parse(l.Bind), l.Port); tcp.Start(); }
			catch (Exception ex) { _log.LogError(ex, "Hospital MLLP: port {Port} on {Bind} could not be opened.", l.Port, l.Bind); return; }
			_log.LogInformation("Hospital MLLP: listening on {Bind}:{Port} for interface {Interface} ({Protocol}).", l.Bind, l.Port, l.Interface, HospitalMllp.ProtocolOf(l));
			try
			{
				while (!stop.IsCancellationRequested)
				{
					var client = await tcp.AcceptTcpClientAsync(stop);
					var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
					if (!HospitalMllp.Allowed(l, remote)) { _log.LogWarning("Hospital MLLP: {Client} refused on port {Port} (not an allowed client).", remote, l.Port); client.Dispose(); continue; }
					if (!await _connections.WaitAsync(0, stop)) { _log.LogWarning("Hospital MLLP: {Client} refused on port {Port} (too many connections).", remote, l.Port); client.Dispose(); continue; }
					_ = Task.Run(async () => { try { await ServeAsync(l, client, stop); } finally { client.Dispose(); _connections.Release(); } }, stop);
				}
			}
			catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
			finally { tcp.Stop(); }
		}

		private async Task ServeAsync(HospitalMllpListenerOptions l, TcpClient client, CancellationToken stop)
		{
			if (HospitalMllp.IsAstm(l)) { await ServeAstmAsync(l, client, stop); return; }
			if (HospitalMllp.IsPoct(l)) { await ServePoctAsync(l, client, stop); return; }
			var stream = client.GetStream();
			var buffer = new List<byte>(); var chunk = new byte[8192]; var messages = new List<string>();
			try
			{
				while (!stop.IsCancellationRequested)
				{
					using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop);
					idle.CancelAfter(Idle);
					int n = await stream.ReadAsync(chunk, idle.Token);
					if (n == 0) return;
					buffer.AddRange(chunk.AsSpan(0, n).ToArray());
					messages.Clear();
					if (!HospitalMllp.TryTake(buffer, messages)) { _log.LogWarning("Hospital MLLP: a frame over 1 MB on port {Port}; connection closed.", l.Port); return; }
					foreach (var m in messages)
					{
						string ack;
						try
						{
							using var scope = _scopes.CreateScope();
							ack = await HospitalInterfaceInbound.MllpAsync(scope.ServiceProvider, l, m, stop);
						}
						catch (Exception ex) when (ex is not OperationCanceledException)
						{
							_log.LogError(ex, "Hospital MLLP: a message on port {Port} could not be filed.", l.Port);
							ack = HospitalInterfaceRules.Ack(HospitalInterfaceRules.ControlId(m) ?? "", "AR", "not filed", DateTime.UtcNow);
						}
						await stream.WriteAsync(HospitalMllp.Frame(ack), stop);
					}
				}
			}
			catch (OperationCanceledException) { }
			catch (IOException) { }
		}

		/// SQL-130: an ASTM session — each frame answered at once (ACK or NAK), each message filed after its EOT.
		private async Task ServeAstmAsync(HospitalMllpListenerOptions l, TcpClient client, CancellationToken stop)
		{
			var stream = client.GetStream();
			var rx = new HospitalAstmReceiver(); var chunk = new byte[8192]; var messages = new List<string>();
			try
			{
				while (!stop.IsCancellationRequested)
				{
					using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop);
					idle.CancelAfter(Idle);
					int n = await stream.ReadAsync(chunk, idle.Token);
					if (n == 0) return;
					messages.Clear();
					var reply = rx.Feed(chunk.AsSpan(0, n), messages);
					if (reply.Length > 0) await stream.WriteAsync(reply, stop);
					if (rx.Overflowed) { _log.LogWarning("Hospital ASTM: a message over 1 MB on port {Port}; connection closed.", l.Port); return; }
					foreach (var m in messages)
					{
						try
						{
							using var scope = _scopes.CreateScope();
							var acks = await HospitalInterfaceInbound.AstmAsync(scope.ServiceProvider, l, m, stop);
							if (acks.Count == 1 && acks[0] == "refused") _log.LogWarning("Hospital ASTM: a message on port {Port} refused (the interface's key no longer opens it).", l.Port);
						}
						catch (Exception ex) when (ex is not OperationCanceledException)
						{
							_log.LogError(ex, "Hospital ASTM: a message on port {Port} could not be filed.", l.Port);
						}
					}
				}
			}
			catch (OperationCanceledException) { }
			catch (IOException) { }
		}

		/// SQL-132: a POCT1-A conversation — every message answered ACK.R01 at once (an observations message after it is
		/// filed), END.R01 after the device's EOT.R01. The device's id comes from its HEL.R01.
		private async Task ServePoctAsync(HospitalMllpListenerOptions l, TcpClient client, CancellationToken stop)
		{
			var stream = client.GetStream();
			var rx = new HospitalPoctReceiver(); var chunk = new byte[8192]; var docs = new List<string>();
			string? device = null; int sent = 0;
			string Next() => "CB-" + (++sent).ToString(System.Globalization.CultureInfo.InvariantCulture);
			async Task Say(string xml) => await stream.WriteAsync(Encoding.UTF8.GetBytes(xml), stop);
			try
			{
				while (!stop.IsCancellationRequested)
				{
					using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop);
					idle.CancelAfter(Idle);
					int n = await stream.ReadAsync(chunk, idle.Token);
					if (n == 0) return;
					docs.Clear();
					rx.Feed(chunk.AsSpan(0, n), docs);
					foreach (var d in docs)
					{
						var (m, why) = HospitalPoct.Parse(d);
						if (m == null)
						{
							using var scope = _scopes.CreateScope();
							var open = await HospitalInterfaceInbound.OpenAsync(scope.ServiceProvider, l.Interface, l.Key, new[] { HospitalInterfaceKind.LabResults }, stop);
							if (open != null) await HospitalInterfaceInbound.LoggedAsync(scope.ServiceProvider, open.Value.I, HospitalInterfaceChannel.Poct, HospitalPoct.RawControlId(d) ?? "", "AR", why, stop);
							await Say(HospitalPoct.AckFor(HospitalPoct.RawControlId(d), "AR", why, Next(), DateTime.UtcNow));
							continue;
						}
						if (m.Type is HospitalPoct.Ack or HospitalPoct.End) continue;   // the device's answer to us: nothing to answer
						if (m.Device != null) device = m.Device;
						string code = "AA"; string? note = null;
						if (m.Type == HospitalPoct.Observations)
						{
							try
							{
								using var scope = _scopes.CreateScope();
								(code, note) = await HospitalInterfaceInbound.PoctAsync(scope.ServiceProvider, l, m, device, stop);
								if (note == "refused") _log.LogWarning("Hospital POCT: a message on port {Port} refused (the interface's key no longer opens it).", l.Port);
							}
							catch (Exception ex) when (ex is not OperationCanceledException)
							{
								_log.LogError(ex, "Hospital POCT: a message on port {Port} could not be filed.", l.Port);
								code = "AR"; note = "not filed";
							}
						}
						await Say(HospitalPoct.AckFor(m.ControlId, code, note, Next(), DateTime.UtcNow));
						if (m.Type == HospitalPoct.EndOfTopic) await Say(HospitalPoct.EndFor(Next(), DateTime.UtcNow));
					}
					if (rx.Overflowed) { _log.LogWarning("Hospital POCT: a message over 1 MB on port {Port}; connection closed.", l.Port); return; }
				}
			}
			catch (OperationCanceledException) { }
			catch (IOException) { }
		}
	}
}
