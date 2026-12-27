using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL SQL-117 — NERVE FUNCTION TEST (Sudoscan; owner 2026-12-20). A doctor requests it with the indication; the
	// device measures the electrochemical skin conductance (ESC, µS) of both hands and both feet; the doctor signs:
	//   · the four readings come from the device (HL7 ORU^R01 on an interface of kind NerveResults, HTTPS or MLLP — the
	//     study number in OBR-2/OBR-3) or are typed from its printout; the doctor confirms or corrects them;
	//   · the MEANS, the left–right ASYMMETRY and the GRADE are the system's, never typed. The grade follows the
	//     manufacturer's published cut-offs: feet ≥ 70 µS no dysfunction, 50–69.9 moderate, < 50 severe; hands ≥ 60 none,
	//     40–59.9 moderate, < 40 severe. The study's grade is the worse of the two, kept with the signed report;
	//   · the device's cardiac autonomic neuropathy risk score (0–100) is kept when the model reports it.
	// Reading the list is `clinical-read`; requesting, signing and a device's message are `consult`.
	// ==========================================================================================
	public sealed class HospitalNerveRequestInput { public int PatientId { get; set; } public string? Indication { get; set; } }

	public sealed class HospitalNerveReportInput
	{
		public decimal? HandLeft { get; set; }
		public decimal? HandRight { get; set; }
		public decimal? FootLeft { get; set; }
		public decimal? FootRight { get; set; }
		public int? CanRisk { get; set; }
		public string? Interpretation { get; set; }
	}

	public sealed record HospitalNerveRow(HospitalNerveStudy Study, string Patient, string PatientEn, string Mrn, string? PatientPhoto, HospitalFace? Reader, HospitalFace? Requester, HospitalNerveStudy? Previous);

	public sealed record HospitalNerveImport(string Ack, string? Detail, int? StudyId);

	public static class HospitalNerveRules
	{
		public const decimal FeetNormalFrom = 70m, FeetSevereBelow = 50m, HandsNormalFrom = 60m, HandsSevereBelow = 40m, MaxEsc = 150m;
		public const int PageSize = 20;

		public static decimal? Mean(decimal? l, decimal? r) => l is decimal a && r is decimal b ? Math.Round((a + b) / 2m, 1, MidpointRounding.AwayFromZero) : null;

		/// |L − R| as a percentage of the higher side, whole percent.
		public static int? Asymmetry(decimal? l, decimal? r)
		{
			if (l is not decimal a || r is not decimal b) return null;
			var hi = Math.Max(a, b);
			return hi <= 0 ? 0 : (int)Math.Round(Math.Abs(a - b) / hi * 100m, 0, MidpointRounding.AwayFromZero);
		}

		public static string? Grade(decimal? mean, decimal normalFrom, decimal severeBelow) =>
			mean is not decimal m ? null : m >= normalFrom ? HospitalNerveGrade.Normal : m < severeBelow ? HospitalNerveGrade.Severe : HospitalNerveGrade.Moderate;

		public static string? FeetGrade(HospitalNerveStudy s) => Grade(Mean(s.FootLeft, s.FootRight), FeetNormalFrom, FeetSevereBelow);
		public static string? HandsGrade(HospitalNerveStudy s) => Grade(Mean(s.HandLeft, s.HandRight), HandsNormalFrom, HandsSevereBelow);

		/// The worse of two grades (null when neither is known).
		public static string? Worst(string? a, string? b)
		{
			int R(string? g) => g == HospitalNerveGrade.Severe ? 3 : g == HospitalNerveGrade.Moderate ? 2 : g == HospitalNerveGrade.Normal ? 1 : 0;
			var w = R(a) >= R(b) ? a : b;
			return R(w) == 0 ? null : w;
		}

		public static HospitalConsultRefusal? RequestRefusal(HospitalNerveRequestInput i)
		{
			if (i.PatientId <= 0) return new("Choose the patient", "PatientId");
			if (string.IsNullOrWhiteSpace(i.Indication)) return new("Write the indication", "Indication");
			return i.Indication.Trim().Length > 500 ? new("The text is too long", "Indication") : null;
		}

		private static bool Esc(decimal? v) => v is decimal d && d >= 0 && d <= MaxEsc;

		public static HospitalConsultRefusal? ReportRefusal(HospitalNerveStudy s, HospitalNerveReportInput i)
		{
			if (s.Status != HospitalNerveStatus.Requested) return new("This test is already reported", null);
			foreach (var (v, f) in new[] { (i.HandLeft, "HandLeft"), (i.HandRight, "HandRight"), (i.FootLeft, "FootLeft"), (i.FootRight, "FootRight") })
				if (!Esc(v)) return new("Write the reading (0 to 150 µS)", f);
			if (i.CanRisk is < 0 or > 100) return new("The risk score is 0 to 100", "CanRisk");
			if (string.IsNullOrWhiteSpace(i.Interpretation)) return new("Write the interpretation", "Interpretation");
			return i.Interpretation.Trim().Length > 2000 ? new("The text is too long", "Interpretation") : null;
		}

		/// Which reading an OBX carries: by its code or its text (FEET/FOOT or HAND, LEFT or RIGHT; the CAN risk score;
		/// the device's statement). The exact codes a given device sends are confirmed on its first message.
		public static string? FieldOf(string code, string text)
		{
			string N(string x) => " " + new string((x ?? "").ToUpperInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : ' ').ToArray()) + " ";
			var c = N(code); var t = N(text); var both = c + t;
			if (both.Contains(" CAN ") || both.Contains("AUTONOMIC")) return "CAN";
			if (both.Contains("INTERP") || both.Contains("CONCLUSION") || both.Contains("COMMENT") || both.Contains("STATEMENT")) return "TEXT";
			string? Side(string x) => x.Contains(" LEFT ") || x.Contains(" L ") ? "L" : x.Contains(" RIGHT ") || x.Contains(" R ") ? "R" : null;
			foreach (var x in new[] { c, t })
			{
				var compact = x.Replace(" ", "");
				if (compact is "LF" or "ESCLF") return "FootLeft";
				if (compact is "RF" or "ESCRF") return "FootRight";
				if (compact is "LH" or "ESCLH") return "HandLeft";
				if (compact is "RH" or "ESCRH") return "HandRight";
				bool foot = x.Contains(" FOOT ") || x.Contains(" FEET "), hand = x.Contains(" HAND ") || x.Contains(" HANDS ");
				if (foot == hand) continue;
				var side = Side(x);
				if (side != null) return (foot ? "Foot" : "Hand") + (side == "L" ? "Left" : "Right");
			}
			return null;
		}

		/// One OBX line as the import files it: the reading it carries, or why it is not taken (not recognised, or a value
		/// outside what the device can give). The import and the interface screen's message tester both read through here.
		public static HospitalObxReading Read(HospitalHl7Obx o)
		{
			var f = FieldOf(o.Code, o.Text);
			if (f == null) return new(null, null, HospitalObxProblem.NotRecognised);
			if (!HospitalHl7.FilesReading(o)) return new(f, null, HospitalObxProblem.NotFinal);   // p141
			if (f == "TEXT") return new(f, null, null);
			var d = Dec(o.Value);
			if (f == "CAN") return d is decimal r && r >= 0 && r <= 100 ? new(f, Math.Round(r, 0, MidpointRounding.AwayFromZero), null) : new(f, null, HospitalObxProblem.OutOfRange);
			return d is decimal e && e >= 0 && e <= MaxEsc ? new(f, d, null) : new(f, null, HospitalObxProblem.OutOfRange);
		}

		public static decimal? Dec(string v) => decimal.TryParse(v, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
	}

	public sealed class HospitalNerveService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		public HospitalNerveService(CrossDbContext db, IHospitalAccessService access) { _db = db; _access = access; }

		private IQueryable<HospitalNerveStudy> Studies(int companyId) => _db.Set<HospitalNerveStudy>().Where(x => x.CompanyId == companyId);
		private static string? Clip(string? s, int n) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length <= n ? s.Trim() : s.Trim()[..n];
		private static readonly HospitalConsultRefusal Forbidden = new("forbidden", null), Missing = new("not_found", null);

		public async Task<bool> ReadyAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			try { await Studies(ctx.CompanyId).AnyAsync(ct); return true; }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return false; }
		}

		public async Task<(HospitalConsultRefusal? Refusal, int? Id)> RequestAsync(BusinessContext ctx, HospitalNerveRequestInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Consult, null, ct)) return (Forbidden, null);
			if (HospitalNerveRules.RequestRefusal(input) is HospitalConsultRefusal why) return (why, null);
			if (!await _db.HospitalPatients.AnyAsync(p => p.ID == input.PatientId && p.CompanyId == ctx.CompanyId, ct)) return (new("Choose the patient", "PatientId"), null);
			var nos = await Studies(ctx.CompanyId).Where(s => s.StudyNo.StartsWith("NERV-")).Select(s => s.StudyNo).ToListAsync(ct);
			int n = 0; foreach (var no in nos) if (int.TryParse(no.AsSpan(5), out var v) && v > n) n = v;
			var s = new HospitalNerveStudy { CompanyId = ctx.CompanyId, StudyNo = "NERV-" + (n + 1).ToString("000000"), PatientId = input.PatientId, Indication = Clip(input.Indication, 500)!,
				Status = HospitalNerveStatus.Requested, RequestedAt = nowUtc, RequestedByEmployeeId = employeeId };
			_db.Add(s);
			await _db.SaveChangesAsync(ct);
			return (null, s.ID);
		}

		public async Task<HospitalConsultRefusal?> ReportAsync(BusinessContext ctx, int id, HospitalNerveReportInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Consult, null, ct)) return Forbidden;
			var s = await Studies(ctx.CompanyId).FirstOrDefaultAsync(x => x.ID == id, ct);
			if (s == null) return Missing;
			if (HospitalNerveRules.ReportRefusal(s, input) is HospitalConsultRefusal why) return why;
			s.HandLeft = input.HandLeft; s.HandRight = input.HandRight; s.FootLeft = input.FootLeft; s.FootRight = input.FootRight; s.CanRisk = input.CanRisk;
			s.Grade = HospitalNerveRules.Worst(HospitalNerveRules.FeetGrade(s), HospitalNerveRules.HandsGrade(s));
			s.Interpretation = Clip(input.Interpretation, 2000); s.Status = HospitalNerveStatus.Reported; s.ReportedAt = nowUtc; s.ReportedByEmployeeId = employeeId;
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateConcurrencyException) { return new("Someone else reported this test: open it again", null); }
			return null;
		}

		/// The device's ORU^R01 filed on the requested study it names, as the device reading (the doctor still confirms
		/// and signs). Checked with the rights of the employee the interface acts for.
		/// p139: receivedBefore as on the ECG import: a resend of a message already taken is answered AA with nothing changed.
		public async Task<HospitalNerveImport> ImportAsync(BusinessContext ctx, string? raw, DateTime nowUtc, CancellationToken ct = default, Func<CancellationToken, Task<bool>>? receivedBefore = null)
		{
			var (msg, refusal) = HospitalHl7.ParseOru(raw);
			if (msg == null) return new("AR", refusal, null);
			if (!await _access.CanAsync(ctx, HospitalActions.Consult, null, ct)) return new("AR", "forbidden", null);
			if (receivedBefore != null && await receivedBefore(ct)) return new("AA", HospitalInterfaceInbound.AlreadyReceived, null);
			var nos = new[] { msg.Placer, msg.Filler }.Where(x => !string.IsNullOrEmpty(x)).ToList();
			var s = await Studies(ctx.CompanyId).FirstOrDefaultAsync(x => nos.Contains(x.StudyNo), ct);
			if (s == null) return new("AR", "No nerve function test has this number", null);
			if (s.Status != HospitalNerveStatus.Requested) return new("AR", "This test is already reported", s.ID);
			int known = 0; var unknown = new List<string>(); var text = new List<string>();
			foreach (var o in msg.Results)
			{
				var r = HospitalNerveRules.Read(o);
				if (r.Problem != null) { unknown.Add((string.IsNullOrEmpty(o.Code) ? o.Text : o.Code) + (r.Problem == HospitalObxProblem.NotFinal ? " (not final)" : "")); continue; }
				switch (r.Field)
				{
					case "HandLeft": s.HandLeft = r.Number; break;
					case "HandRight": s.HandRight = r.Number; break;
					case "FootLeft": s.FootLeft = r.Number; break;
					case "FootRight": s.FootRight = r.Number; break;
					case "CAN": s.CanRisk = (int)r.Number!.Value; break;
					case "TEXT": if (!string.IsNullOrWhiteSpace(o.Value)) text.Add(o.Value.Trim()); break;
				}
				known++;
			}
			if (known == 0) return new("AE", "No nerve function reading in the message" + (unknown.Count > 0 ? ": " + string.Join(", ", unknown.Take(5)) : ""), s.ID);
			s.DeviceName = Clip(msg.Device, 60); s.DeviceInterpretation = Clip(string.Join(" · ", text), 1000); s.DeviceReadAt = nowUtc;
			await _db.SaveChangesAsync(ct);
			return new(unknown.Count == 0 ? "AA" : "AE", unknown.Count == 0 ? null : "Not read: " + string.Join(", ", unknown.Take(5)), s.ID);
		}

		public async Task<(IReadOnlyList<HospitalNerveRow> Rows, int Total, int Waiting, int Severe, bool Ready)> ListAsync(BusinessContext ctx, string? q, string? status, string? grade, int page, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.ClinicalRead, null, ct)) return (Array.Empty<HospitalNerveRow>(), 0, 0, 0, true);
			int co = ctx.CompanyId, size = HospitalNerveRules.PageSize;
			try
			{
				var query = from s in Studies(co).AsNoTracking()
							join p in _db.HospitalPatients.AsNoTracking() on s.PatientId equals p.ID
							where p.CompanyId == co
							select new { s, p };
				// a restricted file: found by its study number or exact MRN, listed by its number
				var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
				var hidden = mask.Hidden;
				if (!string.IsNullOrEmpty(status)) query = query.Where(x => x.s.Status == status);
				if (!string.IsNullOrEmpty(grade)) query = query.Where(x => x.s.Grade == grade);
				if (!string.IsNullOrWhiteSpace(q)) { var t = q.Trim(); query = query.Where(x => x.s.StudyNo.Contains(t) || (hidden.Contains(x.p.ID) ? x.p.Mrn == t : x.p.Name.Contains(t) || x.p.NameEn.Contains(t) || x.p.Mrn.Contains(t))); }
				int total = await query.CountAsync(ct);
				int waiting = await Studies(co).CountAsync(s => s.Status == HospitalNerveStatus.Requested, ct);
				int severe = await Studies(co).CountAsync(s => s.Grade == HospitalNerveGrade.Severe, ct);
				var rows = await query.OrderBy(x => x.s.Status == HospitalNerveStatus.Reported).ThenByDescending(x => x.s.ID).Skip((Math.Max(1, page) - 1) * size).Take(size).ToListAsync(ct);
				// each patient's earlier signed tests, for the change since the last one
				var pids = rows.Select(x => x.s.PatientId).Distinct().ToList();
				var earlier = await Studies(co).AsNoTracking().Where(s => pids.Contains(s.PatientId) && s.Status == HospitalNerveStatus.Reported).OrderByDescending(s => s.ReportedAt).ToListAsync(ct);
				var faces = await HospitalFaces.OfEmployeesAsync(_db, co, rows.SelectMany(x => new[] { x.s.ReportedByEmployeeId, x.s.RequestedByEmployeeId }), ct);
				HospitalFace? F(int? id) => id is int i ? faces.GetValueOrDefault(i) : null;
				return (rows.Select(x => new HospitalNerveRow(x.s, mask.Name(x.p.ID, x.p.Name), mask.NameEn(x.p.ID, x.p.NameEn), x.p.Mrn, mask.Detail(x.p.ID, x.p.PhotoPath), F(x.s.ReportedByEmployeeId), F(x.s.RequestedByEmployeeId),
					earlier.FirstOrDefault(e => e.PatientId == x.s.PatientId && e.ID != x.s.ID && e.ReportedAt < (x.s.ReportedAt ?? DateTime.MaxValue)))).ToList(), total, waiting, severe, true);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return (Array.Empty<HospitalNerveRow>(), 0, 0, 0, false); }
		}

		/// A patient's signed tests, newest first (the consultant portal and the patient file read these).
		public async Task<IReadOnlyList<HospitalNerveStudy>> SignedForPatientAsync(int companyId, int patientId, CancellationToken ct = default)
		{
			try { return await Studies(companyId).AsNoTracking().Where(s => s.PatientId == patientId && s.Status == HospitalNerveStatus.Reported).OrderByDescending(s => s.ReportedAt).Take(20).ToListAsync(ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return Array.Empty<HospitalNerveStudy>(); }
		}
	}
}
