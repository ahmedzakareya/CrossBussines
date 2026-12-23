using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL SQL-132 — point-of-care devices that speak POCT1-A (CLSI POCT1-A2): bedside glucose meters, blood gas,
	// coagulation and urine readers, usually through a docking station. The device opens a TCP connection and sends XML
	// messages, each answered by an ACK.R01: HEL.R01 (hello, who it is), DST.R01 (its status), OBS.R01 (the tests it did,
	// each a SVC with its role — OBS for a patient, LQC/ELC/CAL for quality control), EOT.R01 (nothing more); the manager
	// then ends the conversation with END.R01.
	//
	// A bedside test has no laboratory order before it is done. Each patient test therefore becomes one: the laboratory
	// test whose analytes read every observation code, ordered on the patient's active stay (and charged to its bill, as
	// any order), collected at the bedside with the reason written, and its results filed through the laboratory's own
	// receive path — the same two-step verification as any analyser. A quality-control test is acknowledged and logged,
	// never filed on a patient.
	// ==========================================================================================
	public sealed record HospitalPoctObservation(string Code, string Value, string? Units, string? Range, string? Flag);
	public sealed record HospitalPoctTest(string Role, string? PatientId, string? Operator, DateTime? ObservedAt, IReadOnlyList<HospitalPoctObservation> Observations);
	public sealed record HospitalPoctMessage(string Type, string ControlId, string? Device, IReadOnlyList<HospitalPoctTest> Tests);

	public static class HospitalPoct
	{
		public const int MaxMessage = 1024 * 1024;
		public const string Hello = "HEL.R01", Observations = "OBS.R01", EndOfTopic = "EOT.R01", Ack = "ACK.R01", End = "END.R01";
		/// SVC.role_cd of a test done on a patient; every other role (LQC, ELC, CAL…) is quality control or calibration.
		public const string PatientRole = "OBS";
		const string Facility = "POCT";

		static readonly XmlReaderSettings Safe = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxMessage };

		/// True when the text is a POCT1-A message (an XML document with a POCT1 header), not HL7 or ASTM.
		public static bool Looks(string? raw) => raw != null && raw.TrimStart().StartsWith('<') && raw.Contains("<HDR", StringComparison.Ordinal);

		static string? V(XElement? e, string name)
		{
			var v = e?.Element(name)?.Attribute("V")?.Value?.Trim();
			return string.IsNullOrEmpty(v) ? null : v;
		}

		public static (HospitalPoctMessage? Message, string? Error) Parse(string? xml)
		{
			if (string.IsNullOrWhiteSpace(xml)) return (null, "This is not a POCT1-A message");
			XDocument doc;
			try { using var r = XmlReader.Create(new StringReader(xml), Safe); doc = XDocument.Load(r); }
			catch (XmlException) { return (null, "This is not a POCT1-A message (the XML cannot be read)"); }
			var root = doc.Root!;
			var hdr = root.Element("HDR");
			if (hdr == null) return (null, "This is not a POCT1-A message (no header)");
			string type = V(hdr, "HDR.message_type") ?? root.Name.LocalName;
			string control = V(hdr, "HDR.control_id") ?? "";
			string? device = V(root.Element("DEV"), "DEV.device_id");
			var tests = new List<HospitalPoctTest>();
			foreach (var svc in root.Elements("SVC"))
			{
				string role = (V(svc, "SVC.role_cd") ?? PatientRole).ToUpperInvariant();
				var pt = svc.Element("PT");
				DateTime? at = DateTimeOffset.TryParse(V(svc, "SVC.observation_dttm"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto) ? dto.UtcDateTime : null;
				var obs = svc.Descendants("OBS").Select(o => new { Id = V(o, "OBS.observation_id"), Val = o.Element("OBS.value") })
					.Where(o => o.Id != null && !string.IsNullOrWhiteSpace(o.Val?.Attribute("V")?.Value))
					.Select(o => new HospitalPoctObservation(o.Id!, o.Val!.Attribute("V")!.Value.Trim(), o.Val.Attribute("U")?.Value?.Trim(),
						V(o.Val.Parent, "OBS.normal_lo-hi_limit"), V(o.Val.Parent, "OBS.interpretation_cd")))
					.ToList();
				tests.Add(new HospitalPoctTest(role, V(pt, "PT.patient_id"), V(svc.Element("OPR"), "OPR.operator_id"), at, obs));
			}
			if (type == Observations && tests.All(t => t.Observations.Count == 0)) return (null, "The message holds no observations");
			return (new HospitalPoctMessage(type, control, device, tests), null);
		}

		/// The control id a test is filed under: the message's own (HDR.control_id), else a fingerprint of the message;
		/// "-n" when the message carries several tests.
		public static string ControlId(HospitalPoctMessage m, int test)
		{
			string id = m.ControlId;
			if (id.Length == 0)
			{
				var t = m.Tests[test];
				string text = $"{m.Device}|{t.PatientId}|{t.ObservedAt:O}|" + string.Join(";", t.Observations.Select(o => $"{o.Code}={o.Value}"));
				id = "POCT-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
			}
			return m.Tests.Count > 1 ? $"{id}-{test + 1}" : id;
		}

		/// The laboratory test that reads a bedside test: the active test whose analytes (or the device's code map) cover
		/// every observation code — one named for point of care first (its code holds POC), then the smallest. Null: none.
		public static int? PickService(IEnumerable<(int ServiceId, string Code, IReadOnlyCollection<string> Reads)> tests, IEnumerable<string> codes)
		{
			var want = codes.Select(c => c.Trim().ToUpperInvariant()).Distinct().ToList();
			if (want.Count == 0) return null;
			return tests.Where(t => want.All(w => t.Reads.Any(r => string.Equals(r.Trim(), w, StringComparison.OrdinalIgnoreCase))))
				.OrderByDescending(t => t.Code.Contains("POC", StringComparison.OrdinalIgnoreCase)).ThenBy(t => t.Reads.Count).ThenBy(t => t.ServiceId)
				.Select(t => (int?)t.ServiceId).FirstOrDefault();
		}

		/// One patient test as the HL7 result message the laboratory reads, on the order made for it.
		public static string ToHl7(HospitalPoctMessage m, int test, string device, string accession, DateTime nowUtc)
		{
			var t = m.Tests[test];
			var sb = new StringBuilder();
			sb.Append($"MSH|^~\\&|{Clean(device)}|{Facility}|CROSSBUSINESS|HOSPITAL|{nowUtc:yyyyMMddHHmmss}||ORU^R01|{Clean(ControlId(m, test))}|P|2.5\r");
			sb.Append($"OBR|1|{Clean(accession)}||\r");
			int n = 0;
			foreach (var o in t.Observations)
			{
				string type = decimal.TryParse(o.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out _) ? "NM" : "ST";
				string code = Clean(o.Code);
				sb.Append($"OBX|{++n}|{type}|{code}^{code}||{Clean(o.Value)}|{Clean(o.Units ?? "")}|{Clean(o.Range ?? "")}|{Clean(o.Flag ?? "")}|||F\r");
			}
			return sb.ToString();
		}

		static string Clean(string s) => new string(s.Where(c => c is not ('|' or '^' or '~' or '\\' or '&' or '\r' or '\n')).ToArray()).Trim();

		static XElement Header(string type, string control, DateTime nowUtc) => new("HDR",
			new XElement("HDR.message_type", new XAttribute("V", type)),
			new XElement("HDR.control_id", new XAttribute("V", control)),
			new XElement("HDR.version_id", new XAttribute("V", "POCT1")),
			new XElement("HDR.creation_dttm", new XAttribute("V", nowUtc.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "+00:00")));

		/// The manager's ACK.R01 for a message: AA (taken), AE (taken in part), AR (refused), with the message's control id.
		public static string AckFor(string? controlId, string code, string? note, string ownControl, DateTime nowUtc)
		{
			var ack = new XElement("ACK", new XElement("ACK.type_cd", new XAttribute("V", code)), new XElement("ACK.ack_control_id", new XAttribute("V", controlId ?? "")));
			if (!string.IsNullOrWhiteSpace(note)) ack.Add(new XElement("ACK.note_txt", new XAttribute("V", note.Length > 200 ? note[..200] : note)));
			return new XElement(Ack, Header(Ack, ownControl, nowUtc), ack).ToString(SaveOptions.DisableFormatting);
		}

		/// The manager's END.R01: the conversation is over, normally.
		public static string EndFor(string ownControl, DateTime nowUtc) =>
			new XElement(End, Header(End, ownControl, nowUtc), new XElement("TRM", new XElement("TRM.reason_cd", new XAttribute("V", "NRM")))).ToString(SaveOptions.DisableFormatting);

		/// The control id of a message that could not be read as a whole (for its refusal), if one can be found.
		public static string? RawControlId(string xml)
		{
			var m = System.Text.RegularExpressions.Regex.Match(xml, "<HDR\\.control_id\\s+V=\"([^\"]{1,60})\"");
			return m.Success ? m.Groups[1].Value : null;
		}
	}

	public sealed record HospitalPoctTarget(int PatientId, int AdmissionId, int ServiceId, string ServiceCode);

	/// Where a bedside test goes, the same for the listener and the message tester: the patient by file number, their
	/// active stay, the laboratory test that reads every code. A refusal is a resource key and its values.
	public static class HospitalPoctFiling
	{
		public const string NoPatient = "The test names no patient";
		public const string UnknownPatient = "No patient has the file number {0}";
		public const string NoStay = "The patient {0} has no active stay: a bedside test is ordered on the stay";
		public const string NoLabTest = "No laboratory test reads {0}: add it under Lab tests & analytes";
		public const string NoObservations = "The test holds no observations";
		public const string QualityControl = "Quality control ({0}): kept in the log, not filed on a patient";
		public const string NoPatientTest = "The message holds no patient test";

		public static async Task<(HospitalPoctTarget? Target, string? Key, object[] Args)> ResolveAsync(CrossDbContext db, int co, HospitalPoctTest t, string device, CancellationToken ct)
		{
			if (t.Observations.Count == 0) return (null, NoObservations, Array.Empty<object>());
			string mrn = (t.PatientId ?? "").Trim();
			if (mrn.Length == 0) return (null, NoPatient, Array.Empty<object>());
			var patient = await db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == co && p.Mrn == mrn).Select(p => (int?)p.ID).FirstOrDefaultAsync(ct);
			if (patient == null) return (null, UnknownPatient, new object[] { mrn });
			var adm = await db.HospitalAdmissions.AsNoTracking().Where(a => a.CompanyId == co && a.PatientId == patient && a.Status == HospitalAdmissionStatus.Active)
				.OrderByDescending(a => a.ID).Select(a => (int?)a.ID).FirstOrDefaultAsync(ct);
			if (adm == null) return (null, NoStay, new object[] { mrn });
			var labs = await db.HospitalServices.AsNoTracking().Where(s => s.CompanyId == co && s.IsActive && s.Category == HospitalServiceCategories.Lab)
				.Select(s => new { s.ID, s.Code }).ToListAsync(ct);
			var ids = labs.Select(x => x.ID).ToList();
			var analytes = await db.HospitalLabAnalytes.AsNoTracking().Where(a => a.CompanyId == co && a.IsActive && ids.Contains(a.ServiceId)).Select(a => new { a.ID, a.ServiceId, a.Code }).ToListAsync(ct);
			var maps = await db.Set<HospitalDeviceCodeMap>().AsNoTracking().Where(x => x.CompanyId == co && x.Device == device).Select(x => new { x.AnalyteId, x.DeviceCode }).ToListAsync(ct);
			var reads = labs.Select(s => (s.ID, s.Code, (IReadOnlyCollection<string>)analytes.Where(a => a.ServiceId == s.ID)
				.SelectMany(a => maps.Where(x => x.AnalyteId == a.ID).Select(x => x.DeviceCode).Append(a.Code)).ToList())).ToList();
			var svc = HospitalPoct.PickService(reads, t.Observations.Select(o => o.Code));
			if (svc == null) return (null, NoLabTest, new object[] { string.Join(", ", t.Observations.Select(o => o.Code)) });
			return (new HospitalPoctTarget(patient.Value, adm.Value, svc.Value, labs.First(x => x.ID == svc).Code), null, Array.Empty<object>());
		}
	}

	/// One POCT1-A conversation's bytes: each complete XML document as it closes. A document is the root element from its
	/// opening tag to its closing tag; an XML declaration or whitespace between documents is skipped.
	public sealed class HospitalPoctReceiver
	{
		private readonly Decoder _utf8 = new UTF8Encoding(false, false).GetDecoder();
		private readonly StringBuilder _text = new();

		/// True once a document grew past the limit: the conversation is then over (the connection is closed).
		public bool Overflowed { get; private set; }

		public void Feed(ReadOnlySpan<byte> data, List<string> documents)
		{
			if (Overflowed) return;
			var chars = new char[_utf8.GetCharCount(data, false)];
			int n = _utf8.GetChars(data, chars, false);
			_text.Append(chars, 0, n);
			while (Take(documents)) { }
			if (_text.Length > HospitalPoct.MaxMessage) Overflowed = true;
		}

		private bool Take(List<string> documents)
		{
			string s = _text.ToString();
			int at = 0;
			while (true)
			{
				at = s.IndexOf('<', at);
				if (at < 0) { _text.Clear(); return false; }   // only whitespace or noise so far
				if (at + 1 >= s.Length) { Keep(s, at); return false; }
				char c = s[at + 1];
				if (c == '?' || c == '!')   // a declaration or a comment before the root
				{
					int close = s.IndexOf('>', at);
					if (close < 0) { Keep(s, at); return false; }
					at = close + 1; continue;
				}
				break;
			}
			int nameEnd = at + 1;
			while (nameEnd < s.Length && !char.IsWhiteSpace(s[nameEnd]) && s[nameEnd] != '>' && s[nameEnd] != '/') nameEnd++;
			if (nameEnd >= s.Length) { Keep(s, at); return false; }
			string name = s[(at + 1)..nameEnd];
			string closing = "</" + name + ">";
			int end = s.IndexOf(closing, nameEnd, StringComparison.Ordinal);
			if (end < 0) { Keep(s, at); return false; }
			end += closing.Length;
			documents.Add(s[at..end]);
			_text.Clear().Append(s, end, s.Length - end);
			return true;
		}

		private void Keep(string s, int from) { if (from > 0) _text.Clear().Append(s, from, s.Length - from); }
	}
}
