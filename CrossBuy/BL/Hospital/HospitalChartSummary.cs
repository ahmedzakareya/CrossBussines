using CrossBuy.Models.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ============================================================================================
	// 10a — THE CHART SUMMARY: one page of what a clinician needs before opening the file, read from the record as it
	// stands. Deterministic (no model writes any of it). ONE builder serves the screen and the Report Studio document, so
	// the two can never disagree. Every query names the company: most hospital tables sit outside the global company
	// filter. "Abnormal" is what the record already says: a lab result's Flag (set from the stored reference range when
	// it was verified) and an observation's stored risk; nothing here judges a value.
	// ============================================================================================

	/// The sections, in the order the page and the document show them.
	public static class HospitalChartSection
	{
		public const string Problems = "Problems";
		public const string Allergies = "Allergies";
		public const string Medications = "Medications";
		public const string Vitals = "Vitals";
		public const string Lab = "Lab";
		public const string Radiology = "Radiology";
		public const string OpenOrders = "OpenOrders";
		public const string Appointments = "Appointments";
		public const string Stay = "Stay";
		public const string Operation = "Operation";
		public static readonly IReadOnlyList<string> All = new[] { Problems, Allergies, Medications, Vitals, Lab, Radiology, OpenOrders, Appointments, Stay, Operation };
	}

	/// One line of the summary. Name/NameEn are the item in both languages (the reader picks one); Code is the code or
	/// number that names it (ICD code, accession, case no.); Value is what it is (dose, result, impression, status code);
	/// Flag is the record's own mark (a lab flag N/L/H/LL/HH, an early-warning risk, "Critical", a source "Inpatient" /
	/// "Outpatient"); When and Until are local times.
	public sealed record HospitalChartLine(string Section, string Name, string? NameEn = null, string? Code = null, string? Value = null, string? ValueEn = null,
		string? Flag = null, DateTime? When = null, DateTime? Until = null, string? Kind = null);

	public sealed record HospitalChartSummary(HospitalPatient Patient, IReadOnlyList<HospitalChartLine> Lines, DateTime BuiltAt)
	{
		public IEnumerable<HospitalChartLine> Of(string section) => Lines.Where(l => l.Section == section);
	}

	public static class HospitalChartSummaryRules
	{
		/// How many of each recent thing the page keeps: the last verified lab orders, the last signed reports, the open
		/// orders, the upcoming appointments.
		public const int LabOrders = 3, RadReports = 3, OpenOrders = 20, Appointments = 5;

		/// A lab flag the record marked abnormal (anything but Normal; a missing flag is not abnormal).
		public static bool Abnormal(string? labFlag) => labFlag is HospitalLabFlag.Low or HospitalLabFlag.High or HospitalLabFlag.CriticalLow or HospitalLabFlag.CriticalHigh;
		public static bool Critical(string? labFlag) => labFlag is HospitalLabFlag.CriticalLow or HospitalLabFlag.CriticalHigh;

		/// An observation's stored risk that asks for attention (medium or high, or a single 3 on NEWS2).
		public static bool Alarming(string? risk) => risk is HospitalNews2Risk.High or HospitalNews2Risk.Medium or HospitalNews2Risk.LowSingle;

		/// The value of a result as the lab wrote it: the number at its own decimals with its unit, or the text.
		public static string? ResultValue(decimal? value, string? text, int decimals, string? unit)
		{
			if (value is decimal v) return v.ToString("F" + Math.Clamp(decimals, 0, 6), System.Globalization.CultureInfo.InvariantCulture) + (string.IsNullOrWhiteSpace(unit) ? "" : " " + unit);
			return string.IsNullOrWhiteSpace(text) ? null : text;
		}

		/// The vital signs of one set, in a fixed order, codes only (the reader's language does not change "BP 120/80").
		public static string Vitals(HospitalObservation o)
		{
			var inv = System.Globalization.CultureInfo.InvariantCulture; var parts = new List<string>();
			if (o.RespRate is int rr) parts.Add("RR " + rr);
			if (o.SpO2 is int s) parts.Add("SpO2 " + s + "%" + (o.OnOxygen ? " O2" : ""));
			if (o.SystolicBp is int sys) parts.Add("BP " + sys + (o.DiastolicBp is int dia ? "/" + dia : ""));
			if (o.HeartRate is int hr) parts.Add("HR " + hr);
			if (o.TempC is decimal t) parts.Add("T " + t.ToString("0.0", inv));
			if (!string.IsNullOrEmpty(o.Consciousness)) parts.Add("ACVPU " + o.Consciousness);
			if (o.PainScore is int p) parts.Add("Pain " + p);
			return string.Join(" · ", parts);
		}

		/// The score as the chart shows it: "3" for NEWS2 or PEWS, "1-2" (red-yellow) for MEOWS; null when none was scored.
		public static string? Score(HospitalObservation o) =>
			o.Scale == HospitalEwsScale.Meows ? (o.MeowsRed is int r && o.MeowsYellow is int y ? r + "-" + y : null) : o.News2?.ToString();

		/// The lines in section order, each section in the order it was read (newest first where time matters).
		public static IReadOnlyList<HospitalChartLine> Ordered(IEnumerable<HospitalChartLine> lines)
		{
			var list = lines.ToList();
			return HospitalChartSection.All.SelectMany(s => list.Where(l => l.Section == s)).ToList();
		}
	}

	public sealed class HospitalChartSummaryService
	{
		private readonly CrossDbContext _db;
		public HospitalChartSummaryService(CrossDbContext db) { _db = db; }

		/// The summary of one patient of this company, or null when there is no such patient. The caller has already
		/// passed the file's gate (HospitalRestrictedAccessService) and the clinical read permission.
		public async Task<HospitalChartSummary?> BuildAsync(BusinessContext ctx, int patientId, DateTime nowUtc, CancellationToken ct = default)
		{
			int co = ctx.CompanyId;
			if (co <= 0) return null;
			var p = await _db.HospitalPatients.AsNoTracking().FirstOrDefaultAsync(x => x.ID == patientId && x.CompanyId == co, ct);
			if (p == null) return null;
			var lines = new List<HospitalChartLine>();

			// active problems, chronic first, then the newest
			var problems = await _db.Set<HospitalProblem>().AsNoTracking().Where(x => x.CompanyId == co && x.PatientId == p.ID && x.Status == HospitalProblemStatus.Active)
				.OrderBy(x => x.Kind == HospitalProblemKind.Chronic ? 0 : 1).ThenByDescending(x => x.CreatedAt).Take(30).ToListAsync(ct);
			lines.AddRange(problems.Select(x => new HospitalChartLine(HospitalChartSection.Problems, x.Name, x.NameEn, x.Code, Kind: x.Kind, When: x.OnsetDate)));

			// coded allergies (the same list the file's form opens with)
			foreach (var a in await HospitalAllergenCatalog.ItemsAsync(_db, co, p, ct))
			{
				if (a.Code == HospitalAllergenCatalog.NoKnownAllergy) { lines.Add(new HospitalChartLine(HospitalChartSection.Allergies, "", Kind: "NoKnown")); continue; }
				var known = HospitalAllergenCatalog.Find(a.Code);
				var r = HospitalAllergenCatalog.Reactions.FirstOrDefault(x => x.Code == a.Reaction);
				lines.Add(new HospitalChartLine(HospitalChartSection.Allergies, known?.Ar ?? a.Text ?? "", known?.En ?? a.Text, a.Code,
					r.Code == null ? null : r.Ar, r.Code == null ? null : r.En, Flag: a.Severity));
			}

			// medications: what runs on the ward now, then the last signed outpatient prescription
			var meds = await _db.Set<HospitalMedOrder>().AsNoTracking().Where(x => x.CompanyId == co && x.PatientId == p.ID && x.Status == HospitalMedOrderStatus.Active)
				.OrderBy(x => x.StartAt).Take(40).ToListAsync(ct);
			lines.AddRange(meds.Select(x => new HospitalChartLine(HospitalChartSection.Medications, x.Drug, null, null,
				string.Join(" · ", new[] { x.Dose, x.Route, x.Hours }.Where(s => !string.IsNullOrWhiteSpace(s))), Flag: x.AsNeeded ? "PRN" : null, When: x.StartAt.ToLocalTime(), Kind: "Inpatient")));
			var lastRx = await _db.Set<HospitalEncounter>().AsNoTracking()
				.Where(e => e.CompanyId == co && e.PatientId == p.ID && e.Status == HospitalEncounterStatus.Signed
					&& _db.Set<HospitalPrescriptionLine>().Any(l => l.CompanyId == co && l.EncounterId == e.ID))
				.OrderByDescending(e => e.SignedAt).Select(e => new { e.ID, e.SignedAt }).FirstOrDefaultAsync(ct);
			if (lastRx != null)
			{
				var rx = await _db.Set<HospitalPrescriptionLine>().AsNoTracking().Where(l => l.CompanyId == co && l.EncounterId == lastRx.ID).OrderBy(l => l.SortOrder).ToListAsync(ct);
				lines.AddRange(rx.Select(l => new HospitalChartLine(HospitalChartSection.Medications, l.Drug, l.DrugEn, null, l.Instructions, l.InstructionsEn,
					When: lastRx.SignedAt?.ToLocalTime(), Kind: "Outpatient")));
			}

			// the last set of observations, with its scale and score as stored
			var obs = await _db.Set<HospitalObservation>().AsNoTracking().Where(x => x.CompanyId == co && x.PatientId == p.ID).OrderByDescending(x => x.TakenAt).FirstOrDefaultAsync(ct);
			if (obs != null)
				lines.Add(new HospitalChartLine(HospitalChartSection.Vitals, obs.Scale ?? HospitalEwsScale.News2, null, HospitalChartSummaryRules.Score(obs),
					HospitalChartSummaryRules.Vitals(obs), Flag: obs.News2Risk, When: obs.TakenAt.ToLocalTime()));

			// the results of the last verified lab orders, each flagged as the lab flagged it
			var labs = await _db.Set<HospitalLabOrder>().AsNoTracking().Where(x => x.CompanyId == co && x.PatientId == p.ID && x.Status == HospitalLabStatus.Verified)
				.OrderByDescending(x => x.VerifiedAt).Take(HospitalChartSummaryRules.LabOrders).ToListAsync(ct);
			if (labs.Count > 0)
			{
				var ids = labs.Select(x => x.ID).ToList();
				var results = await _db.Set<HospitalLabResult>().AsNoTracking().Where(r => r.CompanyId == co && ids.Contains(r.LabOrderId)).OrderBy(r => r.SortOrder).ToListAsync(ct);
				foreach (var o in labs)
					foreach (var r in results.Where(r => r.LabOrderId == o.ID))
						lines.Add(new HospitalChartLine(HospitalChartSection.Lab, r.Name, r.NameEn, o.AccessionNo,
							HospitalChartSummaryRules.ResultValue(r.Value, r.TextValue, r.Decimals, r.Unit), Flag: r.Flag, When: o.VerifiedAt?.ToLocalTime(), Kind: o.Name + "|" + o.NameEn));
			}

			// the last signed imaging reports, with their impression
			var rads = await _db.Set<HospitalRadOrder>().AsNoTracking().Where(x => x.CompanyId == co && x.PatientId == p.ID && x.Status == HospitalRadStatus.Signed)
				.OrderByDescending(x => x.SignedAt).Take(HospitalChartSummaryRules.RadReports).ToListAsync(ct);
			lines.AddRange(rads.Select(x => new HospitalChartLine(HospitalChartSection.Radiology, x.Name, x.NameEn, x.AccessionNo, x.Impression, x.ImpressionEn ?? x.Impression,
				Flag: x.IsCritical ? "Critical" : null, When: x.SignedAt?.ToLocalTime(), Kind: x.Modality)));

			// what is ordered and not yet resulted
			var openLab = await _db.Set<HospitalLabOrder>().AsNoTracking().Where(x => x.CompanyId == co && x.PatientId == p.ID && x.Status != HospitalLabStatus.Verified)
				.OrderByDescending(x => x.OrderedAt).Take(HospitalChartSummaryRules.OpenOrders).Select(x => new { x.Name, x.NameEn, x.AccessionNo, x.Status, x.OrderedAt, x.Priority }).ToListAsync(ct);
			var openRad = await _db.Set<HospitalRadOrder>().AsNoTracking().Where(x => x.CompanyId == co && x.PatientId == p.ID && x.Status != HospitalRadStatus.Signed)
				.OrderByDescending(x => x.OrderedAt).Take(HospitalChartSummaryRules.OpenOrders).Select(x => new { x.Name, x.NameEn, x.AccessionNo, x.Status, x.OrderedAt, x.Priority }).ToListAsync(ct);
			lines.AddRange(openLab.Select(x => new HospitalChartLine(HospitalChartSection.OpenOrders, x.Name, x.NameEn, x.AccessionNo, x.Status, Flag: x.Priority, When: x.OrderedAt.ToLocalTime(), Kind: "Lab"))
				.Concat(openRad.Select(x => new HospitalChartLine(HospitalChartSection.OpenOrders, x.Name, x.NameEn, x.AccessionNo, x.Status, Flag: x.Priority, When: x.OrderedAt.ToLocalTime(), Kind: "Radiology")))
				.OrderByDescending(l => l.When).Take(HospitalChartSummaryRules.OpenOrders));

			// the coming appointments, with the doctor
			var today = nowUtc.ToLocalTime().Date;
			var appts = await (from a in _db.Set<HospitalAppointment>().AsNoTracking()
							   join d in _db.HospitalPractitioners.AsNoTracking() on a.PractitionerId equals d.ID
							   where a.CompanyId == co && d.CompanyId == co && a.PatientId == p.ID && a.AppointmentDate >= today
									 && (a.Status == HospitalAppointmentStatus.Booked || a.Status == HospitalAppointmentStatus.Arrived)
							   orderby a.AppointmentDate, a.StartMinute
							   select new { a.AppointmentDate, a.StartMinute, a.VisitType, a.Status, d.Name, d.NameEn }).Take(HospitalChartSummaryRules.Appointments).ToListAsync(ct);
			lines.AddRange(appts.Select(x => new HospitalChartLine(HospitalChartSection.Appointments, x.Name, x.NameEn, null, x.VisitType, Flag: x.Status,
				When: x.AppointmentDate.Date.AddMinutes(x.StartMinute))));

			// the stay: the current one, else the last
			var stay = await _db.Set<HospitalAdmission>().AsNoTracking().Where(x => x.CompanyId == co && x.PatientId == p.ID)
				.OrderBy(x => x.Status == HospitalAdmissionStatus.Active ? 0 : 1).ThenByDescending(x => x.AdmittedAt).FirstOrDefaultAsync(ct);
			if (stay != null)
			{
				// SQL-152: a stay whose summary is signed reads as its principal code and name; otherwise the admission's words
				var pr = (await HospitalDischargeCodes.SignedByAdmissionAsync(_db, co, new[] { stay.ID }, ct)).GetValueOrDefault(stay.ID)?.FirstOrDefault(c => c.IsPrincipal);
				lines.Add(pr != null
					? new HospitalChartLine(HospitalChartSection.Stay, pr.Name, pr.NameEn, pr.Code, stay.Status, When: stay.AdmittedAt.ToLocalTime(), Until: stay.DischargedAt?.ToLocalTime())
					: new HospitalChartLine(HospitalChartSection.Stay, stay.Diagnosis ?? "", null, null, stay.Status, When: stay.AdmittedAt.ToLocalTime(), Until: stay.DischargedAt?.ToLocalTime()));
			}

			// the operation: the next one planned, else the last one done
			var ops = await _db.Set<HospitalSurgery>().AsNoTracking().Where(x => x.CompanyId == co && x.PatientId == p.ID && x.Status != HospitalSurgeryStatus.Cancelled)
				.OrderByDescending(x => x.CaseDate).ThenByDescending(x => x.StartMinute).Take(10).ToListAsync(ct);
			var op = ops.Where(x => x.Status != HospitalSurgeryStatus.Done && x.CaseDate.Date >= today).OrderBy(x => x.CaseDate).ThenBy(x => x.StartMinute).FirstOrDefault()
				?? ops.FirstOrDefault(x => x.Status == HospitalSurgeryStatus.Done) ?? ops.FirstOrDefault();
			if (op != null)
				lines.Add(new HospitalChartLine(HospitalChartSection.Operation, op.Name, op.NameEn, op.CaseNo, op.Status,
					When: op.StartedAt?.ToLocalTime() ?? op.CaseDate.Date.AddMinutes(op.StartMinute), Until: op.EndedAt?.ToLocalTime()));

			return new HospitalChartSummary(p, HospitalChartSummaryRules.Ordered(lines), nowUtc);
		}
	}
}
