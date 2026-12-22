using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL SQL-125 — watching a transfusion (assessment report, Phase A: "the transfusion starts with two scans,
	// then nothing is recorded"). The minimum the BCSH guideline on the administration of blood components asks, for
	// every bag:
	//   · before the start: pulse, blood pressure, temperature and respiration, no more than 60 minutes before;
	//   · 15 minutes after the start: pulse, blood pressure and temperature;
	//   · after the end: pulse, blood pressure and temperature, no more than 60 minutes after;
	//   · a suspected reaction: the full set, and what the patient shows.
	// A suspected reaction STOPS the bag in the same save, and the blood bank that issued it and the doctor who asked for
	// it are told at once. The sets live apart from the routine observations (the guideline asks for that); no number
	// here decides that a reaction is happening — the nurse at the bedside does, and the guideline gives no threshold.
	// ==========================================================================================
	public sealed class HospitalTransfusionCheckInput
	{
		public string Phase { get; set; } = "";
		public int? Pulse { get; set; }
		public int? SystolicBp { get; set; }
		public int? DiastolicBp { get; set; }
		public decimal? TempC { get; set; }
		public int? RespRate { get; set; }
		public List<string>? Symptoms { get; set; }
		public string? Note { get; set; }
	}

	public static class HospitalTransfusionState
	{
		public const string Done = "Done";
		public const string Due = "Due";
		public const string Missed = "Missed";
		public const string Waiting = "Waiting";
	}

	public static class HospitalTransfusionRules
	{
		public static readonly TimeSpan BeforeWindow = TimeSpan.FromMinutes(60);
		public static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(15);
		public static readonly TimeSpan AfterWindow = TimeSpan.FromMinutes(60);

		public const string ChoosePhase = "Choose which observations these are";
		public const string NeedPulse = "Enter the pulse";
		public const string NeedBp = "Enter the blood pressure";
		public const string NeedTemp = "Enter the temperature";
		public const string NeedResp = "Enter the respiration";
		public const string NeedSign = "Tick what the patient shows";
		public const string NeedNote = "Write what the other sign is";
		public const string AfterStart = "The transfusion has started: the set before it is taken before the start";
		public const string StartFirst = "Start the transfusion first";
		public const string EndFirst = "End the transfusion first";
		public const string HasEnded = "This transfusion has ended";
		public const string Already = "These observations are already recorded";
		public const string NotRunning = "Only a running transfusion is ended";

		/// The guideline's minimum per set: respiration before the start and at a reaction; pulse, pressure, temperature always.
		public static bool NeedsResp(string phase) => phase is HospitalTransfusionPhase.Before or HospitalTransfusionPhase.Reaction;

		/// What is wrong with the set itself (the field it is about is the key). Symptoms are kept only at a reaction.
		public static string? Refusal(HospitalTransfusionCheckInput i)
		{
			if (!HospitalTransfusionPhase.All.Contains(i.Phase)) return ChoosePhase;
			if (i.Pulse is null) return NeedPulse;
			if (i.SystolicBp is null || i.DiastolicBp is null) return NeedBp;
			if (i.TempC is null) return NeedTemp;
			if (NeedsResp(i.Phase) && i.RespRate is null) return NeedResp;
			// the same ranges as every other observation on the ward
			if (HospitalNews2Rules.Refusal(new HospitalObservationInput { HeartRate = i.Pulse, SystolicBp = i.SystolicBp, DiastolicBp = i.DiastolicBp, TempC = i.TempC, RespRate = i.RespRate }) is string range) return range;
			i.Note = string.IsNullOrWhiteSpace(i.Note) ? null : i.Note.Trim()[..Math.Min(300, i.Note.Trim().Length)];
			if (i.Phase != HospitalTransfusionPhase.Reaction) { i.Symptoms = null; return null; }
			var s = (i.Symptoms ?? new List<string>()).Distinct().ToList();
			if (s.Count == 0 || s.Any(x => !HospitalTransfusionSymptom.All.Contains(x))) return NeedSign;
			if (s.Contains(HospitalTransfusionSymptom.Other) && i.Note == null) return NeedNote;
			i.Symptoms = s;
			return null;
		}

		/// Whether this set may be taken now, given where the bag is and what was taken for it.
		public static string? WhenRefusal(string phase, DateTime? startedAt, DateTime? endedAt, IEnumerable<(string Phase, DateTime At)> taken, DateTime nowUtc)
		{
			var t = taken.ToList();
			switch (phase)
			{
				case HospitalTransfusionPhase.Before:
					if (startedAt != null) return AfterStart;
					// a set older than the hour no longer counts, so a new one may be taken
					return t.Any(x => x.Phase == phase && nowUtc - x.At <= BeforeWindow) ? Already : null;
				case HospitalTransfusionPhase.Start15:
					if (startedAt == null) return StartFirst;
					if (endedAt != null) return HasEnded;
					return t.Any(x => x.Phase == phase) ? Already : null;
				case HospitalTransfusionPhase.End:
					if (endedAt == null) return EndFirst;
					return t.Any(x => x.Phase == phase) ? Already : null;
				default:
					return startedAt == null ? StartFirst : null;   // a reaction: any time after the start, again if it comes again
			}
		}

		/// Where each of the three sets stands for one bag: Done, Due (now), Missed (its window has passed), Waiting.
		public static IReadOnlyList<(string Phase, string State)> Plan(DateTime? startedAt, DateTime? endedAt, IEnumerable<(string Phase, DateTime At)> taken, DateTime nowUtc)
		{
			var t = taken.ToList();
			string before = startedAt is DateTime s
				? (t.Any(x => x.Phase == HospitalTransfusionPhase.Before && x.At <= s && s - x.At <= BeforeWindow) ? HospitalTransfusionState.Done : HospitalTransfusionState.Missed)
				: (t.Any(x => x.Phase == HospitalTransfusionPhase.Before && nowUtc - x.At <= BeforeWindow) ? HospitalTransfusionState.Done : HospitalTransfusionState.Due);
			// once the bag has ended the 15-minute set can no longer be taken (WhenRefusal), so it is missed — even when the bag
			// was stopped before its fifteenth minute
			string first = t.Any(x => x.Phase == HospitalTransfusionPhase.Start15) ? HospitalTransfusionState.Done
				: startedAt is not DateTime s2 ? HospitalTransfusionState.Waiting
				: endedAt != null ? HospitalTransfusionState.Missed
				: nowUtc < s2 + FirstCheck ? HospitalTransfusionState.Waiting : HospitalTransfusionState.Due;
			string end = t.Any(x => x.Phase == HospitalTransfusionPhase.End) ? HospitalTransfusionState.Done
				: endedAt is not DateTime e ? HospitalTransfusionState.Waiting
				: nowUtc - e <= AfterWindow ? HospitalTransfusionState.Due : HospitalTransfusionState.Missed;
			return new[] { (HospitalTransfusionPhase.Before, before), (HospitalTransfusionPhase.Start15, first), (HospitalTransfusionPhase.End, end) };
		}

		/// A suspected reaction stops a bag still running (one already ended stays as it ended).
		public static bool Stops(string phase, DateTime? endedAt) => phase == HospitalTransfusionPhase.Reaction && endedAt == null;

		public static string DedupKey(int checkId) => "hospital_tx_reaction:" + checkId;
	}

	public sealed class HospitalTransfusionMonitor
	{
		public const string NotificationType = "hospital_tx_reaction";
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly INotificationService? _notify;
		public HospitalTransfusionMonitor(CrossDbContext db, IHospitalAccessService access, INotificationService? notify = null) { _db = db; _access = access; _notify = notify; }

		private static readonly IReadOnlyDictionary<string, (string Ar, string En)> Signs = new Dictionary<string, (string, string)>
		{
			[HospitalTransfusionSymptom.Shivering] = ("رعشة", "shivering"), [HospitalTransfusionSymptom.Rash] = ("طفح", "rash"),
			[HospitalTransfusionSymptom.Flushing] = ("احمرار", "flushing"), [HospitalTransfusionSymptom.Breathless] = ("ضيق نفس", "shortness of breath"),
			[HospitalTransfusionSymptom.SitePain] = ("ألم مكان النقل", "pain at the site"), [HospitalTransfusionSymptom.LoinPain] = ("ألم في الخاصرة", "loin pain"),
			[HospitalTransfusionSymptom.Other] = ("علامة أخرى", "another sign"),
		};

		/// The sets of each bag, oldest first, for the board.
		public async Task<IReadOnlyDictionary<int, List<HospitalTransfusionCheck>>> ChecksAsync(BusinessContext ctx, IReadOnlyCollection<int> unitIds, CancellationToken ct = default)
		{
			if (unitIds.Count == 0) return new Dictionary<int, List<HospitalTransfusionCheck>>();
			var rows = await _db.Set<HospitalTransfusionCheck>().AsNoTracking().Where(c => c.CompanyId == ctx.CompanyId && unitIds.Contains(c.UnitId)).OrderBy(c => c.TakenAt).ToListAsync(ct);
			return rows.GroupBy(c => c.UnitId).ToDictionary(g => g.Key, g => g.ToList());
		}

		/// One set for one issued bag. A reaction stops the bag in the same save and tells the blood bank and the doctor.
		public async Task<HospitalResult> RecordAsync(BusinessContext ctx, int unitId, HospitalTransfusionCheckInput input, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Admit, null, ct)) return HospitalResult.Fail("forbidden");
			var u = await _db.Set<HospitalBloodUnit>().FirstOrDefaultAsync(x => x.ID == unitId && x.CompanyId == ctx.CompanyId, ct);
			if (u == null || u.RequestId == null || u.Status != HospitalBloodUnitStatus.Issued) return HospitalResult.Fail("not_found");
			if (HospitalTransfusionRules.Refusal(input) is string why) return HospitalResult.Fail(why);
			var taken = await _db.Set<HospitalTransfusionCheck>().AsNoTracking().Where(c => c.CompanyId == ctx.CompanyId && c.UnitId == u.ID).Select(c => new { c.Phase, c.TakenAt }).ToListAsync(ct);
			if (HospitalTransfusionRules.WhenRefusal(input.Phase, u.TransfusedAt, u.TransfusionEndedAt, taken.Select(x => (x.Phase, x.TakenAt)), nowUtc) is string when) return HospitalResult.Fail(when);
			var req = await _db.Set<HospitalTransfusionRequest>().AsNoTracking().FirstAsync(r => r.ID == u.RequestId && r.CompanyId == ctx.CompanyId, ct);
			var row = new HospitalTransfusionCheck
			{
				CompanyId = ctx.CompanyId, UnitId = u.ID, PatientId = req.PatientId, Phase = input.Phase, Pulse = input.Pulse, SystolicBp = input.SystolicBp, DiastolicBp = input.DiastolicBp,
				TempC = input.TempC, RespRate = input.RespRate, Symptoms = input.Symptoms == null ? null : string.Join(",", input.Symptoms), Note = input.Note, TakenAt = nowUtc, TakenByEmployeeId = employeeId,
			};
			_db.Add(row);
			bool stops = HospitalTransfusionRules.Stops(input.Phase, u.TransfusionEndedAt);
			if (stops) { u.TransfusionEndedAt = nowUtc; u.TransfusionEndedByEmployeeId = employeeId; u.TransfusionStopped = true; }
			await _db.SaveChangesAsync(ct);
			if (input.Phase == HospitalTransfusionPhase.Reaction) await TellAsync(ctx, u, req, row, stops, ct);
			return HospitalResult.Success(row.ID);
		}

		/// The bag has run through: its end is recorded, and the set after it falls due (within the hour).
		public async Task<HospitalResult> EndAsync(BusinessContext ctx, int unitId, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Admit, null, ct)) return HospitalResult.Fail("forbidden");
			var u = await _db.Set<HospitalBloodUnit>().FirstOrDefaultAsync(x => x.ID == unitId && x.CompanyId == ctx.CompanyId, ct);
			if (u == null || u.RequestId == null) return HospitalResult.Fail("not_found");
			if (u.Status != HospitalBloodUnitStatus.Issued || u.TransfusedAt == null || u.TransfusionEndedAt != null) return HospitalResult.Fail(HospitalTransfusionRules.NotRunning);
			u.TransfusionEndedAt = nowUtc; u.TransfusionEndedByEmployeeId = employeeId;
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success(u.ID);
		}

		/// The blood bank that issued the bag and the doctor who asked for it — each once per reaction.
		private async Task TellAsync(BusinessContext ctx, HospitalBloodUnit u, HospitalTransfusionRequest req, HospitalTransfusionCheck c, bool stopped, CancellationToken ct)
		{
			if (_notify == null) return;
			var to = new[] { req.IssuedByEmployeeId, req.RequestedByEmployeeId }.OfType<int>().Distinct().ToList();
			if (to.Count == 0) return;
			var p = await _db.HospitalPatients.AsNoTracking().Where(x => x.ID == req.PatientId && x.CompanyId == ctx.CompanyId).Select(x => new { x.Name, x.NameEn, x.Mrn }).FirstAsync(ct);
			var signs = (c.Symptoms ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Where(Signs.ContainsKey).ToList();
			string ar = $"الكيس {u.UnitNo} للمريض {p.Name} ({p.Mrn}): {string.Join("، ", signs.Select(s => Signs[s].Ar))}." + (stopped ? " أُوقف النقل." : ""),
				en = $"Bag {u.UnitNo} for {(string.IsNullOrWhiteSpace(p.NameEn) ? p.Name : p.NameEn)} ({p.Mrn}): {string.Join(", ", signs.Select(s => Signs[s].En))}." + (stopped ? " The transfusion was stopped." : "");
			foreach (var e in to)
				await _notify.NotifyAsync(e, "اشتباه تفاعل لنقل الدم", "Suspected transfusion reaction", ar, en, NotificationType, u.ID, "/Hospital/BloodBank", ctx.CompanyId, c.TakenByEmployeeId,
					priority: "High", category: "hospital", dedupKey: HospitalTransfusionRules.DedupKey(c.ID) + ":" + e, icon: "ki-drop");
		}
	}
}
