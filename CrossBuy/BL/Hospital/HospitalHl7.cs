using CrossBuy.Models.Context.Hospital;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H198 — reading an HL7 v2 ORU^R01 (unsolicited observation result), the message laboratory analysers and
	// their middleware send. Only what the laboratory needs is read; the rest is kept in the raw message:
	//   MSH-3 sending application · MSH-9 message type · MSH-10 control id
	//   OBR-2 placer order number / OBR-3 filler order number — our accession number (LAB-000016)
	//   OBX-3 the observation (identifier ^ text ^ coding system), OBX-5 value, OBX-6 units, OBX-11 result status
	//     (F final, C corrected; P preliminary and anything else is not a result to file)
	// The encoding characters are the message's own (MSH-1 field separator, MSH-2 component separator); segments end
	// with a carriage return, a line feed being tolerated.
	// ==========================================================================================
	public sealed record HospitalHl7Obx(string Code, string Text, string Value, string? Units, string Status);
	public sealed record HospitalHl7Oru(string Device, string MessageId, string Type, string? Placer, string? Filler, IReadOnlyList<HospitalHl7Obx> Results, IReadOnlyList<string>? PatientIds = null);   // p124c: PID-3, every repetition
	/// p124 B1: one specimen of an OUL^R22, as the ORU^R01 the laboratory already reads (Index from 1, in message order).
	public sealed record HospitalOulSpecimen(int Index, string Accession, string Oru, IReadOnlyList<string>? PatientIds = null);
	/// p124 B1: a specimen the laboratory did not take whole, for the ACK^R22's ERR (accession and reason only).
	public sealed record HospitalOulError(int Index, string Accession, string Reason);

	public static class HospitalHl7
	{
		public static (HospitalHl7Oru? Message, string? Refusal) ParseOru(string? raw)
		{
			if (string.IsNullOrWhiteSpace(raw)) return (null, "The message is empty");
			raw = raw.Trim('\uFEFF', '\u000B', '\u001C', ' ', '\t', '\r', '\n');   // a BOM from a saved file, or MLLP's start/end bytes around a pasted message
			var segments = raw.Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimStart()).Where(s => s.Length > 0).ToList();
			var msh = segments.FirstOrDefault();
			if (msh == null || !msh.StartsWith("MSH") || msh.Length < 8) return (null, "This is not an HL7 message (no MSH segment)");
			char fs = msh[3]; char cs = msh[4]; char rs = msh.Length > 5 ? msh[5] : '~';
			char ec = msh.Length > 6 ? msh[6] : '\\', sc = msh.Length > 7 ? msh[7] : '&';
			string[] F(string seg) => seg.Split(fs);
			// MSH-1 is the separator itself, so MSH field n is at index n-1
			var m = F(msh);
			string Msh(int n) => m.Length > n - 1 ? m[n - 1] : "";
			string Comp(string field, int n) { var c = field.Split(cs); return c.Length > n - 1 ? c[n - 1].Trim() : ""; }
			string type = Comp(Msh(9), 1) + "^" + Comp(Msh(9), 2);
			if (!type.StartsWith("ORU^R01", StringComparison.OrdinalIgnoreCase)) return (null, "Only result messages (ORU^R01) are read");
			string device = Comp(Msh(3), 1), control = Msh(10).Trim();
			if (device.Length == 0) return (null, "The message names no sending device (MSH-3)");
			if (control.Length == 0) return (null, "The message has no control id (MSH-10)");
			string? placer = null, filler = null; var obx = new List<HospitalHl7Obx>(); var pids = new List<string>();
			foreach (var s in segments.Skip(1))
			{
				var f = F(s);
				string Fld(int n) => f.Length > n ? f[n] : "";
				switch (f[0])
				{
					case "PID": pids.AddRange(Fld(3).Split(rs).Select(x => Comp(x, 1)).Where(x => x.Length > 0)); break;   // p124c: checked against the order's patient
					case "OBR": placer ??= Comp(Fld(2), 1); filler ??= Comp(Fld(3), 1); break;
					case "OBX": obx.Add(new HospitalHl7Obx(Comp(Fld(3), 1), Comp(Fld(3), 2), Unescape(Fld(5), fs, cs, rs, ec, sc).Trim(), Comp(Fld(6), 1) is { Length: > 0 } u ? u : null, Fld(11).Trim().ToUpperInvariant())); break;
				}
			}
			if (string.IsNullOrEmpty(placer) && string.IsNullOrEmpty(filler)) return (null, "The message names no order (OBR-2 or OBR-3)");
			if (obx.Count == 0) return (null, "The message holds no results (OBX)");
			return (new HospitalHl7Oru(device, control, type, string.IsNullOrEmpty(placer) ? null : placer, string.IsNullOrEmpty(filler) ? null : filler, obx, pids), null);
		}

		/// p126 C2 (F2): a value as the sender meant it — HL7 v2 escape sequences (chapter 2.7) decoded with the message's
		/// own encoding characters: \F\ field, \S\ component, \T\ subcomponent, \R\ repetition, \E\ the escape itself.
		/// Any other sequence (\H\, \N\, \Xhh\, \.br\) is kept as it came; an escape with no end is kept too.
		public static string Unescape(string s, char fs, char cs, char rs, char ec, char sc)
		{
			if (s.IndexOf(ec) < 0) return s;
			var sb = new System.Text.StringBuilder(s.Length);
			for (int i = 0; i < s.Length; i++)
			{
				int end = s[i] == ec ? s.IndexOf(ec, i + 1) : -1;
				if (end == i + 2)
				{
					char? c = s[i + 1] switch { 'F' => fs, 'S' => cs, 'T' => sc, 'R' => rs, 'E' => ec, _ => null };
					if (c is char ch) { sb.Append(ch); i = end; continue; }
				}
				sb.Append(s[i]);
			}
			return sb.ToString();
		}

		// ==========================================================================================
		// p124 B1 — IHE LAW (Laboratory Analytical Workflow): an analyser that speaks HL7 v2.5.1 sends its results as
		// OUL^R22, specimen by specimen: MSH, [PID [PV1]], then for each specimen SPM (SPM-2 its id: our accession),
		// its own OBX (observations about the specimen, not results), [SAC], then one or more OBR [ORC] [TQ1] each
		// followed by its result OBX. Each specimen becomes the ORU^R01 the laboratory already reads (MSH-9 ORU^R01,
		// MSH-10 «control-n», OBR-2 the accession, its result OBX unchanged), so it is filed by the one path there is:
		// the same duplicate check, code maps, final-or-corrected rule and refusals. The answer is ACK^R22.
		// ==========================================================================================
		public static bool IsOul(string? raw)
		{
			var msh = (raw ?? "").Trim('\uFEFF', '\u000B', '\u001C', ' ', '\t', '\r', '\n').Replace("\r\n", "\r").Replace('\n', '\r').Split('\r').FirstOrDefault()?.TrimStart();
			if (msh == null || !msh.StartsWith("MSH") || msh.Length < 8) return false;
			var f = msh.Split(msh[3]); char cs = msh[4];
			if (f.Length < 9) return false;
			var c = f[8].Split(cs);
			return c.Length > 1 && c[0].Trim().Equals("OUL", StringComparison.OrdinalIgnoreCase) && c[1].Trim().Equals("R22", StringComparison.OrdinalIgnoreCase);
		}

		/// The specimens of an OUL^R22, each as an ORU^R01; or why the message cannot be read at all.
		public static (IReadOnlyList<HospitalOulSpecimen>? Specimens, string? Device, string? Control, string? Refusal) SplitOul(string? raw)
		{
			if (string.IsNullOrWhiteSpace(raw)) return (null, null, null, "The message is empty");
			raw = raw.Trim('\uFEFF', '\u000B', '\u001C', ' ', '\t', '\r', '\n');
			var segments = raw.Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimStart()).Where(s => s.Length > 0).ToList();
			var msh = segments.FirstOrDefault();
			if (msh == null || !msh.StartsWith("MSH") || msh.Length < 8) return (null, null, null, "This is not an HL7 message (no MSH segment)");
			char fs = msh[3], cs = msh[4], sc = msh.Length > 7 ? msh[7] : '&';
			var m = msh.Split(fs);
			string Msh(int n) => m.Length > n - 1 ? m[n - 1] : "";
			string Comp(string field, int n) { var c = field.Split(cs); return c.Length > n - 1 ? c[n - 1].Trim() : ""; }
			string device = Comp(Msh(3), 1), control = Msh(10).Trim();
			if (!IsOul(msh)) return (null, device, control, "Only result messages (OUL^R22) are read here");
			if (device.Length == 0) return (null, device, control, "The message names no sending device (MSH-3)");
			if (control.Length == 0) return (null, device, control, "The message has no control id (MSH-10)");
			var groups = new List<(string Spm, List<string> Obr, List<string> Obx)>();
			bool inOrder = false;
			char rs = msh.Length > 5 ? msh[5] : '~';
			var patientIds = new List<string>();
			foreach (var s in segments.Skip(1))
			{
				string id = s.Split(fs)[0];
				if (id == "PID" && groups.Count == 0)                             // PID-3, every repetition: checked against the order's patient, never filed
				{
					var pf = s.Split(fs);
					if (pf.Length > 3) patientIds.AddRange(pf[3].Split(rs).Select(x => Comp(x, 1)).Where(x => x.Length > 0));
					continue;
				}
				if (id == "SPM") { groups.Add((s, new List<string>(), new List<string>())); inOrder = false; continue; }
				if (groups.Count == 0) continue;                                   // PID, PV1: the patient is ours, found by the order
				if (id == "OBR") { groups[^1].Obr.Add(s); inOrder = true; continue; }
				if (id == "OBX" && inOrder) groups[^1].Obx.Add(s);                // an OBX right after SPM describes the specimen: not a result
			}
			if (groups.Count == 0) return (null, device, control, "The message names no specimen (SPM)");
			var list = new List<HospitalOulSpecimen>();
			for (int k = 0; k < groups.Count; k++)
			{
				var (spm, obr, obx) = groups[k];
				var sf = spm.Split(fs);
				string spm2 = sf.Length > 2 ? sf[2] : "";
				string First(string comp) => comp.Split(sc)[0].Trim();
				string acc = First(Comp(spm2, 1)) is { Length: > 0 } a ? a : First(Comp(spm2, 2));
				if (acc.Length == 0)
					foreach (var o in obr) { var of = o.Split(fs); acc = (of.Length > 2 ? Comp(of[2], 1) : "") is { Length: > 0 } p ? p : of.Length > 3 ? Comp(of[3], 1) : ""; if (acc.Length > 0) break; }
				var mm = (string[])m.Clone();
				mm[8] = "ORU" + cs + "R01";
				mm[9] = control + "-" + (k + 1);
				var oru = string.Join(fs, mm) + "\r" + "OBR" + fs + "1" + fs + acc + "\r" + string.Concat(obx.Select(x => x + "\r"));
				list.Add(new HospitalOulSpecimen(k + 1, acc, oru, patientIds));
			}
			return (list, device, control, null);
		}

		/// p140: an ORU^R01 that names more than one order (OBR) as one ORU^R01 per order, so each order's results are filed on
		/// that order and not all on the first: the header (MSH with MSH-10 «control-n», PID, PV1 ...) then that OBR and what
		/// follows it up to the next OBR (an ORC is left out: the laboratory reads none). Null for one order or none, no
		/// control id, or another message type: the message is filed whole, as before (and refused there when it must be).
		public static IReadOnlyList<HospitalOulSpecimen>? SplitOru(string? raw)
		{
			if (string.IsNullOrWhiteSpace(raw)) return null;
			var segments = raw.Trim('\uFEFF', '\u000B', '\u001C', ' ', '\t', '\r', '\n').Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimStart()).Where(s => s.Length > 0).ToList();
			var msh = segments.FirstOrDefault();
			if (msh == null || !msh.StartsWith("MSH") || msh.Length < 8) return null;
			char fs = msh[3], cs = msh[4];
			string Id(string s) => s.Split(fs)[0];
			if (segments.Count(s => Id(s) == "OBR") < 2) return null;
			var m = msh.Split(fs);
			if (m.Length < 10 || m[9].Trim().Length == 0 || !m[8].Trim().StartsWith("ORU" + cs + "R01", StringComparison.OrdinalIgnoreCase)) return null;
			string control = m[9].Trim();
			string Comp(string field, int n) { var c = field.Split(cs); return c.Length > n - 1 ? c[n - 1].Trim() : ""; }
			var header = new List<string>(); var groups = new List<List<string>>();
			foreach (var s in segments.Skip(1))
			{
				string id = Id(s);
				if (id == "OBR") { groups.Add(new List<string> { s }); continue; }
				if (id == "ORC") continue;
				if (groups.Count == 0) header.Add(s); else groups[^1].Add(s);
			}
			var list = new List<HospitalOulSpecimen>();
			for (int k = 0; k < groups.Count; k++)
			{
				var of = groups[k][0].Split(fs);
				string acc = (of.Length > 2 ? Comp(of[2], 1) : "") is { Length: > 0 } p ? p : of.Length > 3 ? Comp(of[3], 1) : "";
				var mm = (string[])m.Clone();
				mm[9] = control + "-" + (k + 1);
				var oru = string.Join(fs, mm) + "\r" + string.Concat(header.Select(x => x + "\r")) + string.Concat(groups[k].Select(x => x + "\r"));
				list.Add(new HospitalOulSpecimen(k + 1, acc, oru));
			}
			return list;
		}

		/// The ACK^R22 code: AA when every specimen was taken (or had been already), AR when none was, AE otherwise.
		public static string OulCode(IReadOnlyList<string> acks) =>
			acks.Count > 0 && acks.All(a => a == "AA") ? "AA" : acks.Count == 0 || acks.All(a => a == "AR") ? "AR" : "AE";

		/// HL7 table 0357: 204 unknown key (no such order), 207 application error (any other refusal).
		public static string ErrCode(string reason) => reason is NoOrder or PatientMismatch ? "204^Unknown key identifier^HL70357" : "207^Application internal error^HL70357";
		public const string NoOrder = "No order has this accession number";
		public const string PatientMismatch = "The patient does not match the order";

		/// A specimen whose message names a patient (PID-3) other than its order's: refused, nothing filed. A message
		/// naming no patient is judged by the accession alone, as an ORU^R01 is.
		/// p124c: formerMrns, the file numbers merged into the order's patient (HospitalPatientMerge): the same person.
		public static bool PatientDiffers(IReadOnlyList<string>? patientIds, string? orderMrn, IEnumerable<string>? formerMrns = null) =>
			patientIds is { Count: > 0 } && !string.IsNullOrEmpty(orderMrn) && !patientIds.Contains(orderMrn, StringComparer.OrdinalIgnoreCase)
			&& !(formerMrns ?? Array.Empty<string>()).Any(f => patientIds.Contains(f, StringComparer.OrdinalIgnoreCase));

		/// The ACK^R22: MSA, and one ERR per specimen not taken whole (where: SPM n field 2; the code; severity E; the
		/// accession and the reason in ERR-8). No patient data.
		public static string AckR22(string? device, string? controlId, string code, IReadOnlyList<HospitalOulError> errors, DateTime nowUtc)
		{
			static string Esc(string? s) => (s ?? "").Replace("\\", "\\E\\").Replace("|", "\\F\\").Replace("^", "\\S\\").Replace("&", "\\T\\").Replace("~", "\\R\\").Replace("\r", " ").Replace("\n", " ");
			var sb = new System.Text.StringBuilder();
			sb.Append("MSH|^~\\&|CROSSBUSINESS|HOSPITAL|" + Esc(device) + "||" + nowUtc.ToString("yyyyMMddHHmmss") + "||ACK^R22^ACK|ACK" + nowUtc.ToString("yyyyMMddHHmmssfff") + "|P|2.5.1\r");
			sb.Append("MSA|" + code + "|" + Esc(controlId) + "\r");
			foreach (var e in errors)
			{
				var text = e.Accession + ": " + e.Reason;
				sb.Append("ERR||SPM^" + e.Index + "^2|" + ErrCode(e.Reason) + "|E||||" + Esc(text.Length > 200 ? text[..200] : text) + "\r");
			}
			return sb.ToString();
		}

		// ==========================================================================================
		// p124 B2 — IHE LAW orders: an order waiting for an analyser that speaks HL7 goes out on its link as OML^O33
		// (MSH, PID, then the specimen: SPM, and per test ORC NW, TQ1 priority, OBR its code), built from the same
		// answer an ASTM analyser gets (HospitalAstmQuery.Build: this company's rows only, the named analyser's codes
		// only, the name only when the interface sends it and the file is not restricted). The analyser answers ORL^O34:
		// MSA AA taken; AE or AR, each test it refused named by an ERR (location OBR^n) or by its ORC (UA, DE, UX).
		// ==========================================================================================
		/// How long the link waits for the analyser's ORL^O34 (seconds); silence counts one try.
		public const int OrlWaitSeconds = 30;
		public const string NoOrl = "The analyser did not answer the order (no ORL)";

		public static string Oml(HospitalAstmQueryOrder o, string controlId, string? device, DateTime nowWard)
		{
			static string E(string? s) => (s ?? "").Replace("\\", "\\E\\").Replace("|", "\\F\\").Replace("^", "\\S\\").Replace("&", "\\T\\").Replace("~", "\\R\\").Replace("\r", " ").Replace("\n", " ").Trim();
			var inv = System.Globalization.CultureInfo.InvariantCulture;
			string sex = o.Sex == HospitalPatientSex.Male ? "M" : o.Sex == HospitalPatientSex.Female ? "F" : "U";
			string birth = o.Birth is DateTime b ? b.ToString("yyyyMMdd", inv) : "";
			string coll = o.CollectedAt is DateTime c ? c.ToString("yyyyMMddHHmmss", inv) : "";
			var sb = new System.Text.StringBuilder();
			sb.Append("MSH|^~\\&|CROSSBUSINESS|HOSPITAL|" + E(device) + "||" + nowWard.ToString("yyyyMMddHHmmss", inv) + "||OML^O33^OML_O33|" + E(controlId) + "|P|2.5.1\r");
			// PID-3 the file number, PID-5 the name (one component: our names are not split; empty when not sent), PID-7, PID-8
			sb.Append("PID|1||" + E(o.Mrn) + "^^^HOSPITAL^MR||" + E(o.Name) + "||" + birth + "|" + sex + "\r");
			// SPM-2 the specimen (our accession), SPM-17 collected
			sb.Append("SPM|1|" + E(o.Specimen) + new string('|', 15) + coll + "\r");
			int n = 0;
			foreach (var code in o.DeviceCodes)
			{
				n++;
				sb.Append("ORC|NW|" + E(o.Specimen) + "\r");
				sb.Append("TQ1|1||||||||" + o.Priority + "\r");          // TQ1-9 priority: S stat, R routine
				sb.Append("OBR|" + n + "|" + E(o.Specimen) + "||" + E(code) + "\r");
			}
			return sb.ToString();
		}

		/// The analyser's ORL^O34 to one OML^O33: its code (AA, AE, AR), the control id it answers, and the tests it
		/// refused, each with its reason. Null when the message is not an ORL^O34.
		public sealed record HospitalOrl(string Code, string Control, IReadOnlyList<(string Code, string Why)> Refused);

		public static HospitalOrl? ParseOrl(string? raw, IReadOnlyList<string> codesSent)
		{
			var segs = (raw ?? "").Trim('\uFEFF', '\u000B', '\u001C', ' ', '\t', '\r', '\n').Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimStart()).Where(s => s.Length > 0).ToList();
			var msh = segs.FirstOrDefault();
			if (msh == null || !msh.StartsWith("MSH") || msh.Length < 8) return null;
			char fs = msh[3], cs = msh[4];
			var m = msh.Split(fs);
			var type = (m.Length > 8 ? m[8] : "").Split(cs);
			if (type.Length < 2 || !type[0].Trim().Equals("ORL", StringComparison.OrdinalIgnoreCase) || !type[1].Trim().Equals("O34", StringComparison.OrdinalIgnoreCase)) return null;
			string F(string[] f, int n) => f.Length > n ? f[n] : "";
			string C(string field, int n) { var c = field.Split(cs); return c.Length > n - 1 ? c[n - 1].Trim() : ""; }
			var msa = segs.FirstOrDefault(s => s.StartsWith("MSA" + fs))?.Split(fs);
			if (msa == null) return null;
			string code = F(msa, 1).Trim().ToUpperInvariant(), control = F(msa, 2).Trim(), said = F(msa, 3).Trim();
			var refused = new List<(string Code, string Why)>();
			void Add(string c, string why) { if (c.Length > 0 && !refused.Any(r => string.Equals(r.Code, c, StringComparison.OrdinalIgnoreCase))) refused.Add((c, why.Length > 0 ? why : "refused")); }
			string pendingOrc = "";
			foreach (var s in segs.Skip(1))
			{
				var f = s.Split(fs);
				if (f[0] == "ERR")
				{
					string where = F(f, 2), why = F(f, 8).Trim() is { Length: > 0 } w ? w : C(F(f, 3), 2);
					if (C(where, 1) == "OBR" && int.TryParse(C(where, 2), out int k) && k >= 1 && k <= codesSent.Count) Add(codesSent[k - 1], why);
				}
				else if (f[0] == "ORC") pendingOrc = F(f, 1).Trim().ToUpperInvariant();
				else if (f[0] == "OBR" && pendingOrc is "UA" or "DE" or "UX")
				{
					string c = C(F(f, 4), 1);
					var sent = codesSent.FirstOrDefault(x => string.Equals(x, c, StringComparison.OrdinalIgnoreCase));
					if (sent != null) Add(sent, pendingOrc == "UA" ? "unable to accept" : pendingOrc == "DE" ? "data errors" : "change refused");
					pendingOrc = "";
				}
			}
			// refused as a whole and naming no test: every test it was sent
			if (code == "AR" && refused.Count == 0) foreach (var c in codesSent) Add(c, said);
			return new HospitalOrl(code is "AA" or "AE" or "AR" ? code : "AR", control, refused);
		}

		/// p124c: the tests a refusal line (OrlLine) names, for the specimen trail.
		public static IReadOnlyList<string> RefusedCodes(string? line)
		{
			const string head = "Refused by the analyser: ";
			if (line == null || !line.StartsWith(head, StringComparison.Ordinal)) return Array.Empty<string>();
			// each «CODE (reason)»: the code ends at the first " (" (a code never holds one, a reason may)
			return line[head.Length..].Split("; ").Select(x => { int p = x.IndexOf(" (", StringComparison.Ordinal); return (p > 0 ? x[..p] : x).Trim(); }).Where(x => x.Length > 0 && x != "...").ToList();
		}

		/// The log line of the analyser's answer: the tests refused and why (codes and reasons only; at most 500).
		public static string OrlLine(HospitalOrl a)
		{
			var s = a.Refused.Count == 0 ? Took : RefusedHead + string.Join("; ", a.Refused.Select(r => r.Code + " (" + r.Why + ")"));
			return s.Length <= 500 ? s : s[..497] + "...";
		}
		public const string Took = "The analyser took the order", RefusedHead = "Refused by the analyser: ";
		public const string AskedHead = "Specimens asked: {0}", UnaskedHead = "Sent without the analyser asking", SentTo = "{0}: sent {1}", AskedNone = "Asked for no specimen";

		// ==========================================================================================
		// p124b3a — the interface log keeps its lines in English, as written (the log is history: never rewritten). A
		// screen says them in its reader's language: an order's answer (taken, refused, no ORL, no ACK; led by the
		// specimen when a query sent it), a query's or an unasked order's line, each specimen's outcome through the
		// same «aq:» words the specimen trail uses. Codes, specimens and the analyser's own words stay as they are, each
		// isolated (FSI) so a Latin code keeps its order in an Arabic sentence. Any other line: HospitalDeviceVitalRules.Said.
		// ==========================================================================================
		public static IEnumerable<string> SayLog(string? detail, Func<string, string> t)
		{
			if (string.IsNullOrEmpty(detail)) return Array.Empty<string>();
			static string I(string s) => "\u2068" + s + "\u2069";
			string d = detail; string? spec = null;
			var lead = System.Text.RegularExpressions.Regex.Match(d, @"^([^;:\s]+): (?=The analyser |Refused by the analyser: )");
			if (lead.Success) { spec = lead.Groups[1].Value; d = d[lead.Length..]; }
			string? one = d is NoOrl or HospitalAstmQuery.LostText or Took ? t(d)
				: d.StartsWith(RefusedHead, StringComparison.Ordinal) ? t(RefusedHead[..^2]) + ": " + I(d[RefusedHead.Length..]) : null;
			if (one != null) return new[] { spec == null ? one : I(spec) + ": " + one };
			if (d == AskedNone) return new[] { t(AskedNone) };
			var head = System.Text.RegularExpressions.Regex.Match(d, @"^(?:Asked (\d+)|Sent unasked): ");
			if (!head.Success) return HospitalDeviceVitalRules.Said(detail, t);
			string h = head.Groups[1].Success ? string.Format(t(AskedHead), I(head.Groups[1].Value)) : t(UnaskedHead);
			const string nm = "; not mapped: ";
			var parts = new List<string>();
			foreach (var seg in System.Text.RegularExpressions.Regex.Split(d[head.Length..], @"; (?=[^;:\s]+: (?:sent |no information \())"))
			{
				int c = seg.IndexOf(": ", StringComparison.Ordinal);
				string sp = c > 0 ? seg[..c] : "", rest = c > 0 ? seg[(c + 2)..] : seg;
				int k = rest.IndexOf(nm, StringComparison.Ordinal);
				string miss = k < 0 ? "" : "; " + t("No code on the analyser") + ": " + I(rest[(k + nm.Length)..].TrimEnd(')'));
				if (k >= 0) rest = rest[..k] + (rest.EndsWith(")", StringComparison.Ordinal) ? ")" : "");
				if (c > 0 && rest.StartsWith("sent ", StringComparison.Ordinal)) parts.Add(string.Format(t(SentTo), I(sp), I(rest[5..])) + miss);
				else if (c > 0 && rest.StartsWith("no information (", StringComparison.Ordinal) && rest.EndsWith(")", StringComparison.Ordinal))
					parts.Add(I(sp) + ": " + t("aq:" + rest["no information (".Length..^1]) + miss);
				else parts.Add(I(seg));   // a line cut at 500 characters: its last piece as written
			}
			return new[] { h + ": " + string.Join("; ", parts) };
		}

		// ==========================================================================================
		// p124 B3 — IHE LAW LAB-27: an analyser that speaks HL7 scans a tube and asks for its orders, QBP^Q11 (MSH-9
		// QBP^Q11^QBP_Q11, or QBP^WOS^QBP_Q11 as LAW writes it): QPD-1 the query name (WOS, Work Order Step), QPD-2 the
		// query tag, QPD-3 the specimen id(s): our accession. The answer, at once on the same link, is RSP^K11: MSA, QAK
		// (the tag; OK, NF no information, AE a query it cannot read, AR refused) and the QPD echoed; then each order goes
		// out as OML^O33 (B2's message), one after another, each waiting for its ORL^O34. What the analyser is told comes
		// from HospitalAstmQuery.Build, the one decision there is: this company's rows only, collected or received only,
		// the analyser's own codes only, the name only when sent and never for a restricted file. NF is the same bytes
		// whatever the reason; the reason goes to the interface's log only.
		// ==========================================================================================
		/// One query: who asks (MSH-3, empty when it names none), their control id, the tag and query name, the QPD's
		/// fields as sent (for the echo) and the specimens asked.
		public sealed record HospitalQbp(string Device, string Control, string Tag, string QueryName, IReadOnlyList<IReadOnlyList<IReadOnlyList<string>>> Qpd, HospitalAstmQueryRequest Request);

		/// One order a query will send: its control id (the query's «Q-» id and its number), the specimen, the OML^O33 and
		/// the codes it names, in order (an ORL^O34 names a refused test by its OBR).
		public sealed record HospitalQueryOml(string Control, string Specimen, string Text, IReadOnlyList<string> Codes);

		public static bool IsQbp(string? raw)
		{
			var msh = (raw ?? "").Trim('\uFEFF', '\u000B', '\u001C', ' ', '\t', '\r', '\n').Replace("\r\n", "\r").Replace('\n', '\r').Split('\r').FirstOrDefault()?.TrimStart();
			if (msh == null || !msh.StartsWith("MSH") || msh.Length < 8) return false;
			var f = msh.Split(msh[3]);
			if (f.Length < 9) return false;
			var c = f[8].Split(msh[4]);
			return c[0].Trim().Equals("QBP", StringComparison.OrdinalIgnoreCase);
		}

		/// The query, or why it cannot be read (with what of it could: device, control, tag, for the answer).
		public static (HospitalQbp? Query, string Device, string Control, string Tag, string? Refusal) ParseQbp(string? raw)
		{
			var segs = (raw ?? "").Trim('\uFEFF', '\u000B', '\u001C', ' ', '\t', '\r', '\n').Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimStart()).Where(s => s.Length > 0).ToList();
			var msh = segs.FirstOrDefault();
			if (msh == null || !msh.StartsWith("MSH") || msh.Length < 8) return (null, "", "", "", "This is not an HL7 message (no MSH segment)");
			char fs = msh[3], cs = msh[4], rs = msh.Length > 5 ? msh[5] : '~', sc = msh.Length > 7 ? msh[7] : '&';
			var m = msh.Split(fs);
			string Msh(int n) => m.Length > n - 1 ? m[n - 1] : "";
			string Comp(string field, int n) { var c = field.Split(cs); return c.Length > n - 1 ? c[n - 1].Trim() : ""; }
			string device = Comp(Msh(3), 1), control = Msh(10).Trim();
			device = device.Length <= 60 ? device : device[..60];
			control = control.Length <= 60 ? control : control[..60];
			var t = Msh(9).Split(cs).Select(x => x.Trim()).ToArray();
			bool lab27 = t.Length > 1 && t[0].Equals("QBP", StringComparison.OrdinalIgnoreCase) && (t[1].Equals("Q11", StringComparison.OrdinalIgnoreCase) || t[1].Equals("WOS", StringComparison.OrdinalIgnoreCase));
			var qpd = segs.FirstOrDefault(s => s.StartsWith("QPD" + fs))?.Split(fs);
			string Q(int n) => qpd != null && qpd.Length > n ? qpd[n] : "";
			string tag = Q(2).Trim(); tag = tag.Length <= 32 ? tag : tag[..32];
			if (!lab27) return (null, device, control, tag, "Only a query for a specimen's orders (QBP^Q11) is answered here");
			if (control.Length == 0) return (null, device, control, tag, "The message has no control id (MSH-10)");
			if (qpd == null) return (null, device, control, tag, "The query has no QPD segment");
			string name = Comp(Q(1), 1);
			if (name.Length > 0 && !name.Equals("WOS", StringComparison.OrdinalIgnoreCase)) return (null, device, control, tag, "Only the Work Order Step query (WOS) is answered here");
			if (tag.Length == 0) return (null, device, control, tag, "The query has no tag (QPD-2)");
			var specimens = new List<string>();
			foreach (var rep in Q(3).Split(rs))
			{
				// SPM-2's EIP: placer ^ filler, each id & namespace; the placer's id, else the filler's
				string First(string comp) => comp.Split(sc)[0].Trim();
				string id = First(Comp(rep, 1)) is { Length: > 0 } a ? a : First(Comp(rep, 2));
				if (id.Length > 30) id = id[..30];
				if (id.Length > 0 && !specimens.Contains(id, StringComparer.Ordinal)) specimens.Add(id);
			}
			if (specimens.Count == 0) return (null, device, control, tag, "The query names no specimen (QPD-3)");
			var fields = qpd.Skip(1).Select(f => (IReadOnlyList<IReadOnlyList<string>>)f.Split(rs).Select(r => (IReadOnlyList<string>)r.Split(cs).ToList()).ToList()).ToList();
			string print = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\r", segs))))[..16];
			return (new HospitalQbp(device, control, tag, name.Length == 0 ? "WOS" : name.ToUpperInvariant(), fields,
				new HospitalAstmQueryRequest(device, specimens.Take(HospitalAstmQuery.MaxSpecimens).ToList(), print)), device, control, tag, null);
		}

		/// The RSP^K11: MSA (AA, or AR when the query is refused or cannot be read), QAK (the tag; OK, NF, AE, AR; the
		/// query name), and the QPD echoed in our delimiters. Built from the query alone: nothing in it says why NF.
		public static string Rsp(string? device, string? control, string? tag, string qak, HospitalQbp? q, DateTime nowUtc)
		{
			static string E(string? s) => (s ?? "").Replace("\\", "\\E\\").Replace("|", "\\F\\").Replace("^", "\\S\\").Replace("&", "\\T\\").Replace("~", "\\R\\").Replace("\r", " ").Replace("\n", " ").Trim();
			var inv = System.Globalization.CultureInfo.InvariantCulture;
			string msa = qak is "OK" or "NF" ? "AA" : "AR";
			var sb = new System.Text.StringBuilder();
			sb.Append("MSH|^~\\&|CROSSBUSINESS|HOSPITAL|" + E(device) + "||" + nowUtc.ToString("yyyyMMddHHmmss", inv) + "||RSP^K11^RSP_K11|R-" + E(control) + "|P|2.5.1\r");
			sb.Append("MSA|" + msa + "|" + E(control) + "\r");
			sb.Append("QAK|" + E(tag) + "|" + qak + "|" + (q == null ? "" : E(q.QueryName) + "^Work Order Step^IHE_LABTF") + "\r");
			if (q != null)
				sb.Append("QPD|" + string.Join("|", q.Qpd.Select(f => string.Join("~", f.Select(r => string.Join("^", r.Select(c => E(c))))))) + "\r");
			return sb.ToString();
		}

		/// What one query does on the link: the orders to send (none for a specimen whose order is still waiting on the
		/// link for its answer: «already sent»; none past the room the link has: «link busy»), each specimen's log
		/// segment, and the QAK: OK when an order goes out or is already out, NF otherwise.
		public static (IReadOnlyList<HospitalQueryOml> Orders, IReadOnlyList<string> Log, string Qak) QueryPlan(HospitalQbp q, HospitalAstmQueryAnswer a,
			string queryId, string? device, DateTime nowWard, Func<string, IReadOnlyList<string>, bool> waiting, int room)
		{
			var log = a.Log.ToList(); var orders = new List<HospitalQueryOml>(); bool already = false;
			foreach (var o in a.Orders)
			{
				int k = log.FindIndex(x => x.StartsWith(o.Specimen + ": sent ", StringComparison.Ordinal));
				string miss = k < 0 ? "" : log[k].IndexOf("; not mapped: ", StringComparison.Ordinal) is int p and >= 0 ? log[k][p..] : "";
				string? why = waiting(o.Specimen, o.DeviceCodes) ? HospitalAstmQuery.AlreadySent : orders.Count >= Math.Max(0, room) ? HospitalAstmQuery.Busy : null;
				if (why != null)
				{
					already |= why == HospitalAstmQuery.AlreadySent;
					if (k >= 0) log[k] = o.Specimen + ": no information (" + why + miss + ")";
					continue;
				}
				string control = queryId + "-" + (orders.Count + 1);
				orders.Add(new HospitalQueryOml(control, o.Specimen, Oml(o, control, device, nowWard), o.DeviceCodes));
			}
			return (orders, log, orders.Count > 0 || already ? "OK" : "NF");
		}

		/// Two sends of one specimen name the same tests (in any order).
		public static bool SameCodes(IReadOnlyList<string> a, IReadOnlyList<string> b) =>
			a.Count == b.Count && a.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).SequenceEqual(b.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

		/// A result is filed only when final or a correction.
		public static bool Files(HospitalHl7Obx o) => o.Status is "F" or "C";

		/// p141: a cardiology or nerve device's reading is filed when final (F), a correction (C), or when the device sends no
		/// status at all (many carts leave OBX-11 empty); a preliminary or any other status (P, R, I, X, D, W ...) is not.
		public static bool FilesReading(HospitalHl7Obx o) => o.Status is "" or "F" or "C";

		/// The acknowledgement the sender expects: AA accepted, AE an error (with the reason), AR a message refused.
		public static string Ack(string? device, string? controlId, string code, string? text, DateTime nowUtc) =>
			"MSH|^~\\&|CROSSBUSINESS|HOSPITAL|" + (device ?? "") + "||" + nowUtc.ToString("yyyyMMddHHmmss") + "||ACK^R01|ACK" + nowUtc.ToString("yyyyMMddHHmmssfff") + "|P|2.5\r" +
			"MSA|" + code + "|" + (controlId ?? "") + (string.IsNullOrEmpty(text) ? "" : "|" + text.Replace("|", "/").Replace("\r", " ")) + "\r";
	}
}
