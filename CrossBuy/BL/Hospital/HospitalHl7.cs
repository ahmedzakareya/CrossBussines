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
					case "OBX": obx.Add(new HospitalHl7Obx(Comp(Fld(3), 1), Comp(Fld(3), 2), Fld(5).Trim(), Comp(Fld(6), 1) is { Length: > 0 } u ? u : null, Fld(11).Trim().ToUpperInvariant())); break;
				}
			}
			if (string.IsNullOrEmpty(placer) && string.IsNullOrEmpty(filler)) return (null, "The message names no order (OBR-2 or OBR-3)");
			if (obx.Count == 0) return (null, "The message holds no results (OBX)");
			return (new HospitalHl7Oru(device, control, type, string.IsNullOrEmpty(placer) ? null : placer, string.IsNullOrEmpty(filler) ? null : filler, obx, pids), null);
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
			var s = a.Refused.Count == 0 ? "The analyser took the order" : "Refused by the analyser: " + string.Join("; ", a.Refused.Select(r => r.Code + " (" + r.Why + ")"));
			return s.Length <= 500 ? s : s[..497] + "...";
		}

		/// A result is filed only when final or a correction.
		public static bool Files(HospitalHl7Obx o) => o.Status is "F" or "C";

		/// The acknowledgement the sender expects: AA accepted, AE an error (with the reason), AR a message refused.
		public static string Ack(string? device, string? controlId, string code, string? text, DateTime nowUtc) =>
			"MSH|^~\\&|CROSSBUSINESS|HOSPITAL|" + (device ?? "") + "||" + nowUtc.ToString("yyyyMMddHHmmss") + "||ACK^R01|ACK" + nowUtc.ToString("yyyyMMddHHmmssfff") + "|P|2.5\r" +
			"MSA|" + code + "|" + (controlId ?? "") + (string.IsNullOrEmpty(text) ? "" : "|" + text.Replace("|", "/").Replace("\r", " ")) + "\r";
	}
}
