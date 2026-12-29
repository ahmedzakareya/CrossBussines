using CrossBuy.BL.Hospital;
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
			Assert.Equal(new[] { "OrderSet", "CareGap" }, HospitalSuggestionSource.All);
		}

		[Fact]
		public void The_slice_matches_the_model_and_its_checks_match_the_rules()
		{
			var m = HospitalSliceParity.Model(HospitalSuggestionModel.Configure);
			var s = HospitalSliceParity.Slice("hospital_visit_suggestions.sql");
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
				"suggest:OrderSet", "suggest:CareGap", "{0}: never recorded", "{0} overdue {1} days" });
			foreach (var l in new[] { "ar", "en", "fr" })
			{
				var r = Repo("CrossBuy", "Resources", $"HospitalResources.{l}.resx");
				var missing = keys.Where(k => !r.Contains($"<data name=\"{System.Security.SecurityElement.Escape(k).Replace("&apos;", "'")}\" xml:space=\"preserve\">")).ToList();
				Assert.True(missing.Count == 0, l + ": " + string.Join(" | ", missing));
			}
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
