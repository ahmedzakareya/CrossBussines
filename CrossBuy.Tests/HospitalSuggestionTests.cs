using System.Text.Json;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL - local-AI plan, phase 1: suggestions in the visit, with no database. Why an order set is suggested, when
	// a rejection is complete, the slice against the model, the accept path through the consultation's own save (shared
	// with the specialty visit, no second copy), the endpoints' gates, and every key in three languages.
	// ==========================================================================================
	public class HospitalSuggestionTests
	{
		[Fact]
		public void An_order_set_names_the_diagnosis_and_the_prefix_it_matched()
		{
			Assert.Equal(("E11.9", "E11"), HospitalSuggestionRules.MatchOf("I10, E11", new[] { "J02.9", "e11.9" }));
			Assert.Equal(("I10", "I10"), HospitalSuggestionRules.MatchOf("I10,E11", new[] { "I10", "E11.9" }));
			Assert.Null(HospitalSuggestionRules.MatchOf("E11", new[] { "E10.9" }));
			Assert.Null(HospitalSuggestionRules.MatchOf(null, new[] { "E11" }));
			Assert.Null(HospitalSuggestionRules.MatchOf(" ", new[] { "E11" }));
			// the reason agrees with the rule that proposes the set
			foreach (var (set, codes) in new[] { ("E11", new[] { "E11.9" }), ("I10, J", new[] { "j02.9" }), ("E11", new[] { "E10" }) })
				Assert.Equal(HospitalOrderSetRules.Proposes(set, codes), HospitalSuggestionRules.MatchOf(set, codes) != null);
		}

		[Fact]
		public void A_rejection_names_its_reason_and_other_says_it_in_words()
		{
			Assert.Null(HospitalSuggestionRules.RejectRefusal("NotSuitable", null));
			Assert.Null(HospitalSuggestionRules.RejectRefusal("Other", "the patient refuses blood tests"));
			var r = HospitalSuggestionRules.RejectRefusal(null, null)!;
			Assert.Equal(("reason", "Choose why the suggestion is rejected"), (r.Field, r.Error));
			Assert.Equal("reason", HospitalSuggestionRules.RejectRefusal("Whatever", null)!.Field);
			Assert.Equal(("note", "Write why the suggestion is rejected"), (HospitalSuggestionRules.RejectRefusal("Other", "  ")!.Field, HospitalSuggestionRules.RejectRefusal("Other", "  ")!.Error));
			Assert.Equal("note", HospitalSuggestionRules.RejectRefusal("AlreadyDone", new string('x', 201))!.Field);
			Assert.Equal(new[] { "NotSuitable", "AlreadyDone", "BetterChoice", "Other" }, HospitalSuggestionRejectReason.All);
			Assert.Equal(new[] { "OrderSet", "CareGap", "Model", "Rule", "ModelOrder", "History" }, HospitalSuggestionSource.All);
		}

		[Fact]
		public void The_slice_matches_the_model_and_its_checks_match_the_rules()
		{
			var m = HospitalSliceParity.Model(HospitalSuggestionModel.Configure);
			// phase 2 (SQL-202) adds columns to both tables: the model is read against every slice that builds them
			var s = HospitalSliceParity.Slice("hospital_visit_suggestions.sql") + "\n" + HospitalSliceParity.Slice("hospital_visit_suggestions_model.sql") + "\n" + HospitalSliceParity.Slice("hospital_suggestion_measures.sql") + "\n" + HospitalSliceParity.Slice("hospital_suggestion_orders_history.sql");
			HospitalSliceParity.NamesItsTable(m, s, typeof(HospitalSuggestionDecision), "HospitalSuggestionDecisions");
			HospitalSliceParity.ColumnsMatch(m, s, typeof(HospitalSuggestionDecision), "HospitalSuggestionDecisions");
			HospitalSliceParity.NamesItsTable(m, s, typeof(HospitalSuggestionSettings), "HospitalSuggestionSettings");
			HospitalSliceParity.ColumnsMatch(m, s, typeof(HospitalSuggestionSettings), "HospitalSuggestionSettings");
			Assert.Contains("CHECK (Source IN (N'OrderSet', N'CareGap'))", s);
			Assert.Contains("RejectReason IN (N'NotSuitable', N'AlreadyDone', N'BetterChoice', N'Other')", s);
			Assert.Contains("CREATE UNIQUE INDEX UX_HospitalSuggestionDecisions_Once ON dbo.HospitalSuggestionDecisions (EncounterId, Source, RefId);", s);
			Assert.Contains("IsOn                 bit NOT NULL CONSTRAINT DF_HospitalSuggestionSettings_IsOn DEFAULT (0)", s);   // off until a manager turns it on
			Assert.False(new HospitalSuggestionSettings().IsOn);
		}

		[Fact]
		public void Accepting_goes_through_the_visits_own_save_and_shares_the_rules()
		{
			var svc = Repo("CrossBuy", "BL", "Hospital", "HospitalSuggestionService.cs").Replace("\r\n", "\n");
			Assert.Contains("await Visits.ApplyOrderSetAsync(ctx, consult, encounterId, refId,", svc);
			Assert.Contains(": await Visits.OrderServiceAsync(ctx, consult, encounterId, refId, employeeId, ct);", svc);
			Assert.Contains("await using var tx = await ScopedTx.BeginOrJoinAsync(_db);", svc);
			Assert.Contains("var sets = await Visits.ProposedSetsAsync(ctx, codes, ct);", svc);
			Assert.Contains("var gapServices = await Visits.GapServicesAsync(ctx, care, ct);", svc);
			Assert.DoesNotContain("HospitalLabAnalyte", svc);   // the gap's test is found in one place only
			var visit = Repo("CrossBuy", "BL", "Hospital", "HospitalSpecialtyVisitService.cs").Replace("\r\n", "\n");
			Assert.Contains("var gapServices = await GapServicesAsync(ctx, care, ct);", visit);
			Assert.Contains("var osets = await ProposedSetsAsync(ctx, visit.Diagnoses.Select(x => x.Code), ct);", visit);
			Assert.Single(System.Text.RegularExpressions.Regex.Matches(visit, "Q<HospitalLabAnalyte>"));
		}

		[Fact]
		public void The_endpoints_keep_their_gates_and_the_panel_saves_before_accepting()
		{
			var c = Repo("CrossBuy", "Controllers", "HospitalController.Suggestions.cs").Replace("\r\n", "\n");
			Assert.Contains("[HttpGet(\"Consult/{id:int}/Suggestions\")]\n\t\t[HospitalPerm(HospitalActions.Consult)]\n\t\t[HospitalRecord(HospitalRecordKind.Encounter, \"id\")]", c);
			Assert.Contains("[HttpPost(\"Consult/{id:int}/Suggestions/Accept\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]\n\t\t[HospitalRecord(HospitalRecordKind.Encounter, \"id\")]", c);
			Assert.Contains("[HttpPost(\"Consult/{id:int}/Suggestions/Reject\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Consult)]\n\t\t[HospitalRecord(HospitalRecordKind.Encounter, \"id\")]", c);
			Assert.Contains("[HttpPost(\"OrderSets/Suggestions\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]", c);
			var v = Repo("CrossBuy", "Views", "Hospital", "Consult.cshtml").Replace("\r\n", "\n");
			Assert.Contains("send(urls.save).then(function (saved) { if (!saved) { t.disabled = false; return; }", v);
			Assert.Contains("cbConfirm(SG.ask.replace('{0}', s.label))", v);
			Assert.Contains("cbFieldError.refusal(row, res, { at: t, failed: W.failed })", v);
			var o = Repo("CrossBuy", "Views", "Hospital", "OrderSets.cshtml").Replace("\r\n", "\n");
			Assert.Contains("cbConfirm(@Json.Serialize(T[\"Save the suggestion settings?\"].Value))", o);
		}

		[Fact]
		public void Every_text_is_a_key_in_three_languages()
		{
			var views = new[] { "Consult.cshtml", "OrderSets.cshtml", "SuggestionMeasures.cshtml" }.Select(v => Repo("CrossBuy", "Views", "Hospital", v).Replace("\r\n", "\n")).ToArray();
			var keys = views.SelectMany(v => System.Text.RegularExpressions.Regex.Matches(v, @"\bT\[([^\]]*)\]").Select(m => m.Groups[1].Value))
				.SelectMany(e => System.Text.RegularExpressions.Regex.Matches(e, "\"((?:[^\"\\\\]|\\\\.)*)\"").Select(m => m.Groups[1].Value))
				.Where(k => !k.EndsWith(":"))   // the start of a key a view completes: each whole key is listed below
				.Where(k => k.Contains("uggest") || k.Contains("reject", StringComparison.OrdinalIgnoreCase) || k.StartsWith("Why") || k == "Adds" || k.StartsWith("Add «") || k.StartsWith("Decided") || k.StartsWith("The reason") || k.StartsWith("From the hospital") || k.StartsWith("Overdue care") || k.StartsWith("Order sets matched"))
				.Distinct().ToList();
			Assert.True(keys.Count >= 18, string.Join(" | ", keys));
			keys.AddRange(new[] { "Choose why the suggestion is rejected", "Write why the suggestion is rejected", "The reason is longer than 200 characters",
				"Keep at least one source on, or turn the suggestions off", "The visit's diagnosis {0} matches this order set ({1})", "This visit is signed; it cannot change",
				"Suggestions are not set up yet", "Suggestions are off", "This suggestion is no longer offered", "This suggestion is already decided",
				"suggest:OrderSet", "suggest:CareGap", "{0}: never recorded", "{0} overdue {1} days",
				// phases 4 and 5
				"suggest:ModelOrder", "suggest:History", "Ordered in {0}% of {1} signed visits with diagnosis {2}", "The local model is choosing tests for the note…", "The model found no test on the catalogue the note calls for.",
				"Every test the model chose is already ordered, offered above or decided.", "Tests and imaging the local model reads from the note", "What our doctors order for the diagnosis",
				"Fewest similar visits our history speaks from", "Share of those visits that ordered the test (%)", "Enter a number from 5 to 1000", "Measure the model's tests on at least {0} signed visits first",
				"Measuring the model's tests on signed visits", "Run {0} on {1} visits ({2}): a test the doctor ordered among the model's picks in {3}; {4} of {5} picks were not ordered by the doctor; no pick in {6} visits.",
				// phase 3
				"suggest:Rule", "{0} is dosed by the kidney and there is no eGFR in the last {1} days", "The panel is full. Decide on a suggestion and the model will read the note.",
				"{0} more are not shown: the panel shows {1} at most.", "Clinical rules approved in the register", "Clinics whose visits show suggestions", "Rejections that mark a rule for review (%)",
				"Enter a number from 1 to 20", "Enter a number from 1 to 100", "By source", "By rule", "By clinic", "sgm:Shown", "sgm:Left", "sgm:Waiting", "Acceptance", "No clinic",
				"Acceptance is of the decided ones, and is shown from {0} decisions up. Counts only: no patient and no doctor.", "Accepted almost always: worth a look", "Accepted", "Rejected", "Total", "Source", "Rule", "Clinic", "All clinics",
				// phase 2
				"suggest:Model", "From your note: «{0}»", "Measure the model on at least {0} signed visits first", "This measuring run is over; start a new one",
				"The model is starting; try again in a minute", "The model did not answer; try again", "This visit is already measured in this run",
				"Diagnosis codes the local model reads from the note", "Measuring the model on signed visits", "Measure now", "No signed visit with a note and a diagnosis to measure",
				"Measuring visit {0} of {1}…", "The local model is reading the note…", "The local model is starting; it will read the note in a moment…",
				"The model reads the saved note: write the complaint, history or examination and save.", "The model found no catalogue code the note supports.", "Every code the model read in the note is already on this visit or decided.",
				"The model did not answer; it will be asked again at the next save.", "In the note",
				"Not measured yet. The model's source can be turned on after at least {0} signed visits are measured.",
				"Measure the model on the latest signed visits? It reads each note with the doctor's codes hidden and keeps only the counts.",
				"Run {0} on {1} visits ({2}): the doctor's code among the model's picks in {3}, the same category in {4}; {5} of {6} picks outside every category the doctor chose; no pick in {7} visits." });
			foreach (var l in new[] { "ar", "en", "fr" })
			{
				var r = Repo("CrossBuy", "Resources", $"HospitalResources.{l}.resx");
				var missing = keys.Where(k => !r.Contains($"<data name=\"{System.Security.SecurityElement.Escape(k).Replace("&apos;", "'")}\" xml:space=\"preserve\">")).ToList();
				Assert.True(missing.Count == 0, l + ": " + string.Join(" | ", missing));
			}
		}

		// ---- phase 2: the local model's diagnosis codes ------------------------------------------------------------

		private static HospitalDiagnosisCode Dx(int id, string code, string name, string nameEn) => new() { ID = id, Code = code, Name = name, NameEn = nameEn, IsActive = true };
		private static readonly HospitalDiagnosisCode[] Catalogue =
		{
			Dx(1, "E11.9", "داء السكري من النوع الثاني دون مضاعفات", "Type 2 diabetes mellitus without complications"),
			Dx(2, "I10", "ارتفاع ضغط الدم الأساسي", "Essential hypertension"),
			Dx(3, "J02.9", "التهاب البلعوم الحاد", "Acute pharyngitis, unspecified"),
			Dx(4, "N39.0", "عدوى المسالك البولية", "Urinary tract infection, site not specified"),
			Dx(5, "I50.9", "قصور القلب", "Heart failure, unspecified") ,
		};

		[Fact]
		public void The_short_list_holds_only_codes_whose_words_the_note_shares()
		{
			var list = HospitalDiagnosisModelRules.Shortlist("Known hypertension. Sore throat, pharyngitis on examination.", Catalogue);
			Assert.Equal(new[] { "I10", "J02.9" }, list.Select(c => c.Code).OrderBy(c => c));
			// Arabic: the article and a joined «و» are not the word
			Assert.Contains(HospitalDiagnosisModelRules.Shortlist("مريض بالسكري وارتفاع الضغط", Catalogue), c => c.Code == "I10");
			// a code typed in the note ranks first
			Assert.Equal("N39.0", HospitalDiagnosisModelRules.Shortlist("treated for N39.0 last year; hypertension", Catalogue)[0].Code);
			// words every name shares do not make a match; an empty note has no list; the list is capped
			Assert.Empty(HospitalDiagnosisModelRules.Shortlist("unspecified, acute, other", Catalogue));
			Assert.Empty(HospitalDiagnosisModelRules.Shortlist("", Catalogue));
			var many = Enumerable.Range(1, 40).Select(i => Dx(100 + i, "Z" + i, "", "fever variant " + i));
			Assert.Equal(HospitalDiagnosisModelRules.ShortList, HospitalDiagnosisModelRules.Shortlist("fever", many).Count);
			Assert.DoesNotContain(HospitalDiagnosisModelRules.Shortlist("fever", many.Select(c => { c.IsActive = c.ID % 2 == 0; return c; }).ToList()), c => !c.IsActive);
		}

		[Fact]
		public void The_schema_lets_the_model_pick_only_from_the_list_and_at_most_three()
		{
			using var doc = JsonDocument.Parse(HospitalDiagnosisModelRules.Schema(new[] { "I10", "J02.9" }));
			var picks = doc.RootElement.GetProperty("properties").GetProperty("picks");
			Assert.Equal(3, picks.GetProperty("maxItems").GetInt32());
			var item = picks.GetProperty("items");
			Assert.Equal(new[] { "I10", "J02.9" }, item.GetProperty("properties").GetProperty("code").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
			Assert.Equal(200, item.GetProperty("properties").GetProperty("evidence").GetProperty("maxLength").GetInt32());
			Assert.False(item.GetProperty("additionalProperties").GetBoolean());
			Assert.False(doc.RootElement.GetProperty("additionalProperties").GetBoolean());
			var turns = HospitalDiagnosisModelRules.Turns("sore throat", new[] { Catalogue[2] });
			Assert.Equal(ChatTurn.System, turns[0].Role);
			Assert.Contains("J02.9 - Acute pharyngitis, unspecified / التهاب البلعوم الحاد", turns[1].Content);
			Assert.StartsWith("The doctor's note:\nsore throat\n\nCodes:\n", turns[1].Content);   // the note first: measured, see Rules
			Assert.Contains("The list is a rough net", HospitalDiagnosisModelRules.Rules);
			// the code before the words: the other order ran the engine to its limit on every visit
			Assert.True(HospitalDiagnosisModelRules.Schema(new[] { "I10" }).IndexOf("\"code\"", StringComparison.Ordinal) < HospitalDiagnosisModelRules.Schema(new[] { "I10" }).IndexOf("\"evidence\"", StringComparison.Ordinal));
		}

		[Fact]
		public void A_pick_stays_only_on_the_list_once_and_resting_on_the_notes_own_words()
		{
			const string note = "ألم في الحلق منذ يومين. ضغط الدم ١٤٠/٩٠ في المتابعة.";
			var list = new[] { Catalogue[1], Catalogue[2] };
			var kept = HospitalDiagnosisModelRules.Keep("""{"picks":[{"code":"J02.9","evidence":"الم في الحلق"},{"code":"i10","evidence":"ضغط الدم 140/90"},{"code":"J02.9","evidence":"ألم في الحلق"}]}""", list, note);
			Assert.Equal(new[] { "J02.9", "I10" }, kept.Select(k => k.Code.Code));   // folded Arabic and Arabic-Indic digits ground; the repeat is dropped
			Assert.Empty(HospitalDiagnosisModelRules.Keep("""{"picks":[{"code":"E11.9","evidence":"ألم في الحلق"}]}""", list, note));   // not on the list
			Assert.Empty(HospitalDiagnosisModelRules.Keep("""{"picks":[{"code":"J02.9","evidence":"sore throat"}]}""", list, note));    // a translation is not the note
			Assert.Empty(HospitalDiagnosisModelRules.Keep("""{"picks":[{"code":"J02.9","evidence":"في"}]}""", list, note));            // too short to rest on
			Assert.Empty(HospitalDiagnosisModelRules.Keep("not json", list, note));
			Assert.Empty(HospitalDiagnosisModelRules.Keep(null, list, note));
			Assert.True(HospitalDiagnosisModelRules.Grounded("  ضغط الدم ", note));
			Assert.False(HospitalDiagnosisModelRules.Grounded(null, note));
			Assert.Equal("ألم" + "\n" + "فحص", HospitalDiagnosisModelRules.NoteOf(new HospitalEncounter { ChiefComplaint = " ألم ", History = " ", Examination = "فحص", PlanNote = "خطة" }));
		}

		[Fact]
		public void A_decision_takes_a_code_out_of_the_answer_and_never_out_of_the_question()
		{
			var picks = new[] { new HospitalDiagnosisPick(Catalogue[1], "a"), new HospitalDiagnosisPick(Catalogue[2], "b"), new HospitalDiagnosisPick(Catalogue[3], "c") };
			Assert.Equal(new[] { "N39.0" }, HospitalDiagnosisModelRules.StillOpen(picks, new[] { " i10 " }, new[] { 3 }).Select(p => p.Code.Code));
			Assert.Equal(3, HospitalDiagnosisModelRules.StillOpen(picks, Array.Empty<string>(), Array.Empty<int>()).Count);
			Assert.Empty(HospitalDiagnosisModelRules.StillOpen(picks, new[] { "I10", "J02.9" }, new[] { 4 }));
			// the panel asks with the whole active catalogue, as the measuring run does: a decision must not change the question
			var svc = Repo("CrossBuy", "BL", "Hospital", "HospitalSuggestionService.cs").Replace("\r\n", "\n");
			Assert.Equal(2, svc.Split("Q<HospitalDiagnosisCode>(ctx).AsNoTracking().Where(c => c.IsActive).ToListAsync(ct);").Length - 1);
			Assert.Equal(2, svc.Split("_model.PickAsync(HospitalDiagnosisModelRules.NoteOf(visit.Encounter), catalogue, ct);").Length - 1);
			Assert.Contains("HospitalDiagnosisModelRules.StillOpen(picks, visit.Diagnoses.Select(d => d.Code), decided);", svc);
		}

		[Fact]
		public void A_measured_visit_counts_exact_codes_categories_and_picks_off_the_doctors()
		{
			Assert.Equal((true, true, 0), HospitalDiagnosisModelRules.Score(new[] { "i10" }, new[] { "I10", "E11.9" }));
			Assert.Equal((false, true, 1), HospitalDiagnosisModelRules.Score(new[] { "E11.65", "J02.9" }, new[] { "E11.9" }));
			Assert.Equal((false, false, 0), HospitalDiagnosisModelRules.Score(Array.Empty<string>(), new[] { "E11.9" }));
			// the counts always satisfy the evaluations table's check
			foreach (var (picks, doc) in new[] { (new[] { "I10", "I50.9", "Z00" }, new[] { "I10" }), (new[] { "N39.0" }, new[] { "J02.9" }) })
			{
				var (e, c, off) = HospitalDiagnosisModelRules.Score(picks, doc);
				Assert.True(off <= picks.Length && (!c || picks.Length > 0) && (!e || c));
			}
		}

		private sealed class FakeChat : ILocalChat
		{
			public bool Ready { get; set; }
			public int Warmed, Asked;
			public string? Answer;
			public void WarmUp() => Warmed++;
			public async IAsyncEnumerable<string> StreamAsync(IReadOnlyList<ChatTurn> turns, int maxTokens, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default, bool exact = false) { await Task.Yield(); yield break; }
			public Task<string?> FillAsync(IReadOnlyList<ChatTurn> turns, string jsonSchema, int maxTokens, CancellationToken ct = default) { Asked++; return Task.FromResult(Answer); }
		}

		[Fact]
		public async Task The_suggester_never_waits_for_a_cold_engine_and_keeps_only_grounded_picks()
		{
			var chat = new FakeChat { Answer = """{"picks":[{"code":"I10","evidence":"hypertension"},{"code":"J02.9","evidence":"tonsillitis"}]}""" };
			var s = new HospitalDiagnosisSuggester(chat, new LocalChatOptions { ModelPath = @"C:\m\Qwen3-4B.gguf" });
			Assert.Equal("Qwen3-4B", s.ModelVersion);
			Assert.Equal(HospitalModelState.NoNote, (await s.PickAsync("  ", Catalogue)).State);
			Assert.Equal(HospitalModelState.NoMatch, (await s.PickAsync("bruised knee", Catalogue)).State);
			Assert.Equal(0, chat.Warmed + chat.Asked);   // nothing to read: the engine is not even woken
			Assert.Equal(HospitalModelState.Starting, (await s.PickAsync("hypertension, pharyngitis", Catalogue)).State);
			Assert.Equal((1, 0), (chat.Warmed, chat.Asked));
			chat.Ready = true;
			var (state, picks) = await s.PickAsync("hypertension, pharyngitis", Catalogue);
			Assert.Equal(HospitalModelState.Ok, state);
			Assert.Equal("I10", Assert.Single(picks).Code.Code);   // "tonsillitis" is not in the note
			chat.Answer = null;
			Assert.Equal(HospitalModelState.NoAnswer, (await s.PickAsync("hypertension", Catalogue)).State);
		}

		[Fact]
		public void The_model_slice_matches_the_model_and_opens_the_source_only_on_measured_numbers()
		{
			var m = HospitalSliceParity.Model(HospitalSuggestionModel.Configure);
			var s = HospitalSliceParity.Slice("hospital_visit_suggestions_model.sql") + "\n" + HospitalSliceParity.Slice("hospital_suggestion_orders_history.sql");
			HospitalSliceParity.NamesItsTable(m, s, typeof(HospitalSuggestionEvaluation), "HospitalSuggestionEvaluations");
			HospitalSliceParity.ColumnsMatch(m, s, typeof(HospitalSuggestionEvaluation), "HospitalSuggestionEvaluations");
			Assert.Contains("ADD ModelOn bit NOT NULL CONSTRAINT DF_HospitalSuggestionSettings_ModelOn DEFAULT (0);", s);
			Assert.Contains("ADD Evidence nvarchar(300) NULL;", s);
			Assert.Contains("ADD ModelVersion nvarchar(100) NULL;", s);
			Assert.Contains("CHECK (Source IN (N'OrderSet', N'CareGap', N'Model'));", s);
			Assert.Contains("CHECK (Source <> N'Model' OR (Evidence IS NOT NULL AND ModelVersion IS NOT NULL AND LEN(LTRIM(RTRIM(Evidence))) > 0));", s);
			Assert.Contains("CREATE UNIQUE INDEX UX_HospitalSuggestionEvaluations_Once ON dbo.HospitalSuggestionEvaluations (CompanyId, RunNo, EncounterId);", s);
			var e = m.FindEntityType(typeof(HospitalSuggestionDecision))!;
			Assert.Equal(300, e.FindProperty(nameof(HospitalSuggestionDecision.Evidence))!.GetMaxLength());
			Assert.Equal(100, e.FindProperty(nameof(HospitalSuggestionDecision.ModelVersion))!.GetMaxLength());
			Assert.False(new HospitalSuggestionSettings().ModelOn);
			var svc = Repo("CrossBuy", "BL", "Hospital", "HospitalSuggestionService.cs").Replace("\r\n", "\n");
			Assert.Contains("run.Visits >= MinMeasured && _model != null && run.ModelVersion == _model.ModelVersion", svc);
			Assert.Contains("!HospitalDiagnosisModelRules.Grounded(evidence, HospitalDiagnosisModelRules.NoteOf(visit.Encounter))", svc);   // the client's words are checked again
			Assert.Contains("!restricted.Contains(e.PatientId)", svc);                                                             // no restricted file is measured
			Assert.Contains("input.Diagnoses.Add(new HospitalDiagnosisInput { Code = code.Code, Primary = !input.Diagnoses.Any(d => d.Primary) });", svc);
			Assert.Contains("return await consult.SaveDraftAsync(ctx, visit.Encounter.ID, input, employeeId, ct);", svc);
			Assert.Equal((20, 30), (HospitalSuggestionService.MinMeasured, HospitalSuggestionService.RunSize));
		}

		[Fact]
		public void The_model_endpoints_keep_their_gates()
		{
			var c = Repo("CrossBuy", "Controllers", "HospitalController.Suggestions.cs").Replace("\r\n", "\n");
			Assert.Contains("[HttpGet(\"Consult/{id:int}/Suggestions/Model\")]\n\t\t[HospitalPerm(HospitalActions.Consult)]\n\t\t[HospitalRecord(HospitalRecordKind.Encounter, \"id\")]", c);
			Assert.Contains("[HttpPost(\"OrderSets/Suggestions/Measure\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]", c);
			Assert.Contains("[HttpPost(\"OrderSets/Suggestions/Measure/{runNo:int}/{encounterId:int}\"), ValidateAntiForgeryToken, HospitalPerm(HospitalActions.Manage)]\n\t\t[HospitalRecord(HospitalRecordKind.Encounter, \"encounterId\")]", c);
			var v = Repo("CrossBuy", "Views", "Hospital", "Consult.cshtml").Replace("\r\n", "\n");
			Assert.Contains("post(SG.accept, { source: s.source, refId: s.refId, evidence: s.evidence || null })", v);
			Assert.Contains("if (res.model) loadModel(res.open.length, false, tests);", v);
			Assert.Contains("[HttpGet(\"Consult/{id:int}/Suggestions/ModelOrders\")]\n\t\t[HospitalPerm(HospitalActions.Consult)]\n\t\t[HospitalRecord(HospitalRecordKind.Encounter, \"id\")]", c);
		}

		// ---- phase 3: measuring, the clinics, the limit and the approved rules -------------------------------------

		private static HospitalSuggestionFact Fact(string source, int refId, string? decision, string? reason = null, bool signed = true, int? clinic = 1, string? rule = null) => new(source, refId, rule, clinic, signed, decision, reason);

		[Fact]
		public void The_measures_count_what_was_left_and_keep_a_draft_waiting()
		{
			var facts = new[]
			{
				Fact("OrderSet", 2, "Accepted"), Fact("OrderSet", 2, "Accepted"), Fact("OrderSet", 2, "Rejected", "NotSuitable"), Fact("OrderSet", 2, "Rejected", "AlreadyDone"), Fact("OrderSet", 2, "Rejected", "NotSuitable"),
				Fact("OrderSet", 3, null), Fact("OrderSet", 3, null, signed: false, clinic: 2), Fact("Model", 9, "Accepted", clinic: null), Fact("Rule", 14, "Rejected", "Other", rule: "egfr-dosing"), Fact("Rule", 15, "Accepted", rule: "egfr-dosing"),
			};
			var (total, sources, rules, clinics) = HospitalSuggestionMeasureRules.Build(facts, 60);
			Assert.Equal((10, 4, 4, 1, 1), (total.Shown, total.Accepted, total.Rejected, total.Left, total.Waiting));
			Assert.Equal(50, total.Rate);
			Assert.Equal(new[] { "OrderSet", "Model", "Rule" }, sources.Select(s => s.Source));
			Assert.All(new[] { sources, clinics }, g => Assert.Equal(total.Shown, g.Sum(x => x.Shown)));                         // nothing counted twice or dropped
			var two = rules.Single(r => r.Source == "OrderSet" && r.RefId == 2);
			Assert.Equal((40, "NotSuitable", true), (two.Rate, two.TopReason, two.Review));                                       // 3 of 5 rejected, the manager's 60%
			Assert.False(HospitalSuggestionMeasureRules.Build(facts, 61).Rules.Single(r => r.RefId == 2).Review);
			Assert.Equal(("egfr-dosing", 2, (int?)null), rules.Where(r => r.Source == "Rule").Select(r => (r.RuleCode, r.Shown, r.Rate)).Single());   // one rule, whichever test it asked for
			Assert.DoesNotContain(rules, r => r.Source == "Model");
			// two decisions, both rejections: too few to judge a rule by
			Assert.False(HospitalSuggestionMeasureRules.Build(new[] { Fact("CareGap", 1, "Rejected", "Other"), Fact("CareGap", 1, "Rejected", "Other") }, 1).Rules.Single().Review);
		}

		[Fact]
		public void A_clinic_that_accepts_almost_everything_is_marked_from_twenty_decisions()
		{
			HospitalSuggestionRate Clinic(int yes, int no) => HospitalSuggestionMeasureRules.Build(Enumerable.Range(0, yes).Select(i => Fact("CareGap", i, "Accepted")).Concat(Enumerable.Range(0, no).Select(i => Fact("CareGap", 100 + i, "Rejected", "Other"))).ToList(), 50).Clinics.Single();
			Assert.True(Clinic(19, 1).Review);
			Assert.False(Clinic(18, 2).Review);
			Assert.False(Clinic(19, 0).Review);
		}

		[Fact]
		public void The_limits_are_refused_under_their_own_fields()
		{
			Assert.Null(HospitalSuggestionRules.LimitsRefusal(1, 100));
			Assert.Null(HospitalSuggestionRules.LimitsRefusal(20, 1));
			foreach (var (max, pct, field) in new (int?, int?, string)[] { (0, 50, "maxOpen"), (21, 50, "maxOpen"), (null, 50, "maxOpen"), (5, 0, "reviewRejectPct"), (5, 101, "reviewRejectPct"), (5, null, "reviewRejectPct") })
				Assert.Equal(field, HospitalSuggestionRules.LimitsRefusal(max, pct)!.Field);
		}

		[Fact]
		public void The_measures_slice_matches_the_model_and_starts_with_the_rules_off()
		{
			var m = HospitalSliceParity.Model(HospitalSuggestionModel.Configure);
			var s = HospitalSliceParity.Slice("hospital_suggestion_measures.sql");
			foreach (var (type, table) in new[] { (typeof(HospitalSuggestionShown), "HospitalSuggestionShown"), (typeof(HospitalSuggestionClinicOff), "HospitalSuggestionClinicsOff") })
			{
				HospitalSliceParity.NamesItsTable(m, s, type, table);
				HospitalSliceParity.ColumnsMatch(m, s, type, table);
			}
			Assert.Contains("ADD RulesOn bit NOT NULL CONSTRAINT DF_HospitalSuggestionSettings_RulesOn DEFAULT (0);", s);
			Assert.Contains("CHECK (Source IN (N'OrderSet', N'CareGap', N'Model', N'Rule'));", s);
			Assert.Contains("CHECK (MaxOpen BETWEEN 1 AND 20 AND ReviewRejectPct BETWEEN 1 AND 100);", s);
			Assert.Contains("CREATE UNIQUE INDEX UX_HospitalSuggestionShown_Once ON dbo.HospitalSuggestionShown (EncounterId, Source, RefId);", s);
			var d = new HospitalSuggestionSettings();
			Assert.Equal((false, 5, 50), (d.RulesOn, d.MaxOpen, d.ReviewRejectPct));
			Assert.All(HospitalClinicalRuleCatalog.All, r => Assert.True(r.Code.Length <= 40 && r.Version.Length <= 20));
		}

		[Fact]
		public void A_rule_suggests_only_at_its_approved_version_and_the_limit_and_the_clinic_hold_for_the_model_too()
		{
			var svc = Repo("CrossBuy", "BL", "Hospital", "HospitalSuggestionService.cs").Replace("\r\n", "\n");
			Assert.Contains("if (!rule.Current) return null;", svc);
			Assert.Contains("if (room <= 0) return (HospitalModelState.Full, none);", svc);
			Assert.Contains("open.Take(settings.MaxOpen).ToList()", svc);
			Assert.Equal(6, System.Text.RegularExpressions.Regex.Matches(svc, @"OnForAsync\(").Count);   // its declaration, the list, the model's two lists and its two decisions
			Assert.Contains("if (open.Count == 0 || visit.Encounter.Status != HospitalEncounterStatus.Draft) return;", svc);
			var c = Repo("CrossBuy", "Controllers", "HospitalController.Suggestions.cs").Replace("\r\n", "\n");
			Assert.Contains("[HttpGet(\"Quality/Suggestions\")]\n\t\t[HospitalPerm(HospitalActions.Read)]", c);
			Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(c, "RecordShownAsync").Count);
		}

		// ---- phase 4: the model's tests and imaging; phase 5: the hospital's own history ---------------------------

		private static HospitalService Sv(int id, string code, string category, bool active = true) => new() { ID = id, Code = code, Name = code, NameEn = code, Category = category, IsActive = active };

		[Fact]
		public void The_models_list_holds_only_active_tests_and_imaging_and_the_most_ordered_when_long()
		{
			var all = new[] { Sv(1, "LAB-A", "Lab"), Sv(2, "RAD-B", "Radiology"), Sv(3, "PROC", "Procedure"), Sv(4, "CONS", "Consultation"), Sv(5, "LAB-OLD", "Lab", false), Sv(6, "LAB-C", "Lab") };
			Assert.Equal(new[] { 1, 6, 2 }, HospitalOrderModelRules.Shortlist(all, new Dictionary<int, int>()).Select(s => s.ID));
			Assert.Equal(new[] { 2 }, HospitalOrderModelRules.Shortlist(all, new Dictionary<int, int> { [2] = 4, [3] = 99 }, 1).Select(s => s.ID));
		}

		[Fact]
		public void A_test_stays_only_from_the_list_and_on_the_notes_own_words()
		{
			var list = new[] { Sv(1, "LAB-CRP", "Lab"), Sv(2, "RAD-CXR", "Radiology") };
			const string note = "سعال منذ أسبوع مع حرارة";
			var kept = HospitalOrderModelRules.Keep("{\"picks\":[{\"code\":\"RAD-CXR\",\"evidence\":\"سعال منذ أسبوع\"},{\"code\":\"LAB-CRP\",\"evidence\":\"ضيق في التنفس\"},{\"code\":\"DRUG-1\",\"evidence\":\"حرارة\"},{\"code\":\"RAD-CXR\",\"evidence\":\"حرارة\"}]}", list, note);
			Assert.Equal((2, "سعال منذ أسبوع"), kept.Select(k => (k.Service.ID, k.Evidence)).Single());
			Assert.Empty(HospitalOrderModelRules.Keep(null, list, note));
			Assert.Equal((true, 1), HospitalOrderModelRules.Score(new[] { 2, 1 }, new[] { 2, 7 }));
			Assert.Equal((false, 0), HospitalOrderModelRules.Score(Array.Empty<int>(), new[] { 2 }));
			var ask = HospitalOrderModelRules.Turns(note, new[] { "Pneumonia" }, list);
			Assert.Contains("Diagnoses: Pneumonia", ask[1].Content); Assert.Contains(note, ask[1].Content);
			// the catalogue is in the part that is the same for every visit: the engine reads it once
			Assert.Contains("RAD-CXR", ask[0].Content);
			Assert.Equal(ask[0].Content, HospitalOrderModelRules.Turns("another note", Array.Empty<string>(), list)[0].Content);
		}

		[Fact]
		public void A_note_repeated_in_many_visits_is_measured_once()
		{
			Assert.Equal(HospitalDiagnosisModelRules.SameNote("حُمّى منذ يومين", "", null), HospitalDiagnosisModelRules.SameNote("حمى  منذ يومين"));
			Assert.NotEqual(HospitalDiagnosisModelRules.SameNote("حمى منذ يومين"), HospitalDiagnosisModelRules.SameNote("حمى منذ ثلاثة أيام"));
			Assert.Contains("latest.DistinctBy(e => HospitalDiagnosisModelRules.SameNote(", Repo("CrossBuy", "BL", "Hospital", "HospitalSuggestionService.cs"));
		}

		[Fact]
		public void The_history_is_silent_below_its_fewest_visits_and_names_a_test_once()
		{
			var visits = new Dictionary<string, int> { ["I10"] = 30, ["E11.9"] = 29 };
			var orders = new[] { ("I10", 14, 24), ("I10", 13, 14), ("E11.9", 11, 29), ("I10", 10, 15) };
			Assert.Equal(new[] { (14, 80), (10, 50) }, HospitalHistoryRules.Of(visits, orders, 30, 50).Select(h => (h.ServiceId, h.Pct)));   // E11.9 has 29 visits: silent, though every one ordered it
			Assert.Empty(HospitalHistoryRules.Of(visits, orders, 31, 1));
			var twice = HospitalHistoryRules.Of(new Dictionary<string, int> { ["A"] = 40, ["B"] = 50 }, new[] { ("A", 1, 20), ("B", 1, 45) }, 30, 50).Single();
			Assert.Equal(("B", 45, 50), (twice.DiagnosisCode, twice.Ordered, twice.Visits));
			foreach (var (min, pct, field) in new (int?, int?, string)[] { (4, 50, "historyMinVisits"), (1001, 50, "historyMinVisits"), (null, 50, "historyMinVisits"), (30, 0, "historySharePct"), (30, 101, "historySharePct") })
				Assert.Equal(field, HospitalSuggestionRules.HistoryRefusal(min, pct)!.Field);
			Assert.Null(HospitalSuggestionRules.HistoryRefusal(30, 50));
		}

		[Fact]
		public void The_orders_and_history_slice_widens_the_checks_and_starts_with_both_off()
		{
			var s = HospitalSliceParity.Slice("hospital_suggestion_orders_history.sql");
			Assert.Contains("CHECK (Source IN (N'OrderSet', N'CareGap', N'Model', N'Rule', N'ModelOrder', N'History'));", s);
			Assert.Contains("CHECK (HistoryMinVisits BETWEEN 5 AND 1000 AND HistorySharePct BETWEEN 1 AND 100);", s);
			Assert.Contains("CHECK (Kind IN (N'Diagnosis', N'Order'));", s);
			var d = new HospitalSuggestionSettings();
			Assert.Equal((false, false, 30, 50), (d.ModelOrdersOn, d.HistoryOn, d.HistoryMinVisits, d.HistorySharePct));
			Assert.All(HospitalSuggestionSource.All, x => Assert.True(x.Length <= 20));
			var svc = Repo("CrossBuy", "BL", "Hospital", "HospitalSuggestionService.cs");
			Assert.Contains("tests.Visits >= MinMeasured && _model != null && tests.ModelVersion == _model.ModelVersion", svc);   // measured before it is turned on
			Assert.DoesNotContain("HospitalServiceCategories.Medic", Repo("CrossBuy", "BL", "Hospital", "HospitalOrderSuggester.cs"));
		}

		private static string Repo(params string[] parts)
		{
			for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
			{
				var f = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
				if (File.Exists(f)) return File.ReadAllText(f);
			}
			throw new FileNotFoundException(string.Join("/", parts));
		}
	}
}
