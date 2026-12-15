using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	public sealed class HospitalRootCanalOpenInput
	{
		public int PatientId { get; set; }
		public int Tooth { get; set; }
		public string PulpDiagnosis { get; set; } = "";
		public string PeriapicalDiagnosis { get; set; } = "";
		public int? PlanLineId { get; set; }
		public int? PractitionerId { get; set; }
		public string? Note { get; set; }
	}

	public sealed class HospitalRootCanalLineInput
	{
		public string Canal { get; set; } = "";
		public decimal? WorkingLength { get; set; }
		public string? ReferencePoint { get; set; }
		public string? LengthBy { get; set; }
		public int? FileSize { get; set; }
		public int? Taper { get; set; }
	}

	public sealed class HospitalRootCanalCloseInput
	{
		public string? Method { get; set; }
		public string? Sealer { get; set; }
		public string? Reason { get; set; }
		public string? Note { get; set; }
	}

	/// One root canal treatment of a tooth, with its canals in the tooth's order.
	public sealed record HospitalRootCanalView(HospitalRootCanalRecord Record, IReadOnlyList<HospitalRootCanalLine> Canals, HospitalDentist? By);

	/// Dental phase 1d: the root canal record of a tooth (opened with its diagnosis, canals measured over the visits, filled
	/// or abandoned). A filled or abandoned treatment is closed: it is no longer edited; a later one is a new record.
	public sealed partial class HospitalDentalCasesService
	{
		private IQueryable<HospitalRootCanalRecord> RcRecords(BusinessContext ctx) => _db.Set<HospitalRootCanalRecord>().Where(x => x.CompanyId == ctx.CompanyId);
		private IQueryable<HospitalRootCanalLine> RcLines(BusinessContext ctx) => _db.Set<HospitalRootCanalLine>().Where(x => x.CompanyId == ctx.CompanyId);

		/// Every root canal treatment of the tooth, the latest first.
		public async Task<IReadOnlyList<HospitalRootCanalView>> RootCanalsOfToothAsync(BusinessContext ctx, int patientId, int tooth, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Read, ct)) return Array.Empty<HospitalRootCanalView>();
			var recs = await RcRecords(ctx).AsNoTracking().Where(r => r.PatientId == patientId && r.Tooth == tooth).OrderByDescending(r => r.OpenedAt).ToListAsync(ct);
			if (recs.Count == 0) return Array.Empty<HospitalRootCanalView>();
			var ids = recs.Select(r => r.ID).ToList();
			var canals = await RcLines(ctx).AsNoTracking().Where(c => ids.Contains(c.RecordId)).ToListAsync(ct);
			var dentists = (await _dental.DentistsAsync(ctx, ct)).ToDictionary(d => d.Id);
			var order = HospitalRootCanalNames.All.ToList();
			return recs.Select(r => new HospitalRootCanalView(r, canals.Where(c => c.RecordId == r.ID).OrderBy(c => order.IndexOf(c.Canal)).ToList(),
				r.PractitionerId is int p && dentists.TryGetValue(p, out var d) ? d : null)).ToList();
		}

		/// The teeth of a patient with a root canal treatment still open (the chart marks them).
		public async Task<IReadOnlyList<int>> OpenRootCanalTeethAsync(BusinessContext ctx, int patientId, CancellationToken ct = default) =>
			await RcRecords(ctx).AsNoTracking().Where(r => r.PatientId == patientId && r.Status == HospitalRootCanalStatus.Open).Select(r => r.Tooth).ToListAsync(ct);

		public async Task<HospitalResult> OpenRootCanalAsync(BusinessContext ctx, HospitalRootCanalOpenInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			if (employeeId is not int by) return HospitalResult.Fail("forbidden");
			if (!await _db.HospitalPatients.AnyAsync(p => p.ID == input.PatientId && p.CompanyId == ctx.CompanyId, ct)) return HospitalResult.Fail("not_found");
			if (!HospitalDentalRules.IsTooth(input.Tooth)) return HospitalResult.Fail("Choose the tooth");
			if (!HospitalRootCanalPulp.All.Contains(input.PulpDiagnosis)) return HospitalResult.Fail("Choose the pulp's diagnosis");
			if (!HospitalRootCanalPeriapical.All.Contains(input.PeriapicalDiagnosis)) return HospitalResult.Fail("Choose the periapical diagnosis");
			if (input.PlanLineId is int pl && !await (from l in _db.Set<HospitalDentalPlanLine>() join p in _db.Set<HospitalDentalPlan>() on l.PlanId equals p.ID
													where l.ID == pl && l.CompanyId == ctx.CompanyId && p.PatientId == input.PatientId && l.Tooth == input.Tooth select l.ID).AnyAsync(ct))
				return HospitalResult.Fail("not_found");
			if (input.PractitionerId is int pr && !await _db.HospitalPractitioners.AnyAsync(x => x.ID == pr && x.CompanyId == ctx.CompanyId, ct)) return HospitalResult.Fail("not_found");
			if (await RcRecords(ctx).AnyAsync(r => r.PatientId == input.PatientId && r.Tooth == input.Tooth && r.Status == HospitalRootCanalStatus.Open, ct))
				return HospitalResult.Fail("This tooth already has a root canal treatment open");
			var rec = new HospitalRootCanalRecord
			{
				CompanyId = ctx.CompanyId, PatientId = input.PatientId, Tooth = input.Tooth, PlanLineId = input.PlanLineId, PractitionerId = input.PractitionerId,
				PulpDiagnosis = input.PulpDiagnosis, PeriapicalDiagnosis = input.PeriapicalDiagnosis, Note = Clip(input.Note, 1000), OpenedAt = nowUtc, OpenedByEmployeeId = by,
			};
			await using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
			_db.Add(rec);
			var r1 = await SaveAsync(ct);
			if (!r1.Ok) return r1;
			// the canals the tooth usually has, to be measured (the dentist adds an MB2 or removes one the tooth lacks)
			foreach (var c in HospitalRootCanalRules.UsualCanals(input.Tooth))
				_db.Add(new HospitalRootCanalLine { CompanyId = ctx.CompanyId, RecordId = rec.ID, Canal = c, RecordedAt = nowUtc, RecordedByEmployeeId = by });
			var r2 = await SaveAsync(ct);
			if (!r2.Ok) return r2;
			if (tx != null) await tx.CommitAsync(ct);
			return HospitalResult.Success(rec.ID);
		}

		private async Task<HospitalRootCanalRecord?> OpenRecordAsync(BusinessContext ctx, int recordId, CancellationToken ct) =>
			await RcRecords(ctx).FirstOrDefaultAsync(r => r.ID == recordId && r.Status == HospitalRootCanalStatus.Open, ct);

		/// A canal's working length and master file, as measured (a canal not yet on the record is added).
		public async Task<HospitalResult> SaveRootCanalLineAsync(BusinessContext ctx, int recordId, HospitalRootCanalLineInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			if (employeeId is not int by) return HospitalResult.Fail("forbidden");
			var rec = await OpenRecordAsync(ctx, recordId, ct);
			if (rec == null) return HospitalResult.Fail("This root canal treatment is closed");
			var (why, _) = HospitalRootCanalRules.CanalRefusal(input.Canal, input.WorkingLength, input.LengthBy, input.FileSize, input.Taper);
			if (why != null) return HospitalResult.Fail(why);
			var c = await RcLines(ctx).FirstOrDefaultAsync(x => x.RecordId == recordId && x.Canal == input.Canal, ct);
			if (c == null) { c = new HospitalRootCanalLine { CompanyId = ctx.CompanyId, RecordId = recordId, Canal = input.Canal }; _db.Add(c); }
			c.WorkingLength = input.WorkingLength; c.ReferencePoint = Clip(input.ReferencePoint, 30); c.LengthBy = input.WorkingLength == null ? null : input.LengthBy;
			c.FileSize = input.FileSize; c.Taper = input.FileSize == null ? null : input.Taper; c.RecordedAt = nowUtc; c.RecordedByEmployeeId = by;
			rec.UpdatedAt = nowUtc; rec.UpdatedByEmployeeId = by;
			var r = await SaveAsync(ct);
			return r.Ok ? HospitalResult.Success(c.ID) : r;
		}

		/// A canal the tooth turned out not to have, taken off the open treatment.
		public async Task<HospitalResult> RemoveRootCanalLineAsync(BusinessContext ctx, int recordId, string canal, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			var rec = await OpenRecordAsync(ctx, recordId, ct);
			if (rec == null) return HospitalResult.Fail("This root canal treatment is closed");
			var c = await RcLines(ctx).FirstOrDefaultAsync(x => x.RecordId == recordId && x.Canal == canal, ct);
			if (c == null) return HospitalResult.Fail("not_found");
			_db.Remove(c);
			rec.UpdatedAt = nowUtc; rec.UpdatedByEmployeeId = employeeId;
			return await SaveAsync(ct);
		}

		/// The canals filled: every canal measured and given its master file; the treatment closes.
		public async Task<HospitalResult> FillRootCanalAsync(BusinessContext ctx, int recordId, HospitalRootCanalCloseInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			var rec = await OpenRecordAsync(ctx, recordId, ct);
			if (rec == null) return HospitalResult.Fail("This root canal treatment is closed");
			if (input.Method == null || !HospitalRootCanalObturation.All.Contains(input.Method)) return HospitalResult.Fail("Choose how the canals were filled");
			var canals = await RcLines(ctx).Where(x => x.RecordId == recordId).ToListAsync(ct);
			if (HospitalRootCanalRules.ObturationRefusal(canals) is string why) return HospitalResult.Fail(why);
			foreach (var c in canals) c.Obturated = true;
			// the chart shows the tooth's root canal as done here (the same save: the record and the mark land together)
			var shown = await _db.Set<HospitalDentalFinding>().AnyAsync(f => f.CompanyId == ctx.CompanyId && f.PatientId == rec.PatientId && f.Tooth == rec.Tooth
				&& f.Work == HospitalToothWork.RootCanal && f.VoidedAt == null && (f.Status == HospitalDentalMark.Completed || f.Status == HospitalDentalMark.Existing), ct);
			if (HospitalRootCanalRules.MarksTheChartWhenFilled(rec.PlanLineId, shown))
				_db.Add(new HospitalDentalFinding
				{
					CompanyId = ctx.CompanyId, PatientId = rec.PatientId, Tooth = rec.Tooth, Work = HospitalToothWork.RootCanal, Status = HospitalDentalMark.Completed,
					PractitionerId = rec.PractitionerId, RecordedAt = nowUtc, RecordedByEmployeeId = employeeId, CompletedAt = nowUtc,
				});
			rec.Status = HospitalRootCanalStatus.Obturated; rec.ObturationMethod = input.Method; rec.Sealer = Clip(input.Sealer, 60); rec.ObturatedAt = nowUtc;
			if (Clip(input.Note, 1000) is string note) rec.Note = note;
			rec.UpdatedAt = nowUtc; rec.UpdatedByEmployeeId = employeeId;
			return await SaveAsync(ct);
		}

		/// The treatment stopped before the canals were filled (referred, the tooth extracted); why is kept.
		public async Task<HospitalResult> StopRootCanalAsync(BusinessContext ctx, int recordId, HospitalRootCanalCloseInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await Can(ctx, HospitalActions.Consult, ct)) return HospitalResult.Fail("forbidden");
			var rec = await OpenRecordAsync(ctx, recordId, ct);
			if (rec == null) return HospitalResult.Fail("This root canal treatment is closed");
			if (Clip(input.Reason, 300) is not string reason) return HospitalResult.Fail("Say why the treatment stops");
			rec.Status = HospitalRootCanalStatus.Abandoned; rec.ClosedReason = reason; rec.UpdatedAt = nowUtc; rec.UpdatedByEmployeeId = employeeId;
			return await SaveAsync(ct);
		}
	}
}
