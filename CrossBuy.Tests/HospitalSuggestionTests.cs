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
			Assert.Equal(new[] { "OrderSet", "CareGap", "Model" }, HospitalSuggestionSource.All);
		}

		[Fact]
		public void The_slice_matches_the_model_and_its_checks_match_the_rules()
		{
			var m = HospitalSliceParity.Model(HospitalSuggestionModel.Configure);
			// phase 2 (SQL-202) adds columns to both tables: the model is read against every slice that builds them
			var s = HospitalSliceParity.Slice("hospital_visit_suggestions.sql") + "\n" + HospitalSliceParity.Slice("hospital_visit_suggestions_model.sql");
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
			var views = new[] { "Consult.cshtml", "OrderSets.cshtml" }.Select(v => Repo("CrossBuy", "Views", "Hospital", v).Replace("\r\n", "\n")).ToArray();
			var keys = views.SelectMany(v => System.Text.RegularExpressions.Regex.Matches(v, @"\bT\[([^\]]*)\]").Select(m => m.Groups[1].Value))
				.SelectMany(e => System.Text.RegularExpressions.Regex.Matches(e, "\"((?:[^\"\\\\]|\\\\.)*)\"").Select(m => m.Groups[1].Value))
				.Where(k => k.Contains("uggest") || k.Contains("reject", StringComparison.OrdinalIgnoreCase) || k.StartsWith("Why") || k == "Adds" || k.StartsWith("Add «") || k.StartsWith("Decided") || k.StartsWith("The reason") || k.StartsWith("From the hospital") || k.StartsWith("Overdue care") || k.StartsWith("Order sets matched"))
				.Distinct().ToList();
			Assert.True(keys.Count >= 18, string.Join(" | ", keys));
			keys.AddRange(new[] { "Choose why the suggestion is rejected", "Write why the suggestion is rejected", "The reason is longer than 200 characters",
				"Keep at least one source on, or turn the suggestions off", "The visit's diagnosis {0} matches this order set ({1})", "This visit is signed; it cannot change",
				"Suggestions are not set up yet", "Suggestions are off", "This suggestion is no longer offered", "This suggestion is already decided",
				"suggest:OrderSet", "suggest:CareGap", "{0}: never recorded", "{0} overdue {1} days",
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
			var s = HospitalSliceParity.Slice("hospital_visit_suggestions_model.sql");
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
			Assert.Contains("if (res.model) loadModel(res.open.length);", v);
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
