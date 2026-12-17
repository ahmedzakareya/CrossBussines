using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Controllers;
using CrossBuy.Models;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Platform;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// AI-3 + AI-4 — the assistant's controls: what it may run, for whom, and up to what amount. DB-free: the rules
	// are folded and compared as pure functions, the run is driven through the real PageAssistant.RunAsync with a
	// fake gate, and the wiring, the company filter and the slice are read from the model and the source.
	// =================================================================================================
	public sealed class AiActPoliciesTests
	{
		// ---- the rules, folded --------------------------------------------------------------------------------

		private static AiActPolicy R(string act, string? role = null, bool on = true, decimal? max = null, bool removed = false) => new()
		{ CompanyId = 1, ActKey = act, Role = role, Enabled = on, MaxAmount = max, RemovedAtUtc = removed ? DateTime.UtcNow : null };

		private static readonly string[] Clerk = { "AccClerk" };

		[Fact]
		public void No_rules_is_todays_behaviour_enabled_and_no_ceiling()
		{
			var rule = AiActPolicyRules.Resolve(Array.Empty<AiActPolicy>(), "acc.journal", Clerk);
			Assert.True(rule.Enabled);
			Assert.False(rule.Stopped);
			Assert.Null(rule.Ceiling);
		}

		[Fact]
		public void The_company_wide_stop_stops_every_act_for_everybody()
		{
			var rule = AiActPolicyRules.Resolve(new[] { R("*", on: false) }, "tasks.create", Array.Empty<string>());
			Assert.True(rule.Stopped);
			Assert.False(rule.Enabled);
		}

		[Fact]
		public void An_act_switched_off_is_off_and_others_are_untouched()
		{
			var rows = new[] { R("acc.journal", on: false) };
			Assert.False(AiActPolicyRules.Resolve(rows, "acc.journal", Clerk).Enabled);
			Assert.False(AiActPolicyRules.Resolve(rows, "ACC.JOURNAL", Clerk).Enabled);   // act keys compare without case
			Assert.True(AiActPolicyRules.Resolve(rows, "inv.transfer", Clerk).Enabled);
		}

		[Fact]
		public void A_role_rule_applies_only_to_holders_of_that_exact_role()
		{
			var rows = new[] { R("acc.journal", "AccClerk", on: false) };
			Assert.False(AiActPolicyRules.Resolve(rows, "acc.journal", Clerk).Enabled);
			Assert.True(AiActPolicyRules.Resolve(rows, "acc.journal", new[] { "AccChief" }).Enabled);
			Assert.True(AiActPolicyRules.Resolve(rows, "acc.journal", new[] { "accclerk" }).Enabled);   // a role is an identifier: ordinal
		}

		[Fact]
		public void The_lowest_matching_ceiling_wins_and_a_removed_rule_counts_for_nothing()
		{
			var rows = new[]
			{
				R("acc.journal", max: 5000m),
				R("acc.journal", "AccClerk", max: 1000m),
				R("acc.journal", "AccChief", max: 50m),          // not held
				R("acc.journal", max: 10m, removed: true),       // removed
				R("*", "AccClerk", on: false, removed: true),    // removed
			};
			var rule = AiActPolicyRules.Resolve(rows, "acc.journal", Clerk);
			Assert.True(rule.Enabled);
			Assert.Equal(1000m, rule.Ceiling);
			Assert.Equal(5000m, AiActPolicyRules.Resolve(rows, "acc.journal", Array.Empty<string>()).Ceiling);
		}

		[Fact]
		public void Every_act_off_for_one_role_is_not_the_company_stop()
		{
			var rule = AiActPolicyRules.Resolve(new[] { R("*", "AccClerk", on: false) }, "acc.journal", Clerk);
			Assert.False(rule.Enabled);
			Assert.False(rule.Stopped);
			Assert.True(AiActPolicyRules.Resolve(new[] { R("*", "AccClerk", on: false) }, "acc.journal", new[] { "AccChief" }).Enabled);
		}

		// ---- the comparison ------------------------------------------------------------------------------------

		[Theory]
		[InlineData(999.99, 1000, false, AiPolicyKind.Allow)]
		[InlineData(1000, 1000, false, AiPolicyKind.Allow)]                 // at the ceiling is within it
		[InlineData(1000.0001, 1000, false, AiPolicyKind.AboveCeilingRefuse)]
		[InlineData(1000.0001, 1000, true, AiPolicyKind.AboveCeilingFile)]
		[InlineData(0, 0, false, AiPolicyKind.Allow)]
		[InlineData(0.01, 0, true, AiPolicyKind.AboveCeilingFile)]          // a zero ceiling files everything that moves money
		public void Compare_allows_at_or_under_and_files_or_refuses_above(double value, double ceiling, bool files, AiPolicyKind kind)
		{
			var v = AiActPolicyGate.Compare((decimal)value, (decimal)ceiling, files);
			Assert.Equal(kind, v.Kind);
		}

		[Theory]
		[InlineData(AiPolicyKind.Allow, false, null)]
		[InlineData(AiPolicyKind.AboveCeilingFile, false, "filed_for_approval")]
		[InlineData(AiPolicyKind.Disabled, true, "act_disabled")]
		[InlineData(AiPolicyKind.Stopped, true, "assistant_stopped")]
		[InlineData(AiPolicyKind.AboveCeilingRefuse, true, "above_ceiling")]
		[InlineData(AiPolicyKind.NoRate, true, "no_rate")]
		[InlineData(AiPolicyKind.AmountUnknown, true, "amount_unknown")]
		[InlineData(AiPolicyKind.Unavailable, true, "policy_unavailable")]
		public void Every_verdict_has_its_code_and_every_refusal_says_why_in_both_languages(AiPolicyKind kind, bool refuses, string? code)
		{
			var v = new AiPolicyVerdict(kind);
			Assert.Equal(refuses, v.Refuses);
			Assert.Equal(code, v.Code);
			if (refuses)
			{
				Assert.False(string.IsNullOrWhiteSpace(v.Said.Ar));
				Assert.False(string.IsNullOrWhiteSpace(v.Said.En));
			}
		}

		// ---- checking a rule field by field --------------------------------------------------------------------

		private static (string? Field, AskText? Error) V(AiActPolicyInput i, params AiActPolicy[] live) =>
			AiActPolicyStore.Validate(i, live,
				roleIsKnown: (act, role) => role is "AccClerk" or "AccChief",
				actIsKnown: k => k.ToLowerInvariant() is "acc.journal" or "tasks.create",   // as the screen: act keys without case
				actMovesMoney: k => k.ToLowerInvariant() == "acc.journal");

		[Fact]
		public void A_good_rule_passes()
		{
			Assert.Null(V(new AiActPolicyInput(null, "acc.journal", "AccClerk", true, 1000m)).Field);
			Assert.Null(V(new AiActPolicyInput(null, "tasks.create", null, false, null)).Field);
			Assert.Null(V(new AiActPolicyInput(null, "*", null, false, null)).Field);       // the stop
			Assert.Null(V(new AiActPolicyInput(null, "*", "AccClerk", false, null)).Field);
		}

		[Theory]
		[InlineData("", null, true, null, "ActKey")]
		[InlineData("no.such.act", null, true, null, "ActKey")]
		[InlineData("acc.journal", "Janitor", true, null, "Role")]
		[InlineData("acc.journal", null, true, "-1", "MaxAmount")]
		[InlineData("acc.journal", null, true, "1000000000000", "MaxAmount")]
		[InlineData("tasks.create", null, true, "10", "MaxAmount")]   // not a money act
		[InlineData("*", "AccClerk", true, "10", "MaxAmount")]       // never on every act
		[InlineData("*", null, true, null, "Enabled")]             // a new enabled rule for everything does nothing
		public void A_wrong_rule_names_the_field_it_is_wrong_in(string act, string? role, bool on, string? max, string field)
		{
			var (f, e) = V(new AiActPolicyInput(null, act, role, on, max == null ? null : decimal.Parse(max, System.Globalization.CultureInfo.InvariantCulture)));
			Assert.Equal(field, f);
			Assert.False(string.IsNullOrWhiteSpace(e!.Ar));
			Assert.False(string.IsNullOrWhiteSpace(e.En));
		}

		[Fact]
		public void A_second_rule_for_the_same_act_and_role_is_refused_but_editing_the_first_is_not()
		{
			var live = R("acc.journal", "AccClerk", max: 5m);
			live.Id = 4;
			Assert.Equal("Role", V(new AiActPolicyInput(null, "acc.journal", "AccClerk", true, 9m), live).Field);
			Assert.Equal("Role", V(new AiActPolicyInput(null, "ACC.JOURNAL", "AccClerk", true, 9m), live).Field);
			Assert.Null(V(new AiActPolicyInput(4, "acc.journal", "AccClerk", true, 9m), live).Field);
			Assert.Null(V(new AiActPolicyInput(null, "acc.journal", "AccChief", true, 9m), live).Field);
		}

		// ---- the run: the gate is asked at the press, and its answer is obeyed --------------------------------

		private sealed class FakeGate : IAiActPolicyGate
		{
			public AiPolicyVerdict Verdict = new(AiPolicyKind.Allow);
			public int Asked;
			public Task<AiPolicyVerdict> CheckAsync(IPageAction act, PagePlan plan, AskScope scope, CancellationToken ct = default)
			{ Asked++; return Task.FromResult(Verdict); }
		}

		private sealed class FixedContext : IBusinessContextAccessor
		{
			public static readonly BusinessContext Me = new()
			{ CompanyId = 1, EmployeeId = 7, UserId = "u7", Source = BusinessContextSource.Http, CorrelationId = Guid.NewGuid() };
			public Task<BusinessContext> GetCurrentAsync(CancellationToken ct = default) => Task.FromResult(Me);
			public Task<BusinessContext?> TryGetCurrentAsync(CancellationToken ct = default) => Task.FromResult<BusinessContext?>(Me);
		}

		private sealed class Company : IRequestCompanyResolver
		{
			public Task<CompanyResolution> ResolveAsync(int? requestSuppliedCompanyId = null, CancellationToken cancellationToken = default)
				=> Task.FromResult(new CompanyResolution { Ok = true, CompanyId = 1, EmployeeId = 7 });
		}

		private sealed class Module : IModuleAccessService
		{
			public string Scope => "TestMod";
			public IReadOnlyCollection<string> Actions => new[] { "write" };
			public Task<bool> CanAsync(BusinessContext context, string action, PermissionTarget? target = null, CancellationToken cancellationToken = default)
				=> Task.FromResult(true);
			public Task<IReadOnlyList<string>> RolesAsync(BusinessContext context, CancellationToken cancellationToken = default)
				=> Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
		}

		private sealed class Plans : IPagePlanStore
		{
			public PagePlan? Held;
			public void Keep(PagePlan plan) => Held = plan;
			public PagePlan? Take(string? planId) { var p = Held; Held = null; return p; }
		}

		private class Act : IPageAction
		{
			public int Ran;
			public string Page => "t.page";
			public string Key => "t.act";
			public string Module => "TestMod";
			public string Action => "write";
			public AskText Title => AskText.Of("إجراء تجريبي", "A test act");
			public AskText Example => AskText.Of("", "");
			public IReadOnlyCollection<string> Keywords => Array.Empty<string>();
			public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
			{ Ran++; return Task.FromResult(new PageDone(true, AskText.Of("تم", "Done"), null, 1, "/x/1")); }
		}

		private sealed class MoneyAct : Act, IPageMoneyAct
		{
			public bool CanFile = true;
			public int Filed;
			public Task<MoneyAmount?> AmountAsync(PagePlan plan, AskScope scope, CancellationToken ct = default) => Task.FromResult<MoneyAmount?>(new MoneyAmount(10m));
			public bool Files => CanFile;
			public Task<PageDone> FileAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
			{ Filed++; return Task.FromResult(new PageDone(true, AskText.Of("رُفع للاعتماد", "Filed"), "filed_for_approval", 2, "/x/2")); }
		}

		private static PagePlan Plan() => new()
		{
			Id = "p1", Page = "t.page", ActionKey = "t.act",
			Summary = AskText.Of("قيد تجريبي", "A test entry"),
			Fields = new[] { new PagePlanField("amount", AskText.Of("المبلغ", "Amount"), "10") },
			Parameters = new Dictionary<string, string?> { ["amount"] = "10" },
		};

		private static PageAssistant Build(IPageAction act, FakeGate gate) =>
			new(new Company(), new FixedContext(), Array.Empty<IPageAi>(), new[] { act }, new IModuleAccessService[] { new Module() },
				new Plans { Held = Plan() }, NullLogger<PageAssistant>.Instance, policy: gate);

		[Theory]
		[InlineData(AiPolicyKind.Stopped, "assistant_stopped")]
		[InlineData(AiPolicyKind.Disabled, "act_disabled")]
		[InlineData(AiPolicyKind.AboveCeilingRefuse, "above_ceiling")]
		[InlineData(AiPolicyKind.NoRate, "no_rate")]
		[InlineData(AiPolicyKind.AmountUnknown, "amount_unknown")]
		[InlineData(AiPolicyKind.Unavailable, "policy_unavailable")]
		public async Task A_refusing_verdict_runs_nothing_and_points_at_the_acts_screen(AiPolicyKind kind, string code)
		{
			var act = new MoneyAct();
			var gate = new FakeGate { Verdict = new AiPolicyVerdict(kind) };
			var done = await Build(act, gate).RunAsync("p1");
			Assert.False(done.Ok);
			Assert.Equal(code, done.Code);
			Assert.Equal(1, gate.Asked);
			Assert.Equal(0, act.Ran);
			Assert.Equal(0, act.Filed);
		}

		[Fact]
		public async Task Within_the_limit_the_act_runs_as_today()
		{
			var act = new MoneyAct();
			var done = await Build(act, new FakeGate()).RunAsync("p1");
			Assert.True(done.Ok);
			Assert.Equal(1, act.Ran);
			Assert.Equal(0, act.Filed);
		}

		[Fact]
		public async Task Above_the_limit_an_act_with_an_approval_workflow_files_and_does_not_run()
		{
			var act = new MoneyAct();
			var done = await Build(act, new FakeGate { Verdict = new AiPolicyVerdict(AiPolicyKind.AboveCeilingFile, 10m, 5m) }).RunAsync("p1");
			Assert.True(done.Ok);
			Assert.Equal("filed_for_approval", done.Code);
			Assert.Equal(1, act.Filed);
			Assert.Equal(0, act.Ran);
		}

		[Fact]
		public async Task File_it_for_an_act_that_cannot_file_is_refused_never_run()
		{
			var money = new MoneyAct { CanFile = false };
			var done = await Build(money, new FakeGate { Verdict = new AiPolicyVerdict(AiPolicyKind.AboveCeilingFile) }).RunAsync("p1");
			Assert.False(done.Ok);
			Assert.Equal("above_ceiling", done.Code);
			Assert.Equal(0, money.Ran);
			Assert.Equal(0, money.Filed);

			var plain = new Act();
			done = await Build(plain, new FakeGate { Verdict = new AiPolicyVerdict(AiPolicyKind.AboveCeilingFile) }).RunAsync("p1");
			Assert.False(done.Ok);
			Assert.Equal(0, plain.Ran);
		}

		// ---- while the plan is still asking: a refusal that is already certain ends it now ---------------------------

		/// An act that has the amount but still asks a question (which cash account), the way the vouchers do.
		private sealed class AskingAct : IPageAction, IPageMoneyAct
		{
			public int Ran;
			public string Page => "t.page";
			public string Key => "t.ask";
			public string Module => "TestMod";
			public string Action => "write";
			public AskText Title => AskText.Of("سند قبض تجريبي", "A test receipt");
			public AskText Example => AskText.Of("", "");
			public IReadOnlyCollection<string> Keywords => new[] { "سند قبض" };
			public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default) => Task.FromResult(new PagePlan
			{
				Page = Page,
				Fields = new[]
				{
					new PagePlanField("amount", AskText.Of("المبلغ", "Amount"), "250"),
					new PagePlanField("blocked", AskText.Of("الصندوق", "Account"), null, AskText.Of("من أي حساب؟", "Which account?")),
				},
				Choices = new[] { new PageChoice("110101", null, null, question + " __1") },
				Parameters = new Dictionary<string, string?> { ["amount"] = "250" },
			});
			public Task<MoneyAmount?> AmountAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
				=> Task.FromResult<MoneyAmount?>(new MoneyAmount(250m));
			public Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
			{ Ran++; return Task.FromResult(new PageDone(true, AskText.Of("تم", "Done"))); }
		}

		[Theory]
		[InlineData(AiPolicyKind.AboveCeilingRefuse)]
		[InlineData(AiPolicyKind.Disabled)]
		[InlineData(AiPolicyKind.Stopped)]
		[InlineData(AiPolicyKind.Unavailable)]
		public async Task A_certain_refusal_ends_the_conversation_before_the_next_question(AiPolicyKind kind)
		{
			var act = new AskingAct();
			var gate = new FakeGate { Verdict = new AiPolicyVerdict(kind) };
			var plan = await Build(act, gate).PlanAsync("t.page", "سند قبض 250");
			Assert.Equal(AskRefusal.NotPermitted, plan.Refusal);
			Assert.Equal(new AiPolicyVerdict(kind).Said.Ar, plan.Message?.Ar);
			Assert.Empty(plan.Choices);
			Assert.Equal(1, gate.Asked);
			Assert.Equal(0, act.Ran);
		}

		[Theory]
		[InlineData(AiPolicyKind.Allow)]
		[InlineData(AiPolicyKind.AmountUnknown)]
		[InlineData(AiPolicyKind.NoRate)]
		[InlineData(AiPolicyKind.AboveCeilingFile)]
		public async Task An_amount_not_yet_measured_or_a_limit_the_act_files_past_keeps_asking(AiPolicyKind kind)
		{
			var plan = await Build(new AskingAct(), new FakeGate { Verdict = new AiPolicyVerdict(kind) }).PlanAsync("t.page", "سند قبض 250");
			Assert.Equal(AskRefusal.None, plan.Refusal);
			Assert.False(plan.Ready);
			Assert.Single(plan.Choices);
		}

		[Fact]
		public void The_vouchers_carry_the_amount_on_every_question_asked_after_it()
		{
			var src = Source("BL", "Platform", "Ai", "Pages", "AccountingMoneyActs.cs");
			// materiality, cash-or-bank, no account, which account: every Blocked after the amount is known
			Assert.Equal(4, Regex.Matches(src, @"Said\(Blocked\(").Count);
			var after = src[src.IndexOf("keep.Add(new PagePlanField(\"amount\"", StringComparison.Ordinal)..];
			Assert.Equal(Regex.Matches(after, @"return (Said\()?Blocked\(").Count, Regex.Matches(after, @"Said\(Blocked\(").Count);
		}

		// ---- which acts move money, and which file ----------------------------------------------------------------

		[Fact]
		public void The_money_acts_are_the_ones_that_move_money_and_two_of_them_file()
		{
			var money = typeof(PageAssistant).Assembly.GetTypes()
				.Where(t => t.IsClass && typeof(IPageMoneyAct).IsAssignableFrom(t)).Select(t => t.Name).ToHashSet();
			foreach (var n in new[] { "AccJournalAction", "AccountingMoneyActBase", "BillingCollectAction", "DentalLabBillAction",
				"InventoryTransferAction", "PosItemPriceAction", "PurchasingInvoiceAction", "SellingInvoiceAction" })
				Assert.Contains(n, money);
			var filing = typeof(PageAssistant).Assembly.GetTypes()
				.Where(t => t.IsClass && typeof(IPageMoneyAct).IsAssignableFrom(t) && t.GetProperty("Files")?.DeclaringType == t)
				.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
			Assert.Equal(new[] { "AccJournalAction", "InventoryTransferAction" }, filing);
		}

		// ---- who may change them --------------------------------------------------------------------------------

		[Fact]
		public void Only_company_administration_or_platform_security_may_change_the_rules()
		{
			Assert.True(AiActPoliciesController.MayWrite(new[] { "Admin" }));
			Assert.True(AiActPoliciesController.MayWrite(new[] { "HrManager", "Administrator" }));
			Assert.True(AiActPoliciesController.MayWrite(new[] { "SuperAdmin" }));
			Assert.True(AiActPoliciesController.MayWrite(new[] { "PlatformOps" }));
			Assert.False(AiActPoliciesController.MayWrite(new[] { "HrManager" }));
			Assert.False(AiActPoliciesController.MayWrite(new[] { "admin" }));
			Assert.False(AiActPoliciesController.MayWrite(Array.Empty<string>()));
		}

		[Fact]
		public void Every_write_asks_the_authority_in_its_own_body()
		{
			var src = Source("Controllers", "AiActPoliciesController.cs");
			Assert.Equal(3, Regex.Matches(src, @"\[HttpPost\(").Count);
			Assert.Equal(3, Regex.Matches(src, @"\[ValidateAntiForgeryToken\]").Count);
			Assert.Equal(3, CountOf(src, "if (who == null || !writer) return Forbid();"));
			// declared too, so the authorization analyzer sees it: the elevated platform gate, never the accounting tier
			Assert.Equal(3, Regex.Matches(src, @"^\s*\[PlatformOps\(requireElevated: true\)\]\s*$", RegexOptions.Multiline).Count);
			Assert.Equal(new[] { "Admin", "Administrator", "SuperAdmin", "PlatformOps" }.OrderBy(x => x, StringComparer.Ordinal),
				GrantAdminIdentityRoles.CompanyAdministration.Concat(GrantAdminIdentityRoles.PlatformSecurity).OrderBy(x => x, StringComparer.Ordinal));
			Assert.Equal(PlatformOpsAttribute.AdminRoles.OrderBy(x => x, StringComparer.Ordinal),
				GrantAdminIdentityRoles.CompanyAdministration.Concat(GrantAdminIdentityRoles.PlatformSecurity).OrderBy(x => x, StringComparer.Ordinal));
			// and every write goes through the store, which records the change in the same SaveChanges
			Assert.DoesNotContain("SaveChangesAsync", src, StringComparison.Ordinal);
			var store = Source("BL", "Platform", "Ai", "AiActPolicies.cs");
			Assert.Equal(2, CountOf(store, "_db.SaveChangesAsync("));
			Assert.Equal(3, CountOf(store, "new AiActPolicyChange"));   // add, edit, remove
		}

		// ---- wiring, filter, slice ---------------------------------------------------------------------------------

		private static string RepoRoot()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy.sln"))) dir = dir.Parent;
			Assert.NotNull(dir);
			return dir!.FullName;
		}

		private static string Source(params string[] parts) =>
			File.ReadAllText(Path.Combine(new[] { RepoRoot(), "CrossBuy" }.Concat(parts).ToArray()));

		[Fact]
		public void The_gate_and_the_store_are_registered_per_request()
		{
			var program = Source("Program.cs");
			Assert.Contains("builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAiActPolicyGate, CrossBuy.BL.Platform.Ai.AiActPolicyGate>();", program, StringComparison.Ordinal);
			Assert.Contains("builder.Services.AddScoped<CrossBuy.BL.Platform.Ai.IAiActPolicyStore, CrossBuy.BL.Platform.Ai.AiActPolicyStore>();", program, StringComparison.Ordinal);
			Assert.Contains("AiActPolicyModel.Configure(builder, this);", Source("Models", "Context", "CrossDbContext.cs"), StringComparison.Ordinal);
		}

		private static IModel Model()
		{
			var mb = new ModelBuilder();
			AiActPolicyModel.Configure(mb, null);
			return mb.FinalizeModel();
		}

		[Fact]
		public void Both_tables_are_held_to_the_resolved_company()
		{
			var m = Model();
			foreach (var t in new[] { typeof(AiActPolicy), typeof(AiActPolicyChange) })
			{
				var filter = m.FindEntityType(t)!.GetQueryFilter();
				Assert.NotNull(filter);
				Assert.Contains("CompanyScope", filter!.ToString(), StringComparison.Ordinal);
				Assert.Contains("CompanyId", filter.ToString(), StringComparison.Ordinal);
			}
		}

		[Fact]
		public void The_slice_creates_exactly_the_columns_the_model_reads()
		{
			var sql = Source("deploy", "sql", "platform_ai_act_policies.sql");
			var m = Model();
			foreach (var (type, table) in new[] { (typeof(AiActPolicy), "AiActPolicies"), (typeof(AiActPolicyChange), "AiActPolicyChanges") })
			{
				var et = m.FindEntityType(type)!;
				Assert.Equal(table, et.GetTableName());
				var start = sql.IndexOf("CREATE TABLE dbo." + table + "\n", StringComparison.Ordinal);
				Assert.True(start >= 0, table);
				var body = sql.Substring(start, sql.IndexOf("\n    );", start, StringComparison.Ordinal) - start);
				var created = Regex.Matches(body, @"^\s+\[(\w+)\]\s+\w", RegexOptions.Multiline).Select(x => x.Groups[1].Value).OrderBy(x => x, StringComparer.Ordinal).ToArray();
				// every scalar property of the entity (a bare ModelBuilder lists only the configured ones), not the navigation
				var read = type.GetProperties().Where(p => p.CanWrite && (p.PropertyType.IsValueType || p.PropertyType == typeof(string)))
					.Select(p => p.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray();
				Assert.Equal(read, created);
			}
			Assert.Contains("REFERENCES dbo.AiActPolicies ([Id])", sql, StringComparison.Ordinal);
			Assert.Equal(DeleteBehavior.NoAction, m.FindEntityType(typeof(AiActPolicyChange))!.GetForeignKeys().Single().DeleteBehavior);
		}

		[Fact]
		public void The_controls_are_on_the_platform_menu_beside_the_record()
		{
			var items = CrossBuy.Models.Menu.MainMenu.Platform().SelectMany(c => c.Items).ToList();
			var item = items.SingleOrDefault(i => i.Controller == "AiActPolicies");
			Assert.NotNull(item);
			Assert.Equal("ضوابط المساعد", item!.LabelAr);
			Assert.Null(item.Perm);
			Assert.Equal(items.FindIndex(i => i.Controller == "AiActRuns") + 1, items.IndexOf(item));
		}

		private static int CountOf(string s, string what)
		{
			int n = 0, i = 0;
			while ((i = s.IndexOf(what, i, StringComparison.Ordinal)) >= 0) { n++; i += what.Length; }
			return n;
		}
	}
}
