using CrossBuy.Models;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Platform;
using CrossBuy.Models.Context.Hospital;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL — EXTERNAL CONSULTANTS (owner 2026-12-20). A doctor abroad reads a patient's record and answers a question.
	//   · The hospital keeps a list of external doctors (`manage`) and gives each a portal sign-in. Their fee, if
	//     consultations are paid at all, is a company setting with a per-doctor override (owner: «دي باعداد»).
	//   · A treating doctor (`consult`) shares ONE patient with ONE consultant: a question, a window no longer than the
	//     company's limit, and the consent of the patient or the person who speaks for them — written down, never assumed.
	//     The grant keeps the fee of its day. The doctor may revoke it at any time, with a reason.
	//   · The consultant reads only through /ConsultPortal, only patients with a live grant, read-only, and every read is
	//     kept (HospitalConsultReads). They send an opinion; the treating doctor accepts or declines it (a decline says why).
	//   · The whole hospital (wards, clinics, dental): the record is the patient's, wherever it was written.
	// ==========================================================================================
	public sealed record HospitalConsultantRow(HospitalConsultant Consultant, string? UserName, int ActiveGrants);
	public sealed record HospitalConsultGrantRow(HospitalConsultGrant Grant, string Consultant, string? ConsultantEn, string? Country, string Patient, string PatientEn,
		string Mrn, string? Photo, string? RequestedBy, int Reads, DateTime? LastRead, int Opinions, int PendingOpinions);
	public sealed record HospitalConsultOpinionRow(HospitalConsultOpinion Opinion, HospitalConsultGrant Grant, string Consultant, string? ConsultantEn, string? Country,
		string Patient, string PatientEn, string Mrn, string? Photo, string? DecidedBy);
	public sealed record HospitalConsultPage<T>(IReadOnlyList<T> Rows, int Total, int Page, int PageSize);

	public sealed record HospitalConsultPatientHead(int Id, string Name, string NameEn, string Mrn, string Sex, DateTime? BirthDate, string? BloodGroup, string? Allergies, string? Photo);
	public sealed record HospitalConsultVisit(int Id, DateTime At, string? Complaint, string? History, string? Examination, string? Plan, int? BpSys, int? BpDia, int? HeartRate,
		decimal? TempC, decimal? WeightKg, IReadOnlyList<(string Code, string Name, string NameEn, bool Primary)> Diagnoses, IReadOnlyList<(string Drug, string? DrugEn, string? Instructions, string? InstructionsEn, int Qty)> Medicines);
	public sealed record HospitalConsultLab(int OrderId, string Name, string NameEn, DateTime At, bool Critical, IReadOnlyList<HospitalLabResult> Values);
	public sealed record HospitalConsultImaging(int OrderId, string Name, string NameEn, string Modality, DateTime At, string? Findings, string? Impression, string? FindingsEn, string? ImpressionEn, string? Category, bool Critical);
	public sealed record HospitalConsultRecord(HospitalConsultGrant Grant, HospitalConsultPatientHead Patient, IReadOnlyList<HospitalObservation> Observations,
		IReadOnlyList<HospitalConsultVisit> Visits, IReadOnlyList<HospitalConsultLab> Labs, IReadOnlyList<HospitalConsultImaging> Imaging, IReadOnlyList<HospitalConsultOpinion> Opinions,
		IReadOnlyList<HospitalNerveStudy>? Nerves = null, HospitalVitalTrend? Vitals = null);

	public sealed class HospitalConsultantInput
	{
		public int? Id { get; set; }
		public string? Name { get; set; } public string? NameEn { get; set; }
		public string? Specialty { get; set; } public string? Institution { get; set; } public string? Country { get; set; } public string? LicenseNo { get; set; }
		public string? Email { get; set; } public string? Phone { get; set; }
		public decimal? Fee { get; set; }
		/// A new sign-in (only while the consultant has none).
		public string? UserName { get; set; } public string? Password { get; set; }
	}

	public sealed class HospitalConsultShareInput
	{
		public int ConsultantId { get; set; } public int PatientId { get; set; }
		public string? Question { get; set; } public int Days { get; set; }
		public string? ConsentBy { get; set; } public string? ConsentRelation { get; set; }
		/// The doctor ticks that the consent was given (to them, now).
		public bool ConsentGiven { get; set; }
	}

	public sealed class HospitalConsultSettingsInput
	{
		public bool Paid { get; set; } public decimal DefaultFee { get; set; } public int MaxDays { get; set; } = 14;
		/// SQL-182: a remote exam with no activity for this many minutes ends by itself.
		public int IdleMinutes { get; set; } = HospitalConsultSessionIdle.DefaultMinutes;
		public string? Reason { get; set; }
	}

	/// A refusal with the field it belongs under (null = the whole form).
	public sealed record HospitalConsultRefusal(string Error, string? Field, object[]? Args = null, CrossBuy.BL.Platform.Ai.AskText? Said = null);

	public static class HospitalConsultRules
	{
		public const string NoTables = "The external consultants tables are not created yet (hospital_external_consult.sql)";
		public const int PageSize = 20;
		public const int MaxAllowedDays = 90;

		/// A grant is live between its two times, unless revoked.
		public static bool Live(HospitalConsultGrant g, DateTime nowUtc) => g.RevokedAt == null && g.ValidFrom <= nowUtc && nowUtc < g.ValidTo;

		/// What a consultation costs on the day it is shared: nothing when consultations are not paid; otherwise the
		/// consultant's own fee, or the hospital's default.
		public static decimal? FeeOf(HospitalConsultSetting? s, decimal? consultantFee) => s is { Paid: true } ? (consultantFee ?? s.DefaultFee) : null;

		public static HospitalConsultRefusal? ShareRefusal(HospitalConsultShareInput i, int maxDays)
		{
			if (i.ConsultantId <= 0) return new("Choose the consultant", "ConsultantId");
			if (i.PatientId <= 0) return new("Choose the patient", "PatientId");
			var q = (i.Question ?? "").Trim();
			if (q.Length < 10) return new("Write the question for the consultant (at least 10 characters)", "Question");
			if (q.Length > 1000) return new("The question is longer than 1000 characters", "Question");
			if (i.Days < 1 || i.Days > maxDays) return new("The access lasts between 1 and {0} days", "Days", new object[] { maxDays });
			var by = (i.ConsentBy ?? "").Trim();
			if (by.Length < 3) return new("Write who gave the consent", "ConsentBy");
			if (by.Length > 200) return new("The name is longer than 200 characters", "ConsentBy");
			if (!HospitalConsentRelation.All.Contains(i.ConsentRelation ?? "")) return new("Choose who gave the consent", "ConsentRelation");
			if (!i.ConsentGiven) return new("The record is shared only with the consent of the patient or the person who speaks for them", "ConsentGiven");
			return null;
		}

		public static HospitalConsultRefusal? SettingsRefusal(HospitalConsultSettingsInput i)
		{
			if (i.DefaultFee < 0 || i.DefaultFee > 1_000_000m) return new("The fee is between 0 and 1,000,000", "DefaultFee");
			if (i.MaxDays < 1 || i.MaxDays > MaxAllowedDays) return new("The longest access is between 1 and {0} days", "MaxDays", new object[] { MaxAllowedDays });
			if (i.IdleMinutes < HospitalConsultSessionIdle.MinMinutes || i.IdleMinutes > HospitalConsultSessionIdle.MaxMinutes)
				return new("An idle remote exam ends after {0} to {1} minutes", "IdleMinutes", new object[] { HospitalConsultSessionIdle.MinMinutes, HospitalConsultSessionIdle.MaxMinutes });
			return null;
		}

		public static HospitalConsultRefusal? ConsultantRefusal(HospitalConsultantInput i, bool hasSignIn)
		{
			var n = (i.Name ?? "").Trim();
			if (n.Length < 3) return new("Write the consultant's name", "Name");
			if (n.Length > 200 || (i.NameEn ?? "").Trim().Length > 200) return new("The name is longer than 200 characters", "Name");
			if ((i.Country ?? "").Trim().Length == 0) return new("Write the country the consultant works in", "Country");
			if (i.Fee is decimal f && (f < 0 || f > 1_000_000m)) return new("The fee is between 0 and 1,000,000", "Fee");
			if (!string.IsNullOrWhiteSpace(i.Email) && !HospitalPortalPasswordRules.LooksLikeEmail(i.Email)) return new("This is not an email address", "Email");
			if (!hasSignIn && !string.IsNullOrWhiteSpace(i.UserName) && i.UserName.Trim().Length < 4) return new("A user name has at least 4 characters", "UserName");
			if (!hasSignIn && !string.IsNullOrWhiteSpace(i.UserName) && string.IsNullOrEmpty(i.Password)) return new("Choose a password", "Password");
			return null;
		}

		public static HospitalConsultRefusal? OpinionRefusal(string? body)
		{
			var b = (body ?? "").Trim();
			if (b.Length < 10) return new("Write your opinion (at least 10 characters)", "Body");
			if (b.Length > 4000) return new("The opinion is longer than 4000 characters", "Body");
			return null;
		}

		/// Accepting needs nothing more; declining says why (the consultant reads it).
		public static HospitalConsultRefusal? DecideRefusal(string status, bool accept, string? note)
		{
			if (status != HospitalConsultOpinionStatus.Pending) return new("This opinion was already decided", null);
			var n = (note ?? "").Trim();
			if (!accept && n.Length < 5) return new("Write why the opinion is declined (at least 5 characters)", "Note");
			if (n.Length > 400) return new("The note is longer than 400 characters", "Note");
			return null;
		}

		public static HospitalConsultRefusal? RevokeRefusal(HospitalConsultGrant g, string? reason)
		{
			if (g.RevokedAt != null) return new("This access was already ended", null);
			var r = (reason ?? "").Trim();
			if (r.Length < 5) return new("Write why the access ends (at least 5 characters)", "Reason");
			if (r.Length > 400) return new("The reason is longer than 400 characters", "Reason");
			return null;
		}

		private static string Clip(string? s, int n) { var t = (s ?? "").Trim(); return t.Length > n ? t[..n] : t; }
		internal static string? ClipOrNull(string? s, int n) => string.IsNullOrWhiteSpace(s) ? null : Clip(s, n);
		internal static string ClipReq(string? s, int n) => Clip(s, n);
	}

	public sealed class HospitalExternalConsultService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly UserManager<Users>? _users;

		/// Without sign-ins (the tests, the assistant): creating a consultant's sign-in and checking a password are refused.
		public HospitalExternalConsultService(CrossDbContext db, IHospitalAccessService access) { _db = db; _access = access; }

		/// The container's: a required UserManager (an optional one is never injected — it stays null).
		[Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
		public HospitalExternalConsultService(CrossDbContext db, IHospitalAccessService access, UserManager<Users> users) { _db = db; _access = access; _users = users; }

		private IQueryable<HospitalConsultant> Consultants(int co) => _db.Set<HospitalConsultant>().Where(x => x.CompanyId == co);
		private IQueryable<HospitalConsultGrant> Grants(int co) => _db.Set<HospitalConsultGrant>().Where(x => x.CompanyId == co);
		private IQueryable<HospitalConsultOpinion> Opinions(int co) => _db.Set<HospitalConsultOpinion>().Where(x => x.CompanyId == co);
		private IQueryable<HospitalConsultRead> Reads(int co) => _db.Set<HospitalConsultRead>().Where(x => x.CompanyId == co);

		private static bool Missing(Microsoft.Data.SqlClient.SqlException ex) => ex.Number == 208;

		/// The tables exist (SQL-116 applied).
		public async Task<bool> ReadyAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			try { await _db.Set<HospitalConsultSetting>().AsNoTracking().Where(s => s.CompanyId == ctx.CompanyId).AnyAsync(ct); await Reads(ctx.CompanyId).AnyAsync(ct); return true; }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return false; }
		}

		// ------------------------------------------------------------------ settings (manage)
		public async Task<HospitalConsultSetting> SettingsAsync(BusinessContext ctx, CancellationToken ct = default) =>
			await _db.Set<HospitalConsultSetting>().AsNoTracking().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId, ct)
			?? new HospitalConsultSetting { CompanyId = ctx.CompanyId };

		/// Saves the fee rule and the longest window; the change and its reason go to the security log.
		public async Task<HospitalConsultRefusal?> SaveSettingsAsync(BusinessContext ctx, HospitalConsultSettingsInput i, string? ip, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return new("forbidden", null);
			if (HospitalConsultRules.SettingsRefusal(i) is { } bad) return bad;
			var row = await _db.Set<HospitalConsultSetting>().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId, ct);
			var inv = System.Globalization.CultureInfo.InvariantCulture;
			var changes = CrossBuy.BL.Platform.ControlChangeAudit.Diff(
				new("ConsultPaid", row?.Paid.ToString() ?? "False", i.Paid.ToString()),
				new("ConsultDefaultFee", (row?.DefaultFee ?? 0m).ToString("0.###", inv), i.DefaultFee.ToString("0.###", inv)),
				new("ConsultMaxDays", (row?.MaxDays ?? 14).ToString(inv), i.MaxDays.ToString(inv)),
				new("ConsultIdleMinutes", (row?.IdleMinutes ?? HospitalConsultSessionIdle.DefaultMinutes).ToString(inv), i.IdleMinutes.ToString(inv)));
			if (changes.Count == 0) return null;
			if (CrossBuy.BL.Platform.ControlChangeAudit.ReasonRefusal(i.Reason) is { } why) return new("reason", "Reason", null, why);
			if (row == null) { row = new HospitalConsultSetting { CompanyId = ctx.CompanyId }; _db.Add(row); }
			row.Paid = i.Paid; row.DefaultFee = i.DefaultFee; row.MaxDays = i.MaxDays; row.IdleMinutes = i.IdleMinutes; row.UpdatedAt = nowUtc; row.UpdatedByEmployeeId = ctx.EmployeeId;
			_db.SecurityAuditLog.Add(CrossBuy.BL.Platform.ControlChangeAudit.Entry(ctx.CompanyId, "HospitalConsultSettings", ctx.EmployeeId, null, changes, i.Reason, ip));
			await _db.SaveChangesAsync(ct);
			return null;
		}

		// ------------------------------------------------------------------ consultants (manage)
		public async Task<HospitalConsultPage<HospitalConsultantRow>> ConsultantsAsync(BusinessContext ctx, string? q, int page, DateTime nowUtc, CancellationToken ct = default)
		{
			var query = Consultants(ctx.CompanyId).AsNoTracking();
			if (!string.IsNullOrWhiteSpace(q))
			{
				var s = q.Trim();
				query = query.Where(c => c.Name.Contains(s) || (c.NameEn != null && c.NameEn.Contains(s)) || (c.Specialty != null && c.Specialty.Contains(s))
					|| (c.Country != null && c.Country.Contains(s)) || (c.Institution != null && c.Institution.Contains(s)));
			}
			int total = await query.CountAsync(ct);
			page = Math.Max(1, Math.Min(page, Math.Max(1, (total + HospitalConsultRules.PageSize - 1) / HospitalConsultRules.PageSize)));
			var rows = await query.OrderByDescending(c => c.IsActive).ThenBy(c => c.Name).Skip((page - 1) * HospitalConsultRules.PageSize).Take(HospitalConsultRules.PageSize).ToListAsync(ct);
			var ids = rows.Select(r => r.ID).ToList();
			var live = await Grants(ctx.CompanyId).AsNoTracking().Where(g => ids.Contains(g.ConsultantId) && g.RevokedAt == null && g.ValidFrom <= nowUtc && g.ValidTo > nowUtc)
				.GroupBy(g => g.ConsultantId).Select(x => new { x.Key, N = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
			var userIds = rows.Where(r => r.UserId != null).Select(r => r.UserId!).ToList();
			var names = await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.UserName }).ToDictionaryAsync(u => u.Id, u => u.UserName, ct);
			return new(rows.Select(r => new HospitalConsultantRow(r, r.UserId != null && names.TryGetValue(r.UserId, out var n) ? n : null, live.GetValueOrDefault(r.ID))).ToList(),
				total, page, HospitalConsultRules.PageSize);
		}

		public async Task<IReadOnlyList<HospitalConsultant>> ActiveConsultantsAsync(BusinessContext ctx, CancellationToken ct = default) =>
			await Consultants(ctx.CompanyId).AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Name).ToListAsync(ct);

		/// Adds or changes an external doctor; a new sign-in is made only while they have none.
		public async Task<(HospitalConsultRefusal? Refusal, int? Id)> SaveConsultantAsync(BusinessContext ctx, HospitalConsultantInput i, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return (new("forbidden", null), null);
			HospitalConsultant? row = null;
			if (i.Id is int id)
			{
				row = await Consultants(ctx.CompanyId).FirstOrDefaultAsync(c => c.ID == id, ct);
				if (row == null) return (new("not_found", null), null);
			}
			if (HospitalConsultRules.ConsultantRefusal(i, row?.UserId != null) is { } bad) return (bad, null);
			if (row == null) { row = new HospitalConsultant { CompanyId = ctx.CompanyId, CreatedAt = nowUtc, CreatedByEmployeeId = ctx.EmployeeId, IsActive = true }; _db.Add(row); }
			row.Name = HospitalConsultRules.ClipReq(i.Name, 200); row.NameEn = HospitalConsultRules.ClipOrNull(i.NameEn, 200);
			row.Specialty = HospitalConsultRules.ClipOrNull(i.Specialty, 200); row.Institution = HospitalConsultRules.ClipOrNull(i.Institution, 200);
			row.Country = HospitalConsultRules.ClipOrNull(i.Country, 100); row.LicenseNo = HospitalConsultRules.ClipOrNull(i.LicenseNo, 100);
			row.Email = HospitalConsultRules.ClipOrNull(i.Email, 200); row.Phone = HospitalConsultRules.ClipOrNull(i.Phone, 40); row.Fee = i.Fee;
			Users? made = null;
			if (row.UserId == null && !string.IsNullOrWhiteSpace(i.UserName))
			{
				if (_users == null) return (new("The sign-in could not be created", "UserName"), null);
				var (user, why) = await HospitalPortalIdentityService.CreateEndUserAsync(_users, i.UserName.Trim(), i.Password, row.Phone);
				if (why != null) return (new(why, why is "This user name is taken" or "This user name cannot be used" or "The sign-in could not be created" ? "UserName" : "Password"), null);
				made = user; row.UserId = user!.Id;
			}
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException) { _db.ChangeTracker.Clear(); if (made != null) await _users!.DeleteAsync(made); return (new(HospitalInsuranceService.ConcurrentChange, null), null); }
			return (null, row.ID);
		}

		/// Stops (or restores) a consultant. Stopping ends nothing by itself: the portal refuses an inactive consultant.
		public async Task<HospitalConsultRefusal?> SetActiveAsync(BusinessContext ctx, int id, bool active, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return new("forbidden", null);
			int n = await Consultants(ctx.CompanyId).Where(c => c.ID == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsActive, active), ct);
			return n == 0 ? new("not_found", null) : null;
		}

		// ------------------------------------------------------------------ grants (consult)
		public async Task<(HospitalConsultRefusal? Refusal, int? Id)> ShareAsync(BusinessContext ctx, HospitalConsultShareInput i, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Consult, null, ct) || ctx.EmployeeId is not int me) return (new("forbidden", null), null);
			var settings = await SettingsAsync(ctx, ct);
			if (HospitalConsultRules.ShareRefusal(i, settings.MaxDays) is { } bad) return (bad, null);
			var c = await Consultants(ctx.CompanyId).AsNoTracking().FirstOrDefaultAsync(x => x.ID == i.ConsultantId, ct);
			if (c == null || !c.IsActive) return (new("Choose the consultant", "ConsultantId"), null);
			if (c.UserId == null) return (new("This consultant has no sign-in yet: give them one first", "ConsultantId"), null);
			if (!await _db.HospitalPatients.AsNoTracking().AnyAsync(p => p.ID == i.PatientId && p.CompanyId == ctx.CompanyId, ct)) return (new("Choose the patient", "PatientId"), null);
			if (await Grants(ctx.CompanyId).AnyAsync(g => g.ConsultantId == c.ID && g.PatientId == i.PatientId && g.RevokedAt == null && g.ValidTo > nowUtc, ct))
				return (new("This patient is already shared with this consultant", "PatientId"), null);
			var g = new HospitalConsultGrant
			{
				CompanyId = ctx.CompanyId, ConsultantId = c.ID, PatientId = i.PatientId, Question = HospitalConsultRules.ClipReq(i.Question, 1000),
				ValidFrom = nowUtc, ValidTo = nowUtc.AddDays(i.Days), ConsentBy = HospitalConsultRules.ClipReq(i.ConsentBy, 200), ConsentRelation = i.ConsentRelation!,
				ConsentAt = nowUtc, ConsentRecordedByEmployeeId = me, RequestedByEmployeeId = me, Fee = HospitalConsultRules.FeeOf(settings, c.Fee), CreatedAt = nowUtc,
			};
			_db.Add(g);
			await _db.SaveChangesAsync(ct);
			return (null, g.ID);
		}

		public async Task<HospitalConsultRefusal?> RevokeAsync(BusinessContext ctx, int grantId, string? reason, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Consult, null, ct) || ctx.EmployeeId is not int me) return new("forbidden", null);
			var g = await Grants(ctx.CompanyId).FirstOrDefaultAsync(x => x.ID == grantId, ct);
			if (g == null) return new("not_found", null);
			if (HospitalConsultRules.RevokeRefusal(g, reason) is { } bad) return bad;
			g.RevokedAt = nowUtc; g.RevokedByEmployeeId = me; g.RevokeReason = HospitalConsultRules.ClipReq(reason, 400);
			await _db.SaveChangesAsync(ct);
			return null;
		}

		/// The shared patients — live first — with who, why, how often read and what came back. state: live|ended|all.
		public async Task<HospitalConsultPage<HospitalConsultGrantRow>> GrantsAsync(BusinessContext ctx, string? q, string? state, int page, DateTime nowUtc, CancellationToken ct = default)
		{
			// staff lists: a restricted file is found by its exact MRN and listed by its number (the consultant's own list,
			// MyGrantsAsync, is the grant itself: not masked)
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
			var hidden = mask.Hidden;
			var query = from g in Grants(ctx.CompanyId).AsNoTracking()
						join c in Consultants(ctx.CompanyId).AsNoTracking() on g.ConsultantId equals c.ID
						join p in _db.HospitalPatients.AsNoTracking() on g.PatientId equals p.ID
						where p.CompanyId == ctx.CompanyId
						select new { g, c, p };
			if (state == "live") query = query.Where(x => x.g.RevokedAt == null && x.g.ValidTo > nowUtc);
			else if (state == "ended") query = query.Where(x => x.g.RevokedAt != null || x.g.ValidTo <= nowUtc);
			if (!string.IsNullOrWhiteSpace(q))
			{
				var s = q.Trim();
				query = query.Where(x => x.c.Name.Contains(s) || (x.c.NameEn != null && x.c.NameEn.Contains(s)) || (hidden.Contains(x.p.ID) ? x.p.Mrn == s
					: x.p.Name.Contains(s) || x.p.NameEn.Contains(s) || x.p.Mrn.Contains(s)));
			}
			int total = await query.CountAsync(ct);
			page = Math.Max(1, Math.Min(page, Math.Max(1, (total + HospitalConsultRules.PageSize - 1) / HospitalConsultRules.PageSize)));
			var rows = await query.OrderByDescending(x => x.g.RevokedAt == null && x.g.ValidTo > nowUtc).ThenByDescending(x => x.g.CreatedAt)
				.Skip((page - 1) * HospitalConsultRules.PageSize).Take(HospitalConsultRules.PageSize).ToListAsync(ct);
			var ids = rows.Select(r => r.g.ID).ToList();
			var reads = await Reads(ctx.CompanyId).AsNoTracking().Where(r => ids.Contains(r.GrantId)).GroupBy(r => r.GrantId)
				.Select(x => new { x.Key, N = x.Count(), Last = x.Max(r => r.At) }).ToDictionaryAsync(x => x.Key, ct);
			var ops = await Opinions(ctx.CompanyId).AsNoTracking().Where(o => ids.Contains(o.GrantId)).GroupBy(o => o.GrantId)
				.Select(x => new { x.Key, N = x.Count(), P = x.Count(o => o.Status == HospitalConsultOpinionStatus.Pending) }).ToDictionaryAsync(x => x.Key, ct);
			var empIds = rows.Select(r => r.g.RequestedByEmployeeId).Distinct().ToList();
			var emps = await EmployeeNamesAsync(empIds, ct);
			return new(rows.Select(r => new HospitalConsultGrantRow(r.g, r.c.Name, r.c.NameEn, r.c.Country, mask.Name(r.p.ID, r.p.Name), mask.NameEn(r.p.ID, r.p.NameEn!), r.p.Mrn, mask.Detail(r.p.ID, r.p.PhotoPath),
				emps.GetValueOrDefault(r.g.RequestedByEmployeeId), reads.TryGetValue(r.g.ID, out var rd) ? rd.N : 0, reads.TryGetValue(r.g.ID, out var rd2) ? rd2.Last : null,
				ops.TryGetValue(r.g.ID, out var o) ? o.N : 0, ops.TryGetValue(r.g.ID, out var o2) ? o2.P : 0)).ToList(), total, page, HospitalConsultRules.PageSize);
		}

		/// The opinions that came back — waiting for the treating doctor first.
		public async Task<HospitalConsultPage<HospitalConsultOpinionRow>> OpinionsAsync(BusinessContext ctx, string? q, int page, CancellationToken ct = default)
		{
			var mask = await HospitalNameMask.ForAsync(_db, _access, ctx, ct);
			var hidden = mask.Hidden;
			var query = from o in Opinions(ctx.CompanyId).AsNoTracking()
						join g in Grants(ctx.CompanyId).AsNoTracking() on o.GrantId equals g.ID
						join c in Consultants(ctx.CompanyId).AsNoTracking() on g.ConsultantId equals c.ID
						join p in _db.HospitalPatients.AsNoTracking() on g.PatientId equals p.ID
						where p.CompanyId == ctx.CompanyId
						select new { o, g, c, p };
			if (!string.IsNullOrWhiteSpace(q))
			{
				var s = q.Trim();
				query = query.Where(x => x.c.Name.Contains(s) || (x.c.NameEn != null && x.c.NameEn.Contains(s)) || (hidden.Contains(x.p.ID) ? x.p.Mrn == s
					: x.p.Name.Contains(s) || x.p.NameEn.Contains(s) || x.p.Mrn.Contains(s)));
			}
			int total = await query.CountAsync(ct);
			page = Math.Max(1, Math.Min(page, Math.Max(1, (total + HospitalConsultRules.PageSize - 1) / HospitalConsultRules.PageSize)));
			var rows = await query.OrderByDescending(x => x.o.Status == HospitalConsultOpinionStatus.Pending).ThenByDescending(x => x.o.CreatedAt)
				.Skip((page - 1) * HospitalConsultRules.PageSize).Take(HospitalConsultRules.PageSize).ToListAsync(ct);
			var emps = await EmployeeNamesAsync(rows.Where(r => r.o.DecidedByEmployeeId != null).Select(r => r.o.DecidedByEmployeeId!.Value).Distinct().ToList(), ct);
			return new(rows.Select(r => new HospitalConsultOpinionRow(r.o, r.g, r.c.Name, r.c.NameEn, r.c.Country, mask.Name(r.p.ID, r.p.Name), mask.NameEn(r.p.ID, r.p.NameEn!), r.p.Mrn, mask.Detail(r.p.ID, r.p.PhotoPath),
				r.o.DecidedByEmployeeId is int d ? emps.GetValueOrDefault(d) : null)).ToList(), total, page, HospitalConsultRules.PageSize);
		}

		public async Task<int> PendingOpinionsAsync(BusinessContext ctx, CancellationToken ct = default) =>
			await Opinions(ctx.CompanyId).CountAsync(o => o.Status == HospitalConsultOpinionStatus.Pending, ct);

		public async Task<HospitalConsultRefusal?> DecideAsync(BusinessContext ctx, int opinionId, bool accept, string? note, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Consult, null, ct) || ctx.EmployeeId is not int me) return new("forbidden", null);
			var o = await Opinions(ctx.CompanyId).FirstOrDefaultAsync(x => x.ID == opinionId, ct);
			if (o == null) return new("not_found", null);
			if (HospitalConsultRules.DecideRefusal(o.Status, accept, note) is { } bad) return bad;
			o.Status = accept ? HospitalConsultOpinionStatus.Accepted : HospitalConsultOpinionStatus.Declined;
			o.DecidedAt = nowUtc; o.DecidedByEmployeeId = me; o.DecisionNote = HospitalConsultRules.ClipOrNull(note, 400);
			await _db.SaveChangesAsync(ct);
			return null;
		}

		private async Task<Dictionary<int, string>> EmployeeNamesAsync(List<int> ids, CancellationToken ct)
		{
			if (ids.Count == 0) return new();
			var rows = await _db.Employee.AsNoTracking().Where(e => ids.Contains(e.ID)).Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToListAsync(ct);
			return rows.ToDictionary(e => e.ID, e => EmployeeNames.Of(e.FullName, e.FullNameEn));
		}

		// ------------------------------------------------------------------ the consultant (portal)
		/// The consultant a signed-in portal user is: active, by their user id alone.
		public Task<HospitalConsultant?> ConsultantOfAsync(string? userId, CancellationToken ct = default) =>
			string.IsNullOrEmpty(userId) ? Task.FromResult<HospitalConsultant?>(null)
				: _db.Set<HospitalConsultant>().AsNoTracking().FirstOrDefaultAsync(c => c.UserId == userId && c.IsActive, ct);

		/// Their live grants, newest first, with each patient's name and photo.
		public async Task<IReadOnlyList<(HospitalConsultGrant Grant, string Name, string NameEn, string Mrn, string? Photo, int Opinions)>> MyGrantsAsync(HospitalConsultant me, DateTime nowUtc, CancellationToken ct = default)
		{
			var rows = await (from g in Grants(me.CompanyId).AsNoTracking()
							  join p in _db.HospitalPatients.AsNoTracking() on g.PatientId equals p.ID
							  where g.ConsultantId == me.ID && g.RevokedAt == null && g.ValidFrom <= nowUtc && g.ValidTo > nowUtc && p.CompanyId == me.CompanyId
							  orderby g.CreatedAt descending
							  select new { g, p.Name, p.NameEn, p.Mrn, p.PhotoPath }).ToListAsync(ct);
			var ids = rows.Select(r => r.g.ID).ToList();
			var ops = await Opinions(me.CompanyId).AsNoTracking().Where(o => ids.Contains(o.GrantId)).GroupBy(o => o.GrantId).Select(x => new { x.Key, N = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
			return rows.Select(r => (r.g, r.Name, r.NameEn, r.Mrn, (string?)r.PhotoPath, ops.GetValueOrDefault(r.g.ID))).ToList();
		}

		/// The shared record, read-only — null unless this consultant holds a live grant on it. Every read is kept.
		public async Task<HospitalConsultRecord?> RecordAsync(HospitalConsultant me, int grantId, string? ip, DateTime nowUtc, CancellationToken ct = default)
		{
			var g = await Grants(me.CompanyId).AsNoTracking().FirstOrDefaultAsync(x => x.ID == grantId && x.ConsultantId == me.ID, ct);
			if (g == null || !HospitalConsultRules.Live(g, nowUtc)) return null;
			int co = me.CompanyId, pid = g.PatientId;
			var p = await _db.HospitalPatients.AsNoTracking().Where(x => x.ID == pid && x.CompanyId == co)
				.Select(x => new HospitalConsultPatientHead(x.ID, x.Name, x.NameEn, x.Mrn, x.Sex, x.BirthDate, x.BloodGroup, x.Allergies, x.PhotoPath)).FirstOrDefaultAsync(ct);
			if (p == null) return null;
			_db.Add(new HospitalConsultRead { CompanyId = co, GrantId = g.ID, At = nowUtc, Ip = HospitalConsultRules.ClipOrNull(ip, 45) });
			await _db.SaveChangesAsync(ct);

			var vitals = await HospitalVitalTrendRules.LoadAsync(_db, co, pid, ct);   // device linking: each set with the monitor it came from
			var obs = vitals.Observations;

			var enc = await _db.Set<HospitalEncounter>().AsNoTracking().Where(e => e.CompanyId == co && e.PatientId == pid && e.Status == HospitalEncounterStatus.Signed)
				.OrderByDescending(e => e.SignedAt).Take(20).ToListAsync(ct);
			var encIds = enc.Select(e => e.ID).ToList();
			var dx = await _db.Set<HospitalEncounterDiagnosis>().AsNoTracking().Where(d => d.CompanyId == co && encIds.Contains(d.EncounterId)).OrderBy(d => d.SortOrder).ToListAsync(ct);
			var rx = await _db.Set<HospitalPrescriptionLine>().AsNoTracking().Where(l => l.CompanyId == co && encIds.Contains(l.EncounterId)).OrderBy(l => l.SortOrder).ToListAsync(ct);
			var visits = enc.Select(e => new HospitalConsultVisit(e.ID, e.SignedAt ?? e.StartedAt, e.ChiefComplaint, e.History, e.Examination, e.PlanNote, e.BpSystolic, e.BpDiastolic, e.HeartRate,
				e.TemperatureC, e.WeightKg,
				dx.Where(d => d.EncounterId == e.ID).Select(d => (d.Code, d.Name, d.NameEn, d.IsPrimary)).ToList(),
				rx.Where(l => l.EncounterId == e.ID).Select(l => (l.Drug, l.DrugEn, l.Instructions, l.InstructionsEn, l.Quantity)).ToList())).ToList();

			var labOrders = await _db.Set<HospitalLabOrder>().AsNoTracking().Where(o => o.CompanyId == co && o.PatientId == pid && o.Status == HospitalLabStatus.Verified)
				.OrderByDescending(o => o.VerifiedAt).Take(30).ToListAsync(ct);
			var labIds = labOrders.Select(o => o.ID).ToList();
			var values = await _db.Set<HospitalLabResult>().AsNoTracking().Where(r => r.CompanyId == co && labIds.Contains(r.LabOrderId)).OrderBy(r => r.SortOrder).ToListAsync(ct);
			var labs = labOrders.Select(o => new HospitalConsultLab(o.ID, o.Name, o.NameEn, o.VerifiedAt ?? o.OrderedAt, o.IsCritical, values.Where(v => v.LabOrderId == o.ID).ToList())).ToList();

			var imaging = await _db.Set<HospitalRadOrder>().AsNoTracking().Where(o => o.CompanyId == co && o.PatientId == pid && o.Status == HospitalRadStatus.Signed)
				.OrderByDescending(o => o.SignedAt).Take(20)
				.Select(o => new HospitalConsultImaging(o.ID, o.Name, o.NameEn, o.Modality, o.SignedAt ?? o.OrderedAt, o.Findings, o.Impression, o.FindingsEn, o.ImpressionEn, o.ImpressionCategory, o.IsCritical))
				.ToListAsync(ct);

			var opinions = await Opinions(co).AsNoTracking().Where(o => o.GrantId == g.ID).OrderByDescending(o => o.CreatedAt).ToListAsync(ct);
			// SQL-117: the signed nerve function tests (none when that slice is not applied)
			var nerves = await new HospitalNerveService(_db, _access).SignedForPatientAsync(co, pid, ct);
			return new HospitalConsultRecord(g, p, obs, visits, labs, imaging, opinions, nerves, vitals);
		}

		/// The patient of a live grant of theirs (for the photo), or null.
		public async Task<int?> LivePatientOfAsync(HospitalConsultant me, int grantId, DateTime nowUtc, CancellationToken ct = default) =>
			await Grants(me.CompanyId).AsNoTracking().Where(g => g.ID == grantId && g.ConsultantId == me.ID && g.RevokedAt == null && g.ValidFrom <= nowUtc && g.ValidTo > nowUtc)
				.Select(g => (int?)g.PatientId).FirstOrDefaultAsync(ct);

		/// The consultant's answer to the question, on a live grant of theirs.
		public async Task<HospitalConsultRefusal?> SubmitOpinionAsync(HospitalConsultant me, int grantId, string? body, DateTime nowUtc, CancellationToken ct = default)
		{
			var g = await Grants(me.CompanyId).AsNoTracking().FirstOrDefaultAsync(x => x.ID == grantId && x.ConsultantId == me.ID, ct);
			if (g == null || !HospitalConsultRules.Live(g, nowUtc)) return new("not_found", null);
			if (HospitalConsultRules.OpinionRefusal(body) is { } bad) return bad;
			_db.Add(new HospitalConsultOpinion { CompanyId = me.CompanyId, GrantId = g.ID, Body = HospitalConsultRules.ClipReq(body, 4000), CreatedAt = nowUtc, Status = HospitalConsultOpinionStatus.Pending });
			await _db.SaveChangesAsync(ct);
			return null;
		}

		/// The credential check for the consultant portal: an active end user, the right password, an active consultant.
		/// The same lockout as the patient portal. Null on any failure.
		public async Task<(Users User, HospitalConsultant Consultant)?> CheckAsync(string? userName, string? password, CancellationToken ct = default)
		{
			if (_users == null || string.IsNullOrWhiteSpace(userName) || string.IsNullOrWhiteSpace(password)) return null;
			var user = await _users.FindByNameAsync(userName.Trim());
			if (user == null || !user.IsActive || !user.IsEndUser) return null;
			if (await _users.IsLockedOutAsync(user)) return null;
			if (!await _users.CheckPasswordAsync(user, password))
			{
				if (await _users.GetAccessFailedCountAsync(user) + 1 >= HospitalPortalPasswordRules.MaxFailures)
				{
					await _users.SetLockoutEnabledAsync(user, true);
					await _users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(HospitalPortalPasswordRules.LockMinutes));
					await _users.ResetAccessFailedCountAsync(user);
				}
				else await _users.AccessFailedAsync(user);
				return null;
			}
			if (await _users.GetAccessFailedCountAsync(user) > 0) await _users.ResetAccessFailedCountAsync(user);
			var c = await ConsultantOfAsync(user.Id, ct);
			return c == null ? null : (user, c);
		}
	}
}
