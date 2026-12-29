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
		/// Phase 3: a clinical rule approved in the register, at the version approved (RefId = the test it asks for).
		public const string Rule = "Rule";
		/// Phase 4: a test or an imaging exam the local model picked from the note (RefId = the catalogue service).
		public const string ModelOrder = "ModelOrder";
		/// Phase 5: a test the hospital's doctors order for the visit's diagnosis (RefId = the catalogue service).
		public const string History = "History";
		public static readonly string[] All = { OrderSet, CareGap, Model, Rule, ModelOrder, History };
		/// The sources whose suggestion is one catalogue test: the same test is offered once, whichever source names it.
		public static readonly string[] Tests = { CareGap, Rule, ModelOrder, History };
		/// The local model's sources: each decision keeps the note's words and the weights.
		public static bool IsModel(string source) => source is Model or ModelOrder;
	}

	/// What a measuring run measures: the diagnosis codes, or the tests and imaging.
	public static class HospitalMeasureKind
	{
		public const string Diagnosis = "Diagnosis";
		public const string Order = "Order";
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
		/// Phase 3: the clinical rule behind the suggestion and its approved version (null for the other sources).
		public string? RuleCode { get; init; }
		public string? RuleVersion { get; init; }
	}

	/// What a manager sets: the suggestions and each source on or off, the most a visit shows at once, the share of
	/// rejections that marks a rule for review, and the clinics whose visits show none.
	public sealed class HospitalSuggestionSettingsInput
	{
		public bool On { get; set; }
		public bool OrderSets { get; set; }
		public bool CareGaps { get; set; }
		public bool Rules { get; set; }
		public bool Model { get; set; }
		public bool ModelOrders { get; set; }
		public bool History { get; set; }
		public int? HistoryMinVisits { get; set; }
		public int? HistorySharePct { get; set; }
		public int? MaxOpen { get; set; }
		public int? ReviewRejectPct { get; set; }
		public List<int>? ClinicsOff { get; set; }
	}

	/// A decided suggestion with its current name in both languages (the record keeps the English name of the moment).
	public sealed record HospitalSuggestionDone(HospitalSuggestionDecision Row, string Label, string LabelEn);

	/// The visit's suggestions: on or off (NotReady = the slice is not applied), the open ones, the ones decided, and how
	/// many more the limit keeps back.
	public sealed record HospitalSuggestionList(bool On, bool NotReady, IReadOnlyList<HospitalSuggestion> Open, IReadOnlyList<HospitalSuggestionDone> Decided, bool ModelOn = false, bool ModelOrdersOn = false, int More = 0, int MaxOpen = 0);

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

		/// The limits a manager may set, or the refusal: 1 to 20 suggestions at once, 1 to 100 percent for a review.
		public static HospitalResult? LimitsRefusal(int? maxOpen, int? reviewRejectPct)
		{
			if (maxOpen is not (>= 1 and <= 20)) return HospitalResult.FailAt("maxOpen", "Enter a number from 1 to 20");
			if (reviewRejectPct is not (>= 1 and <= 100)) return HospitalResult.FailAt("reviewRejectPct", "Enter a number from 1 to 100");
			return null;
		}

		/// The history's limits: 5 to 1000 visits, and 1 to 100 percent of them.
		public static HospitalResult? HistoryRefusal(int? minVisits, int? sharePct)
		{
			if (minVisits is not (>= 5 and <= 1000)) return HospitalResult.FailAt("historyMinVisits", "Enter a number from 5 to 1000");
			if (sharePct is not (>= 1 and <= 100)) return HospitalResult.FailAt("historySharePct", "Enter a number from 1 to 100");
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
		private readonly HospitalOrderSuggester? _orders;
		public HospitalSuggestionService(CrossDbContext db, IHospitalAccessService access) { _db = db; _access = access; }
		[Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
		public HospitalSuggestionService(CrossDbContext db, IHospitalAccessService access, ILocalChat chat, LocalChatOptions opt) : this(db, access) { _model = new HospitalDiagnosisSuggester(chat, opt); _orders = new HospitalOrderSuggester(chat); }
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
		public async Task<HospitalResult> SaveSettingsAsync(BusinessContext ctx, HospitalSuggestionSettingsInput i, int? employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return HospitalResult.Fail("forbidden");
			if (i.On && !i.OrderSets && !i.CareGaps && !i.Rules && !i.Model && !i.ModelOrders && !i.History) return HospitalResult.FailAt("sources", "Keep at least one source on, or turn the suggestions off");
			// the model's source opens only on numbers: a run of at least 20 signed visits on the weights in use
			if (i.Model && !(await LastRunAsync(ctx, ct) is { } run && run.Visits >= MinMeasured && _model != null && run.ModelVersion == _model.ModelVersion))
				return HospitalResult.FailAt("sources", "Measure the model on at least {0} signed visits first", MinMeasured);
			if (i.ModelOrders && !(await LastRunAsync(ctx, ct, HospitalMeasureKind.Order) is { } tests && tests.Visits >= MinMeasured && _model != null && tests.ModelVersion == _model.ModelVersion))
				return HospitalResult.FailAt("sources", "Measure the model's tests on at least {0} signed visits first", MinMeasured);
			if (HospitalSuggestionRules.HistoryRefusal(i.HistoryMinVisits, i.HistorySharePct) is HospitalResult badHistory) return badHistory;
			if (HospitalSuggestionRules.LimitsRefusal(i.MaxOpen, i.ReviewRejectPct) is HospitalResult bad) return bad;
			if (await SettingsAsync(ctx, ct) == null) return HospitalResult.Fail("Suggestions are not set up yet");
			var off = (i.ClinicsOff ?? new()).Distinct().ToList();
			if (await Q<HospitalDepartment>(ctx).CountAsync(d => off.Contains(d.ID), ct) != off.Count) return HospitalResult.Fail("not_found");
			var row = await _db.Set<HospitalSuggestionSettings>().FirstOrDefaultAsync(s => s.CompanyId == ctx.CompanyId, ct);
			if (row == null) { row = new HospitalSuggestionSettings { CompanyId = ctx.CompanyId }; _db.Add(row); }
			row.IsOn = i.On; row.OrderSetsOn = i.OrderSets; row.CareGapsOn = i.CareGaps; row.RulesOn = i.Rules; row.ModelOn = i.Model;
			row.ModelOrdersOn = i.ModelOrders; row.HistoryOn = i.History; row.HistoryMinVisits = i.HistoryMinVisits!.Value; row.HistorySharePct = i.HistorySharePct!.Value;
			row.MaxOpen = i.MaxOpen!.Value; row.ReviewRejectPct = i.ReviewRejectPct!.Value; row.UpdatedAt = nowUtc; row.UpdatedByEmployeeId = employeeId;
			var was = await Q<HospitalSuggestionClinicOff>(ctx).ToListAsync(ct);
			_db.RemoveRange(was.Where(w => !off.Contains(w.DepartmentId)));
			_db.AddRange(off.Where(o => was.All(w => w.DepartmentId != o)).Select(o => new HospitalSuggestionClinicOff { CompanyId = ctx.CompanyId, DepartmentId = o, OffAt = nowUtc, OffByEmployeeId = employeeId }));
			await _db.SaveChangesAsync(ct);
			return HospitalResult.Success();
		}

		/// The clinics whose visits show no suggestions.
		public async Task<IReadOnlyList<int>> ClinicsOffAsync(BusinessContext ctx, CancellationToken ct = default) =>
			await Q<HospitalSuggestionClinicOff>(ctx).AsNoTracking().Select(c => c.DepartmentId).ToListAsync(ct);

		/// Suggestions are on for this visit: on for the hospital and not turned off for the visit's clinic (its doctor's
		/// department).
		private async Task<bool> OnForAsync(BusinessContext ctx, HospitalSuggestionSettings s, HospitalEncounter e, CancellationToken ct) => s.IsOn
			&& !await Q<HospitalPractitioner>(ctx).AnyAsync(p => p.ID == e.PractitionerId && _db.Set<HospitalSuggestionClinicOff>().Any(c => c.CompanyId == ctx.CompanyId && c.DepartmentId == p.DepartmentId), ct);

		/// What was offered is kept once per visit, at its first showing: the measuring screen counts from here what the
		/// doctors leave without a decision. A signed visit offers nothing, so it records nothing.
		public async Task RecordShownAsync(BusinessContext ctx, HospitalEncounterView visit, IReadOnlyList<HospitalSuggestion> open, int employeeId, DateTime nowUtc, CancellationToken ct = default)
		{
			if (open.Count == 0 || visit.Encounter.Status != HospitalEncounterStatus.Draft) return;
			var had = (await Q<HospitalSuggestionShown>(ctx).AsNoTracking().Where(s => s.EncounterId == visit.Encounter.ID).Select(s => new { s.Source, s.RefId }).ToListAsync(ct)).Select(s => (s.Source, s.RefId)).ToHashSet();
			var rows = open.Where(o => !had.Contains((o.Source, o.RefId))).Select(o => new HospitalSuggestionShown
			{
				CompanyId = ctx.CompanyId, EncounterId = visit.Encounter.ID, Source = o.Source, RefId = o.RefId, RuleCode = o.RuleCode, RuleVersion = o.RuleVersion,
				ModelVersion = HospitalSuggestionSource.IsModel(o.Source) ? _model?.ModelVersion : null, ShownAt = nowUtc, ShownToEmployeeId = employeeId,
			}).ToList();
			if (rows.Count == 0) return;
			_db.AddRange(rows);
			try { await _db.SaveChangesAsync(ct); }
			catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
			{
				foreach (var r in rows) _db.Entry(r).State = EntityState.Detached;   // the same visit open in two pages: the other one recorded it
			}
		}

		/// The visit's suggestions: the order sets its saved diagnoses propose and the overdue care tests not on it yet,
		/// less the ones already decided in this visit.
		public async Task<HospitalSuggestionList> ListAsync(BusinessContext ctx, HospitalEncounterView visit, DateTime nowUtc, CancellationToken ct = default)
		{
			var settings = await SettingsAsync(ctx, ct);
			if (settings == null) return new(false, true, Array.Empty<HospitalSuggestion>(), Array.Empty<HospitalSuggestionDone>());
			var rows = await Q<HospitalSuggestionDecision>(ctx).AsNoTracking().Where(d => d.EncounterId == visit.Encounter.ID).OrderBy(d => d.ID).ToListAsync(ct);
			var setIds = rows.Where(d => d.Source == HospitalSuggestionSource.OrderSet).Select(d => d.RefId).ToList();
			var svcIds = rows.Where(d => HospitalSuggestionSource.Tests.Contains(d.Source)).Select(d => d.RefId).ToList();
			var dxIds = rows.Where(d => d.Source == HospitalSuggestionSource.Model).Select(d => d.RefId).ToList();
			var dxNames = dxIds.Count == 0 ? new() : await Q<HospitalDiagnosisCode>(ctx).AsNoTracking().Where(x => dxIds.Contains(x.ID)).ToDictionaryAsync(x => x.ID, x => (Name: x.Code + " " + x.Name, NameEn: x.Code + " " + x.NameEn), ct);
			var setNames = setIds.Count == 0 ? new() : await Q<HospitalOrderSet>(ctx).AsNoTracking().Where(x => setIds.Contains(x.ID)).ToDictionaryAsync(x => x.ID, x => (x.Name, x.NameEn), ct);
			var svcNames = svcIds.Count == 0 ? new() : await Q<HospitalService>(ctx).AsNoTracking().Where(x => svcIds.Contains(x.ID)).ToDictionaryAsync(x => x.ID, x => (x.Name, x.NameEn), ct);
			var decided = rows.Select(d => (d.Source == HospitalSuggestionSource.OrderSet ? setNames : d.Source == HospitalSuggestionSource.Model ? dxNames : svcNames).TryGetValue(d.RefId, out var n)
				? new HospitalSuggestionDone(d, n.Name, n.NameEn) : new HospitalSuggestionDone(d, d.Label, d.Label)).ToList();
			if (!await OnForAsync(ctx, settings, visit.Encounter, ct)) return new(false, false, Array.Empty<HospitalSuggestion>(), decided);

			var open = new List<HospitalSuggestion>();
			var done = rows.Select(d => (d.Source, d.RefId)).ToHashSet();
			var codes = visit.Diagnoses.Select(d => d.Code).ToList();
			var settledTests = rows.Where(d => HospitalSuggestionSource.Tests.Contains(d.Source)).Select(d => d.RefId).ToHashSet();
			var ordered = (visit.Orders ?? Array.Empty<HospitalEncounterOrder>()).Where(o => o.CancelledAt == null).Select(o => o.ServiceId).ToHashSet();

			// phase 3: the approved clinical rules come first
			if (settings.RulesOn && await RuleOneAsync(ctx, visit, nowUtc, ct) is HospitalSuggestion rule && !ordered.Contains(rule.RefId)
				&& !settledTests.Contains(rule.RefId)) open.Add(rule);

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
					if (ordered.Contains(sid) || settledTests.Contains(sid) || open.Any(o => o.Source != HospitalSuggestionSource.OrderSet && o.RefId == sid) || !names.TryGetValue(sid, out var sv)) continue;
					var (key, args, argsEn, en) = g.LastAt == null
						? ("{0}: never recorded", new object[] { g.Text }, new object[] { g.TextEn }, $"{g.TextEn}: never recorded")
						: ("{0} overdue {1} days", new object[] { g.Text, g.DaysOverdue ?? 0 }, new object[] { g.TextEn, g.DaysOverdue ?? 0 }, $"{g.TextEn} overdue {g.DaysOverdue ?? 0} days");
					open.Add(new HospitalSuggestion(HospitalSuggestionSource.CareGap, sid, sv.Name, sv.NameEn, key, args, argsEn, en, new[] { sv.Name }, new[] { sv.NameEn }));
				}
			}

			// phase 5: what the hospital's doctors order for these diagnoses, once enough signed visits carry them
			if (settings.HistoryOn && codes.Count > 0)
			{
				var usual = (await HistoryAsync(ctx, codes, settings.HistoryMinVisits, settings.HistorySharePct, ct))
					.Where(h => !ordered.Contains(h.ServiceId) && !settledTests.Contains(h.ServiceId) && !open.Any(o => o.Source != HospitalSuggestionSource.OrderSet && o.RefId == h.ServiceId)).ToList();
				var ids = usual.Select(h => h.ServiceId).ToList();
				var names = await Q<HospitalService>(ctx).AsNoTracking().Where(s => ids.Contains(s.ID) && s.IsActive).ToDictionaryAsync(s => s.ID, ct);
				foreach (var h in usual)
				{
					if (!names.TryGetValue(h.ServiceId, out var sv)) continue;
					var args = new object[] { h.Pct, h.Visits, h.DiagnosisCode };
					open.Add(new HospitalSuggestion(HospitalSuggestionSource.History, sv.ID, sv.Name, sv.NameEn, "Ordered in {0}% of {1} signed visits with diagnosis {2}", args, args,
						$"Ordered in {h.Pct}% of {h.Visits} signed visits with diagnosis {h.DiagnosisCode}", new[] { sv.Name }, new[] { sv.NameEn }));
				}
			}
			return new(true, false, open.Take(settings.MaxOpen).ToList(), decided, settings.ModelOn, settings.ModelOrdersOn, Math.Max(0, open.Count - settings.MaxOpen), settings.MaxOpen);
		}

		/// Phase 5: the laboratory tests and imaging ordered in the signed visits with each of these diagnoses. Counts only.
		private async Task<IReadOnlyList<HospitalHistoryOrder>> HistoryAsync(BusinessContext ctx, IReadOnlyCollection<string> codes, int minVisits, int sharePct, CancellationToken ct)
		{
			var signed = from x in Q<HospitalEncounterDiagnosis>(ctx) join e in Q<HospitalEncounter>(ctx) on x.EncounterId equals e.ID
						 where e.Status == HospitalEncounterStatus.Signed && codes.Contains(x.Code) select new { x.Code, x.EncounterId };
			var visits = await signed.Distinct().GroupBy(x => x.Code).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N, ct);
			if (!visits.Values.Any(n => n >= minVisits)) return Array.Empty<HospitalHistoryOrder>();
			var orders = await (from v in signed join o in Q<HospitalEncounterOrder>(ctx) on v.EncounterId equals o.EncounterId
								where o.CancelledAt == null && HospitalOrderModelRules.Categories.Contains(o.Category)
								select new { v.Code, o.ServiceId, v.EncounterId }).Distinct().GroupBy(x => new { x.Code, x.ServiceId }).Select(g => new { g.Key.Code, g.Key.ServiceId, N = g.Count() }).ToListAsync(ct);
			return HospitalHistoryRules.Of(visits, orders.Select(o => (o.Code, o.ServiceId, o.N)), minVisits, sharePct);
		}

		/// Phase 3: the kidney-dosing rule's suggestion - the test it needs for a medicine it cannot check - and only while
		/// the register holds an approval of the rule's current version.
		private async Task<HospitalSuggestion?> RuleOneAsync(BusinessContext ctx, HospitalEncounterView visit, DateTime nowUtc, CancellationToken ct)
		{
			var rule = (await new HospitalClinicalRuleService(_db, _access).RegisterAsync(ctx, ct)).First(r => r.Rule.Code == HospitalClinicalRuleCatalog.EgfrDosing);
			if (!rule.Current) return null;
			if (await HospitalRenalRules.MissingEgfrAsync(_db, ctx.CompanyId, visit.Encounter.PatientId, nowUtc, ct) is not HospitalRenalGap gap) return null;
			if (await Visits.EgfrServiceAsync(ctx, ct) is not int sid) return null;
			var sv = await Q<HospitalService>(ctx).AsNoTracking().FirstOrDefaultAsync(s => s.ID == sid && s.IsActive, ct);
			if (sv == null) return null;
			return new HospitalSuggestion(HospitalSuggestionSource.Rule, sid, sv.Name, sv.NameEn, "{0} is dosed by the kidney and there is no eGFR in the last {1} days",
				new object[] { gap.Drug, gap.Days }, new object[] { gap.DrugEn, gap.Days }, $"{gap.DrugEn} is dosed by the kidney and there is no eGFR in the last {gap.Days} days",
				new[] { sv.Name }, new[] { sv.NameEn }) { RuleCode = rule.Rule.Code, RuleVersion = rule.Rule.Version };
		}

		/// Phase 2: the codes the model picks from the visit's saved note, less the visit's own diagnoses and the codes
		/// already decided in it. Never waits for the engine to load (Starting: ask again shortly).
		public async Task<(HospitalModelState State, IReadOnlyList<HospitalSuggestion> Open)> ModelAsync(BusinessContext ctx, HospitalEncounterView visit, DateTime nowUtc, CancellationToken ct = default)
		{
			var none = Array.Empty<HospitalSuggestion>();
			var settings = await SettingsAsync(ctx, ct);
			if (settings == null || !settings.ModelOn || _model == null || !await OnForAsync(ctx, settings, visit.Encounter, ct)) return (HospitalModelState.Off, none);
			// the rules fill the panel first; with no room left the engine is not asked at all
			int room = settings.MaxOpen - (await ListAsync(ctx, visit, nowUtc, ct)).Open.Count;
			if (room <= 0) return (HospitalModelState.Full, none);
			var decided = await Q<HospitalSuggestionDecision>(ctx).AsNoTracking().Where(d => d.EncounterId == visit.Encounter.ID && d.Source == HospitalSuggestionSource.Model).Select(d => d.RefId).ToListAsync(ct);
			var catalogue = await Q<HospitalDiagnosisCode>(ctx).AsNoTracking().Where(c => c.IsActive).ToListAsync(ct);
			var (state, picks) = await _model.PickAsync(HospitalDiagnosisModelRules.NoteOf(visit.Encounter), catalogue, ct);
			var open = HospitalDiagnosisModelRules.StillOpen(picks, visit.Diagnoses.Select(d => d.Code), decided);
			if (state == HospitalModelState.Ok && picks.Count > 0 && open.Count == 0) return (HospitalModelState.AllSettled, none);
			return (state, open.Take(room).Select(p => ModelSuggestion(p.Code, p.Evidence)).ToList());
		}

		/// The tests the model may pick from: the catalogue's laboratory and imaging services, the most ordered first.
		private async Task<IReadOnlyList<HospitalService>> TestsAsync(BusinessContext ctx, CancellationToken ct)
		{
			var all = await Q<HospitalService>(ctx).AsNoTracking().Where(s => s.IsActive && HospitalOrderModelRules.Categories.Contains(s.Category)).ToListAsync(ct);
			var times = all.Count <= HospitalOrderModelRules.ShortList ? new() : await Q<HospitalEncounterOrder>(ctx).Where(o => o.CancelledAt == null).GroupBy(o => o.ServiceId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N, ct);
			return HospitalOrderModelRules.Shortlist(all, times);
		}

		/// Phase 4: the tests and imaging the model picks from the visit's saved note, less what is ordered, decided or
		/// already offered in it. Taken = how many diagnosis codes the panel shows from the model: the limit covers both.
		public async Task<(HospitalModelState State, IReadOnlyList<HospitalSuggestion> Open)> ModelOrdersAsync(BusinessContext ctx, HospitalEncounterView visit, int taken, DateTime nowUtc, CancellationToken ct = default)
		{
			var none = Array.Empty<HospitalSuggestion>();
			var settings = await SettingsAsync(ctx, ct);
			if (settings == null || !settings.ModelOrdersOn || _orders == null || !await OnForAsync(ctx, settings, visit.Encounter, ct)) return (HospitalModelState.Off, none);
			var list = await ListAsync(ctx, visit, nowUtc, ct);
			int room = settings.MaxOpen - list.Open.Count - Math.Max(0, taken);
			if (room <= 0) return (HospitalModelState.Full, none);
			var (state, picks) = await _orders.PickAsync(HospitalDiagnosisModelRules.NoteOf(visit.Encounter), visit.Diagnoses.Select(d => d.NameEn), await TestsAsync(ctx, ct), ct);
			// taken out of the model's answer, never out of the question: see HospitalDiagnosisModelRules.StillOpen
			var have = (visit.Orders ?? Array.Empty<HospitalEncounterOrder>()).Where(o => o.CancelledAt == null).Select(o => o.ServiceId)
				.Concat(list.Decided.Where(d => HospitalSuggestionSource.Tests.Contains(d.Row.Source)).Select(d => d.Row.RefId))
				.Concat(list.Open.Where(o => o.Source != HospitalSuggestionSource.OrderSet).Select(o => o.RefId)).ToHashSet();
			var open = picks.Where(p => !have.Contains(p.Service.ID)).ToList();
			if (state == HospitalModelState.Ok && picks.Count > 0 && open.Count == 0) return (HospitalModelState.AllSettled, none);
			return (state, open.Take(room).Select(p => OrderSuggestion(p.Service, p.Evidence)).ToList());
		}

		private static HospitalSuggestion OrderSuggestion(HospitalService s, string evidence) =>
			new(HospitalSuggestionSource.ModelOrder, s.ID, s.Name, s.NameEn, "From your note: «{0}»", new object[] { evidence }, new object[] { evidence },
				$"From the note: \"{evidence}\"", Array.Empty<string>(), Array.Empty<string>()) { Evidence = evidence };

		/// A model's test checked again when the doctor decides, as ModelOneAsync does for a code.
		private async Task<(HospitalSuggestion? S, HospitalResult? Refusal)> ModelOrderOneAsync(BusinessContext ctx, HospitalEncounterView visit, int serviceId, string? evidence, CancellationToken ct)
		{
			var settings = await SettingsAsync(ctx, ct);
			if (settings == null) return (null, HospitalResult.Fail("Suggestions are not set up yet"));
			if (!settings.ModelOrdersOn || !await OnForAsync(ctx, settings, visit.Encounter, ct)) return (null, HospitalResult.Fail("Suggestions are off"));
			var sv = await Q<HospitalService>(ctx).AsNoTracking().FirstOrDefaultAsync(s => s.ID == serviceId && s.IsActive && HospitalOrderModelRules.Categories.Contains(s.Category), ct);
			if (sv == null || (visit.Orders ?? Array.Empty<HospitalEncounterOrder>()).Any(o => o.CancelledAt == null && o.ServiceId == serviceId)
				|| !HospitalDiagnosisModelRules.Grounded(evidence, HospitalDiagnosisModelRules.NoteOf(visit.Encounter)))
				return (null, HospitalResult.Fail("This suggestion is no longer offered"));
			return (OrderSuggestion(sv, HospitalSuggestionRules.Clip(evidence!.Trim(), HospitalDiagnosisModelRules.MaxEvidence)), null);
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
			if (!settings.ModelOn || !await OnForAsync(ctx, settings, visit.Encounter, ct)) return (null, HospitalResult.Fail("Suggestions are off"));
			var code = await Q<HospitalDiagnosisCode>(ctx).AsNoTracking().FirstOrDefaultAsync(c => c.ID == codeId && c.IsActive, ct);
			if (code == null || visit.Diagnoses.Any(d => string.Equals(d.Code, code.Code, StringComparison.OrdinalIgnoreCase))
				|| !HospitalDiagnosisModelRules.Grounded(evidence, HospitalDiagnosisModelRules.NoteOf(visit.Encounter)))
				return (null, HospitalResult.Fail("This suggestion is no longer offered"));
			var words = evidence!.Trim();
			return (ModelSuggestion(code, words.Length > HospitalDiagnosisModelRules.MaxEvidence ? words[..HospitalDiagnosisModelRules.MaxEvidence] : words), null);
		}

		// ---- phase 2: measuring the model on signed visits ---------------------------------------------------------

		/// The latest run, or null (none yet, or the slice not applied).
		public async Task<HospitalSuggestionRun?> LastRunAsync(BusinessContext ctx, CancellationToken ct = default, string kind = HospitalMeasureKind.Diagnosis)
		{
			try
			{
				var q = Q<HospitalSuggestionEvaluation>(ctx).AsNoTracking().Where(e => e.Kind == kind);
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
		public async Task<(HospitalResult Result, int RunNo, IReadOnlyList<int> Visits)> StartRunAsync(BusinessContext ctx, CancellationToken ct = default, string kind = HospitalMeasureKind.Diagnosis)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return (HospitalResult.Fail("forbidden"), 0, Array.Empty<int>());
			if (await SettingsAsync(ctx, ct) == null) return (HospitalResult.Fail("Suggestions are not set up yet"), 0, Array.Empty<int>());
			var restricted = _db.Set<HospitalRestrictedFile>().Where(r => r.CompanyId == ctx.CompanyId && r.LiftedAt == null).Select(r => r.PatientId);
			// the doctor's own answer to score against: the visit's diagnoses, or its tests and imaging
			var withDx = kind == HospitalMeasureKind.Order
				? Q<HospitalEncounterOrder>(ctx).Where(o => o.CancelledAt == null && HospitalOrderModelRules.Categories.Contains(o.Category)).Select(o => o.EncounterId)
				: Q<HospitalEncounterDiagnosis>(ctx).Select(d => d.EncounterId);
			var latest = await Q<HospitalEncounter>(ctx).AsNoTracking()
				.Where(e => e.Status == HospitalEncounterStatus.Signed && !restricted.Contains(e.PatientId) && withDx.Contains(e.ID)
					&& ((e.ChiefComplaint ?? "") != "" || (e.History ?? "") != "" || (e.Examination ?? "") != ""))
				.OrderByDescending(e => e.SignedAt).ThenByDescending(e => e.ID).Select(e => new { e.ID, e.ChiefComplaint, e.History, e.Examination }).Take(RunSize * 20).ToListAsync(ct);
			// a note written many times over is one question: measured once, or it would decide the whole run
			var ids = latest.DistinctBy(e => HospitalDiagnosisModelRules.SameNote(e.ChiefComplaint, e.History, e.Examination)).Select(e => e.ID).Take(RunSize).ToList();
			var runNo = (await Q<HospitalSuggestionEvaluation>(ctx).MaxAsync(e => (int?)e.RunNo, ct) ?? 0) + 1;
			return (HospitalResult.Success(runNo), runNo, ids);
		}

		/// Measures one signed visit: the model reads its note with the doctor's codes hidden, and its picks are scored
		/// against them. Only the counts are kept - never the note, never the picks' words.
		public async Task<(HospitalResult Result, HospitalSuggestionEvaluation? Row)> EvaluateAsync(BusinessContext ctx, HospitalConsultationService consult, int runNo, int encounterId,
			int employeeId, DateTime nowUtc, CancellationToken ct = default, string kind = HospitalMeasureKind.Diagnosis)
		{
			if (!await _access.CanAsync(ctx, HospitalActions.Manage, null, ct)) return (HospitalResult.Fail("forbidden"), null);
			if (_model == null || _orders == null) return (HospitalResult.Fail("The model did not answer; try again"), null);
			var last = await Q<HospitalSuggestionEvaluation>(ctx).MaxAsync(e => (int?)e.RunNo, ct) ?? 0;
			if (runNo < 1 || runNo < last || runNo > last + 1) return (HospitalResult.Fail("This measuring run is over; start a new one"), null);
			var visit = await consult.GetAsync(ctx, encounterId, ct);
			if (visit == null || visit.Encounter.Status != HospitalEncounterStatus.Signed || (kind == HospitalMeasureKind.Diagnosis && visit.Diagnoses.Count == 0)) return (HospitalResult.Fail("not_found"), null);
			if (await _db.Set<HospitalRestrictedFile>().AnyAsync(r => r.CompanyId == ctx.CompanyId && r.PatientId == visit.Encounter.PatientId && r.LiftedAt == null, ct))
				return (HospitalResult.Fail("not_found"), null);
			HospitalModelState state; int count; bool exact, category; int off;
			if (kind == HospitalMeasureKind.Order)
			{
				var doctors = (visit.Orders ?? Array.Empty<HospitalEncounterOrder>()).Where(o => o.CancelledAt == null && HospitalOrderModelRules.Categories.Contains(o.Category)).Select(o => o.ServiceId).ToList();
				if (doctors.Count == 0) return (HospitalResult.Fail("not_found"), null);
				var (st, tests) = await _orders.PickAsync(HospitalDiagnosisModelRules.NoteOf(visit.Encounter), visit.Diagnoses.Select(d => d.NameEn), await TestsAsync(ctx, ct), ct);   // the doctor's orders are never shown to it
				(state, count) = (st, tests.Count);
				(exact, off) = HospitalOrderModelRules.Score(tests.Select(p => p.Service.ID), doctors); category = exact;
			}
			else
			{
				var catalogue = await Q<HospitalDiagnosisCode>(ctx).AsNoTracking().Where(c => c.IsActive).ToListAsync(ct);
				var (st, picks) = await _model.PickAsync(HospitalDiagnosisModelRules.NoteOf(visit.Encounter), catalogue, ct);   // the doctor's codes are never shown to it
				(state, count) = (st, picks.Count);
				(exact, category, off) = HospitalDiagnosisModelRules.Score(picks.Select(p => p.Code.Code), visit.Diagnoses.Select(d => d.Code));
			}
			if (state == HospitalModelState.Starting) return (HospitalResult.Fail("The model is starting; try again in a minute"), null);
			if (state is HospitalModelState.NoAnswer or HospitalModelState.Off) return (HospitalResult.Fail("The model did not answer; try again"), null);
			var row = new HospitalSuggestionEvaluation
			{
				CompanyId = ctx.CompanyId, RunNo = runNo, EncounterId = encounterId, Kind = kind, ModelVersion = _model.ModelVersion, Picks = count,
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
			if (source == HospitalSuggestionSource.ModelOrder) { var (m, why) = await ModelOrderOneAsync(ctx, visit, refId, evidence, ct); return (visit, m, why); }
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
				Evidence = HospitalSuggestionSource.IsModel(s.Source) ? HospitalSuggestionRules.Clip(s.Evidence ?? "", 300) : null,
				ModelVersion = HospitalSuggestionSource.IsModel(s.Source) ? _model?.ModelVersion ?? "unknown" : null, RuleCode = s.RuleCode, RuleVersion = s.RuleVersion,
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
