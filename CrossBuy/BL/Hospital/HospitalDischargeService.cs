using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H55 — the discharge summary (HospitalDischargeSummary). The stay's facts are read each time from the stay
	// itself; the doctor writes the rest and signs (`consult`), after which nothing changes. Anyone who reads the
	// hospital may read it (`read`), and it prints through Report Studio (Hospital.DischargeSummary).
	// ==========================================================================================

	public sealed class HospitalDischargeInput
	{
		public string? FinalDiagnosis { get; set; } public string? Course { get; set; } public string? Procedures { get; set; } public string? Condition { get; set; }
		public string? Medications { get; set; } public string? Instructions { get; set; } public DateTime? FollowUpOn { get; set; } public string? FollowUpWith { get; set; }
		/// SQL-152: the stay's diagnoses coded from the hospital's catalogue (the visit's list); the one marked primary is the principal.
		public List<HospitalDiagnosisInput> Diagnoses { get; set; } = new();
	}

	public sealed record HospitalDischargeOperation(string Name, string NameEn, DateTime Date, string? Surgeon, string? SurgeonEn);

	/// The stay as the summary shows it, and the summary when one has been started.
	public sealed record HospitalDischargeView(HospitalAdmission Admission, HospitalPatient Patient, string? Ward, string? WardEn, string? Room, string? Bed,
		string? Attending, string? AttendingEn, decimal StayDays, IReadOnlyList<HospitalDischargeOperation> Operations, HospitalDischargeSummary? Summary,
		string? SignedBy, string? SignedByEn, IReadOnlyList<HospitalDischargeDiagnosis> Codes, bool NeedsCode);

	public static class HospitalDischargeRules
	{
		/// What signing needs: the final diagnosis, the condition at discharge, and a follow-up date not in the past; and,
		/// where the hospital asks for it (HospitalBillingSettings.DischargeNeedsCode, SQL-152), a principal diagnosis code.
		public static string? SignRefusal(HospitalDischargeInput s, DateTime todayWard, bool needsCode = false)
		{
			if (string.IsNullOrWhiteSpace(s.FinalDiagnosis)) return "Write the final diagnosis before signing";
			if (needsCode && !s.Diagnoses.Any(d => !string.IsNullOrWhiteSpace(d.Code))) return "Choose the principal diagnosis code before signing";
			if (!HospitalDischargeCondition.All.Contains(s.Condition ?? "")) return "Choose the condition at discharge before signing";
			if (s.FollowUpOn is { } f && f.Date < todayWard.Date) return "The follow-up date is in the past";
			return null;
		}

		/// What any save refuses: an unknown condition, a text longer than its column.
		public static string? SaveRefusal(HospitalDischargeInput s)
		{
			if (s.Condition != null && s.Condition != "" && !HospitalDischargeCondition.All.Contains(s.Condition)) return "Choose the condition at discharge";
			if ((s.FinalDiagnosis?.Length ?? 0) > 1000 || (s.Course?.Length ?? 0) > 4000 || (s.Procedures?.Length ?? 0) > 2000 || (s.Medications?.Length ?? 0) > 2000
				|| (s.Instructions?.Length ?? 0) > 2000 || (s.FollowUpWith?.Length ?? 0) > 200) return "A text is too long";
			return null;
		}

		public const int MaxCodes = 25;

		/// SQL-152: the codes as they are stored - blanks dropped, the principal first (the one marked, else the first
		/// listed), then the rest in the doctor's order - or why they cannot be.
		public static (IReadOnlyList<(string Code, bool Principal)> Codes, string? Refusal) Codes(IEnumerable<HospitalDiagnosisInput>? dx)
		{
			var list = (dx ?? Enumerable.Empty<HospitalDiagnosisInput>()).Select(d => (Code: (d.Code ?? "").Trim(), d.Primary)).Where(d => d.Code.Length > 0).ToList();
			var none = Array.Empty<(string, bool)>();
			if (list.Count > MaxCodes) return (none, "A summary takes at most 25 diagnosis codes");
			if (list.Select(d => d.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count() != list.Count) return (none, "A diagnosis is listed twice");
			int marked = list.Count(d => d.Primary);
			if (marked > 1) return (none, "Mark exactly one diagnosis as principal");
			if (list.Count == 0) return (none, null);
			int p = marked == 1 ? list.FindIndex(d => d.Primary) : 0;
			var ordered = new List<(string, bool)> { (list[p].Code, true) };
			ordered.AddRange(list.Where((_, i) => i != p).Select(d => (d.Code, false)));
			return (ordered, null);
		}

		/// Length of stay in days (to now while the patient is still in).
		public static decimal StayDays(DateTime admittedUtc, DateTime? dischargedUtc, DateTime nowUtc) =>
			Math.Round((decimal)((dischargedUtc ?? nowUtc) - admittedUtc).TotalDays, 1);

		/// The operations of the stay as the summary's "procedures" starts from (the doctor may edit it).
		public static string ProceduresText(IEnumerable<HospitalDischargeOperation> ops, bool arabic) =>
			string.Join(Environment.NewLine, ops.Select(o => o.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + " — " + (arabic ? o.Name : (string.IsNullOrWhiteSpace(o.NameEn) ? o.Name : o.NameEn))));
	}

	public sealed class HospitalDischargeService
	{
		public const string NoTables = "The discharge summary is not installed yet (hospital_h55_discharge_summary.sql).";
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly CrossBuy.BL.Platform.IBusinessEventService? _events;   // Tasks hub §9.31 (optional)

		public HospitalDischargeService(CrossDbContext db, IHospitalAccessService access, CrossBuy.BL.Platform.IBusinessEventService? events = null) { _db = db; _access = access; _events = events; }
		private Task<bool> Can(BusinessContext ctx, string action, CancellationToken ct) => _access.CanAsync(ctx, action, null, ct);
		private IQueryable<HospitalDischargeSummary> Summaries(BusinessContext ctx) => _db.Set<HospitalDischargeSummary>().Where(s => s.CompanyId == ctx.CompanyId);
		private static string? Clip(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(max, s.Trim().Length)];

		/// The stay and its summary; null when the admission is not this company's. `Ready` false = no H55 table.
		public async Task<(HospitalDischargeView? View, bool Ready)> GetAsync(BusinessContext ctx, int admissionId, DateTime nowUtc, CancellationToken ct = default)
		{
			var a = await _db.HospitalAdmissions.AsNoTracking().FirstOrDefaultAsync(x => x.ID == admissionId && x.CompanyId == ctx.CompanyId, ct);
			if (a == null) return (null, true);
			var p = await _db.HospitalPatients.AsNoTracking().FirstAsync(x => x.ID == a.PatientId && x.CompanyId == ctx.CompanyId, ct);
			// the last bed of the stay: where the patient was discharged from (or is now)
			var stay = await _db.HospitalBedStays.AsNoTracking().Where(s => s.AdmissionId == a.ID && s.CompanyId == ctx.CompanyId).OrderByDescending(s => s.StartedAt).FirstOrDefaultAsync(ct);
			string? ward = null, wardEn = null, room = null, bed = null;
			if (stay != null)
			{
				var r = await _db.HospitalRooms.AsNoTracking().FirstOrDefaultAsync(x => x.ID == stay.RoomId && x.CompanyId == ctx.CompanyId, ct);
				room = r?.Number;
				bed = await _db.HospitalBeds.AsNoTracking().Where(x => x.ID == stay.BedId && x.CompanyId == ctx.CompanyId).Select(x => x.Code).FirstOrDefaultAsync(ct);
				if (r?.WardId is int wid && await _db.HospitalWards.AsNoTracking().FirstOrDefaultAsync(w => w.ID == wid && w.CompanyId == ctx.CompanyId, ct) is { } w) { ward = w.Name; wardEn = w.NameEn ?? w.Name; }
			}
			var ops = await (from s in _db.Set<HospitalSurgery>().AsNoTracking()
							 join d in _db.HospitalPractitioners.AsNoTracking() on s.SurgeonId equals d.ID into dj from d in dj.DefaultIfEmpty()
							 where s.CompanyId == ctx.CompanyId && s.AdmissionId == a.ID && s.Status == HospitalSurgeryStatus.Done
							 orderby s.CaseDate
							 select new HospitalDischargeOperation(s.Name, s.NameEn, s.CaseDate, d == null ? null : d.Name, d == null ? null : d.NameEn)).ToListAsync(ct);
			var names = await NamesAsync(ctx, new[] { a.AttendingEmployeeId }, ct);
			try
			{
				var sum = await Summaries(ctx).AsNoTracking().FirstOrDefaultAsync(s => s.AdmissionId == a.ID, ct);
				var signer = sum?.SignedByEmployeeId is int sid ? (await NamesAsync(ctx, new int?[] { sid }, ct)).GetValueOrDefault(sid) : default;
				var att = a.AttendingEmployeeId is int aid ? names.GetValueOrDefault(aid) : default;
				var codes = sum == null ? new List<HospitalDischargeDiagnosis>()
					: HospitalDischargeCodes.Ordered(await _db.Set<HospitalDischargeDiagnosis>().AsNoTracking().Where(d => d.CompanyId == ctx.CompanyId && d.SummaryId == sum.ID).ToListAsync(ct)).ToList();
				return (new HospitalDischargeView(a, p, ward, wardEn, room, bed, att.Name, att.NameEn, HospitalDischargeRules.StayDays(a.AdmittedAt, a.DischargedAt, nowUtc), ops, sum, signer.Name, signer.NameEn,
					codes, await NeedsCodeAsync(ctx, ct)), true);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208)
			{
				return (new HospitalDischargeView(a, p, ward, wardEn, room, bed, null, null, HospitalDischargeRules.StayDays(a.AdmittedAt, a.DischargedAt, nowUtc), ops, null, null, null,
					Array.Empty<HospitalDischargeDiagnosis>(), false), false);
			}
		}

		/// SQL-152: does this hospital sign a summary only with a principal code (off without the column: nothing can switch it on).
		private async Task<bool> NeedsCodeAsync(BusinessContext ctx, CancellationToken ct)
		{
			try { return await _db.HospitalBillingSettings.AsNoTracking().Where(x => x.CompanyId == ctx.CompanyId).Select(x => x.DischargeNeedsCode).FirstOrDefaultAsync(ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 207) { return false; }   // the column not installed
		}

		private async Task<Dictionary<int, (string? Name, string? NameEn)>> NamesAsync(BusinessContext ctx, IEnumerable<int?> ids, CancellationToken ct)
		{
			var list = ids.Where(i => i != null).Select(i => i!.Value).Distinct().ToList();
			return (await _db.Employee.AsNoTracking().Where(e => list.Contains(e.ID) && e.EmpCompanyID == ctx.CompanyId).Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToListAsync(ct))
				.ToDictionary(e => e.ID, e => ((string?)e.FullName, (string?)(e.FullNameEn ?? e.FullName)));
		}

		/// Saves the draft (creating it the first time). A signed summary is final.
		public async Task<HospitalResult> SaveAsync(BusinessContext ctx, int admissionId, HospitalDischargeInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			if (HospitalDischargeRules.SaveRefusal(input) is string why) return HospitalResult.Fail(why);
			var (codes, codeWhy) = HospitalDischargeRules.Codes(input.Diagnoses);
			if (codeWhy != null) return HospitalResult.Fail(codeWhy);
			var a = await _db.HospitalAdmissions.AsNoTracking().FirstOrDefaultAsync(x => x.ID == admissionId && x.CompanyId == ctx.CompanyId, ct);
			if (a == null) return HospitalResult.Fail("not_found");
			try
			{
				var s = await Summaries(ctx).FirstOrDefaultAsync(x => x.AdmissionId == admissionId, ct);
				// a signed summary is final, its codes with it: this is the only writer of HospitalDischargeDiagnoses (SQL-152)
				if (s?.Status == HospitalDischargeSummaryStatus.Signed) return HospitalResult.Fail("This summary is signed and cannot change");
				// the codes, resolved against the hospital's catalogue (the visit's list): an unknown code is refused, never stored
				var wanted = codes.Select(c => c.Code).ToList();
				await HospitalIcd10List.AdoptAsync(_db, ctx.CompanyId, wanted, ct);   // SQL-207
				var catalogue = wanted.Count == 0 ? new Dictionary<string, HospitalDiagnosisCode>(StringComparer.OrdinalIgnoreCase)
					: (await _db.HospitalDiagnosisCodes.AsNoTracking().Where(c => c.CompanyId == ctx.CompanyId && wanted.Contains(c.Code)).ToListAsync(ct))
						.GroupBy(c => c.Code, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
				if (wanted.FirstOrDefault(c => !catalogue.ContainsKey(c)) is string unknown) return HospitalResult.Fail("Unknown diagnosis code: {0}", unknown);
				await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
				if (s == null) { s = new HospitalDischargeSummary { CompanyId = ctx.CompanyId, AdmissionId = a.ID, PatientId = a.PatientId, CreatedAt = nowUtc, CreatedByEmployeeId = employeeId }; _db.Add(s); }
				s.FinalDiagnosis = Clip(input.FinalDiagnosis, 1000); s.Course = Clip(input.Course, 4000); s.Procedures = Clip(input.Procedures, 2000);
				s.Condition = string.IsNullOrWhiteSpace(input.Condition) ? null : input.Condition; s.Medications = Clip(input.Medications, 2000);
				s.Instructions = Clip(input.Instructions, 2000); s.FollowUpOn = input.FollowUpOn?.Date; s.FollowUpWith = Clip(input.FollowUpWith, 200);
				s.UpdatedAt = nowUtc; s.UpdatedByEmployeeId = employeeId;
				await _db.SaveChangesAsync(ct);
				_db.RemoveRange(await _db.Set<HospitalDischargeDiagnosis>().Where(d => d.CompanyId == ctx.CompanyId && d.SummaryId == s.ID).ToListAsync(ct));
				await _db.SaveChangesAsync(ct);   // the old codes go first: a code may come back, and the principal is one per summary
				int order = 0;
				foreach (var (code, principal) in codes)
				{
					var c = catalogue[code];
					_db.Add(new HospitalDischargeDiagnosis { CompanyId = ctx.CompanyId, SummaryId = s.ID, AdmissionId = a.ID, Code = c.Code, Name = c.Name, NameEn = c.NameEn, SnomedCode = c.SnomedCode, IsPrincipal = principal, SortOrder = order++ });
				}
				await _db.SaveChangesAsync(ct);
				await tx.CommitAsync();
				return HospitalResult.Success(s.ID);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(NoTables); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(HospitalNursingService.ConcurrentChange); }
		}

		/// Saves what is on the screen and signs it: from then on the summary is final.
		public async Task<HospitalResult> SignAsync(BusinessContext ctx, int admissionId, HospitalDischargeInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			if (HospitalDischargeRules.SignRefusal(input, HospitalNursingService.UtcToWard(nowUtc), await NeedsCodeAsync(ctx, ct)) is string why) return HospitalResult.Fail(why);
			var saved = await SaveAsync(ctx, admissionId, input, employeeId, nowUtc, ct);
			if (!saved.Ok) return saved;
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
			int n = await Summaries(ctx).Where(s => s.ID == saved.Id && s.Status == HospitalDischargeSummaryStatus.Draft)
				.ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, HospitalDischargeSummaryStatus.Signed).SetProperty(s => s.SignedAt, nowUtc).SetProperty(s => s.SignedByEmployeeId, employeeId), ct);
			if (n != 1) return HospitalResult.Fail(HospitalNursingService.ConcurrentChange);
			// Tasks hub §9.31: the signed summary is the doctor's work on this stay
			await CrossBuy.BL.Platform.Orchestration.HospitalWorkEvents.RecordAsync(_events, CrossBuy.BL.Platform.EntityRegistry.HospitalAdmission, admissionId, CrossBuy.BL.Platform.Orchestration.HospitalStayWorkEvents.SummarySigned,
				new CrossBuy.BL.Platform.Orchestration.HospitalStayWorkPayload(null, nowUtc), ctx.CompanyId, "once", nowUtc, ct);
			await tx.CommitAsync();
			return HospitalResult.Success(saved.Id!.Value);
		}
	}

	// ==========================================================================================
	// SQL-152 - the coded diagnoses of SIGNED summaries, by stay: what the inpatient claim, the claim check, the DRG
	// worklist, the clinical registers, FHIR and the chart summary read. A draft's codes are the doctor's work in progress
	// and go nowhere. Without the table (not yet installed) there are none, and every reader falls back to the text.
	// ==========================================================================================
	public static class HospitalDischargeCodes
	{
		public static IEnumerable<HospitalDischargeDiagnosis> Ordered(IEnumerable<HospitalDischargeDiagnosis> rows) =>
			rows.OrderByDescending(r => r.IsPrincipal).ThenBy(r => r.SortOrder);

		public static async Task<Dictionary<int, List<HospitalDischargeDiagnosis>>> SignedByAdmissionAsync(CrossDbContext db, int companyId, IReadOnlyCollection<int> admissionIds, CancellationToken ct)
		{
			if (companyId <= 0 || admissionIds.Count == 0) return new();
			var ids = admissionIds.Distinct().ToList();
			try
			{
				var rows = await (from d in db.Set<HospitalDischargeDiagnosis>().AsNoTracking()
								  join s in db.Set<HospitalDischargeSummary>().AsNoTracking() on d.SummaryId equals s.ID
								  where d.CompanyId == companyId && s.CompanyId == companyId && s.Status == HospitalDischargeSummaryStatus.Signed && ids.Contains(d.AdmissionId)
								  select d).ToListAsync(ct);
				return rows.GroupBy(r => r.AdmissionId).ToDictionary(g => g.Key, g => Ordered(g).ToList());
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208) { return new(); }   // the table not installed: no codes
		}

		/// A stay's codes in a visit's shape, so what sends a visit's coded diagnoses sends a stay's the same way.
		public static List<HospitalEncounterDiagnosis> AsVisitDiagnoses(IEnumerable<HospitalDischargeDiagnosis> rows) =>
			Ordered(rows).Select(r => new HospitalEncounterDiagnosis { CompanyId = r.CompanyId, Code = r.Code, Name = r.Name, NameEn = r.NameEn, SnomedCode = r.SnomedCode, IsPrimary = r.IsPrincipal, SortOrder = r.SortOrder }).ToList();

		/// "Code name" of the principal, in the reader's language; null when the stay has no codes.
		public static string? PrincipalText(IEnumerable<HospitalDischargeDiagnosis>? rows, bool arabic) =>
			rows?.FirstOrDefault(r => r.IsPrincipal) is { } p ? p.Code + " " + (arabic || string.IsNullOrWhiteSpace(p.NameEn) ? p.Name : p.NameEn) : null;
	}
}
