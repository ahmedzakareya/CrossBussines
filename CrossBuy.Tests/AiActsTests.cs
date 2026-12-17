using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Controllers;
using CrossBuy.Models.Context.Platform;
using Xunit;

namespace CrossBuy.Tests
{
	/// AI-9: the catalogue of the assistant's acts (AiActsController). DB-free: fake acts and rule objects only.
	/// What is pinned: the list is the acts themselves, one per key; and the limit shown for an act is the one the
	/// policy gate applies to the reader, read through the gate's own resolver.
	public class AiActsTests
	{
		private class Act : IPageAction
		{
			public Act(string key, string module = "Accounting", PageUndo undo = PageUndo.Final) { Key = key; Module = module; Undo = undo; }
			public string Page => "acc.page";
			public PageUndo Undo { get; }
			public string Key { get; }
			public string Module { get; }
			public string Action => "post";
			public AskText Title => AskText.Of("إجراء " + Key, "Act " + Key);
			public AskText Example => AskText.Of("", "");
			public IReadOnlyCollection<string> Keywords => Array.Empty<string>();
			public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default) => Task.FromResult(new PagePlan());
			public Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
				=> Task.FromResult(new PageDone(false, AskText.Of("", ""), "no"));
		}

		private sealed class MoneyAct : Act, IPageMoneyAct
		{
			private readonly bool _files;
			public MoneyAct(string key, bool files = false) : base(key) { _files = files; }
			public Task<MoneyAmount?> AmountAsync(PagePlan plan, AskScope scope, CancellationToken ct = default) => Task.FromResult<MoneyAmount?>(null);
			public bool Files => _files;
		}

		private static AiActPolicy Rule(string act, string? role = null, bool on = true, decimal? max = null)
			=> new() { ActKey = act, Role = role, Enabled = on, MaxAmount = max, CompanyId = 1 };

		private static readonly string[] None = Array.Empty<string>();

		[Fact]
		public void The_catalogue_is_the_acts_one_per_key_by_module_then_key()
		{
			var list = AiActsController.Distinct(new IPageAction[]
			{
				new Act("tasks.create", "Tasks"), new Act("acc.receipt"), new Act("ACC.RECEIPT"), new Act("acc.journal"),
			});
			Assert.Equal(new[] { "acc.journal", "acc.receipt", "tasks.create" }, list.Select(a => a.Key).ToArray());
		}

		[Fact]
		public void No_rule_means_no_limit_of_its_own()
			=> Assert.Equal(AiActLimitKind.None, AiActsController.LimitOf(new MoneyAct("acc.receipt"), Array.Empty<AiActPolicy>(), None).Kind);

		[Fact]
		public void The_company_wide_stop_is_shown_on_every_act()
		{
			var rules = new[] { Rule(AiActPolicy.EveryAct, on: false) };
			Assert.Equal(AiActLimitKind.Stopped, AiActsController.LimitOf(new Act("tasks.create", "Tasks"), rules, None).Kind);
			Assert.Equal(AiActLimitKind.Stopped, AiActsController.LimitOf(new MoneyAct("acc.receipt"), rules, None).Kind);
		}

		[Fact]
		public void A_switched_off_act_is_off()
			=> Assert.Equal(AiActLimitKind.Disabled, AiActsController.LimitOf(new Act("acc.journal"), new[] { Rule("acc.journal", on: false) }, None).Kind);

		[Fact]
		public void A_ceiling_is_shown_on_an_act_that_moves_money_with_where_the_excess_goes()
		{
			var limit = AiActsController.LimitOf(new MoneyAct("acc.journal", files: true), new[] { Rule("acc.journal", max: 500m), Rule(AiActPolicy.EveryAct, max: 1000m) }, None);
			Assert.Equal(AiActLimitKind.Ceiling, limit.Kind);
			Assert.Equal(500m, limit.Max);   // the smaller of the act's own and every act's, as the gate takes it
		}

		[Fact]
		public void A_ceiling_on_an_act_that_moves_no_money_is_no_ceiling_as_in_the_gate()
			=> Assert.Equal(AiActLimitKind.Rule, AiActsController.LimitOf(new Act("tasks.create", "Tasks"), new[] { Rule("tasks.create", max: 100m) }, None).Kind);

		[Fact]
		public void A_rule_for_a_role_the_reader_lacks_does_not_apply_to_them_but_is_mentioned()
		{
			var rules = new[] { Rule("acc.receipt", role: "Cashier", on: false) };
			var forOthers = AiActsController.LimitOf(new MoneyAct("acc.receipt"), rules, new[] { "Accountant" });
			Assert.Equal(AiActLimitKind.None, forOthers.Kind);
			Assert.True(forOthers.ByRole);
			Assert.Equal(AiActLimitKind.Disabled, AiActsController.LimitOf(new MoneyAct("acc.receipt"), rules, new[] { "Cashier" }).Kind);
		}

		[Fact]
		public void A_removed_rule_is_no_rule()
		{
			var gone = Rule("acc.journal", on: false);
			gone.RemovedAtUtc = DateTime.UtcNow;
			Assert.Equal(AiActLimitKind.None, AiActsController.LimitOf(new Act("acc.journal"), new[] { gone }, None).Kind);
		}

		[Theory]
		[InlineData(false, null, null)]
		[InlineData(true, null, null)]
		[InlineData(true, 250.0, null)]
		[InlineData(true, null, "Cashier")]
		[InlineData(false, 250.0, "Cashier")]
		public void Off_and_stopped_agree_with_the_gates_own_resolver(bool on, double? max, string? role)
		{
			var rules = new[] { Rule("acc.receipt", role, on, max is double d ? (decimal)d : null) };
			var roles = new[] { "Cashier" };
			var gate = AiActPolicyRules.Resolve(rules, "acc.receipt", roles);
			var shown = AiActsController.LimitOf(new MoneyAct("acc.receipt"), rules, roles);
			Assert.Equal(!gate.Enabled, shown.Kind is AiActLimitKind.Disabled or AiActLimitKind.Stopped);
			if (gate.Enabled) Assert.Equal(gate.Ceiling, shown.Kind == AiActLimitKind.Ceiling ? shown.Max : null);
		}

		private static string Source(params string[] parts)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy.sln"))) dir = dir.Parent;
			Assert.NotNull(dir);
			return File.ReadAllText(Path.Combine(new[] { dir!.FullName, "CrossBuy" }.Concat(parts).ToArray()));
		}

		[Fact]
		public void The_screen_reads_the_acts_and_the_gates_resolver_and_is_in_the_menu()
		{
			var c = Source("Controllers", "AiActsController.cs");
			Assert.Contains("IEnumerable<IPageAction> acts", c);
			Assert.Contains("AiActPolicyRules.Resolve(", c);
			Assert.Contains("Controller = \"AiActs\"", Source("Models", "Menu", "MainMenu.cs"));
		}
	}
}
