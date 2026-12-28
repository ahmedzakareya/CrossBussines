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
		/// p123 B1: "Listen" (the default: the device connects to us on Port) or "Connect" (we dial the device at Host:Port;
		/// many analysers, and every serial one behind a serial-to-Ethernet converter, are the TCP server themselves).
		public string Mode { get; set; } = HospitalMllp.Listen;
		public string Host { get; set; } = "";
		/// Connect only: a host outside the private ranges is dialled only when this is true (never by accident).
		public bool AllowPublic { get; set; }
	}

	/// p123 B1: the state of each dialled link, for the interfaces screen (one application instance: kept in memory).
	/// A state that does not change keeps the time it began: «not connected since 20:15» stays 20:15 while it retries.
	public static class HospitalDialState
	{
		public const string NotYet = "not connected yet", Closed = "the device closed the connection", NoAnswer = "no answer within 10 s",
			Refused = "the device refused the connection", NoAddress = "the host has no address", PublicAddress = "the host is not a private address and AllowPublic is off",
			Failed = "the connection failed";
		public static readonly IReadOnlyList<string> Problems = new[] { NotYet, Closed, NoAnswer, Refused, NoAddress, PublicAddress, Failed };
		public sealed record Status(bool Connected, DateTime SinceUtc, string? Problem);
		private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Status> _links = new(StringComparer.OrdinalIgnoreCase);
		public static Status? Of(string interfaceCode) => _links.TryGetValue(interfaceCode, out var s) ? s : null;
		public static void Up(string code, DateTime nowUtc) => _links.AddOrUpdate(code, new Status(true, nowUtc, null), (_, o) => o.Connected ? o : new Status(true, nowUtc, null));
		public static void Down(string code, string problem, DateTime nowUtc) => _links.AddOrUpdate(code, new Status(false, nowUtc, problem), (_, o) => o.Connected ? new Status(false, nowUtc, problem) : o with { Problem = problem });
	}

	/// p138: whether each listening port opened when the listener started, and if not, why, in a form the screen can
	/// say in plain words (never the exception). Kept in memory, by port (one application instance; a port listens once).
	public static class HospitalListenState
	{
		public const string NotStarted = "not started", PortInUse = "the port is in use", NotOnThisServer = "the address is not on this server",
			NoPermission = "no permission to open the port", Failed = "the port could not be opened";
		public static readonly IReadOnlyList<string> Problems = new[] { NotStarted, PortInUse, NotOnThisServer, NoPermission, Failed };
		public sealed record Status(bool Listening, DateTime SinceUtc, string? Problem);
		private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Status> _ports = new();
		public static Status? Of(int port) => _ports.TryGetValue(port, out var s) ? s : null;
		public static void Up(int port, DateTime nowUtc) => _ports[port] = new Status(true, nowUtc, null);
		public static void Down(int port, string problem, DateTime nowUtc) => _ports[port] = new Status(false, nowUtc, problem);
		/// Why a port did not open, from the socket's own error. Pure: exposed for the tests.
		public static string ProblemOf(Exception ex) => ex is SocketException s ? s.SocketErrorCode switch
		{
			SocketError.AddressAlreadyInUse => PortInUse,
			SocketError.AddressNotAvailable => NotOnThisServer,
			SocketError.AccessDenied => NoPermission,
			_ => Failed,
		} : Failed;
	}

	public static class HospitalMllp
	{
		public const byte Start = 0x0B, End = 0x1C, Cr = 0x0D;
		public const int MaxFrame = 1_000_000;
		public const string Hl7 = "HL7", Astm = "ASTM", Poct = "POCT1A";
		public const string Listen = "Listen", Connect = "Connect";
		/// p123 B1: a dialled link: the device is the server and we connect to it.
		public static bool IsConnect(HospitalMllpListenerOptions l) => string.Equals(l.Mode?.Trim(), Connect, StringComparison.OrdinalIgnoreCase);

		/// p123 B1: a dial-out goes only to a private address (loopback, RFC 1918, link-local, IPv6 unique-local and
		/// link-local) unless the configuration says AllowPublic. Checked on the address the host resolves to, at each dial.
		public static bool DialAllowed(IPAddress a, bool allowPublic)
		{
			if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
			if (a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any) || a.Equals(IPAddress.Broadcast) || a.Equals(IPAddress.None)) return false;
			if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && a.GetAddressBytes()[0] is >= 224) return false;   // multicast and reserved
			if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && a.IsIPv6Multicast) return false;
			return allowPublic || IsPrivate(a);
		}

		public static bool IsPrivate(IPAddress a)
		{
			if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
			if (IPAddress.IsLoopback(a)) return true;
			var b = a.GetAddressBytes();
			if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
				return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
			if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
				return (b[0] & 0xFE) == 0xFC || a.IsIPv6LinkLocal;   // fc00::/7 unique-local, fe80::/10 link-local
			return false;
		}

		/// p123 B1: seconds to wait before dialling again after the given number of failures in a row: 5, 10, 20, 40,
		/// then 60 at most. After a session that worked and ended, the count starts again at 0 (5 s).
		public static int Backoff(int failures) => failures <= 0 ? 5 : (int)Math.Min(60, 5 * Math.Pow(2, Math.Min(failures, 6)));

		/// What a link is called in the log: the port it listens on, or the host and port it dials.
		public static string Where(HospitalMllpListenerOptions l) => IsConnect(l) ? $"dial {l.Host}:{l.Port}" : $"port {l.Port}";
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

		/// p123: the skipped entries logged as errors: a dialled link, and one interface both listened for and dialled.
		public const string BothLinks = "is both listened for and dialled";
		public static bool Loud(string reason) => reason.StartsWith("dial ", StringComparison.Ordinal) || reason.Contains(BothLinks, StringComparison.Ordinal);

		public static (List<HospitalMllpListenerOptions> Ok, List<string> Skipped) Validate(IEnumerable<HospitalMllpListenerOptions> all)
		{
			var ok = new List<HospitalMllpListenerOptions>(); var skipped = new List<string>();
			foreach (var l in all)
			{
				string w = Where(l);
				if (!string.IsNullOrWhiteSpace(l.Mode) && !IsConnect(l) && !string.Equals(l.Mode.Trim(), Listen, StringComparison.OrdinalIgnoreCase))
				{ skipped.Add($"{(string.IsNullOrWhiteSpace(l.Host) ? w : $"dial {l.Host}:{l.Port}")}: mode '{l.Mode}' is not Listen or Connect"); continue; }   // an entry with a host meant to dial: refused loudly
				if (l.Port is < 1 or > 65535) { skipped.Add($"{w}: not a port"); continue; }
				if (string.IsNullOrWhiteSpace(l.Interface) || string.IsNullOrWhiteSpace(l.Key)) { skipped.Add($"{w}: no interface or key"); continue; }
				if (IsConnect(l))
				{
					// p123 B1: a dialled link needs its host; a written address must be allowed; one dialled link per interface
					if (string.IsNullOrWhiteSpace(l.Host)) { skipped.Add($"{w}: no host to dial"); continue; }
					if (IPAddress.TryParse(l.Host.Trim(), out var ip) && !DialAllowed(ip, l.AllowPublic)) { skipped.Add($"{w}: {l.Host} is not a private address and AllowPublic is off"); continue; }
					if (ok.Any(o => IsConnect(o) && string.Equals(o.Interface, l.Interface, StringComparison.OrdinalIgnoreCase))) { skipped.Add($"{w}: interface {l.Interface} is dialled twice"); continue; }
					if (ok.Any(o => !IsConnect(o) && string.Equals(o.Interface, l.Interface, StringComparison.OrdinalIgnoreCase))) { skipped.Add($"{w}: interface {l.Interface} is both listened for and dialled"); continue; }   // p123 B2: one link per interface
				}
				else
				{
					if (!IPAddress.TryParse(l.Bind, out _)) { skipped.Add($"{w}: bind '{l.Bind}' is not an address"); continue; }
					if (ok.Any(o => !IsConnect(o) && o.Port == l.Port)) { skipped.Add($"{w}: configured twice"); continue; }
					if (ok.Any(o => IsConnect(o) && string.Equals(o.Interface, l.Interface, StringComparison.OrdinalIgnoreCase))) { skipped.Add($"{w}: interface {l.Interface} is both listened for and dialled"); continue; }
				}
				if (!string.IsNullOrWhiteSpace(l.Protocol) && !IsAstm(l) && !IsPoct(l) && !string.Equals(l.Protocol.Trim(), Hl7, StringComparison.OrdinalIgnoreCase))
				{ skipped.Add($"{w}: protocol '{l.Protocol}' is not HL7, ASTM or POCT1A"); continue; }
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
				var body = buffer.GetRange(1, e - 1).ToArray();
				messages.Add(CharsetOf(body).GetString(body));   // p146: in the character set MSH-18 names
				buffer.RemoveRange(0, e + 2);
			}
		}

		/// p146: the character set a frame's MSH-18 names (its first repetition), read from the bytes before any decoding:
		/// ISO 8859 parts 1-9 and 15 (8859/6 is Arabic), else UTF-8 (empty, ASCII, UNICODE, UNICODE UTF-8, an unknown name,
		/// or no MSH at all, as for ASTM and POCT1-A).
		public static Encoding CharsetOf(byte[] frame)
		{
			var text = Encoding.Latin1.GetString(frame);   // one character per byte: MSH is ASCII in every set
			var msh = text.Replace("\r\n", "\r").Replace('\n', '\r').Split('\r').FirstOrDefault(x => x.TrimStart().StartsWith("MSH", StringComparison.Ordinal))?.TrimStart();
			if (msh == null || msh.Length < 8) return Encoding.UTF8;
			var f = msh.Split(msh[3]);
			if (f.Length <= 17) return Encoding.UTF8;
			string cs = f[17];
			int rep = cs.IndexOf(msh[5]);   // MSH-2 is ^~\& : its second character (MSH[5]) separates repetitions
			if (rep >= 0) cs = cs[..rep];
			return EncodingOf(cs.Trim().ToUpperInvariant());
		}

		/// p146: an HL7 body sent over HTTPS, read as bytes and decoded as an MLLP frame is (a UTF-8 byte order mark is UTF-8).
		public static async Task<string> ReadHl7Async(Stream body, CancellationToken ct)
		{
			using var ms = new MemoryStream();
			await body.CopyToAsync(ms, ct);
			var b = ms.ToArray();
			if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
			return CharsetOf(b).GetString(b);
		}

		public static Encoding EncodingOf(string msh18) => msh18 switch
		{
			"8859/1" => Encoding.Latin1,
			"8859/15" => System.Text.CodePagesEncodingProvider.Instance.GetEncoding(28605) ?? Encoding.UTF8,
			_ when msh18.StartsWith("8859/", StringComparison.Ordinal) && msh18.Length == 6 && msh18[5] is >= '2' and <= '9'
				=> System.Text.CodePagesEncodingProvider.Instance.GetEncoding(28590 + (msh18[5] - '0')) ?? Encoding.UTF8,
			_ => Encoding.UTF8,
		};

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
		public static async Task<(HospitalInterface I, BusinessContext Ctx)?> OpenAsync(IServiceProvider sp, string? code, string? key, IReadOnlyList<string> kinds, CancellationToken ct, bool touch = true)
			=> (await OpenWhyAsync(sp, code, key, kinds, ct, touch)).Open;

		/// As OpenAsync, with the reason when the key opened an interface whose employee may not act (Why null: no interface).
		public static async Task<((HospitalInterface I, BusinessContext Ctx)? Open, string? Why)> OpenWhyAsync(IServiceProvider sp, string? code, string? key, IReadOnlyList<string> kinds, CancellationToken ct, bool touch = true)
		{
			var svc = ActivatorUtilities.CreateInstance<HospitalInterfaceService>(sp);
			foreach (var kind in kinds)
			{
				var i = await svc.ByKeyAsync(code, key, kind, DateTime.UtcNow, ct, touch);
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
			if (HospitalHl7.IsOul(raw)) return await OulAsync(sp, i, ctx, raw, ct, channel);   // p124 B1: an analyser speaking IHE LAW
			if (HospitalHl7.SplitOru(raw) is { } orders) return await OrdersAsync(sp, i, ctx, raw, orders, ct, channel);   // p140: several orders in one message
			var r = await ActivatorUtilities.CreateInstance<HospitalLabDeviceService>(sp).ReceiveAsync(ctx, raw, i.ActsAsEmployeeId, DateTime.UtcNow, ct);
			string control = HospitalInterfaceRules.ControlId(raw) ?? "";
			if (!r.Ok) return await LoggedAsync(sp, i, channel, control, "AR", r.Error, ct);
			var m = await sp.GetRequiredService<CrossDbContext>().Set<HospitalDeviceMessage>().AsNoTracking()
				.Where(x => x.ID == r.Id && x.CompanyId == i.CompanyId).Select(x => new { x.Status, x.Detail }).FirstOrDefaultAsync(ct);
			return await LoggedAsync(sp, i, channel, control, HospitalInterfaceRules.AckCode(m?.Status ?? ""), m?.Detail, ct);
		}

		/// p140: an ORU^R01 naming several orders, order by order: each filed as its own ORU^R01 (MSH-10 «control-n») through the
		/// laboratory's one receive path, in its own transaction, before the next, with its duplicate check, code maps and patient
		/// check. One ACK after all of them: AA every order taken (or already), AE some, AR none; the text names each order not
		/// taken whole. One log line, under the message's own control id.
		public static async Task<string> OrdersAsync(IServiceProvider sp, HospitalInterface i, BusinessContext ctx, string raw, IReadOnlyList<HospitalOulSpecimen> orders, CancellationToken ct, string channel = HospitalInterfaceChannel.Https)
		{
			var nowUtc = DateTime.UtcNow;
			var svc = ActivatorUtilities.CreateInstance<HospitalLabDeviceService>(sp);
			var db = sp.GetRequiredService<CrossDbContext>();
			var acks = new List<string>(); var said = new List<string>(); var notTaken = new List<string>();
			foreach (var o in orders)
			{
				var r = await svc.ReceiveAsync(ctx, o.Oru, i.ActsAsEmployeeId, nowUtc, ct);   // its own transaction, committed before the next; its own PID checked there
				string status = "", detail = r.Ok ? "" : r.Error ?? "";
				if (r.Ok)
				{
					var m = await db.Set<HospitalDeviceMessage>().AsNoTracking().Where(x => x.ID == r.Id && x.CompanyId == i.CompanyId).Select(x => new { x.Status, x.Detail }).FirstOrDefaultAsync(ct);
					status = m?.Status ?? ""; detail = m?.Detail ?? "";
				}
				var ack = r.Ok ? HospitalInterfaceRules.AckCode(status) : "AR";
				acks.Add(ack);
				string line = (o.Accession.Length > 0 ? o.Accession : "?") + ": " + ack + (ack == "AA" ? "" : " (" + (string.IsNullOrEmpty(detail) ? status : detail) + ")");
				said.Add(line);
				if (ack != "AA") notTaken.Add(line);
			}
			string code = HospitalHl7.OulCode(acks), control = HospitalInterfaceRules.ControlId(raw) ?? "";
			await LoggedAsync(sp, i, channel, control, code, "Orders " + orders.Count + ": " + string.Join("; ", said), ct);
			return HospitalInterfaceRules.Ack(control, code, notTaken.Count == 0 ? null : string.Join("; ", notTaken), nowUtc);
		}

		/// p124 B1: an OUL^R22, specimen by specimen. Each specimen is filed as its own ORU^R01 through the laboratory's one
		/// receive path, in its own transaction, before the next; the ACK^R22 is built only after all of them: AA every
		/// specimen taken (or already), AE some, AR none; an ERR names each specimen not taken whole, with the reason.
		public static async Task<string> OulAsync(IServiceProvider sp, HospitalInterface i, BusinessContext ctx, string raw, CancellationToken ct, string channel = HospitalInterfaceChannel.Https)
		{
			var nowUtc = DateTime.UtcNow;
			var (specs, device, control, why) = HospitalHl7.SplitOul(raw);
			if (specs == null)
			{
				await LoggedAsync(sp, i, channel, control ?? "", "AR", why, ct);
				return HospitalHl7.AckR22(device, control, "AR", Array.Empty<HospitalOulError>(), nowUtc);
			}
			var svc = ActivatorUtilities.CreateInstance<HospitalLabDeviceService>(sp);
			var db = sp.GetRequiredService<CrossDbContext>();
			var acks = new List<string>(); var errors = new List<HospitalOulError>(); var said = new List<string>();
			foreach (var s in specs)
			{
				var r = await svc.ReceiveAsync(ctx, s.Oru, i.ActsAsEmployeeId, nowUtc, ct, patientIds: s.PatientIds);   // its own transaction, committed before the next; p124c: the patient checked there, a mismatch kept as a refused row
				string status = "", detail = r.Ok ? "" : r.Error ?? "";
				if (r.Ok)
				{
					var m = await db.Set<HospitalDeviceMessage>().AsNoTracking().Where(x => x.ID == r.Id && x.CompanyId == i.CompanyId).Select(x => new { x.Status, x.Detail }).FirstOrDefaultAsync(ct);
					status = m?.Status ?? ""; detail = m?.Detail ?? "";
				}
				var ack = r.Ok ? HospitalInterfaceRules.AckCode(status) : "AR";
				acks.Add(ack);
				if (ack != "AA") errors.Add(new HospitalOulError(s.Index, s.Accession, string.IsNullOrEmpty(detail) ? status : detail));
				said.Add((s.Accession.Length > 0 ? s.Accession : "?") + ": " + ack + (ack == "AA" ? "" : " (" + (string.IsNullOrEmpty(detail) ? status : detail) + ")"));
			}
			string code = HospitalHl7.OulCode(acks);
			await LoggedAsync(sp, i, channel, control, code, "Specimens " + specs.Count + ": " + string.Join("; ", said), ct);
			return HospitalHl7.AckR22(device, control, code, errors, nowUtc);
		}

		/// An ECG cart's measurements filed on the requested study; the HL7 acknowledgement back.
		public static async Task<string> EcgAsync(IServiceProvider sp, HospitalInterface i, BusinessContext ctx, string raw, CancellationToken ct, string channel = HospitalInterfaceChannel.Https)
		{
			raw = Unframe(raw);
			var r = await ActivatorUtilities.CreateInstance<HospitalCardiologyService>(sp).ImportAsync(ctx, raw, DateTime.UtcNow, ct, c => ReceivedBeforeAsync(sp, i, HospitalInterfaceRules.ControlId(raw), c));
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
			var r = await ActivatorUtilities.CreateInstance<HospitalNerveService>(sp).ImportAsync(ctx, raw, DateTime.UtcNow, ct, c => ReceivedBeforeAsync(sp, i, HospitalInterfaceRules.ControlId(raw), c));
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

		/// p139: what a resend is answered and logged with, as the laboratory's own duplicate (AA, nothing changed).
		public const string AlreadyReceived = "Already received: nothing changed";

		/// p139: this interface already took a message with this control id (MSH-10) and did not refuse it (AA or AE in its
		/// message log), so a resend is answered without filing it again. No control id: never a duplicate.
		public static async Task<bool> ReceivedBeforeAsync(IServiceProvider sp, HospitalInterface i, string? control, CancellationToken ct)
		{
			if (HospitalInterfaceHealthRules.LoggedId(control) is not string id) return false;
			return await sp.GetRequiredService<CrossDbContext>().Set<HospitalInterfaceMessage>().AsNoTracking()
				.AnyAsync(x => x.CompanyId == i.CompanyId && x.InterfaceId == i.ID && x.MessageId == id && x.Ack != "AR", ct);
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

		/// SQL-172 (p122): an analyser's host query (H, Q, L) on a port configured for ASTM, for a laboratory interface only.
		/// Every reader is this interface's company's and runs whatever was asked (the same reads for a known specimen and
		/// an unknown one); HospitalAstmQuery.Build keeps only that company's rows, decides each specimen and writes the
		/// log line (codes and outcomes, never a name or a birth date). The answer is the ASTM message to send back: L|1|I
		/// alone when nothing can be ordered, whatever the reason; also when the key no longer opens the interface.
		public static async Task<(string Answer, string Fingerprint)> AstmQueryAsync(IServiceProvider sp, HospitalMllpListenerOptions l, string message, CancellationToken ct)
		{
			var nowWard = HospitalNursingService.UtcToWard(DateTime.UtcNow);
			string none = HospitalAstmQuery.Answer(Array.Empty<HospitalAstmQueryOrder>(), nowWard);
			var open = await OpenAsync(sp, l.Interface, l.Key, new[] { HospitalInterfaceKind.LabResults }, ct);
			if (open == null) return (none, "");
			var (i, ctx) = open.Value;
			var (q, why) = HospitalAstmQuery.Parse(message);
			if (q == null) { await LoggedAsync(sp, i, HospitalInterfaceChannel.Astm, "", "AR", why, ct); return (none, ""); }
			string control = "Q-" + q.Fingerprint;
			if (!await sp.GetRequiredService<IHospitalAccessService>().CanAsync(ctx, HospitalActions.Lab, null, ct))
			{ await LoggedAsync(sp, i, HospitalInterfaceChannel.Astm, control, "AR", "forbidden", ct); return (none, q.Fingerprint); }
			var a = await BuildAsync(sp, i, q, ct);
			await LoggedAsync(sp, i, HospitalInterfaceChannel.Astm, control, a.Orders.Count == q.Specimens.Count && q.Specimens.Count > 0 ? "AA" : "AE", HospitalAstmQuery.LogLine(q, a), ct);
			return (HospitalAstmQuery.Answer(a.Orders, nowWard), q.Fingerprint);
		}

		/// p124 B3: an analyser's QBP^Q11 on an HL7 link, for a laboratory interface only: the RSP^K11 to write back at once,
		/// and the OML^O33s to send after it, one at a time. The same reads and the same decision as the ASTM query
		/// (BuildAsync, HospitalAstmQuery.Build); the codes are those of the analyser the query names (MSH-3), else the
		/// interface's own analyser. NF, the same bytes whatever the reason; a query it cannot read, QAK AE; a key that no
		/// longer opens a laboratory interface, QAK AR and nothing logged (there is no interface to log on). waiting: an
		/// order for this specimen with these codes is still waiting on the link for its answer; room: how many more
		/// orders the link may hold. Logged as the ASTM query is (codes and outcomes only), on the channel MLLP.
		public static async Task<(string Answer, IReadOnlyList<HospitalHl7.HospitalQueryOml> Orders)> Hl7QueryAsync(IServiceProvider sp, HospitalMllpListenerOptions l, string message,
			Func<string, IReadOnlyList<string>, bool> waiting, int room, CancellationToken ct)
		{
			var nowUtc = DateTime.UtcNow;
			var none = Array.Empty<HospitalHl7.HospitalQueryOml>();
			var (q, device, control, tag, why) = HospitalHl7.ParseQbp(message);
			var open = await OpenAsync(sp, l.Interface, l.Key, new[] { HospitalInterfaceKind.LabResults }, ct);
			if (open == null) return (HospitalHl7.Rsp(device, control, tag, "AR", null, nowUtc), none);
			var (i, ctx) = open.Value;
			if (q == null) { await LoggedAsync(sp, i, HospitalInterfaceChannel.Mllp, control, "AR", why, ct); return (HospitalHl7.Rsp(device, control, tag, "AE", null, nowUtc), none); }
			string id = "Q-" + q.Request.Fingerprint;
			string nf = HospitalHl7.Rsp(device, control, tag, "NF", q, nowUtc);
			if (!await sp.GetRequiredService<IHospitalAccessService>().CanAsync(ctx, HospitalActions.Lab, null, ct))
			{ await LoggedAsync(sp, i, HospitalInterfaceChannel.Mllp, id, "AR", "forbidden", ct); return (nf, none); }
			var r = q.Request with { Device = q.Device.Length > 0 ? q.Device : i.AnalyserDevice ?? "" };
			var a = await BuildAsync(sp, i, r, ct);
			var (orders, log, qak) = HospitalHl7.QueryPlan(q, a, id, r.Device, HospitalNursingService.UtcToWard(nowUtc), waiting, room);
			await LoggedAsync(sp, i, HospitalInterfaceChannel.Mllp, id, orders.Count == r.Specimens.Count ? "AA" : "AE", HospitalAstmQuery.LogLine(r, a with { Log = log }), ct);
			return (qak == "OK" ? HospitalHl7.Rsp(device, control, tag, "OK", q, nowUtc) : nf, orders);
		}

		/// p124 B3: the analyser's ORL^O34 to an order a query sent, or none (silence, the link closed). Nothing is kept to
		/// try again: the analyser asks again when it wants the order. Taken: nothing more to log. Refused, or not
		/// answered: logged under the query's id, the line led by the specimen so the specimen trail reads it.
		public static async Task Hl7QueryOrderDoneAsync(IServiceProvider sp, HospitalMllpListenerOptions l, string queryId, string specimen, HospitalHl7.HospitalOrl? orl, CancellationToken ct)
		{
			if (orl is { Code: "AA" }) return;
			var open = await OpenAsync(sp, l.Interface, l.Key, new[] { HospitalInterfaceKind.LabResults }, ct, touch: false);
			if (open == null) return;
			await LoggedAsync(sp, open.Value.I, HospitalInterfaceChannel.Mllp, queryId, orl?.Code ?? "AR", specimen + ": " + (orl == null ? HospitalHl7.NoOrl : HospitalHl7.OrlLine(orl)), ct);
		}

		/// SQL-172/173: what the analyser is told about these specimens, read for the interface's company only (a query's
		/// answer and an order sent unasked are the same answer).
		public static async Task<HospitalAstmQueryAnswer> BuildAsync(IServiceProvider sp, HospitalInterface i, HospitalAstmQueryRequest q, CancellationToken ct)
		{
			var db = sp.GetRequiredService<CrossDbContext>();
			int co = i.CompanyId;
			var asked = q.Specimens.ToList();
			var orders = await db.HospitalLabOrders.AsNoTracking().Where(o => o.CompanyId == co && asked.Contains(o.AccessionNo)).ToListAsync(ct);
			var pids = orders.Select(o => o.PatientId).Distinct().ToList();
			var svcs = orders.Select(o => o.ServiceId).Distinct().ToList();
			var oids = orders.Select(o => o.ID).ToList();
			var patients = await db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == co && pids.Contains(p.ID)).ToListAsync(ct);
			List<int> restricted;
			try { restricted = await db.Set<HospitalRestrictedFile>().AsNoTracking().Where(r => r.CompanyId == co && r.LiftedAt == null && pids.Contains(r.PatientId)).Select(r => r.PatientId).ToListAsync(ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { restricted = pids; }   // not installed: no name goes out
			var analytes = await db.HospitalLabAnalytes.AsNoTracking().Where(a => a.CompanyId == co && svcs.Contains(a.ServiceId) && a.IsActive).ToListAsync(ct);
			var results = await db.HospitalLabResults.AsNoTracking().Where(r => r.CompanyId == co && oids.Contains(r.LabOrderId)).ToListAsync(ct);
			var maps = await db.Set<HospitalDeviceCodeMap>().AsNoTracking().Where(m => m.CompanyId == co && m.Device == q.Device).ToListAsync(ct);
			return HospitalAstmQuery.Build(co, q, orders, patients, restricted, analytes, results, maps, i.SendsPatientName != false);
		}

		/// SQL-173 (p123 B2): the next order waiting for this link's analyser, as the answer to send (OutboxId 0: none). The
		/// key is read without counting a use. An order with nothing left to send it (resulted, no codes, gone) is closed
		/// here with its reason and logged; the next is looked at, at most ten in one look.
		public static async Task<(string Text, int OutboxId)> AstmDownloadAsync(IServiceProvider sp, HospitalMllpListenerOptions l, CancellationToken ct)
		{
			var (_, o, id) = await NextDownloadAsync(sp, l, HospitalInterfaceChannel.Astm, ct);
			return o == null ? ("", 0) : (HospitalAstmQuery.Answer(new[] { o }, HospitalNursingService.UtcToWard(DateTime.UtcNow)), id);
		}

		/// p124 B2: the same next order for an analyser that speaks HL7, as OML^O33 (control id «D-» and the outbox row),
		/// with the codes it names, in order, so its ORL^O34 can name a refused test by its OBR.
		public static async Task<(string Text, int OutboxId, IReadOnlyList<string> Codes)> Hl7DownloadAsync(IServiceProvider sp, HospitalMllpListenerOptions l, CancellationToken ct)
		{
			var (i, o, id) = await NextDownloadAsync(sp, l, HospitalInterfaceChannel.Mllp, ct);
			return o == null ? ("", 0, Array.Empty<string>()) : (HospitalHl7.Oml(o, HospitalOrderDownload.MessageId(id), i!.AnalyserDevice, HospitalNursingService.UtcToWard(DateTime.UtcNow)), id, o.DeviceCodes);
		}

		/// SQL-173 / p124 B2: the next order waiting for this link's analyser, whatever its protocol; logged on the link's
		/// channel. The key is read without counting a use; an order with nothing left to send is closed with its reason.
		private static async Task<(HospitalInterface? I, HospitalAstmQueryOrder? Order, int OutboxId)> NextDownloadAsync(IServiceProvider sp, HospitalMllpListenerOptions l, string channel, CancellationToken ct)
		{
			var open = await OpenAsync(sp, l.Interface, l.Key, new[] { HospitalInterfaceKind.LabResults }, ct, touch: false);
			if (open == null || open.Value.I.SendsOrdersOn == null) return (null, null, 0);
			var i = open.Value.I; int co = i.CompanyId; int max = HospitalOrderDownload.MaxTries;
			var db = sp.GetRequiredService<CrossDbContext>();
			for (int look = 0; look < 10; look++)
			{
				var row = await db.Set<HospitalInterfaceOutboxRow>().Where(r => r.CompanyId == co && r.InterfaceId == i.ID && r.SentAt == null && r.Tries < max).OrderBy(r => r.ID).FirstOrDefaultAsync(ct);
				if (row == null) return (i, null, 0);
				var q = new HospitalAstmQueryRequest(i.AnalyserDevice ?? "", new[] { row.AccessionNo }, HospitalOrderDownload.MessageId(row.ID));
				var a = await BuildAsync(sp, i, q, ct);
				string id = HospitalOrderDownload.MessageId(row.ID);
				if (a.Orders.Count == 0)
				{
					HospitalOrderDownload.Done(row, DateTime.UtcNow, a.Log.FirstOrDefault());
					await db.SaveChangesAsync(ct);
					await LoggedAsync(sp, i, channel, id, "AE", HospitalOrderDownload.LogLine(a), ct);
					continue;
				}
				await LoggedAsync(sp, i, channel, id, "AA", HospitalOrderDownload.LogLine(a), ct);
				return (i, a.Orders[0], row.ID);   // one specimen asked: at most one order
			}
			return (i, null, 0);
		}

		/// SQL-173: the analyser took the order (SentAt), or did not (one more try; logged as a query's lost answer is).
		public static Task AstmDownloadDoneAsync(IServiceProvider sp, HospitalMllpListenerOptions l, int outboxId, bool taken, CancellationToken ct) =>
			DownloadDoneAsync(sp, l, outboxId, HospitalInterfaceChannel.Astm, taken ? null : HospitalAstmQuery.LostText, null, ct);

		/// p124 B2: the analyser's ORL^O34 to an order sent as OML^O33, or none (null: silence, the link closed, or not an
		/// ORL): AA taken; AE or AR taken as answered (a refusal is not tried again: the analyser said no), each refused
		/// test logged with its reason; no answer, one more try, logged as an answer not taken.
		public static Task Hl7DownloadDoneAsync(IServiceProvider sp, HospitalMllpListenerOptions l, int outboxId, HospitalHl7.HospitalOrl? orl, CancellationToken ct) =>
			DownloadDoneAsync(sp, l, outboxId, HospitalInterfaceChannel.Mllp, orl == null ? HospitalHl7.NoOrl : null, orl, ct);

		private static async Task DownloadDoneAsync(IServiceProvider sp, HospitalMllpListenerOptions l, int outboxId, string channel, string? failed, HospitalHl7.HospitalOrl? orl, CancellationToken ct)
		{
			var open = await OpenAsync(sp, l.Interface, l.Key, new[] { HospitalInterfaceKind.LabResults }, ct, touch: false);
			if (open == null) return;
			var i = open.Value.I; int co = i.CompanyId;
			var db = sp.GetRequiredService<CrossDbContext>();
			var row = await db.Set<HospitalInterfaceOutboxRow>().FirstOrDefaultAsync(r => r.ID == outboxId && r.CompanyId == co && r.InterfaceId == i.ID, ct);
			if (row == null || row.SentAt != null) return;
			bool refused = orl != null && orl.Code != "AA";
			if (failed == null) HospitalOrderDownload.Done(row, DateTime.UtcNow, refused ? HospitalHl7.OrlLine(orl!) : null); else HospitalOrderDownload.Failed(row, failed);
			await db.SaveChangesAsync(ct);
			if (failed != null) await LoggedAsync(sp, i, channel, HospitalOrderDownload.MessageId(row.ID), "AR", failed, ct);
			else if (refused) await LoggedAsync(sp, i, channel, HospitalOrderDownload.MessageId(row.ID), orl!.Code, HospitalHl7.OrlLine(orl), ct);
		}

		/// SQL-172: an answer the analyser never took (no ACK in time, or NAK six times at one frame): the log says so.
		public static async Task AstmAnswerLostAsync(IServiceProvider sp, HospitalMllpListenerOptions l, string fingerprint, string why, CancellationToken ct)
		{
			var open = await OpenAsync(sp, l.Interface, l.Key, new[] { HospitalInterfaceKind.LabResults }, ct);
			if (open != null) await LoggedAsync(sp, open.Value.I, HospitalInterfaceChannel.Astm, "Q-" + fingerprint, "AR", why, ct);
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
			foreach (var s in skipped)
				if (HospitalMllp.Loud(s)) _log.LogError("Hospital MLLP: a dialled link is NOT started — {Reason}. Fix Hospital:Mllp:Listeners; the rest of the application runs.", s);   // p123 B1: refused loudly
				else _log.LogWarning("Hospital MLLP listener skipped — {Reason}.", s);
			if (listeners.Count == 0) { _log.LogInformation("Hospital MLLP: no listener configured (Hospital:Mllp:Listeners); no port is open."); return; }
			if (_certification.BackgroundWritersSuppressed) { _log.LogInformation("Hospital MLLP is suppressed: this host is a certification runtime."); return; }
			if (!await _gate.WaitUntilAllowedAsync(nameof(HospitalMllpListenerService), stop)) return;
			await Task.WhenAll(listeners.Select(l => HospitalMllp.IsConnect(l) ? DialAsync(l, stop) : ListenAsync(l, stop)));
		}

		/// p123 B1: a dialled link. One connection per interface at a time (Validate keeps one Connect entry per interface,
		/// and this loop holds one client): resolve the host at each dial and check the address itself; connect within 10 s;
		/// then the same session code as an accepted connection (ServeAsync). When the session ends or a dial fails, wait
		/// (HospitalMllp.Backoff) and dial again, until the application stops.
		private async Task DialAsync(HospitalMllpListenerOptions l, CancellationToken stop)
		{
			_log.LogInformation("Hospital MLLP: dialling {Host}:{Port} for interface {Interface} ({Protocol}).", l.Host, l.Port, l.Interface, HospitalMllp.ProtocolOf(l));
			HospitalDialState.Down(l.Interface, HospitalDialState.NotYet, DateTime.UtcNow);
			int failures = 0;
			while (!stop.IsCancellationRequested)
			{
				string problem;
				try
				{
					var found = await Dns.GetHostAddressesAsync(l.Host.Trim(), stop);
					var addr = found.FirstOrDefault(a => HospitalMllp.DialAllowed(a, l.AllowPublic));
					if (addr == null)
					{
						problem = found.Length == 0 ? HospitalDialState.NoAddress : HospitalDialState.PublicAddress;
						_log.LogError("Hospital MLLP: {Host} for interface {Interface} is not dialled — {Problem}.", l.Host, l.Interface, problem);
					}
					else
					{
						using var client = new TcpClient(addr.AddressFamily);
						using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stop))
						{
							limit.CancelAfter(TimeSpan.FromSeconds(10));
							await client.ConnectAsync(addr, l.Port, limit.Token);
						}
						failures = 0;
						HospitalDialState.Up(l.Interface, DateTime.UtcNow);
						_log.LogInformation("Hospital MLLP: connected to {Address}:{Port} for interface {Interface}.", addr, l.Port, l.Interface);
						await ServeAsync(l, client, stop);
						problem = HospitalDialState.Closed;
					}
				}
				catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
				catch (OperationCanceledException) { problem = HospitalDialState.NoAnswer; }
				catch (SocketException ex) { problem = ex.SocketErrorCode == SocketError.ConnectionRefused ? HospitalDialState.Refused : ex.SocketErrorCode == SocketError.HostNotFound ? HospitalDialState.NoAddress : HospitalDialState.Failed; }
				catch (Exception ex) { problem = HospitalDialState.Failed; _log.LogError(ex, "Hospital MLLP: the link to {Host}:{Port} for interface {Interface} failed.", l.Host, l.Port, l.Interface); }
				if (stop.IsCancellationRequested) break;
				HospitalDialState.Down(l.Interface, problem, DateTime.UtcNow);
				int wait = HospitalMllp.Backoff(problem == HospitalDialState.Closed ? 0 : ++failures);
				_log.LogInformation("Hospital MLLP: {Host}:{Port} for interface {Interface}: {Problem}; dialling again in {Seconds} s.", l.Host, l.Port, l.Interface, problem, wait);
				try { await Task.Delay(TimeSpan.FromSeconds(wait), stop); } catch (OperationCanceledException) { break; }
			}
			_log.LogInformation("Hospital MLLP: stopped dialling {Host}:{Port} for interface {Interface}.", l.Host, l.Port, l.Interface);
		}

		private async Task ListenAsync(HospitalMllpListenerOptions l, CancellationToken stop)
		{
			TcpListener tcp;
			try { tcp = new TcpListener(IPAddress.Parse(l.Bind), l.Port); tcp.Start(); }
			catch (Exception ex) { HospitalListenState.Down(l.Port, HospitalListenState.ProblemOf(ex), DateTime.UtcNow); _log.LogError(ex, "Hospital MLLP: port {Port} on {Bind} could not be opened.", l.Port, l.Bind); return; }
			HospitalListenState.Up(l.Port, DateTime.UtcNow);   // p138: the interfaces screen shows it open since now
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
			// p124 B2: an order waiting for this analyser goes out as OML^O33 when the link is free; its ORL^O34 is awaited
			// (OrlWaitSeconds), and whatever else the analyser sends meanwhile is filed and answered as always
			// p124 B3: an order a query asked for goes out the same way, one at a time, before any order waiting unasked;
			// Id 0 and the query's id and specimen: no outbox row, nothing tried again (the analyser asks again)
			(int Id, string Control, IReadOnlyList<string> Codes, DateTime Until, string? Query, string? Specimen)? sent = null;
			var asked = new Queue<(string Query, HospitalHl7.HospitalQueryOml Oml)>();
			DateTime heard = DateTime.UtcNow, pollAt = DateTime.UtcNow;
			try
			{
				while (!stop.IsCancellationRequested)
				{
					if (sent == null && asked.Count > 0)
					{
						var (qid, oml) = asked.Dequeue();
						await stream.WriteAsync(HospitalMllp.Frame(oml.Text), stop);
						sent = (0, oml.Control, oml.Codes, DateTime.UtcNow.AddSeconds(HospitalHl7.OrlWaitSeconds), qid, oml.Specimen);
					}
					if (sent == null && DateTime.UtcNow >= pollAt)
					{
						pollAt = DateTime.UtcNow.AddSeconds(HospitalOrderDownload.PollSeconds);
						try
						{
							using var scope = _scopes.CreateScope();
							var (text, id, codes) = await HospitalInterfaceInbound.Hl7DownloadAsync(scope.ServiceProvider, l, stop);
							if (id > 0)
							{
								await stream.WriteAsync(HospitalMllp.Frame(text), stop);
								sent = (id, HospitalOrderDownload.MessageId(id), codes, DateTime.UtcNow.AddSeconds(HospitalHl7.OrlWaitSeconds), null, null);
							}
						}
						catch (Exception ex) when (ex is not OperationCanceledException and not IOException)
						{
							_log.LogError(ex, "Hospital MLLP: the orders waiting for the analyser on port {Port} could not be read.", l.Port);
						}
					}
					if (sent is { } w && DateTime.UtcNow >= w.Until)
					{
						sent = null;
						_log.LogWarning("Hospital MLLP: an order sent on port {Port} was not answered.", l.Port);
						using var scope = _scopes.CreateScope();
						if (w.Query != null) await HospitalInterfaceInbound.Hl7QueryOrderDoneAsync(scope.ServiceProvider, l, w.Query, w.Specimen!, null, stop);
						else await HospitalInterfaceInbound.Hl7DownloadDoneAsync(scope.ServiceProvider, l, w.Id, null, stop);
					}
					using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop);
					var now = DateTime.UtcNow;
					var until = heard + Idle - now;
					var next = sent is { } s0 ? s0.Until - now : asked.Count > 0 ? TimeSpan.Zero : pollAt - now;
					if (next < until) until = next;
					idle.CancelAfter(until < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : until);
					int n;
					try { n = await stream.ReadAsync(chunk, idle.Token); }
					catch (OperationCanceledException) when (!stop.IsCancellationRequested && DateTime.UtcNow - heard < Idle) { continue; }   // time to look, or to give up waiting
					if (n == 0) break;
					heard = DateTime.UtcNow;
					buffer.AddRange(chunk.AsSpan(0, n).ToArray());
					messages.Clear();
					if (!HospitalMllp.TryTake(buffer, messages)) { _log.LogWarning("Hospital MLLP: a frame over 1 MB on port {Port}; connection closed.", l.Port); break; }
					foreach (var m in messages)
					{
						if (sent is { } a && HospitalHl7.ParseOrl(m, a.Codes) is { } orl && orl.Control == a.Control)
						{
							sent = null;   // the answer to our order: not answered in turn
							using var scope = _scopes.CreateScope();
							if (a.Query != null) await HospitalInterfaceInbound.Hl7QueryOrderDoneAsync(scope.ServiceProvider, l, a.Query, a.Specimen!, orl, stop);
							else await HospitalInterfaceInbound.Hl7DownloadDoneAsync(scope.ServiceProvider, l, a.Id, orl, stop);
							continue;
						}
						if (HospitalHl7.ParseOrl(m, Array.Empty<string>()) != null)   // an answer to no order waiting (late, or another's): never answered, never filed
						{
							_log.LogWarning("Hospital MLLP: an order answer on port {Port} matched no order waiting; ignored.", l.Port);
							continue;
						}
						string ack;
						if (HospitalHl7.IsQbp(m))   // p124 B3: a query for a specimen's orders: answered, never filed as results
						{
							IReadOnlyList<HospitalHl7.HospitalQueryOml> more = Array.Empty<HospitalHl7.HospitalQueryOml>();
							try
							{
								using var scope = _scopes.CreateScope();
								// not twice: an order for this specimen and these tests on its way or waiting for its answer; and at
								// most MaxSpecimens orders waiting on one link, whatever the queries
								var held = sent;
								bool waiting(string specimen, IReadOnlyList<string> codes) =>
									(held is { } h && h.Specimen == specimen && HospitalHl7.SameCodes(h.Codes, codes)) || asked.Any(x => x.Oml.Specimen == specimen && HospitalHl7.SameCodes(x.Oml.Codes, codes));
								(ack, more) = await HospitalInterfaceInbound.Hl7QueryAsync(scope.ServiceProvider, l, m, waiting, HospitalAstmQuery.MaxSpecimens - asked.Count - (sent == null ? 0 : 1), stop);
							}
							catch (Exception ex) when (ex is not OperationCanceledException)
							{
								_log.LogError(ex, "Hospital MLLP: a query on port {Port} could not be answered.", l.Port);
								var (_, dv, ctl, tg, _) = HospitalHl7.ParseQbp(m);
								ack = HospitalHl7.Rsp(dv, ctl, tg, "AR", null, DateTime.UtcNow);
							}
							await stream.WriteAsync(HospitalMllp.Frame(ack), stop);
							foreach (var o in more) asked.Enqueue((o.Control[..o.Control.LastIndexOf('-')], o));
							continue;
						}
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
						await stream.WriteAsync(HospitalMllp.Frame(HospitalInterfaceRules.AddressTo(ack, m)), stop);   // p147: to its sender, in its version
					}
				}
			}
			catch (OperationCanceledException) { }
			catch (IOException) { }
			finally
			{
				// the link went with an order unanswered: one more try (the next link sends it again)
				if (sent is { } lost && !stop.IsCancellationRequested)
					try
					{
						using var scope = _scopes.CreateScope();
						if (lost.Query != null) await HospitalInterfaceInbound.Hl7QueryOrderDoneAsync(scope.ServiceProvider, l, lost.Query, lost.Specimen!, null, CancellationToken.None);
						else await HospitalInterfaceInbound.Hl7DownloadDoneAsync(scope.ServiceProvider, l, lost.Id, null, CancellationToken.None);
					}
					catch (Exception ex) { _log.LogError(ex, "Hospital MLLP: an unanswered order on port {Port} could not be counted.", l.Port); }
				// p124 B3: orders a query asked for that never went out: the analyser did not get them (it asks again)
				if (asked.Count > 0 && !stop.IsCancellationRequested)
					try
					{
						using var scope = _scopes.CreateScope();
						foreach (var (qid, oml) in asked) await HospitalInterfaceInbound.Hl7QueryOrderDoneAsync(scope.ServiceProvider, l, qid, oml.Specimen, null, CancellationToken.None);
					}
					catch (Exception ex) { _log.LogError(ex, "Hospital MLLP: the orders a query left on port {Port} could not be logged.", l.Port); }
			}
		}

		/// SQL-130: an ASTM session — each frame answered at once (ACK or NAK), each message filed after its EOT.
		/// SQL-172: a host query is answered on the same link once the analyser has let the line go (HospitalAstmSender:
		/// LIS01-A2's establishment, frames, retries and timers); on contention the analyser goes first and the answer
		/// waits 20 s; an answer is tried until it is taken, refused six times at a frame, or met with silence.
		private async Task ServeAstmAsync(HospitalMllpListenerOptions l, TcpClient client, CancellationToken stop)
		{
			var stream = client.GetStream();
			var rx = new HospitalAstmReceiver(); var chunk = new byte[8192]; var messages = new List<string>();
			var answers = new Queue<(string Text, string Print)>(); DateTime retryAt = DateTime.MinValue;
			int outbox = 0;   // p123 B2: the answer at the head of the queue is this order sent unasked (0: a query's answer)
			DateTime heard = DateTime.UtcNow, pollAt = DateTime.UtcNow;
			try
			{
				while (!stop.IsCancellationRequested)
				{
					// p123 B2: nothing to send, the line free: an order waiting for this analyser goes next
					if (answers.Count == 0 && !rx.InTransfer && DateTime.UtcNow >= pollAt)
					{
						pollAt = DateTime.UtcNow.AddSeconds(HospitalOrderDownload.PollSeconds);
						try
						{
							using var scope = _scopes.CreateScope();
							var (text, id) = await HospitalInterfaceInbound.AstmDownloadAsync(scope.ServiceProvider, l, stop);
							if (id > 0) { answers.Enqueue((text, "")); outbox = id; }
						}
						catch (Exception ex) when (ex is not OperationCanceledException)
						{
							_log.LogError(ex, "Hospital ASTM: the orders waiting for the analyser on port {Port} could not be read.", l.Port);
						}
						if (answers.Count > 0) continue;
					}
					// an answer waiting, the line free: send it now (or when its wait is over)
					if (answers.Count > 0 && !rx.InTransfer && DateTime.UtcNow >= retryAt)
					{
						var (text, print) = answers.Peek();
						var (outcome, leftover, wait) = await SendAstmAsync(stream, text, stop);
						heard = DateTime.UtcNow;
						if (outcome is HospitalAstmSender.State.Done or HospitalAstmSender.State.Failed)
						{
							answers.Dequeue(); retryAt = DateTime.MinValue;
							if (outbox > 0)
							{
								int sent = outbox; outbox = 0;
								if (outcome == HospitalAstmSender.State.Failed) _log.LogWarning("Hospital ASTM: an order sent unasked on port {Port} was not taken.", l.Port);
								using var scope = _scopes.CreateScope();
								await HospitalInterfaceInbound.AstmDownloadDoneAsync(scope.ServiceProvider, l, sent, outcome == HospitalAstmSender.State.Done, stop);
							}
							else if (outcome == HospitalAstmSender.State.Failed)
							{
								_log.LogWarning("Hospital ASTM: an answer to a query on port {Port} was not taken.", l.Port);
								using var scope = _scopes.CreateScope();
								await HospitalInterfaceInbound.AstmAnswerLostAsync(scope.ServiceProvider, l, print, "The analyser did not take the answer (no ACK)", stop);
							}
						}
						else retryAt = DateTime.UtcNow.AddSeconds(wait);
						if (leftover.Length > 0)   // the analyser's own ENQ (contention) and what followed: its turn
						{
							messages.Clear();
							var r0 = rx.Feed(leftover, messages);
							if (r0.Length > 0) await stream.WriteAsync(r0, stop);
							await FileAstmAsync(l, messages, answers, stop);
						}
						continue;
					}
					using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop);
					var now = DateTime.UtcNow;
					var until = answers.Count > 0 && !rx.InTransfer ? retryAt - now : heard + Idle - now;
					if (answers.Count == 0 && !rx.InTransfer && pollAt - now < until) until = pollAt - now;   // p123 B2: wake to look for orders
					idle.CancelAfter(until < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : until > Idle ? Idle : until);
					int n;
					try { n = await stream.ReadAsync(chunk, idle.Token); }
					catch (OperationCanceledException) when (!stop.IsCancellationRequested && DateTime.UtcNow - heard < Idle) { continue; }   // the wait is over: send, or look (silent for Idle: closed)
					if (n == 0) return;
					heard = DateTime.UtcNow;
					messages.Clear();
					var reply = rx.Feed(chunk.AsSpan(0, n), messages);
					if (reply.Length > 0) await stream.WriteAsync(reply, stop);
					if (rx.Overflowed) { _log.LogWarning("Hospital ASTM: a message over 1 MB on port {Port}; connection closed.", l.Port); return; }
					await FileAstmAsync(l, messages, answers, stop);
				}
			}
			catch (OperationCanceledException) { }
			catch (IOException) { }
		}

		/// SQL-130/172: each message the analyser finished: a host query gets an answer queued, results are filed.
		private async Task FileAstmAsync(HospitalMllpListenerOptions l, List<string> messages, Queue<(string Text, string Print)> answers, CancellationToken stop)
		{
					foreach (var m in messages)
					{
						if (HospitalAstmQuery.Looks(m))
						{
							try
							{
								using var scope = _scopes.CreateScope();
								answers.Enqueue(await HospitalInterfaceInbound.AstmQueryAsync(scope.ServiceProvider, l, m, stop));
							}
							catch (Exception ex) when (ex is not OperationCanceledException)
							{
								_log.LogError(ex, "Hospital ASTM: a query on port {Port} could not be answered.", l.Port);
								answers.Enqueue((HospitalAstmQuery.Answer(Array.Empty<HospitalAstmQueryOrder>(), HospitalNursingService.UtcToWard(DateTime.UtcNow)), ""));
							}
							continue;
						}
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

		/// SQL-172: one answer on the line, by HospitalAstmSender's rules: ENQ; ACK → the frames; NAK to the ENQ (the
		/// analyser is busy) → asked again after 10 s, at most six times; ENQ (contention) → the analyser's turn, the
		/// answer waits 20 s; silence for 15 s → EOT. Returns the outcome, the analyser's bytes not meant for the sender
		/// (from its ENQ on), and the seconds to wait before asking again.
		private static async Task<(HospitalAstmSender.State Outcome, byte[] Leftover, int Wait)> SendAstmAsync(NetworkStream stream, string text, CancellationToken stop)
		{
			var s = new HospitalAstmSender(text); var chunk = new byte[512];
			for (int ask = 0; ask < HospitalAstmSender.MaxTries; ask++)
			{
				await stream.WriteAsync(s.Start(), stop);
				while (s.Now is HospitalAstmSender.State.Asking or HospitalAstmSender.State.Sending)
				{
					using var t = CancellationTokenSource.CreateLinkedTokenSource(stop);
					t.CancelAfter(TimeSpan.FromSeconds(HospitalAstmSender.AnswerSeconds));
					int n;
					try { n = await stream.ReadAsync(chunk, t.Token); }
					catch (OperationCanceledException) when (!stop.IsCancellationRequested) { await stream.WriteAsync(s.TimedOut(), stop); return (s.Now, Array.Empty<byte>(), 0); }
					if (n == 0) return (HospitalAstmSender.State.Failed, Array.Empty<byte>(), 0);
					for (int k = 0; k < n; k++)
					{
						var reply = s.Take(chunk[k]);
						if (reply.Length > 0) await stream.WriteAsync(reply, stop);
						if (s.Now == HospitalAstmSender.State.Contention) return (s.Now, chunk.AsSpan(k, n - k).ToArray(), HospitalAstmSender.ContentionSeconds);
						if (s.Now is HospitalAstmSender.State.Done or HospitalAstmSender.State.Failed or HospitalAstmSender.State.Busy) break;
					}
				}
				if (s.Now != HospitalAstmSender.State.Busy) return (s.Now, Array.Empty<byte>(), 0);
				await Task.Delay(TimeSpan.FromSeconds(HospitalAstmSender.BusySeconds), stop);
			}
			return (HospitalAstmSender.State.Failed, Array.Empty<byte>(), 0);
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
