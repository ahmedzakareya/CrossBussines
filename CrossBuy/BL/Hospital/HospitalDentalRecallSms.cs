using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// DENTAL PHASE 3 — the recall message. A patient whose hygiene recall is overdue, or due within two weeks, and who
	// has no chair visit booked gets the "Recall" SMS (H70 queue, its template editable on the SMS screen). Once per due
	// date: a recall that moves on (a finished preventive visit) may be messaged again. A message that went into the
	// queue counts as a contact attempt; one that could not be addressed (no valid mobile, the patient asked for no
	// messages) is written as Skipped with why and is not an attempt. With no SMS provider connected the queue waits.
	// ==========================================================================================
	public static class HospitalDentalRecallSmsRules
	{
		public const int DaysAhead = 14;

		/// Due for the message: not booked, and overdue or due within DaysAhead.
		public static bool Due(string state, DateTime dueDate, DateTime today) => state != "Booked" && dueDate.Date <= today.Date.AddDays(DaysAhead);

		public static string Key(int recallId, DateTime dueDate) => $"recall:{recallId}:{dueDate:yyyyMMdd}";

		public const string Already = "The recall message for this due date was already written";
		public const string Off = "The recall message is turned off on the SMS screen";
		public const string NotDue = "This recall is booked or not due yet";
	}

	public sealed record HospitalRecallSmsRun(int Queued, int Skipped, int Already, int Off);

	public sealed class HospitalDentalRecallSmsService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		public HospitalDentalRecallSmsService(CrossDbContext db, IHospitalAccessService access) { _db = db; _access = access; }

		private IQueryable<HospitalDentalRecall> Recalls(BusinessContext ctx) => _db.Set<HospitalDentalRecall>().Where(r => r.CompanyId == ctx.CompanyId);

		/// The patients among these who have a chair visit booked today or later.
		private async Task<HashSet<int>> BookedAsync(BusinessContext ctx, List<int> patientIds, DateTime today, CancellationToken ct) =>
			(await (from v in _db.Set<HospitalDentalVisit>().AsNoTracking()
					join a in _db.HospitalAppointments.AsNoTracking() on v.AppointmentId equals a.ID
					where v.CompanyId == ctx.CompanyId && a.AppointmentDate >= today.Date && a.Status == HospitalAppointmentStatus.Booked && patientIds.Contains(a.PatientId)
					select a.PatientId).Distinct().ToListAsync(ct)).ToHashSet();

		/// One recall's message. Ok with the message id when it went into the queue; refused with why otherwise.
		public async Task<HospitalResult> SendAsync(BusinessContext ctx, int recallId, int? employeeId, DateTime nowUtc, DateTime today, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Book, null, ct)) return HospitalResult.Fail("forbidden");
			var r = await Recalls(ctx).AsNoTracking().FirstOrDefaultAsync(x => x.ID == recallId, ct);
			if (r == null) return HospitalResult.Fail("not_found");
			var booked = await BookedAsync(ctx, new List<int> { r.PatientId }, today, ct);
			var state = HospitalDentalPracticeRules.RecallState(r.DueDate, booked.Contains(r.PatientId) ? today : null, today);
			if (!HospitalDentalRecallSmsRules.Due(state, r.DueDate, today)) return HospitalResult.Fail(HospitalDentalRecallSmsRules.NotDue);
			var (outcome, id, why) = await OneAsync(ctx, r, employeeId, nowUtc, ct);
			return outcome == "Queued" ? HospitalResult.Success(id!.Value) : HospitalResult.Fail(why!);
		}

		/// Every recall due for the message, each once per due date.
		public async Task<HospitalRecallSmsRun?> SendAllAsync(BusinessContext ctx, int? employeeId, DateTime nowUtc, DateTime today, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Book, null, ct)) return null;
			var limit = today.Date.AddDays(HospitalDentalRecallSmsRules.DaysAhead);
			var rows = await Recalls(ctx).AsNoTracking().Where(r => r.DueDate <= limit).OrderBy(r => r.DueDate).Take(500).ToListAsync(ct);
			var booked = await BookedAsync(ctx, rows.Select(r => r.PatientId).Distinct().ToList(), today, ct);
			int q = 0, s = 0, a = 0, off = 0;
			foreach (var r in rows.Where(r => !booked.Contains(r.PatientId)))
			{
				var (outcome, _, _) = await OneAsync(ctx, r, employeeId, nowUtc, ct);
				switch (outcome) { case "Queued": q++; break; case "Skipped": s++; break; case "Already": a++; break; default: off++; break; }
			}
			return new HospitalRecallSmsRun(q, s, a, off);
		}

		private async Task<(string Outcome, int? Id, string? Why)> OneAsync(BusinessContext ctx, HospitalDentalRecall r, int? employeeId, DateTime nowUtc, CancellationToken ct)
		{
			var key = HospitalDentalRecallSmsRules.Key(r.ID, r.DueDate);
			if (await _db.Set<HospitalSmsMessage>().AnyAsync(m => m.CompanyId == ctx.CompanyId && m.DedupKey == key, ct)) return ("Already", null, HospitalDentalRecallSmsRules.Already);
			var id = await HospitalSmsService.QueueAsync(_db, ctx.CompanyId, r.PatientId, HospitalSmsKind.Recall,
				new Dictionary<string, string?> { ["date"] = HospitalSmsRules.Date(r.DueDate) }, "DentalRecall", r.ID, key, employeeId, nowUtc, ct);
			if (id == null) return ("Off", null, HospitalDentalRecallSmsRules.Off);
			var m = await _db.Set<HospitalSmsMessage>().AsNoTracking().Where(x => x.ID == id).Select(x => new { x.Status, x.Error }).FirstAsync(ct);
			if (m.Status != HospitalSmsStatus.Queued) return ("Skipped", id, m.Error ?? HospitalDentalRecallSmsRules.Off);
			// a message on its way is a contact attempt
			await Recalls(ctx).Where(x => x.ID == r.ID).ExecuteUpdateAsync(u => u.SetProperty(x => x.Attempts, x => (byte)(x.Attempts < 255 ? x.Attempts + 1 : 255))
				.SetProperty(x => x.LastContactAt, nowUtc).SetProperty(x => x.UpdatedAt, nowUtc), ct);
			return ("Queued", id, null);
		}
	}
}
