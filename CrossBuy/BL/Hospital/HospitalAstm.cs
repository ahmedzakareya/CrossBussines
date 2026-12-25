using System.Security.Cryptography;
using System.Text;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL SQL-130 — analysers that speak ASTM (owner 2026-12-22, phase 4 of the device linking: "connect the hospital
	// to every medical device"). Many haematology and chemistry analysers, and the middleware in front of them, do not
	// speak HL7 at all: they speak ASTM, two standards stacked on a serial line or a TCP stream.
	//
	//   E1381 / CLSI LIS01-A2, the link: the sender asks for the line (ENQ), the receiver says yes (ACK); then each frame
	//     <STX> frame-number text <ETB or ETX> checksum <CR><LF>, numbered 1..7, 0, 1..., checksum the sum of the bytes
	//     from the number through ETB/ETX, modulo 256, in two hex digits; each frame answered ACK (taken) or NAK (send
	//     it again); <EOT> ends the message. A frame holds at most 240 characters: a longer record goes on in ETB frames.
	//   E1394 / CLSI LIS2-A2, the records: H header (its own separators, the sender's name), P patient, O order (the
	//     specimen id: our accession number), R result (the test's code, value, units, range, flag, status), C comment,
	//     L the end.
	//
	// ASTM has no answer about the content: the link's ACK only says a frame arrived whole. So each order of a message is
	// turned into the HL7 result message (ORU^R01) the laboratory already reads, and filed through EXACTLY that path
	// (HospitalInterfaceInbound.LabAsync): the same accession check, the same code map, the same units rule, the same
	// duplicate rule — and the interface's message log records what each order was told, on the channel ASTM.
	// ==========================================================================================
	public sealed record HospitalAstmResult(string Code, string Value, string? Units, string? Range, string? Flag, string Status);
	public sealed record HospitalAstmOrder(string Specimen, IReadOnlyList<HospitalAstmResult> Results);
	public sealed record HospitalAstmMessage(string Device, string? ControlId, string Fingerprint, IReadOnlyList<HospitalAstmOrder> Orders);

	public static class HospitalAstm
	{
		public const byte Enq = 0x05, Ack = 0x06, Nak = 0x15, Eot = 0x04, Stx = 0x02, Etx = 0x03, Etb = 0x17, Cr = 0x0D, Lf = 0x0A;
		public const int MaxFrameText = 240;
		public const int MaxMessage = 1_000_000;
		public const string Facility = "ASTM";   // MSH-4 of the HL7 message an ASTM order becomes: where it came from

		/// The frame checksum: the bytes from the frame number through ETB/ETX, summed modulo 256, two upper-case hex digits.
		public static string Checksum(IEnumerable<byte> numberThroughEnd)
		{
			int sum = 0;
			foreach (var b in numberThroughEnd) sum = (sum + b) & 0xFF;
			return sum.ToString("X2");
		}

		/// The frames a sender writes for a message: one record per frame, a record over 240 characters going on in ETB
		/// frames, numbered from 1 (after 7 comes 0). What the simulator and the tests send; what a real analyser sends.
		public static List<byte[]> Frames(string message)
		{
			var frames = new List<byte[]>(); int fn = 1;
			foreach (var record in Records(message))
			{
				byte[] text = Encode(record + "\r");
				for (int at = 0; at < text.Length; at += MaxFrameText)
				{
					var part = text.AsSpan(at, Math.Min(MaxFrameText, text.Length - at)).ToArray();
					bool last = at + MaxFrameText >= text.Length;
					var body = new List<byte> { (byte)('0' + fn) };
					body.AddRange(part);
					body.Add(last ? Etx : Etb);
					var f = new List<byte> { Stx };
					f.AddRange(body);
					f.AddRange(Encoding.ASCII.GetBytes(Checksum(body)));
					f.Add(Cr); f.Add(Lf);
					frames.Add(f.ToArray());
					fn = (fn + 1) % 8;
				}
			}
			return frames;
		}

		/// The bytes of a text on the line: Latin-1, an analyser's own, when every character fits; else UTF-8 (a frame may
		/// then cut a character in two: the receiver joins the bytes before it reads them).
		public static byte[] Encode(string s) => s.All(c => c <= '\u00FF') ? Encoding.Latin1.GetBytes(s) : Encoding.UTF8.GetBytes(s);

		/// A message's bytes as text: UTF-8 when they are valid UTF-8 (plain ASCII is), else Latin-1.
		public static string Decode(byte[] b)
		{
			try { return new UTF8Encoding(false, true).GetString(b); }
			catch (DecoderFallbackException) { return Encoding.Latin1.GetString(b); }
		}

		/// A message as pasted: the text of its frames when it was copied with them (STX, number, ETB/ETX, checksum),
		/// else the text as it came without the link's control bytes.
		public static string Unframe(string? raw)
		{
			if (string.IsNullOrEmpty(raw)) return "";
			if (raw.IndexOf((char)Stx) < 0) return new string(raw.Where(c => c is not ((char)Enq or (char)Eot or (char)Ack or (char)Nak)).ToArray());
			var sb = new StringBuilder();
			int i = 0;
			while ((i = raw.IndexOf((char)Stx, i)) >= 0)
			{
				int s = i + 2;   // past STX and the frame number
				int e = raw.IndexOfAny(new[] { (char)Etx, (char)Etb }, Math.Min(s, raw.Length));
				if (e < 0) { if (s < raw.Length) sb.Append(raw, s, raw.Length - s); break; }
				sb.Append(raw, s, e - s);
				i = e + 1;
			}
			return sb.ToString();
		}

		/// An ASTM message rather than HL7: its first record is a header H followed by its field separator.
		public static bool Looks(string? raw)
		{
			var t = Unframe(raw).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
			return t.Length >= 5 && t[0] == 'H' && !char.IsLetterOrDigit(t[1]) && !char.IsWhiteSpace(t[1]);
		}

		static IEnumerable<string> Records(string text) =>
			text.Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimStart()).Where(s => s.Length > 0);

		/// Reads the records of one message: the sender, its control id and each order with its results.
		public static (HospitalAstmMessage? Message, string? Refusal) Parse(string? raw)
		{
			var text = Unframe(raw).Trim('\uFEFF', ' ', '\t', '\r', '\n');
			var records = Records(text).ToList();
			var h = records.FirstOrDefault();
			if (h == null || h.Length < 5 || h[0] != 'H' || char.IsLetterOrDigit(h[1])) return (null, "This is not an ASTM message (no header record)");
			char fs = h[1], rs = h[2], cs = h[3], es = h[4];
			string Un(string s) => s.IndexOf(es) < 0 ? s.Trim()
				: s.Replace($"{es}F{es}", fs.ToString()).Replace($"{es}S{es}", cs.ToString()).Replace($"{es}R{es}", rs.ToString()).Replace($"{es}E{es}", es.ToString()).Trim();
			string Comp(string field, int n) { var c = field.Split(rs)[0].Split(cs); return c.Length > n - 1 ? Un(c[n - 1]) : ""; }
			string FirstComp(string field) => field.Split(rs)[0].Split(cs).Select(Un).FirstOrDefault(x => x.Length > 0) ?? "";

			var hf = h.Split(fs);
			string control = hf.Length > 2 ? Un(hf[2]) : "";
			string device = hf.Length > 4 ? Comp(hf[4], 1) : "";
			var orders = new List<(string Specimen, List<HospitalAstmResult> Results)>();
			foreach (var r in records.Skip(1))
			{
				var f = r.Split(fs);
				string Fld(int n) => f.Length > n - 1 ? f[n - 1] : "";   // ASTM field n (n = 1 is the record type)
				string? Opt(int n) { var v = FirstComp(Fld(n)); return v.Length > 0 ? v : null; }
				switch (char.ToUpperInvariant(f[0].Length > 0 ? f[0][^1] : ' '))   // the type is the field's last character (a stray frame digit before it is not)
				{
					case 'O':
						string spec = FirstComp(Fld(3));
						if (spec.Length == 0) spec = FirstComp(Fld(4));
						orders.Add((spec, new List<HospitalAstmResult>()));
						break;
					case 'R':
						if (orders.Count == 0) orders.Add(("", new List<HospitalAstmResult>()));
						// R-3, the universal test id: the local code is its 4th component ("^^^GLU"); some analysers put it one
						// further ("^^^^WBC^1", a dilution after it), a few send the code alone
						var parts = Fld(3).Split(rs)[0].Split(cs).Select(Un).ToList();
						string code = parts.Skip(3).FirstOrDefault(x => x.Length > 0) ?? parts.FirstOrDefault(x => x.Length > 0) ?? "";
						orders[^1].Results.Add(new HospitalAstmResult(code, FirstComp(Fld(4)), Opt(5), Opt(6), Opt(7), Un(Fld(9)).ToUpperInvariant()));
						break;
				}
			}
			if (orders.Count == 0) return (null, "The message names no order (O record)");
			if (orders.Any(o => o.Specimen.Length == 0)) return (null, "An order names no specimen (O-3 or O-4)");
			if (orders.All(o => o.Results.Count == 0)) return (null, "The message holds no results (R records)");
			string print = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
			return (new HospitalAstmMessage(device.Length == 0 ? "ASTM" : device, control.Length == 0 ? null : control, print,
				orders.Where(o => o.Results.Count > 0).Select(o => new HospitalAstmOrder(o.Specimen, o.Results)).ToList()), null);
		}

		/// ASTM's result status as HL7's: final (F) and operator-verified (V) file as final, a correction (C) as a
		/// correction, none given as final (many analysers leave it empty); anything else — preliminary, pending, cannot be
		/// done, sent before — is kept as it came, and HL7's rule does not file it.
		public static string Status(string astm) => astm switch { "" or "F" or "V" => "F", "C" => "C", _ => astm };

		/// The control id of an order's HL7 message: the header's own when it gives one, else the message's fingerprint (so
		/// the same message sent again is the same id, and the laboratory's duplicate rule sees it); one per order.
		public static string ControlId(HospitalAstmMessage m, int order)
		{
			string id = m.ControlId is { Length: > 0 } c ? Clean(c.Length <= 40 ? c : c[..40]) : "ASTM-" + m.Fingerprint;
			return m.Orders.Count > 1 ? id + "-" + (order + 1) : id;
		}

		/// One order as the HL7 result message the laboratory reads (MSH-4 says it came as ASTM).
		public static string ToHl7(HospitalAstmMessage m, int order, DateTime nowUtc)
		{
			var o = m.Orders[order];
			var sb = new StringBuilder();
			sb.Append($"MSH|^~\\&|{Clean(m.Device)}|{Facility}|CROSSBUSINESS|HOSPITAL|{nowUtc:yyyyMMddHHmmss}||ORU^R01|{ControlId(m, order)}|P|2.5\r");
			sb.Append($"OBR|1|{Clean(o.Specimen)}||\r");
			int n = 0;
			foreach (var r in o.Results)
			{
				string type = decimal.TryParse(r.Value, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out _) ? "NM" : "ST";
				string code = Clean(r.Code);
				sb.Append($"OBX|{++n}|{type}|{code}^{code}||{Clean(r.Value)}|{Clean(r.Units ?? "")}|{Clean(r.Range ?? "")}|{Clean(r.Flag ?? "")}|||{Clean(Status(r.Status))}\r");
			}
			return sb.ToString();
		}

		static string Clean(string s) => new string(s.Where(c => c is not ('|' or '^' or '~' or '\\' or '&' or '\r' or '\n')).ToArray()).Trim();
	}

	/// One E1381 receiving session: the bytes that came in, the bytes to answer, and each message once its EOT arrives.
	/// A frame whose checksum fails, or whose number is not the next, is answered NAK (the sender sends it again); the
	/// frame before, sent again because our ACK was lost, is answered ACK and not taken twice.
	public sealed class HospitalAstmReceiver
	{
		private bool _transfer, _inFrame;
		private readonly List<byte> _frame = new();
		private readonly List<byte> _message = new();
		private int _expected = 1;

		/// SQL-172: true while the analyser holds the line (between its ENQ and its EOT): the host waits for it before it
		/// sends an answer of its own.
		public bool InTransfer => _transfer;

		/// True once a message grew past the limit: the session is then over (the connection is closed).
		public bool Overflowed { get; private set; }

		public byte[] Feed(ReadOnlySpan<byte> data, List<string> messages)
		{
			var reply = new List<byte>();
			foreach (var b in data)
			{
				if (Overflowed) break;
				if (!_transfer)
				{
					if (b == HospitalAstm.Enq) { reply.Add(HospitalAstm.Ack); Begin(); }
					continue;   // anything else between messages is line noise
				}
				if (_inFrame)
				{
					_frame.Add(b);
					if (b == HospitalAstm.Lf && _frame.Count >= 2 && _frame[^2] == HospitalAstm.Cr && _frame.Count >= 7 && IsEnd(_frame[^5]))
					{ reply.Add(Take()); _inFrame = false; }
					else if (_frame.Count > HospitalAstm.MaxFrameText + 16) { reply.Add(HospitalAstm.Nak); _inFrame = false; _frame.Clear(); }
					continue;
				}
				if (b == HospitalAstm.Stx) { _inFrame = true; _frame.Clear(); _frame.Add(b); }
				else if (b == HospitalAstm.Eot) { if (_message.Count > 0) messages.Add(HospitalAstm.Decode(_message.ToArray())); _transfer = false; _message.Clear(); }
				else if (b == HospitalAstm.Enq) { reply.Add(HospitalAstm.Ack); Begin(); }   // the sender started over
			}
			return reply.ToArray();
		}

		private void Begin() { _transfer = true; _inFrame = false; _frame.Clear(); _message.Clear(); _expected = 1; }
		private static bool IsEnd(byte b) => b == HospitalAstm.Etx || b == HospitalAstm.Etb;

		private byte Take()
		{
			// STX n text… ETB|ETX c1 c2 CR LF
			int end = _frame.Count - 5;
			var body = _frame.GetRange(1, end);   // the number through ETB/ETX
			string sent = Encoding.ASCII.GetString(_frame.GetRange(end + 1, 2).ToArray());
			if (!string.Equals(sent, HospitalAstm.Checksum(body), StringComparison.OrdinalIgnoreCase)) return HospitalAstm.Nak;
			int fn = _frame[1] - '0';
			if (fn == (_expected + 7) % 8) return HospitalAstm.Ack;   // the frame before, sent again: taken already
			if (fn != _expected) return HospitalAstm.Nak;
			_message.AddRange(_frame.GetRange(2, end - 2));   // the text: after the number, before ETB/ETX
			if (_message.Count > HospitalAstm.MaxMessage) { Overflowed = true; return HospitalAstm.Nak; }
			_expected = (_expected + 1) % 8;
			return HospitalAstm.Ack;
		}
	}
}
