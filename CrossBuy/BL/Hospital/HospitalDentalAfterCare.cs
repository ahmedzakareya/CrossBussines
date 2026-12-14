using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// Dental phase 3g — after the treatment.
	//
	//   · The care instructions the dentist writes into the signed session (H179, required there) reach the patient in
	//     the portal: "After your treatment" on the Treatment plans page, for the sessions of the last 30 days.
	//   · The desk sends one "AfterCare" SMS per session (H70 queue, template on the SMS screen). It carries NO clinical
	//     text — only that the instructions wait in the portal — so nothing medical travels by SMS.
	//   · The patient rates the session in the portal (H65 survey, kind Dental) within the survey window; a low rating
	//     opens the same follow-up a tablet survey opens.
	// ==========================================================================================
	public static class HospitalDentalAfterCareRules
	{
		public const int PortalDays = 30;
		public static string Key(int sessionId) => $"aftercare:{sessionId}";
		public const string Already = "The care-instructions message for this session was already written";
		public const string Off = "The care-instructions message is turned off on the SMS screen";
		public const string NoInstructions = "This session has no care instructions to send";
	}

	/// A session as the patient sees it: when, the dentist, the work, the instructions, and whether it may be rated now.
	public sealed record HospitalPortalAfterCare(int SessionId, string SessionNo, HospitalPortalPerson Person, DateTime At, string? Dentist, string? DentistEn,
		IReadOnlyList<string> Work, IReadOnlyList<string> WorkEn, string Instructions, bool CanRate);

	public sealed class HospitalDentalAfterCareService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		public HospitalDentalAfterCareService(CrossDbContext db, IHospitalAccessService access) { _db = db; _access = access; }

		private IQueryable<HospitalDentalSession> Sessions(BusinessContext ctx) => _db.Set<HospitalDentalSession>().Where(s => s.CompanyId == ctx.CompanyId);

		/// The sessions among these whose message was already written.
		public async Task<HashSet<int>> SentAsync(BusinessContext ctx, IReadOnlyCollection<int> sessionIds, CancellationToken ct = default)
		{
			if (sessionIds.Count == 0) return new HashSet<int>();
			var keys = sessionIds.Select(HospitalDentalAfterCareRules.Key).ToList();
			var found = await _db.Set<HospitalSmsMessage>().AsNoTracking().Where(m => m.CompanyId == ctx.CompanyId && keys.Contains(m.DedupKey)).Select(m => m.DedupKey).ToListAsync(ct);
			return sessionIds.Where(id => found.Contains(HospitalDentalAfterCareRules.Key(id))).ToHashSet();
		}

		/// The desk tells the patient the instructions wait in the portal. Ok with the message id when it went into the
		/// queue; a message that could not be addressed (no valid mobile, no messages wanted) is refused with why.
		public async Task<HospitalResult> SendAsync(BusinessContext ctx, int sessionId, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Book, null, ct)) return HospitalResult.Fail("forbidden");
			var s = await Sessions(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == sessionId, ct);
			if (s == null) return HospitalResult.Fail("not_found");
			if (string.IsNullOrWhiteSpace(s.PostOpInstructions)) return HospitalResult.Fail(HospitalDentalAfterCareRules.NoInstructions);
			var key = HospitalDentalAfterCareRules.Key(s.ID);
			if (await _db.Set<HospitalSmsMessage>().AnyAsync(m => m.CompanyId == ctx.CompanyId && m.DedupKey == key, ct)) return HospitalResult.Fail(HospitalDentalAfterCareRules.Already);
			var id = await HospitalSmsService.QueueAsync(_db, ctx.CompanyId, s.PatientId, HospitalSmsKind.AfterCare,
				new Dictionary<string, string?> { ["date"] = HospitalSmsRules.Date(s.SessionAt.ToLocalTime()) }, "DentalSession", s.ID, key, employeeId, nowUtc, ct);
			if (id == null) return HospitalResult.Fail(HospitalDentalAfterCareRules.Off);
			var m = await _db.Set<HospitalSmsMessage>().AsNoTracking().Where(x => x.ID == id).Select(x => new { x.Status, x.Error }).FirstAsync(ct);
			return m.Status == HospitalSmsStatus.Queued ? HospitalResult.Success(id.Value) : HospitalResult.Fail(m.Error ?? HospitalDentalAfterCareRules.Off);
		}

		/// The portal: the sessions of the account's people in the last 30 days that carry instructions, newest first.
		/// rateable = the session ids the survey still takes (H65 window, not yet rated) — the caller reads them.
		public async Task<IReadOnlyList<HospitalPortalAfterCare>> ForPeopleAsync(BusinessContext ctx, IReadOnlyList<HospitalPortalPerson> people, IReadOnlySet<int> rateable,
			DateTime nowUtc, CancellationToken ct = default)
		{
			if (people.Count == 0) return Array.Empty<HospitalPortalAfterCare>();
			var ids = people.Select(p => p.PatientId).ToList();
			var since = nowUtc.AddDays(-HospitalDentalAfterCareRules.PortalDays);
			var rows = await Sessions(ctx).AsNoTracking().Where(s => ids.Contains(s.PatientId) && s.SignedAt >= since && s.PostOpInstructions != null)
				.OrderByDescending(s => s.SessionAt).Take(20).ToListAsync(ct);
			if (rows.Count == 0) return Array.Empty<HospitalPortalAfterCare>();
			var docIds = rows.Where(r => r.PractitionerId != null).Select(r => r.PractitionerId!.Value).Distinct().ToList();
			var docs = await _db.HospitalPractitioners.AsNoTracking().Where(d => d.CompanyId == ctx.CompanyId && docIds.Contains(d.ID)).ToDictionaryAsync(d => d.ID, ct);
			var sids = rows.Select(r => r.ID).ToList();
			var work = await (from l in _db.Set<HospitalDentalPlanLine>().AsNoTracking() join sv in _db.HospitalServices.AsNoTracking() on l.ServiceId equals sv.ID
							  where l.CompanyId == ctx.CompanyId && l.SessionId != null && sids.Contains(l.SessionId.Value)
							  select new { Session = l.SessionId!.Value, l.Tooth, sv.Name, sv.NameEn }).ToListAsync(ct);
			string W(string name, int? tooth) => tooth is int t ? $"{name} ({t})" : name;
			return rows.Select(r =>
			{
				var d = r.PractitionerId is int pid && docs.TryGetValue(pid, out var x) ? x : null;
				var w = work.Where(k => k.Session == r.ID).ToList();
				return new HospitalPortalAfterCare(r.ID, r.SessionNo, people.First(p => p.PatientId == r.PatientId), r.SessionAt, d?.Name, string.IsNullOrEmpty(d?.NameEn) ? d?.Name : d.NameEn,
					w.Select(k => W(k.Name, k.Tooth)).ToList(), w.Select(k => W(string.IsNullOrEmpty(k.NameEn) ? k.Name : k.NameEn, k.Tooth)).ToList(), r.PostOpInstructions!, rateable.Contains(r.ID));
			}).ToList();
		}
	}
}
