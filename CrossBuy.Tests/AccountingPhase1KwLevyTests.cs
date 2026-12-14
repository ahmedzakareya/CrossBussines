using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.BL.Reporting;
using CrossBuy.Controllers;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// ACCOUNTING PHASE 1 item 2: Zakat, NLST and KFAS.
	// No database of any kind is opened here (owner policy). The working of a levy is a pure function; the company's
	// reads are compiled to SQL with the real provider and no connection. The writes go through the existing writers
	// and were proved end to end on the local database.
	public class AccountingPhase1KwLevyTests
	{
		private static readonly DateTime YearEnd = new(2026, 12, 31);

		private static KwLevyRule Rule(string code, decimal rate, bool reserve = false, bool losses = false, decimal reservePct = 10m) =>
			new() { LevyCode = code, IsApplicable = true, RatePct = rate, DeductStatutoryReserve = reserve, OffsetLossesBroughtForward = losses, StatutoryReservePct = reservePct, DueMonths = 4, DueDay = 15 };

		// ------------------------------------------------------------ defaults

		[Fact]
		public void The_defaults_are_the_published_rates_and_every_levy_starts_switched_off_without_accounts()
		{
			var z = KwLevyService.Defaults(7, KwLevyCodes.Zakat);
			var n = KwLevyService.Defaults(7, KwLevyCodes.Nlst);
			var k = KwLevyService.Defaults(7, KwLevyCodes.Kfas);
			Assert.Equal((1m, 2.5m, 1m), (z.RatePct, n.RatePct, k.RatePct));
			Assert.All(new[] { z, n, k }, r =>
			{
				Assert.False(r.IsApplicable);
				Assert.Null(r.ExpenseAccountId);
				Assert.Null(r.PayableAccountId);
				Assert.Equal(7, r.CompanyID);
				Assert.False(string.IsNullOrWhiteSpace(r.Sources));
			});
			Assert.Contains("Law No. 46 of 2006", z.Sources);
			Assert.Contains("Law No. 19 of 2000", n.Sources);
			Assert.Contains("Art. 222", k.Sources);
			// only KFAS is measured after the statutory reserve and losses brought forward; zakat and NLST carry no losses
			Assert.True(k.DeductStatutoryReserve && k.OffsetLossesBroughtForward);
			Assert.False(z.DeductStatutoryReserve || z.OffsetLossesBroughtForward || n.DeductStatutoryReserve || n.OffsetLossesBroughtForward);
		}

		// ------------------------------------------------------------ due date

		[Theory]
		[InlineData("2026-12-31", 4, 15, "2027-04-15")]
		[InlineData("2026-12-31", 4, 31, "2027-04-30")]   // April has 30 days
		[InlineData("2026-06-30", 4, 15, "2026-10-15")]   // a year ending in June
		[InlineData("2027-12-31", 2, 30, "2028-02-29")]   // a leap February
		[InlineData("2026-12-31", 0, 31, "2026-12-31")]
		public void The_due_date_is_that_day_of_the_month_after_the_year_end(string end, int months, int day, string due)
			=> Assert.Equal(DateTime.Parse(due), KwLevyService.DueDate(DateTime.Parse(end), months, day));

		// ------------------------------------------------------------ the working

		[Fact]
		public void Zakat_deducts_dividends_and_associates_then_takes_the_rate_less_the_subsidiaries_credit()
		{
			var w = KwLevyService.Compute(Rule(KwLevyCodes.Zakat, 1m), 1_000_000m,
				new KwLevyInputs { Dividends = 100_000m, AssociateProfits = 50_000m, SubsidiaryCredits = 500m }, YearEnd, 3);
			Assert.Equal(150_000m, w.Deductions);
			Assert.Equal(850_000m, w.Base);
			Assert.Equal(8_500m, w.Gross);
			Assert.Equal(500m, w.Credits);
			Assert.Equal(8_000m, w.Amount);
			Assert.Equal(new DateTime(2027, 4, 15), w.DueDate);
		}

		[Fact]
		public void Kfas_is_measured_after_the_statutory_reserve_and_the_losses_brought_forward()
		{
			var rule = Rule(KwLevyCodes.Kfas, 1m, reserve: true, losses: true);
			var w = KwLevyService.Compute(rule, 1_000m, new KwLevyInputs { LossesBroughtForward = 200m }, YearEnd, 3);
			Assert.Equal(100m, w.Reserve);
			Assert.Equal(200m, w.Losses);
			Assert.Equal(700m, w.Base);
			Assert.Equal(7m, w.Amount);
			// once the reserve passed half the capital the transfer stops: the accountant enters 0
			Assert.Equal(800m, KwLevyService.Compute(rule, 1_000m, new KwLevyInputs { LossesBroughtForward = 200m, ReserveOverride = 0m }, YearEnd, 3).Base);
		}

		[Fact]
		public void A_switch_that_is_off_ignores_what_was_typed_for_it()
		{
			// zakat carries no loss carry-forward and no reserve: typing them changes nothing
			var w = KwLevyService.Compute(Rule(KwLevyCodes.Zakat, 1m), 1_000m, new KwLevyInputs { LossesBroughtForward = 300m, ReserveOverride = 50m }, YearEnd, 3);
			Assert.Equal((0m, 0m, 1_000m, 10m), (w.Reserve, w.Losses, w.Base, w.Amount));
		}

		[Fact]
		public void A_loss_year_owes_nothing_and_no_reserve_is_taken_from_a_loss()
		{
			var w = KwLevyService.Compute(Rule(KwLevyCodes.Kfas, 1m, reserve: true, losses: true), -5_000m, new KwLevyInputs(), YearEnd, 3);
			Assert.Equal(0m, w.Reserve);
			Assert.Equal(0m, w.Base);
			Assert.Equal(0m, w.Amount);
			Assert.Equal(-5_000m, w.Profit);
		}

		[Fact]
		public void Deductions_larger_than_the_profit_leave_a_zero_base_and_a_credit_never_makes_the_levy_negative()
		{
			var w = KwLevyService.Compute(Rule(KwLevyCodes.Nlst, 2.5m), 1_000m, new KwLevyInputs { Dividends = 600m, ForeignShare = 300m, SubsidiaryCredits = 99m }, YearEnd, 3);
			Assert.Equal(100m, w.Base);
			Assert.Equal(2.5m, w.Gross);
			Assert.Equal(2.5m, w.Credits);   // capped at the levy
			Assert.Equal(0m, w.Amount);
			Assert.Equal(0m, KwLevyService.Compute(Rule(KwLevyCodes.Nlst, 2.5m), 1_000m, new KwLevyInputs { Dividends = 5_000m }, YearEnd, 3).Base);
		}

		[Fact]
		public void The_levy_is_rounded_to_the_currency_away_from_zero()
		{
			// 50.05 × 1% = 0.5005: three decimals away from zero is 0.501 (banker's rounding would give 0.500)
			var w = KwLevyService.Compute(Rule(KwLevyCodes.Zakat, 1m), 50.05m, new KwLevyInputs(), YearEnd, 3);
			Assert.Equal(0.501m, w.Amount);
			Assert.Equal(0.5m, KwLevyService.Compute(Rule(KwLevyCodes.Zakat, 1m), 50.05m, new KwLevyInputs(), YearEnd, 2).Amount);
		}

		// ------------------------------------------------------------ what cannot be used

		[Fact]
		public void Each_typed_figure_is_refused_under_its_own_field()
		{
			var bad = KwLevyService.CheckInputs(new KwLevyInputs { Dividends = -1m, ForeignShare = 1.2345m, ReserveOverride = -0.5m, Note = new string('x', KwLevyService.NoteMax + 1) }, 3);
			Assert.Equal(new[] { "dividends", "foreignShare", "reserveOverride", "note" }, bad.Select(b => b.Field));
			Assert.Equal(KwLevyService.MsgNegative, bad[0].Message);
			Assert.Equal(KwLevyService.MsgDecimals, bad[1].Message);
			Assert.Empty(KwLevyService.CheckInputs(new KwLevyInputs { Dividends = 1.234m, ReserveOverride = 0m }, 3));
		}

		[Fact]
		public void A_rule_is_refused_field_by_field()
		{
			var r = new KwLevyRuleInput { LevyCode = "Nlst", IsApplicable = true, RatePct = 101m, StatutoryReservePct = 10.12345m, DueMonths = 25, DueDay = 32, ExpenseAccountId = 5, PayableAccountId = 5 };
			var bad = KwLevyService.CheckRule(r);
			Assert.Equal(new[] { "Nlst.ratePct", "Nlst.statutoryReservePct", "Nlst.dueMonths", "Nlst.dueDay", "Nlst.payableAccountId" }, bad.Select(b => b.Field));
			Assert.Equal(KwLevyService.MsgSameAccounts, bad[^1].Message);
			// a levy that applies needs both accounts; one that does not, needs none
			var noAccounts = new KwLevyRuleInput { LevyCode = "Zakat", IsApplicable = true, RatePct = 1m, StatutoryReservePct = 10m, DueMonths = 4, DueDay = 15 };
			Assert.Equal(new[] { "Zakat.expenseAccountId", "Zakat.payableAccountId" }, KwLevyService.CheckRule(noAccounts).Select(b => b.Field));
			Assert.Empty(KwLevyService.CheckRule(noAccounts with { IsApplicable = false }));
			Assert.Equal(new[] { "Zakat.ratePct" }, KwLevyService.CheckRule(noAccounts with { IsApplicable = false, RatePct = null }).Select(b => b.Field));
		}

		[Fact]
		public void Any_change_to_what_a_computation_uses_counts_as_a_change()
		{
			var rule = Rule(KwLevyCodes.Kfas, 1m, reserve: true, losses: true);
			rule.ExpenseAccountId = 10; rule.PayableAccountId = 20;
			var same = new KwLevyRuleInput
			{
				LevyCode = "Kfas", IsApplicable = true, RatePct = 1m, ExpenseAccountId = 10, PayableAccountId = 20, DeductStatutoryReserve = true,
				StatutoryReservePct = 10m, OffsetLossesBroughtForward = true, DueMonths = 4, DueDay = 15, Sources = "a new note",
			};
			Assert.False(KwLevyService.Changes(rule, same));   // the sources text is a note, not a rule
			Assert.All(new[]
			{
				same with { IsApplicable = false }, same with { RatePct = 1.5m }, same with { ExpenseAccountId = 11 }, same with { PayableAccountId = 21 },
				same with { DeductStatutoryReserve = false }, same with { StatutoryReservePct = 12m }, same with { OffsetLossesBroughtForward = false },
				same with { DueMonths = 3 }, same with { DueDay = 1 },
			}, changed => Assert.True(KwLevyService.Changes(rule, changed)));
		}

		// ------------------------------------------------------------ company reads

		private static CrossBuy.Models.Context.CrossDbContext NoDb() => new(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
			.UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options);

		private static string Sql(string method, params object?[] args)
		{
			using var db = NoDb();
			var svc = new KwLevyService(db, null!, null!);
			var m = typeof(KwLevyService).GetMethod(method, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
			return ((IQueryable)m.Invoke(svc, args)!).ToQueryString();
		}

		[Fact]
		public void The_profit_is_the_years_posted_revenue_and_expense_without_the_closing_entry_and_the_excluded_accounts()
		{
			var sql = Sql("ProfitLinesQuery", 42, new DateTime(2026, 1, 1), YearEnd, new List<int> { 501, 502 });
			Assert.Contains("N'Posted'", sql);
			Assert.Contains("N'Reversed'", sql);     // a reversed entry and its mirror both count, and cancel
			Assert.Contains("N'Closing'", sql);      // the year-end closing entry would zero the profit
			Assert.Contains("N'REV'", sql);
			Assert.Contains("N'EXP'", sql);
			Assert.Contains("NOT IN", sql);
			Assert.Matches(@"\[CompanyID\] = @\w+", sql);
			Assert.Contains("[Credit] - ", sql);     // credit − debit: revenue counts up, expense down
		}

		[Fact]
		public void The_list_and_the_rules_are_read_for_one_company()
		{
			Assert.Matches(@"\[CompanyID\] = @\w+", Sql("ListQuery", 42, null, null));
			var filtered = Sql("ListQuery", 42, 3, "Zakat");
			Assert.Contains("[FiscalYearId] = @", filtered);
			Assert.Contains("[LevyCode] = @", filtered);
			Assert.Matches(@"\[CompanyID\] = @\w+", Sql("RulesQuery", 42));
		}

		[Fact]
		public void The_model_matches_the_slice_column_by_column()
		{
			var slice = Src("deploy", "sql", "accounting_phase1_kw_levies.sql");
			foreach (var t in new[] { typeof(KwLevySetting), typeof(KwLevyRule), typeof(KwLevyComputation) })
				foreach (var p in t.GetProperties().Where(p => p.PropertyType.IsValueType || p.PropertyType == typeof(string)))
					Assert.Contains("[" + p.Name + "]", slice);
			foreach (var code in KwLevyCodes.All) Assert.Contains("N'" + code + "'", slice);
			foreach (var s in new[] { KwLevyStatuses.Posted, KwLevyStatuses.Draft, KwLevyStatuses.Reversed }) Assert.Contains("N'" + s + "'", slice);
			Assert.Contains("CHECK ([JournalEntryId] IS NOT NULL OR ([Amount] = 0 AND [Status] <> N'Draft'))", slice);
			Assert.Contains("SET LOCK_TIMEOUT 60000;", slice);
			Assert.Contains("THROW 51763", slice);
			using var db = NoDb();
			Assert.Equal("KwLevyComputations", db.Model.FindEntityType(typeof(KwLevyComputation))!.GetTableName());
			Assert.Equal("KwLevyRules", db.Model.FindEntityType(typeof(KwLevyRule))!.GetTableName());
			Assert.Equal("KwLevySettings", db.Model.FindEntityType(typeof(KwLevySetting))!.GetTableName());
			Assert.Equal("decimal(9,4)", db.Model.FindEntityType(typeof(KwLevyRule))!.FindProperty(nameof(KwLevyRule.RatePct))!.GetColumnType());
		}

		// ------------------------------------------------------------ screens

		public static IEnumerable<object[]> Actions() => typeof(AccountingController).GetMethods()
			.Where(m => m.Name.StartsWith("KwLev", StringComparison.Ordinal) && m.ReturnType.Name.StartsWith("Task", StringComparison.Ordinal)).Select(m => new object[] { m.Name });

		[Theory]
		[MemberData(nameof(Actions))]
		public void Each_action_is_gated(string action)
		{
			var m = typeof(AccountingController).GetMethods().Single(x => x.Name == action);
			Assert.Contains(m.CustomAttributes, x => x.AttributeType.Name == "AccPermAttribute");
		}

		[Fact]
		public void Saving_rules_needs_manage_and_posting_or_reversing_needs_post()
		{
			var c = Src("Controllers", "AccountingController.KwLevies.cs");
			foreach (var (action, perm) in new[] { ("KwLevySettingsSave", "manage"), ("KwLevyPost", "post"), ("KwLevyReverse", "post") })
			{
				var body = c[c.IndexOf("public async Task<IActionResult> " + action + "(", StringComparison.Ordinal)..];
				body = body[..body.IndexOf("\n\t\t}", StringComparison.Ordinal)];
				Assert.Contains("if (!await _access.CanAsync(\"" + perm + "\"))", body);
			}
		}

		[Fact]
		public void Every_save_asks_first_and_never_through_the_browser()
		{
			var settings = Src("Views", "Accounting", "KwLevySettings.cshtml");
			// novalidate: the browser's own min/max bubble would block the form before the themed confirm, and the
			// refusal must come back in red under its field (the first run of this screen was stopped by max="100")
			Assert.Matches(@"<form asp-action=""KwLevySettingsSave"" method=""post"" novalidate data-cb-confirm", settings);
			var page = Src("Views", "Accounting", "KwLevies.cshtml");
			Assert.Matches(@"<form asp-action=""KwLevyReverse"" method=""post""[^>]*data-cb-confirm", page);
			Assert.Contains("<form asp-action=\"KwLevyPreview\" method=\"post\" id=\"kwForm\" novalidate>", page);
			Assert.Matches(@"formaction=""@Url.Action\(""KwLevyPost""\)""[^>]*data-cb-confirm", page);
			foreach (var s in new[] { settings, page })
			{
				Assert.DoesNotContain("confirm(", s);
				Assert.DoesNotContain("alert(", s);
				Assert.DoesNotContain("innerHTML", s);
			}
		}

		[Fact]
		public void Until_an_accountant_is_recorded_both_screens_say_the_rules_were_not_reviewed()
		{
			const string mark = "Built from published sources; not reviewed by an accountant";
			foreach (var v in new[] { "KwLevySettings.cshtml", "KwLevies.cshtml" })
			{
				var s = Src("Views", "Accounting", v);
				var at = s.IndexOf("SR[\"" + mark + "\"]", StringComparison.Ordinal);
				Assert.True(at > 0, v);
				Assert.Contains("Reviewed)", s[Math.Max(0, at - 600)..at]);   // shown under the not-reviewed branch
			}
			var ar = Src("Resources", "SharedResources.ar.resx");
			Assert.Contains("<value>مبنية على المصادر المنشورة، ولم يراجعها محاسب</value>", ar[ar.IndexOf("<data name=\"" + mark + "\"", StringComparison.Ordinal)..]);
		}

		[Fact]
		public void A_refusal_is_shown_under_its_field_and_the_list_filters_and_pages()
		{
			var settings = Src("Views", "Accounting", "KwLevySettings.cshtml");
			foreach (var f in new[] { "Errs(code + \".ratePct\")", "Errs(code + \".expenseAccountId\")", "Errs(code + \".payableAccountId\")", "Errs(code + \".dueDay\")", "Errs(\"reviewedByName\")", "Errs(\"boardRemunerationAccountId\")" })
				Assert.Contains(f, settings);
			var page = Src("Views", "Accounting", "KwLevies.cshtml");
			Assert.Contains("RefusalAt(\"levyCode\")", page);
			Assert.Contains("RefusalAt(\"fiscalYearId\")", page);
			Assert.Contains("Errs(x.Name)", page);
			Assert.Contains("name=\"fiscalYearId\"", page);
			Assert.Contains("name=\"levy\"", page);
			Assert.Contains("class=\"pagination\"", page);
			Assert.Contains("class=\"text-danger fs-7 mt-1\"", page);
		}

		[Fact]
		public void Every_string_has_its_three_translations()
		{
			var keys = new List<string>(KwLevyService.AllMessages);
			keys.AddRange(KwLevyCodes.All.Select(KwLevyService.LevyName));
			foreach (var v in new[] { "KwLevySettings.cshtml", "KwLevies.cshtml" })
			{
				var s = Src("Views", "Accounting", v);
				keys.AddRange(Regex.Matches(s, @"S[RL]\[""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value));
				// the calculation form's labels and help live in a tuple list
				keys.AddRange(Regex.Matches(s, @"\(""\w+"", ""([^""]+)"", ""([^""]+)""").SelectMany(m => new[] { m.Groups[1].Value, m.Groups[2].Value }));
			}
			var c = Src("Controllers", "AccountingController.KwLevies.cs");
			keys.AddRange(Regex.Matches(c, @"L\[""((?:[^""\\]|\\.)*)""").Select(m => m.Groups[1].Value));
			keys.AddRange(Regex.Matches(c, @"new(?:KwLevyRefusal)?\(null, ""([^""]+)""\)").Select(m => m.Groups[1].Value));
			keys = keys.Distinct().ToList();
			Assert.True(keys.Count > 80, keys.Count.ToString());
			foreach (var lang in new[] { "ar", "en", "fr" })
			{
				var t = Src("Resources", "SharedResources." + lang + ".resx");
				var have = Regex.Matches(t, @"<data name=""([^""]*)""").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
				Assert.Empty(keys.Where(k => !have.Contains(k)).Select(k => lang + ": " + k));
				Assert.Empty(have.GroupBy(k => k, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1 && keys.Contains(g.Key, StringComparer.OrdinalIgnoreCase)).Select(g => lang + ": " + string.Join(" / ", g)));
			}
		}

		[Fact]
		public void No_local_or_parameter_in_the_new_files_is_named_from_or_to()
		{
			foreach (var f in new[] { new[] { "BL", "KwLevyService.cs" }, new[] { "Controllers", "AccountingController.KwLevies.cs" }, new[] { "BL", "Reporting", "KwLevyDatasets.cs" } })
				Assert.DoesNotMatch(@"\bvar (from|to)\b|\b(DateTime\??|int\??|string\??|decimal\??) (from|to)\b", Src(f));
		}

		[Fact]
		public void The_report_is_registered_and_reads_one_company()
		{
			var def = KwLevyDatasets.Computations();
			Assert.Equal(AccountingReportPermissions.View, def.RequiredPermissionKey);
			Assert.Contains(def.Parameters, p => p.SystemSupplied);
			// a Kuwaiti dinar figure prints with its three decimals (the platform default N2 printed 1,300.000 as 1,300.00)
			Assert.All(def.Fields.Where(f => f.Type == ReportFieldType.Money), f => Assert.Equal("N3", f.Format));
			// A4 portrait leaves about 186 mm. Wider, and the renderer shrinks every column until dates, statuses and entry
			// numbers print cut off ("2027-04...", "Revers..."), which is what the first printed report showed.
			// Report Studio's automatic layout takes at most 9 columns and scales them into 182 mm (A4, 14 mm margins):
			// wider than that and every column shrinks, so a date or a status loses its end to an ellipsis
			var shown = KwLevyDatasets.Computations().Fields.Where(f => f.VisibleByDefault).ToList();
			Assert.InRange(shown.Count, 1, 9);
			Assert.InRange(shown.Sum(f => f.WidthMm), 150, 182);
			Assert.All(shown.Where(f => f.Type == ReportFieldType.Date), f => Assert.True(f.WidthMm >= 21, f.Key));
			var src = Src("BL", "Reporting", "KwLevyDatasets.cs");
			Assert.Contains("if (context.CompanyId <= 0) return builder.Build(totalRowCount: 0);", src);
			Assert.Contains("c.CompanyID == co", src);
			var reg = Src("BL", "Reporting", "ReportingRegistration.cs");
			Assert.Contains("AddSingleton<IReportDefinitionProvider, KwLevyReportDefinitionProvider>()", reg);
			Assert.Contains("AddScoped<IReportDataSource, KwLevyDataSource>()", reg);
			Assert.Contains("KwLevyDatasets.Computations()", reg);
			Assert.Contains("/Reports/Viewer?id=@(CrossBuy.BL.Reporting.KwLevyDatasets.Code)&run=true", Src("Views", "Accounting", "KwLevies.cshtml"));
		}

		[Fact]
		public void The_assistant_and_the_menu_know_the_screens()
		{
			var skill = Src("AiSkills", "compute-kuwait-levies", "SKILL.md");
			Assert.StartsWith("---\nname: compute-kuwait-levies\n", skill.Replace("\r\n", "\n"));
			Assert.Contains("Accounting › Tax › Zakat, NLST and KFAS", skill);
			Assert.Contains("not reviewed by an accountant", skill);
			var menu = Src("Models", "Menu", "MainMenu.cs");
			Assert.Contains("Action = \"KwLevies\", Controller = \"Accounting\"", menu);
			Assert.Contains("AddScoped<CrossBuy.BL.IKwLevyService, CrossBuy.BL.KwLevyService>", Src("Program.cs"));
		}

		private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(parts).ToArray()));
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root not found");
		}
	}
}
