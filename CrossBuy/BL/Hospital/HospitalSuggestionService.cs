using CrossBuy.BL;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL - local-AI plan, phase 1 (docs/hospital/plan-local-ai-suggestions-2026-12-29.md): suggestions in the visit.
	// The visit screen suggests what the hospital's own rules propose - the order sets its diagnoses match, and the tests
	// the patient's care plan says are overdue. Nothing joins the visit without the doctor's click: accepting goes
	// through the consultation's own save (the same checks as typing it in), and every accept or reject is recorded with
	// its reason. Off until a manager turns it on (HospitalSuggestionSettings).
	// ==========================================================================================

	public static class HospitalSuggestionSource
	{
		public const string OrderSet = "OrderSet";
		public const string CareGap = "CareGap";
		/// Phase 2: a diagnosis code the local model picked from the note (RefId = the catalogue code's ID).
		public const string Model = "Model";
		public static readonly string[] All = { OrderSet, CareGap, Model };
	}

	public static class HospitalSuggestionRejectReason
	{
		public const string NotSuitable = "NotSuitable";
		public const string AlreadyDone = "AlreadyDone";
		public const string BetterChoice = "BetterChoice";
		public const string Other = "Other";
		public static readonly string[] All = { NotSuitable, AlreadyDone, BetterChoice, Other };
	}

	/// One open suggestion: its source and the thing it names (an order set's id, a care gap's test), the label in both
	/// languages, why it is suggested (a resource key with its arguments, and the same in English for the record), and
	/// what accepting it adds.
	public sealed record HospitalSuggestion(string Source, int RefId, string Label, string LabelEn, string ReasonKey, object[] ReasonArgs, object[] ReasonArgsEn,
		string ReasonEn, IReadOnlyList<string> Lines, IReadOnlyList<string> LinesEn)
	{
		/// Phase 2: the note's words a model suggestion rests on (null for the rules' suggestions).
		public string? Evidence { get; init; }
	}

	/// A decided suggestion with its current name in both languages (the record keeps the English name of the moment).
	public sealed record HospitalSuggestionDone(HospitalSuggestionDecision Row, string Label, string LabelEn);

	/// The visit's suggestions: on or off (NotReady = the slice is not applied), the open ones, and the ones decided.
	public sealed record HospitalSuggestionList(bool On, bool NotReady, IReadOnlyList<HospitalSuggestion> Open, IReadOnlyList<HospitalSuggestionDone> Decided, bool ModelOn = false);

	/// Phase 2: the latest measuring run of the model's diagnosis codes on signed visits.
	public sealed record HospitalSuggestionRun(int RunNo, string ModelVersion, int Visits, int Exact, int Category, int Picks, int Off, int Silent, DateTime At);

	public static class HospitalSuggestionRules
	{
		/// The rejection's refusal, or null: a known reason, and "Other" says it in words (at most 200 characters).
		public static HospitalResult? RejectRefusal(string? reason, string? note)
		{
			if (string.IsNullOrWhiteSpace(reason) || !HospitalSuggestionRejectReason.All.Contains(reason)) return HospitalResult.FailAt("reason", "Choose why the suggestion is rejected");
			if (reason == HospitalSuggestionRejectReason.Other && string.IsNullOrWhiteSpace(note)) return HospitalResult.FailAt("note", "Write why the suggestion is rejected");
			if ((note ?? "").Trim().Length > 200) return HospitalResult.FailAt("note", "The reason is longer than 200 characters");
			return null;
		}

		/// The first of the visit's diagnoses an order set's codes match, and the prefix it matched (the reason shown).
		public static (string Code, string Prefix)? MatchOf(string? setCodes, IEnumerable<string> visitCodes)
		{
			if (string.IsNullOrWhiteSpace(setCodes)) return null;
			var prefixes = setCodes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();   // as HospitalOrderSetRules.Proposes reads them
			foreach (var v in visitCodes)
			{
				var code = (v ?? "").Trim().ToUpperInvariant();
				var p = prefixes.FirstOrDefault(x => code.StartsWith(x, StringComparison.Ordinal));
				if (p != null) return (code, p);
			}
			return null;
		}

		/// Clips a text to a column's length, so a long name never fails the save.
		public static string Clip(string s, int max) => s.Length <= max ? s : s[..max];
	}

	public sealed class HospitalSuggestionService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly HospitalDiagnosisSuggester? _model;
		public HospitalSuggestionService(CrossDbContext db, IHospitalAccessService access) { _db = db; _access = access; }
		[Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
		public HospitalSuggestionService(CrossDbContext db, IHospitalAccessService access, ILocalChat chat, LocalChatOptions opt) : this(db, access) { _model = new HospitalDiagnosisSuggester(chat, opt); }
		/// The model's source needs at least this many measured visits, on the weights in use, before it may be turned on.
		public const int MinMeasured = 20, RunSize = 30;
		private IQueryable<T> Q<T>(BusinessContext ctx) where T : class => _db.Set<T>().Where(x => EF.Property<int>(x, "CompanyId") == ctx.CompanyId);
		private HospitalSpecialtyVisitService Visits => new(_db, _access);
		private HospitalClinicalFormService Forms => new(_db, _access);

		/// The company's settings; a company with no row has them off. Null when the slice is not applied.
		public async Task<HospitalSuggestionSettings?> SettingsAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			try { return await Q<HospitalSuggestionSettings>(ctx).AsNoTracking().FirstOrDefaultAsync(ct) ?? new HospitalSuggestionSettings { CompanyId = ctx.CompanyId }; }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return null; }
		}

		/// A manager turns the suggestions, or one source, on or off.
		public async Task<HospitalResult> SaveSettingsAsync(BusinessContext ctx, bool on, bool orderSets, bool careGaps, int? employeeId, DateTime nowUtc, CancellationToken ct = default, bool modelOn = false)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			if (on && !orderSets && !careGaps && !modelOn) return HospitalResult.FailAt("sources", "Keep at least one source on, or turn the suggestions off");
			// the model's source opens only on numbers: a run of at least 20 signed visits on the weights in use
			if (modelOn && !(await LastRunAsync(ctx, ct) is { } run && run.Visits >= MinMeasured && _model != null && run.ModelVersion == _model.ModelVersion))
				return HospitalResult.FailAt("sources", "Measure the model on at least {0} signed visits first", MinMeasured);
			if (await SettingsAsync(ctx, ct) == null) return HospitalResult.Fail("Suggestions are not set up yet");
			var row = await _db.Set<HospitalSuggestionSettings>().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId, ct);
			if (row == null) { row = new HospitalSuggestionSettings { CompanyId = ctx.CompanyId }; _db.Add(row); }
			row.IsOn = on; row.OrderSetsOn = orderSets; row.CareGapsOn = careGaps; row.ModelOn = modelOn; row.UpdatedAt = nowUtc; row.UpdatedByEmployeeId = employeeId;
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success();
		}

		/// The visit's suggestions: the order sets its saved diagnoses propose and the overdue care tests not on it yet,
		/// less the ones already decided in this visit.
		public async Task<HospitalSuggestionList> ListAsync(BusinessContext ctx, HospitalEncounterView visit, DateTime nowUtc, CancellationToken ct = default)
		{
			var settings = await SettingsAsync(ctx, ct);
			if (settings == null) return new(false, true, Array.Empty<HospitalSuggestion>(), Array.Empty<HospitalSuggestionDone>());
			var rows = await Q<HospitalSuggestionDecision>(ctx).AsNoTracking().Where(d => d.EncounterId == visit.Encounter.ID).OrderBy(d => d.ID).ToListAsync(ct);
			var setIds = rows.Where(d => d.Source == HospitalSuggestionSource.OrderSet).Select(d => d.RefId).ToList();
			var svcIds = rows.Where(d => d.Source == HospitalSuggestionSource.CareGap).Select(d => d.RefId).ToList();
			var dxIds = rows.Where(d => d.Source == HospitalSuggestionSource.Model).Select(d => d.RefId).ToList();
			var dxNames = dxIds.Count == 0 ? new() : await Q<HospitalDiagnosisCode>(ctx).AsNoTracking().Where(x => dxIds.Contains(x.ID)).ToDictionaryAsync(x => x.ID, x => (Name: x.Code + " " + x.Name, NameEn: x.Code + " " + x.NameEn), ct);
			var setNames = setIds.Count == 0 ? new() : await Q<HospitalOrderSet>(ctx).AsNoTracking().Where(x => setIds.Contains(x.ID)).ToDictionaryAsync(x => x.ID, x => (x.Name, x.NameEn), ct);
			var svcNames = svcIds.Count == 0 ? new() : await Q<HospitalService>(ctx).AsNoTracking().Where(x => svcIds.Contains(x.ID)).ToDictionaryAsync(x => x.ID, x => (x.Name, x.NameEn), ct);
			var decided = rows.Select(d => (d.Source == HospitalSuggestionSource.OrderSet ? setNames : d.Source == HospitalSuggestionSource.Model ? dxNames : svcNames).TryGetValue(d.RefId, out var n)
				? new HospitalSuggestionDone(d, n.Name, n.NameEn) : new HospitalSuggestionDone(d, d.Label, d.Label)).ToList();
			if (!settings.IsOn) return new(false, false, Array.Empty<HospitalSuggestion>(), decided);

			var open = new List<HospitalSuggestion>();
			var done = rows.Select(d => (d.Source, d.RefId)).ToHashSet();
			var codes = visit.Diagnoses.Select(d => d.Code).ToList();
			var ordered = (visit.Orders ?? Array.Empty<HospitalEncounterOrder>()).Where(o => o.CancelledAt == null).Select(o => o.ServiceId).ToHashSet();

			if (settings.OrderSetsOn && codes.Count > 0)
			{
				var sets = await Visits.ProposedSetsAsync(ctx, codes, ct);
				var sids = sets.SelectMany(s => s.Items).Where(i => i.ServiceId != null).Select(i => i.ServiceId!.Value).Distinct().ToList();
				var names = await Q<HospitalService>(ctx).AsNoTracking().Where(s => sids.Contains(s.ID)).ToDictionaryAsync(s => s.ID, ct);
				foreach (var s in sets.Where(s => !done.Contains((HospitalSuggestionSource.OrderSet, s.Set.ID)) && s.Items.Count > 0))
				{
					var m = HospitalSuggestionRules.MatchOf(s.Set.DiagnosisCodes, codes);
					if (m == null) continue;
					string Line(HospitalOrderSetItem i, bool en) => i.ServiceId is int sid && names.TryGetValue(sid, out var sv) ? (en ? sv.NameEn : sv.Name)
						: i.Kind == HospitalOrderSetItemKind.Medication ? string.Join(" ", new[] { i.Drug, i.Dose, i.Route, i.Hours }.Where(x => !string.IsNullOrWhiteSpace(x)))
						: ((en ? i.TitleEn ?? i.TitleAr : i.TitleAr ?? i.TitleEn) ?? "");
					open.Add(new HospitalSuggestion(HospitalSuggestionSource.OrderSet, s.Set.ID, s.Set.Name, s.Set.NameEn,
						"The visit's diagnosis {0} matches this order set ({1})", new object[] { m.Value.Code, m.Value.Prefix }, new object[] { m.Value.Code, m.Value.Prefix },
						$"The visit's diagnosis {m.Value.Code} matches this order set ({m.Value.Prefix})",
						s.Items.Select(i => Line(i, false)).ToList(), s.Items.Select(i => Line(i, true)).ToList()));
				}
			}

			if (settings.CareGapsOn)
			{
				var care = await Forms.CareAsync(ctx, visit.Encounter.PatientId, nowUtc, ct);
				var gapServices = await Visits.GapServicesAsync(ctx, care, ct);
				var ids = gapServices.Values.Distinct().ToList();
				var names = await Q<HospitalService>(ctx).AsNoTracking().Where(s => ids.Contains(s.ID)).ToDictionaryAsync(s => s.ID, ct);
				foreach (var g in care.Where(c => c.Kind == "Gap" && gapServices.ContainsKey(c.Concept.ID)))
				{
					var sid = gapServices[g.Concept.ID];
					if (ordered.Contains(sid) || done.Contains((HospitalSuggestionSource.CareGap, sid)) || open.Any(o => o.Source == HospitalSuggestionSource.CareGap && o.RefId == sid) || !names.TryGetValue(sid, out var sv)) continue;
					var (key, args, argsEn, en) = g.LastAt == null
						? ("{0}: never recorded", new object[] { g.Text }, new object[] { g.TextEn }, $"{g.TextEn}: never recorded")
						: ("{0} overdue {1} days", new object[] { g.Text, g.DaysOverdue ?? 0 }, new object[] { g.TextEn, g.DaysOverdue ?? 0 }, $"{g.TextEn} overdue {g.DaysOverdue ?? 0} days");
					open.Add(new HospitalSuggestion(HospitalSuggestionSource.CareGap, sid, sv.Name, sv.NameEn, key, args, argsEn, en, new[] { sv.Name }, new[] { sv.NameEn }));
				}
			}
			return new(true, false, open, decided, settings.ModelOn);
		}

		/// Phase 2: the codes the model picks from the visit's saved note, less the visit's own diagnoses and the codes
		/// already decided in it. Never waits for the engine to load (Starting: ask again shortly).
		public async Task<(HospitalModelState State, IReadOnlyList<HospitalSuggestion> Open)> ModelAsync(BusinessContext ctx, HospitalEncounterView visit, CancellationToken ct = default)
		{
			var none = Array.Empty<HospitalSuggestion>();
			var settings = await SettingsAsync(ctx, ct);
			if (settings == null || !settings.IsOn || !settings.ModelOn || _model == null) return (HospitalModelState.Off, none);
			var decided = await Q<HospitalSuggestionDecision>(ctx).AsNoTracking().Where(d => d.EncounterId == visit.Encounter.ID && d.Source == HospitalSuggestionSource.Model).Select(d => d.RefId).ToListAsync(ct);
			var catalogue = await Q<HospitalDiagnosisCode>(ctx).AsNoTracking().Where(c => c.IsActive).ToListAsync(ct);
			var (state, picks) = await _model.PickAsync(HospitalDiagnosisModelRules.NoteOf(visit.Encounter), catalogue, ct);
			var open = HospitalDiagnosisModelRules.StillOpen(picks, visit.Diagnoses.Select(d => d.Code), decided);
			if (state == HospitalModelState.Ok && picks.Count > 0 && open.Count == 0) return (HospitalModelState.AllSettled, none);
			return (state, open.Select(p => ModelSuggestion(p.Code, p.Evidence)).ToList());
		}

		private static HospitalSuggestion ModelSuggestion(HospitalDiagnosisCode c, string evidence) =>
			new(HospitalSuggestionSource.Model, c.ID, c.Code + " " + c.Name, c.Code + " " + c.NameEn, "From your note: «{0}»", new object[] { evidence }, new object[] { evidence },
				$"From the note: \"{evidence}\"", Array.Empty<string>(), Array.Empty<string>()) { Evidence = evidence };

		/// A model suggestion is not recomputed when the doctor decides (the engine is slow and the note may have moved
		/// on): it is checked again instead - suggestions and the model's source on, a catalogue code not on the visit,
		/// and the words still in the visit's saved note.
		private async Task<(HospitalSuggestion? S, HospitalResult? Refusal)> ModelOneAsync(BusinessContext ctx, HospitalEncounterView visit, int codeId, string? evidence, CancellationToken ct)
		{
			var settings = await SettingsAsync(ctx, ct);
			if (settings == null) return (null, HospitalResult.Fail("Suggestions are not set up yet"));
			if (!settings.IsOn || !settings.ModelOn) return (null, HospitalResult.Fail("Suggestions are off"));
			var code = await Q<HospitalDiagnosisCode>(ctx).AsNoTracking().FirstOrDefaultAsync(c => c.ID == codeId && c.IsActive, ct);
			if (code == null || visit.Diagnoses.Any(d => string.Equals(d.Code, code.Code, StringComparison.OrdinalIgnoreCase))
				|| !HospitalDiagnosisModelRules.Grounded(evidence, HospitalDiagnosisModelRules.NoteOf(visit.Encounter)))
				return (null, HospitalResult.Fail("This suggestion is no longer offered"));
			var words = evidence!.Trim();
			return (ModelSuggestion(code, words.Length > HospitalDiagnosisModelRules.MaxEvidence ? words[..HospitalDiagnosisModelRules.MaxEvidence] : words), null);
		}

		// ---- phase 2: measuring the model on signed visits ---------------------------------------------------------

		/// The latest run, or null (none yet, or the slice not applied).
		public async Task<HospitalSuggestionRun?> LastRunAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			try
			{
				var q = Q<HospitalSuggestionEvaluation>(ctx).AsNoTracking();
				var last = await q.MaxAsync(e => (int?)e.RunNo, ct);
				if (last == null) return null;
				var rows = await q.Where(e => e.RunNo == last).ToListAsync(ct);
				return new HospitalSuggestionRun(last.Value, rows.First().ModelVersion, rows.Count, rows.Count(r => r.ExactHit), rows.Count(r => r.CategoryHit),
					rows.Sum(r => r.Picks), rows.Sum(r => r.OffPicks), rows.Count(r => r.Picks == 0), rows.Max(r => r.EvaluatedAt));
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return null; }
		}

		/// A new run: its number and the signed visits it measures - the latest 30 with a note and a diagnosis, none of
		/// a restricted file (its note is read only by whoever opened the file with that right).
		public async Task<(HospitalResult Result, int RunNo, IReadOnlyList<int> Visits)> StartRunAsync(BusinessContext ctx, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return (HospitalResult.Fail("forbidden"), 0, Array.Empty<int>());
			if (await SettingsAsync(ctx, ct) == null) return (HospitalResult.Fail("Suggestions are not set up yet"), 0, Array.Empty<int>());
			var restricted = _db.Set<HospitalRestrictedFile>().Where(r => r.CompanyId == ctx.CompanyId && r.LiftedAt == null).Select(r => r.PatientId);
			var withDx = Q<HospitalEncounterDiagnosis>(ctx).Select(d => d.EncounterId);
			var ids = await Q<HospitalEncounter>(ctx).AsNoTracking()
				.Where(e => e.Status == HospitalEncounterStatus.Signed && !restricted.Contains(e.PatientId) && withDx.Contains(e.ID)
					&& ((e.ChiefComplaint ?? "") != "" || (e.History ?? "") != "" || (e.Examination ?? "") != ""))
				.OrderByDescending(e => e.SignedAt).ThenByDescending(e => e.ID).Select(e => e.ID).Take(RunSize).ToListAsync(ct);
			var runNo = (await Q<HospitalSuggestionEvaluation>(ctx).MaxAsync(e => (int?)e.RunNo, ct) ?? 0) + 1;
			return (HospitalResult.Success(runNo), runNo, ids);
		}

		/// Measures one signed visit: the model reads its note with the doctor's codes hidden, and its picks are scored
		/// against them. Only the counts are kept - never the note, never the picks' words.
		public async Task<(HospitalResult Result, HospitalSuggestionEvaluation? Row)> EvaluateAsync(BusinessContext ctx, HospitalConsultationService consult, int runNo, int encounterId,
			int employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return (HospitalResult.Fail("forbidden"), null);
			if (_model == null) return (HospitalResult.Fail("The model did not answer; try again"), null);
			var last = await Q<HospitalSuggestionEvaluation>(ctx).MaxAsync(e => (int?)e.RunNo, ct) ?? 0;
			if (runNo < 1 || runNo < last || runNo > last + 1) return (HospitalResult.Fail("This measuring run is over; start a new one"), null);
			var visit = await consult.GetAsync(ctx, encounterId, ct);
			if (visit == null || visit.Encounter.Status != HospitalEncounterStatus.Signed || visit.Diagnoses.Count == 0) return (HospitalResult.Fail("not_found"), null);
			if (await _db.Set<HospitalRestrictedFile>().AnyAsync(r => r.CompanyId == ctx.CompanyId && r.PatientId == visit.Encounter.PatientId && r.LiftedAt == null, ct))
				return (HospitalResult.Fail("not_found"), null);
			var catalogue = await Q<HospitalDiagnosisCode>(ctx).AsNoTracking().Where(c => c.IsActive).ToListAsync(ct);
			var (state, picks) = await _model.PickAsync(HospitalDiagnosisModelRules.NoteOf(visit.Encounter), catalogue, ct);   // the doctor's codes are never shown to it
			if (state == HospitalModelState.Starting) return (HospitalResult.Fail("The model is starting; try again in a minute"), null);
			if (state is HospitalModelState.NoAnswer or HospitalModelState.Off) return (HospitalResult.Fail("The model did not answer; try again"), null);
			var (exact, category, off) = HospitalDiagnosisModelRules.Score(picks.Select(p => p.Code.Code), visit.Diagnoses.Select(d => d.Code));
			var row = new HospitalSuggestionEvaluation
			{
				CompanyId = ctx.CompanyId, RunNo = runNo, EncounterId = encounterId, ModelVersion = _model.ModelVersion, Picks = picks.Count,
				ExactHit = exact, CategoryHit = category, OffPicks = off, EvaluatedAt = nowUtc, EvaluatedByEmployeeId = employeeId,
			};
			_db.Add(row);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
			{
				_db.Entry(row).State = EntityState.Detached;
				return (HospitalResult.Fail("This visit is already measured in this run"), null);
			}
			return (HospitalResult.Success(row.ID), row);
		}

		/// Accepts an open suggestion: an order set's lines, or the gap's test, join the visit's draft through the
		/// consultation's own save; then the decision is recorded. Both or neither.
		public async Task<HospitalResult> AcceptAsync(BusinessContext ctx, HospitalConsultationService consult, int encounterId, string source, int refId,
			int employeeId, DateTime nowUtc, CancellationToken ct = default, string? evidence = null)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Consult, null, ct)) return HospitalResult.Fail("forbidden");
			var (visit, s, refusal) = await OpenOneAsync(ctx, consult, encounterId, source, refId, nowUtc, ct, evidence);
			if (refusal != null) return refusal;
			await using var tx = await ScopedTx.BeginOrJoinAsync(_db);   // the draft save joins it
			var r = s!.Source == HospitalSuggestionSource.Model ? await AddDiagnosisAsync(ctx, consult, visit!, refId, employeeId, ct)
				: s.Source == HospitalSuggestionSource.OrderSet
				? await Visits.ApplyOrderSetAsync(ctx, consult, encounterId, refId, (await Visits.ProposedSetsAsync(ctx, visit!.Diagnoses.Select(d => d.Code), ct)).First(x => x.Set.ID == refId).Items.Select(i => i.ID).ToList(), employeeId, ct)
				: await Visits.OrderServiceAsync(ctx, consult, encounterId, refId, employeeId, ct);
			if (!r.Ok) return r;   // the transaction rolls back on dispose
			var rec = await RecordAsync(ctx, encounterId, s, "Accepted", null, null, employeeId, nowUtc, ct);
			if (!rec.Ok) return rec;
			await tx.CommitAsync();
			return HospitalResult.Success(rec.Id);
		}

		/// Rejects an open suggestion with its reason; nothing joins the visit.
		public async Task<HospitalResult> RejectAsync(BusinessContext ctx, HospitalConsultationService consult, int encounterId, string source, int refId,
			string? reason, string? note, int employeeId, DateTime nowUtc, CancellationToken ct = default, string? evidence = null)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Consult, null, ct)) return HospitalResult.Fail("forbidden");
			if (HospitalSuggestionRules.RejectRefusal(reason, note) is HospitalResult bad) return bad;
			var (_, s, refusal) = await OpenOneAsync(ctx, consult, encounterId, source, refId, nowUtc, ct, evidence);
			if (refusal != null) return refusal;
			var n = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
			return await RecordAsync(ctx, encounterId, s!, "Rejected", reason, n, employeeId, nowUtc, ct);
		}

		/// The draft visit and the open suggestion it still offers, or the refusal.
		private async Task<(HospitalEncounterView? Visit, HospitalSuggestion? S, HospitalResult? Refusal)> OpenOneAsync(BusinessContext ctx, HospitalConsultationService consult,
			int encounterId, string source, int refId, DateTime nowUtc, CancellationToken ct, string? evidence = null)
		{
			var visit = await consult.GetAsync(ctx, encounterId, ct);
			if (visit == null) return (null, null, HospitalResult.Fail("not_found"));
			if (visit.Encounter.Status != HospitalEncounterStatus.Draft) return (visit, null, HospitalResult.Fail("This visit is signed; it cannot change"));
			if (source == HospitalSuggestionSource.Model) { var (m, why) = await ModelOneAsync(ctx, visit, refId, evidence, ct); return (visit, m, why); }
			var list = await ListAsync(ctx, visit, nowUtc, ct);
			if (list.NotReady) return (visit, null, HospitalResult.Fail("Suggestions are not set up yet"));
			if (!list.On) return (visit, null, HospitalResult.Fail("Suggestions are off"));
			var s = list.Open.FirstOrDefault(x => x.Source == source && x.RefId == refId);
			return s == null ? (visit, null, HospitalResult.Fail("This suggestion is no longer offered")) : (visit, s, null);
		}

		/// A model's diagnosis code joins the visit's draft through the consultation's own save: primary only when the
		/// visit has none yet.
		private async Task<HospitalResult> AddDiagnosisAsync(BusinessContext ctx, HospitalConsultationService consult, HospitalEncounterView visit, int codeId, int employeeId, CancellationToken ct)
		{
			var code = await Q<HospitalDiagnosisCode>(ctx).AsNoTracking().FirstAsync(c => c.ID == codeId, ct);
			var input = HospitalVisitRules.InputOf(visit);
			input.Diagnoses.Add(new HospitalDiagnosisInput { Code = code.Code, Primary = !input.Diagnoses.Any(d => d.Primary) });
			return await consult.SaveDraftAsync(ctx, visit.Encounter.ID, input, employeeId, ct);
		}

		private async Task<HospitalResult> RecordAsync(BusinessContext ctx, int encounterId, HospitalSuggestion s, string decision, string? reason, string? note,
			int employeeId, DateTime nowUtc, CancellationToken ct)
		{
			var row = new HospitalSuggestionDecision
			{
				CompanyId = ctx.CompanyId, EncounterId = encounterId, Source = s.Source, RefId = s.RefId,
				Label = HospitalSuggestionRules.Clip(string.IsNullOrWhiteSpace(s.LabelEn) ? s.Label : s.LabelEn, 200),
				Reason = HospitalSuggestionRules.Clip(s.ReasonEn, 300),
				Decision = decision, RejectReason = reason, RejectNote = note, DecidedAt = nowUtc, DecidedByEmployeeId = employeeId,
				Evidence = s.Source == HospitalSuggestionSource.Model ? HospitalSuggestionRules.Clip(s.Evidence ?? "", 300) : null,
				ModelVersion = s.Source == HospitalSuggestionSource.Model ? _model?.ModelVersion ?? "unknown" : null,
			};
			_db.Add(row);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
			{
				_db.Entry(row).State = EntityState.Detached;
				return HospitalResult.Fail("This suggestion is already decided");
			}
			return HospitalResult.Success(row.ID);
		}
	}
}
