using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL SQL-172 (p122) — an analyser asks for its orders: the ASTM host query. Most haematology and chemistry
	// analysers, and the middleware in front of them, scan a tube's barcode and ask the laboratory system which tests to
	// run on it (CLSI LIS2-A2 / ASTM E1394: a message H, Q, L); the system answers on the same link with H, then a P and
	// an O for each specimen it can order, then L. Without it the technician types every sample's tests by hand.
	//
	//   · the specimen id is our accession number (Q-3, the 2nd component, else the 1st; repeats split by the repeat
	//     separator); at most 50 specimens are answered in one query;
	//   · a specimen is ordered only when it is THIS company's lab order, collected or received in the laboratory (never
	//     ordered-not-collected, resulted or verified); an analyte with a result already is not asked for again;
	//   · the O record names the analyser's OWN codes, through the device code map in reverse (the map the results come
	//     back through): an analyte with no code for this analyser is not sent, and the log names it «not mapped»;
	//   · P carries the file number, sex and date of birth always (the analyser's reference ranges need them), the name
	//     only when the interface sends names (SQL-172, the default) and NEVER for a restricted file;
	//   · when nothing can be ordered — no such order, another company's, locked, not collected, nothing left to ask —
	//     the answer is H then L|1|I ("no information"), the same bytes whatever the reason: the analyser learns nothing
	//     about the hospital's records from a refusal. The reason goes to the interface's log only;
	//   · the log line keeps the specimen, the codes sent, the not-mapped and the outcome: never a name or a birth date.
	// ==========================================================================================
	public sealed record HospitalAstmQueryRequest(string Device, IReadOnlyList<string> Specimens, string Fingerprint);

	/// One specimen's answer: what the analyser is told (P and O) and what the log keeps.
	public sealed record HospitalAstmQueryOrder(string Specimen, string Mrn, string? Name, DateTime? Birth, string? Sex, string Priority,
		DateTime? CollectedAt, IReadOnlyList<string> DeviceCodes);

	public sealed record HospitalAstmQueryAnswer(IReadOnlyList<HospitalAstmQueryOrder> Orders, IReadOnlyList<string> Log);

	/// p122 B2: what one query told the analyser about one specimen, read back from the interface's log for the lab order:
	/// the codes sent, the analytes it has no code for, the reason when nothing was sent, and whether the answer was lost.
	public sealed record HospitalAstmAsk(DateTime At, string Interface, IReadOnlyList<string> Sent, IReadOnlyList<string> NotMapped, string? Reason, bool Lost, bool Unasked = false, IReadOnlyList<string>? Refused = null)   // p123 B2: Unasked, sent without a query; p124c: Refused, the tests the analyser refused (ORL)
	{
		/// p124c: every test sent was refused: the analyser did not accept the order.
		public bool NotAccepted => Refused is { Count: > 0 } && Sent.Count > 0 && Sent.All(s => Refused.Contains(s, StringComparer.OrdinalIgnoreCase));
	}

	public static class HospitalAstmQuery
	{
		public const int MaxSpecimens = 50;
		public const string Sender = "CROSSBUSINESS";
		/// The reasons the log gives when nothing was sent (the screen shows each in the reader's language).
		public const string NoOrder = "no such order", NotCollected = "not collected", Locked = "resulted or verified", NothingToAsk = "nothing to ask";
		/// p124 B3: an HL7 query for a specimen whose order is still waiting on the link for the analyser's answer (nothing
		/// sent twice), or one more than the link holds (at most MaxSpecimens orders waiting on one link).
		public const string AlreadySent = "already sent", Busy = "link busy";
		public static readonly IReadOnlyList<string> Reasons = new[] { NoOrder, NotCollected, Locked, NothingToAsk, AlreadySent, Busy };
		/// The log line of an answer the analyser never took (the listener writes it).
		public const string LostText = "The analyser did not take the answer (no ACK)";

		/// A host query: the header, then a Q record (a results message never carries one).
		public static bool Looks(string? raw)
		{
			if (!HospitalAstm.Looks(raw)) return false;
			return Records(HospitalAstm.Unframe(raw)).Skip(1).Any(r => Type(r) == 'Q');
		}

		/// The analyser's name (H-5, as its results name it) and the specimens it asks about. A request to cancel an
		/// earlier query (Q-13 = A) asks for nothing.
		public static (HospitalAstmQueryRequest? Request, string? Refusal) Parse(string? raw)
		{
			var text = HospitalAstm.Unframe(raw).Trim('\uFEFF', ' ', '\t', '\r', '\n');
			var records = Records(text).ToList();
			var h = records.FirstOrDefault();
			if (h == null || h.Length < 5 || h[0] != 'H' || char.IsLetterOrDigit(h[1])) return (null, "This is not an ASTM message (no header record)");
			char fs = h[1], rs = h[2], cs = h[3], es = h[4];
			string Un(string s) => s.IndexOf(es) < 0 ? s.Trim()
				: s.Replace($"{es}F{es}", fs.ToString()).Replace($"{es}S{es}", cs.ToString()).Replace($"{es}R{es}", rs.ToString()).Replace($"{es}E{es}", es.ToString()).Trim();
			var hf = h.Split(fs);
			string device = hf.Length > 4 ? Un(hf[4].Split(rs)[0].Split(cs)[0]) : "";
			var specimens = new List<string>();
			bool any = false;
			foreach (var r in records.Skip(1).Where(r => Type(r) == 'Q'))
			{
				any = true;
				var f = r.Split(fs);
				string Fld(int n) => f.Length > n - 1 ? f[n - 1] : "";   // ASTM field n (n = 1 is the record type), as HospitalAstm.Parse counts
				if (string.Equals(Un(Fld(13)), "A", StringComparison.OrdinalIgnoreCase)) continue;   // "abort the last request"
				foreach (var rep in Fld(3).Split(rs))
				{
					var c = rep.Split(cs).Select(Un).ToList();
					var id = c.Count > 1 && c[1].Length > 0 ? c[1] : c.FirstOrDefault() ?? "";
					if (id.Length > 0 && id != "ALL" && !specimens.Contains(id, StringComparer.Ordinal)) specimens.Add(id.Length <= 30 ? id : id[..30]);
				}
			}
			if (!any) return (null, "The message asks for nothing (no Q record)");
			string print = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
			return (new HospitalAstmQueryRequest(device.Length == 0 ? "ASTM" : (device.Length <= 60 ? device : device[..60]), specimens.Take(MaxSpecimens).ToList(), print), null);
		}

		/// The orders this company can give the analyser, from rows already read, and the log line of each specimen.
		/// Every row is kept only when it is this company's (a row a reader let through from another company never
		/// reaches the analyser); the specimens are answered in the order asked.
		public static HospitalAstmQueryAnswer Build(int companyId, HospitalAstmQueryRequest q, IEnumerable<HospitalLabOrder> orders,
			IEnumerable<HospitalPatient> patients, IEnumerable<int> restrictedPatientIds, IEnumerable<HospitalLabAnalyte> analytes,
			IEnumerable<HospitalLabResult> results, IEnumerable<HospitalDeviceCodeMap> maps, bool sendsName)
		{
			var byAcc = orders.Where(o => o.CompanyId == companyId).GroupBy(o => o.AccessionNo, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
			var people = patients.Where(p => p.CompanyId == companyId).GroupBy(p => p.ID).ToDictionary(g => g.Key, g => g.First());
			var restricted = restrictedPatientIds.ToHashSet();
			var bySvc = analytes.Where(a => a.CompanyId == companyId && a.IsActive).GroupBy(a => a.ServiceId).ToDictionary(g => g.Key, g => g.OrderBy(a => a.SortOrder).ThenBy(a => a.ID).ToList());
			var done = results.Where(r => r.CompanyId == companyId && (r.Value != null || !string.IsNullOrWhiteSpace(r.TextValue))).Select(r => (r.LabOrderId, r.AnalyteId)).ToHashSet();
			var code = maps.Where(m => m.CompanyId == companyId && string.Equals(m.Device, q.Device, StringComparison.OrdinalIgnoreCase))
				.GroupBy(m => m.AnalyteId).ToDictionary(g => g.Key, g => g.OrderBy(m => m.ID).First().DeviceCode);
			var answered = new List<HospitalAstmQueryOrder>(); var log = new List<string>();
			foreach (var s in q.Specimens)
			{
				if (!byAcc.TryGetValue(s, out var o) || !people.TryGetValue(o.PatientId, out var p)) { log.Add(s + ": no information (" + NoOrder + ")"); continue; }
				if (o.Status is not (HospitalLabStatus.Collected or HospitalLabStatus.Received)) { log.Add(s + ": no information (" + (o.Status == HospitalLabStatus.Ordered ? NotCollected : Locked) + ")"); continue; }
				var wanted = (bySvc.GetValueOrDefault(o.ServiceId) ?? new()).Where(a => !done.Contains((o.ID, a.ID))).ToList();
				var sent = wanted.Where(a => code.ContainsKey(a.ID)).Select(a => code[a.ID]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
				var missing = wanted.Where(a => !code.ContainsKey(a.ID)).Select(a => a.Code).ToList();
				string miss = missing.Count == 0 ? "" : "; not mapped: " + string.Join(", ", missing);
				if (sent.Count == 0) { log.Add(s + ": no information (" + NothingToAsk + miss + ")"); continue; }
				answered.Add(new HospitalAstmQueryOrder(s, p.Mrn, sendsName && !restricted.Contains(p.ID) ? (string.IsNullOrWhiteSpace(p.NameEn) ? p.Name : p.NameEn) : null,
					p.BirthDate, p.Sex, o.Priority == HospitalLabPriority.Routine ? "R" : "S",
					o.CollectedAt is DateTime c ? HospitalNursingService.UtcToWard(c) : null, sent));   // p122c: the order keeps UTC; the analyser reads the ward's clock, as H-14 does
				log.Add(s + ": sent " + string.Join(", ", sent) + miss);
			}
			return new HospitalAstmQueryAnswer(answered, log);
		}

		/// The log line of a query: what was asked and what each specimen got (codes and outcomes only; at most 500).
		public static string LogLine(HospitalAstmQueryRequest q, HospitalAstmQueryAnswer a)
		{
			var s = q.Specimens.Count == 0 ? "Asked for no specimen" : "Asked " + q.Specimens.Count + ": " + string.Join("; ", a.Log);
			return s.Length <= 500 ? s : s[..497] + "...";
		}

		/// p122 B2: one specimen's part of a log line (LogLine's own words), or null when the line does not name it.
		public static (IReadOnlyList<string> Sent, IReadOnlyList<string> NotMapped, string? Reason)? Segment(string? detail, string specimen)
		{
			if (string.IsNullOrEmpty(detail) || string.IsNullOrEmpty(specimen)) return null;
			var body = System.Text.RegularExpressions.Regex.Replace(detail, @"^(?:Asked \d+|Sent unasked): ", "");   // p123 B2: an order sent unasked
			foreach (var seg in System.Text.RegularExpressions.Regex.Split(body, @"; (?=[^;:\s]+: (?:sent |no information \())"))
			{
				if (!seg.StartsWith(specimen + ": ", StringComparison.Ordinal)) continue;
				var rest = seg[(specimen.Length + 2)..].TrimEnd('.');
				static List<string> Codes(string s) => s.Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
				const string nm = "; not mapped: ";
				if (rest.StartsWith("sent ", StringComparison.Ordinal))
				{
					var x = rest[5..]; int k = x.IndexOf(nm, StringComparison.Ordinal);
					return k < 0 ? (Codes(x), new List<string>(), null) : (Codes(x[..k]), Codes(x[(k + nm.Length)..]), null);
				}
				if (rest.StartsWith("no information (", StringComparison.Ordinal))
				{
					var x = rest["no information (".Length..].TrimEnd(')'); int k = x.IndexOf(nm, StringComparison.Ordinal);
					return k < 0 ? (new List<string>(), new List<string>(), x) : (new List<string>(), Codes(x[(k + nm.Length)..]), x[..k]);
				}
			}
			return null;
		}

		/// The answer the analyser is told: H, then P and O for each specimen ordered, then L. Nothing to order: H and
		/// L|1|I, the same whatever the reason.
		public static string Answer(IReadOnlyList<HospitalAstmQueryOrder> orders, DateTime nowWard)
		{
			var sb = new StringBuilder();
			sb.Append("H|\\^&|||" + Sender + "|||||||P|LIS2-A2|" + nowWard.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "\r");
			int n = 0;
			foreach (var o in orders)
			{
				n++;
				string sex = o.Sex == HospitalPatientSex.Male ? "M" : o.Sex == HospitalPatientSex.Female ? "F" : "U";
				string birth = o.Birth is DateTime b ? b.ToString("yyyyMMdd", CultureInfo.InvariantCulture) : "";
				// P-3 the file number, P-6 the name (one component: our names are not split), P-8 the birth date, P-9 the sex
				sb.Append($"P|{n}|{Clean(o.Mrn)}|||{Clean(o.Name ?? "")}||{birth}|{sex}\r");
				// O-3 the specimen, O-5 the tests (^^^code, repeated), O-6 priority, O-8 collected, O-12 action N (new), O-26 O (an order)
				string tests = string.Join("\\", o.DeviceCodes.Select(c => "^^^" + Clean(c)));
				string coll = o.CollectedAt is DateTime c0 ? c0.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) : "";
				sb.Append($"O|1|{Clean(o.Specimen)}||{tests}|{o.Priority}||{coll}||||N||||||||||||||O\r");
			}
			sb.Append(orders.Count == 0 ? "L|1|I\r" : "L|1|N\r");
			return sb.ToString();
		}

		static IEnumerable<string> Records(string text) =>
			text.Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimStart()).Where(s => s.Length > 0);
		static char Type(string record) { var f = record.Split('|')[0]; return f.Length > 0 ? char.ToUpperInvariant(f[^1]) : ' '; }
		/// No delimiter of ours (| \ ^ &), no line break, inside a value.
		static string Clean(string s) => new string(s.Where(c => c is not ('|' or '^' or '\\' or '&' or '\r' or '\n')).ToArray()).Trim();
	}

	/// The sending side of one E1381 / CLSI LIS01-A2 transfer: the host has the line for one message. A pure state
	/// machine: the listener writes what Start/Take/TimedOut return and feeds it every byte the analyser sends.
	///   · LIS01-A2 §8.2.4 establishment: ENQ; the analyser answers ACK (go), NAK (busy: try again after 10 s), or ENQ
	///     (contention: both wanted the line). §8.2.7.1: on contention the INSTRUMENT goes first; the computer system
	///     waits at least 20 s before it asks again;
	///   · §8.3.5 transfer: each frame waits for ACK (next) or NAK (the same frame again); after 6 tries at one frame the
	///     sender gives up with EOT (§8.3.5.3); an EOT in place of ACK asks the sender to stop soon, and counts as ACK;
	///   · §8.4.2 timers: 15 s for any answer; then EOT and the transfer is abandoned.
	public sealed class HospitalAstmSender
	{
		public const int AnswerSeconds = 15, BusySeconds = 10, ContentionSeconds = 20, MaxTries = 6;
		public enum State { Idle, Asking, Sending, Done, Busy, Contention, Failed }

		private readonly List<byte[]> _frames;
		private int _next, _tries;
		public State Now { get; private set; } = State.Idle;

		public HospitalAstmSender(string message) { _frames = HospitalAstm.Frames(message); }
		public int Frames => _frames.Count;

		/// Ask for the line.
		public byte[] Start() { Now = State.Asking; _next = 0; _tries = 0; return new[] { HospitalAstm.Enq }; }

		/// One byte from the analyser; the bytes to write back (none while waiting or once over).
		public byte[] Take(byte b)
		{
			switch (Now)
			{
				case State.Asking:
					if (b == HospitalAstm.Ack) { Now = State.Sending; _tries = 1; return _frames[0]; }
					if (b == HospitalAstm.Nak) { Now = State.Busy; return Array.Empty<byte>(); }
					if (b == HospitalAstm.Enq) { Now = State.Contention; return Array.Empty<byte>(); }   // the analyser goes first
					return Array.Empty<byte>();   // line noise: still waiting
				case State.Sending:
					if (b == HospitalAstm.Ack || b == HospitalAstm.Eot)
					{
						_next++; _tries = 1;
						if (_next < _frames.Count) return _frames[_next];
						Now = State.Done; return new[] { HospitalAstm.Eot };
					}
					if (b == HospitalAstm.Nak)
					{
						if (++_tries > MaxTries) { Now = State.Failed; return new[] { HospitalAstm.Eot }; }
						return _frames[_next];
					}
					return Array.Empty<byte>();
				default:
					return Array.Empty<byte>();
			}
		}

		/// No answer within 15 s: EOT (§8.4.2: the sender enters the termination phase), and the transfer is over.
		public byte[] TimedOut() { Now = State.Failed; return new[] { HospitalAstm.Eot }; }
	}
}
