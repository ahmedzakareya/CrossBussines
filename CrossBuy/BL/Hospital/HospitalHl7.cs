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
	public sealed record HospitalHl7Oru(string Device, string MessageId, string Type, string? Placer, string? Filler, IReadOnlyList<HospitalHl7Obx> Results);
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
			char fs = msh[3]; char cs = msh[4];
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
			string? placer = null, filler = null; var obx = new List<HospitalHl7Obx>();
			foreach (var s in segments.Skip(1))
			{
				var f = F(s);
				string Fld(int n) => f.Length > n ? f[n] : "";
				switch (f[0])
				{
					case "OBR": placer ??= Comp(Fld(2), 1); filler ??= Comp(Fld(3), 1); break;
					case "OBX": obx.Add(new HospitalHl7Obx(Comp(Fld(3), 1), Comp(Fld(3), 2), Fld(5).Trim(), Comp(Fld(6), 1) is { Length: > 0 } u ? u : null, Fld(11).Trim().ToUpperInvariant())); break;
				}
			}
			if (string.IsNullOrEmpty(placer) && string.IsNullOrEmpty(filler)) return (null, "The message names no order (OBR-2 or OBR-3)");
			if (obx.Count == 0) return (null, "The message holds no results (OBX)");
			return (new HospitalHl7Oru(device, control, type, string.IsNullOrEmpty(placer) ? null : placer, string.IsNullOrEmpty(filler) ? null : filler, obx), null);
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
		public static bool PatientDiffers(IReadOnlyList<string>? patientIds, string? orderMrn) =>
			patientIds is { Count: > 0 } && !string.IsNullOrEmpty(orderMrn) && !patientIds.Contains(orderMrn, StringComparer.OrdinalIgnoreCase);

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

		/// A result is filed only when final or a correction.
		public static bool Files(HospitalHl7Obx o) => o.Status is "F" or "C";

		/// The acknowledgement the sender expects: AA accepted, AE an error (with the reason), AR a message refused.
		public static string Ack(string? device, string? controlId, string code, string? text, DateTime nowUtc) =>
			"MSH|^~\\&|CROSSBUSINESS|HOSPITAL|" + (device ?? "") + "||" + nowUtc.ToString("yyyyMMddHHmmss") + "||ACK^R01|ACK" + nowUtc.ToString("yyyyMMddHHmmssfff") + "|P|2.5\r" +
			"MSA|" + code + "|" + (controlId ?? "") + (string.IsNullOrEmpty(text) ? "" : "|" + text.Replace("|", "/").Replace("\r", " ")) + "\r";
	}
}
