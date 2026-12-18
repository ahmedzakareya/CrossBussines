using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Controllers;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// AI-5 — several jobs in one sentence become ONE ordered chain: across screens, each step planned only
	// after the one before it ran, each still confirmed, a stop on the first failure, and a step that says
	// «him» finds the record the step before it made by its file number. DB-free: the real PageAssistant,
	// with fake screens, acts and plan store.
	// =================================================================================================
	public sealed class AiChainTests
	{
		// ---- fakes -------------------------------------------------------------------------------------------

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
			public bool Allow = true;
			public string Scope => "TestMod";
			public IReadOnlyCollection<string> Actions => new[] { "write", "read" };
			public Task<bool> CanAsync(BusinessContext context, string action, PermissionTarget? target = null, CancellationToken cancellationToken = default)
				=> Task.FromResult(Allow);
			public Task<IReadOnlyList<string>> RolesAsync(BusinessContext context, CancellationToken cancellationToken = default)
				=> Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
		}

		private sealed class Plans : IPagePlanStore
		{
			public readonly Dictionary<string, PagePlan> Held = new();
			public void Keep(PagePlan plan) => Held[plan.Id] = plan;
			public PagePlan? Take(string? planId)
			{
				if (planId == null || !Held.TryGetValue(planId, out var p)) return null;
				Held.Remove(planId);
				return p;
			}
		}

		private sealed class Screen : IPageAi
		{
			public Screen(string page) { Page = page; }
			public string Page { get; }
			public string Module => "TestMod";
			public string Action => "read";
			public AskText Title => AskText.Of("شاشة " + Page, "Screen " + Page);
			public Task<PageReport> ReportAsync(AskScope scope, CancellationToken ct = default) => throw new NotSupportedException();
		}

		/// An act that records the sentence it was planned from and plans one good field.
		private sealed class Act : IPageAction
		{
			public Act(string page, string key, params string[] keywords) { Page = page; Key = key; Keywords = keywords; }
			public readonly List<string> PlannedFrom = new();
			public int Ran;
			public Func<PageDone>? Result;
			/// A shared name: the people it could mean, each re-asking the same words with a file number.
			public Func<string, IReadOnlyList<PageChoice>>? Choices;
			public string Page { get; }
			public string Key { get; }
			public string Module => "TestMod";
			public string Action => "write";
			public PageUndo Undo => PageUndo.Correctable;
			public AskText Title => AskText.Of("إجراء " + Key, "Act " + Key);
			public AskText Example => AskText.Of("", "");
			public IReadOnlyCollection<string> Keywords { get; }
			public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default)
			{
				PlannedFrom.Add(question);
				if (Choices?.Invoke(question) is { Count: > 0 } people)
					return Task.FromResult(new PagePlan
					{
						Page = Page, ActionKey = Key,
						Fields = new[] { new PagePlanField("patient", AskText.Of("المريض", "Patient"), null, AskText.Of("اختر", "Pick")) },
						Choices = people,
					});
				return Task.FromResult(new PagePlan
				{
					Page = Page, ActionKey = Key,
					Summary = AskText.Of(question, question),
					Fields = new[] { new PagePlanField("said", AskText.Of("الطلب", "Request"), question) },
				});
			}
			public Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
			{
				Ran++;
				return Task.FromResult(Result?.Invoke() ?? new PageDone(true, AskText.Of("تم", "Done"), null, 31, "/x/31"));
			}
		}

		private const string Reg = "t.reg", Desk = "t.desk";

		/// «أحمد» is two people until a file number is added.
		private static IReadOnlyList<PageChoice> Ahmads(string said) =>
			said.Contains("أحمد") && !said.Contains("MRN-")
				? new[]
				{
					new PageChoice("أحمد علي", "MRN-200", null, said + " MRN-200"),
					new PageChoice("أحمد سالم", "MRN-201", null, said + " MRN-201"),
				}
				: Array.Empty<PageChoice>();

		private static (PageAssistant Gate, Act Open, Act Arrive, Module Module, Plans Plans) Build() => Build(out _);

		private static (PageAssistant Gate, Act Open, Act Arrive, Module Module, Plans Plans) Build(out Act close)
		{
			var open = new Act(Reg, "t.open", "افتح ملف", "open a file")
			{ Result = () => new PageDone(true, AskText.Of("اتفتح الملف", "File open"), null, 31, "/p/31") { Subject = "MRN-100031" } };
			var arrive = new Act(Desk, "t.arrive", "سجل وصول", "check in") { Choices = Ahmads };
			close = new Act(Desk, "t.close", "اقفل الحساب", "close the account");
			var module = new Module();
			var plans = new Plans();
			var gate = new PageAssistant(new Company(), new FixedContext(), new IPageAi[] { new Screen(Reg), new Screen(Desk) },
				new IPageAction[] { open, arrive, close }, new IModuleAccessService[] { module }, plans, NullLogger<PageAssistant>.Instance);
			return (gate, open, arrive, module, plans);
		}

		private static bool Never(string _) => false;

		// ---- does a step point back? ----------------------------------------------------------------------

		[Theory]
		[InlineData("سجل وصوله عند د. أحمد")]
		[InlineData("احجز له موعدًا")]
		[InlineData("سجل وصول المريض")]
		[InlineData("check him in")]
		public void A_step_that_points_back_is_seen(string said) => Assert.True(PageAssistant.RefersBack(said, Never));

		[Theory]
		[InlineData("سجل وصول أحمد عند د. سامي")]
		[InlineData("check in Ahmad")]
		[InlineData("")]
		public void A_step_that_names_its_own_person_is_not(string said) => Assert.False(PageAssistant.RefersBack(said, Never));

		[Fact]
		public void A_pronoun_glued_to_the_acts_own_word_is_seen_only_where_the_bare_word_is_the_act()
		{
			Assert.True(PageAssistant.RefersBack("سجّله عند د. أحمد", w => w.StartsWith("سجل ", StringComparison.Ordinal)));
			Assert.False(PageAssistant.RefersBack("وجّه الطلب", w => false));
		}

		[Fact]
		public void The_file_number_is_carried_only_into_a_step_of_the_same_module_that_points_back()
		{
			Assert.Equal("سجل وصوله MRN-1", PageAssistant.Carry("سجل وصوله", "MRN-1", "Hospital", "hospital", Never));
			Assert.Equal("سجل وصوله", PageAssistant.Carry("سجل وصوله", "MRN-1", "Hospital", "Inventory", Never));
			Assert.Equal("سجل وصوله", PageAssistant.Carry("سجل وصوله", "MRN-1", "Hospital", null, Never));
			Assert.Equal("سجل وصول أحمد", PageAssistant.Carry("سجل وصول أحمد", "MRN-1", "Hospital", "Hospital", Never));
			Assert.Equal("سجل وصوله MRN-1", PageAssistant.Carry("سجل وصوله MRN-1", "MRN-1", "Hospital", "Hospital", Never));
		}

		// ---- the chain ------------------------------------------------------------------------------------

		[Fact]
		public async Task A_sentence_of_two_screens_jobs_is_one_chain_in_order_each_on_its_own_screen()
		{
			var (gate, _, _, _, _) = Build();
			var chain = await gate.ChainAsync(Reg, "افتح ملف لسالم ثم سجل وصوله");
			Assert.NotNull(chain);
			Assert.Equal(2, chain!.Count);
			Assert.Equal((1, 2, Reg), (chain[0].Number, chain[0].Of, chain[0].Page));
			Assert.Equal((2, 2, Desk), (chain[1].Number, chain[1].Of, chain[1].Page));
			Assert.StartsWith("سجل وصول", chain[1].Said);
		}

		[Fact]
		public async Task One_job_is_no_chain()
		{
			var (gate, _, _, _, _) = Build();
			Assert.Null(await gate.ChainAsync(Reg, "افتح ملف لسالم بن علي"));
		}

		[Fact]
		public async Task A_caller_who_may_run_nothing_gets_no_chain()
		{
			var (gate, _, _, module, _) = Build();
			module.Allow = false;
			Assert.Null(await gate.ChainAsync(Reg, "افتح ملف لسالم ثم سجل وصوله"));
		}

		[Fact]
		public async Task Only_the_first_step_is_planned_and_it_holds_the_rest_on_the_server()
		{
			var (gate, open, arrive, _, plans) = Build();
			var chain = (await gate.ChainAsync(Reg, "افتح ملف لسالم ثم سجل وصوله"))!;
			var first = await gate.PlanStepAsync(chain[0], chain.Skip(1).ToList(), null);

			Assert.True(first.Ready);
			Assert.Single(open.PlannedFrom);
			Assert.Empty(arrive.PlannedFrom);              // the second step is NOT planned before the first runs
			var held = Assert.Single(plans.Held.Values);
			Assert.Equal(Desk, Assert.Single(held.Then).Page);
		}

		[Fact]
		public async Task After_the_first_step_runs_the_next_is_planned_with_the_new_file_number()
		{
			var (gate, open, arrive, _, _) = Build();
			var chain = (await gate.ChainAsync(Reg, "افتح ملف لسالم ثم سجل وصوله"))!;
			var first = await gate.PlanStepAsync(chain[0], chain.Skip(1).ToList(), null);

			var done = await gate.RunAsync(first.Id);
			Assert.True(done.Ok);
			Assert.Equal(1, open.Ran);
			Assert.Equal("TestMod", done.Module);          // stamped by the gate from the act
			Assert.Equal("MRN-100031", done.Subject);
			var next = Assert.Single(done.Then);

			var second = await gate.PlanStepAsync(next, done.Then.Skip(1).ToList(), done);
			Assert.True(second.Ready);
			Assert.EndsWith("MRN-100031", Assert.Single(arrive.PlannedFrom));
			Assert.Equal(0, arrive.Ran);                    // planned, not run: it waits for its own confirm
		}

		[Fact]
		public async Task A_step_that_names_another_person_is_planned_exactly_as_said()
		{
			var (gate, _, arrive, _, _) = Build();
			var chain = (await gate.ChainAsync(Reg, "افتح ملف لسالم ثم سجل وصول أحمد"))!;
			var first = await gate.PlanStepAsync(chain[0], chain.Skip(1).ToList(), null);
			var done = await gate.RunAsync(first.Id);
			await gate.PlanStepAsync(done.Then[0], Array.Empty<PageStep>(), done);
			Assert.DoesNotContain("MRN-", Assert.Single(arrive.PlannedFrom));
		}

		[Fact]
		public async Task A_refused_run_stops_the_chain_and_still_names_the_steps_behind_it()
		{
			var (gate, open, arrive, module, _) = Build();
			var chain = (await gate.ChainAsync(Reg, "افتح ملف لسالم ثم سجل وصوله"))!;
			var first = await gate.PlanStepAsync(chain[0], chain.Skip(1).ToList(), null);

			module.Allow = false;                           // the right was withdrawn between plan and press
			var done = await gate.RunAsync(first.Id);
			Assert.False(done.Ok);
			Assert.Equal(0, open.Ran);
			Assert.Equal(Desk, Assert.Single(done.Then).Page);
			Assert.Empty(arrive.PlannedFrom);
		}

		[Fact]
		public async Task A_failed_act_stops_the_chain()
		{
			var (gate, open, arrive, _, _) = Build();
			open.Result = () => new PageDone(false, AskText.Of("لم يُفتح", "Not opened"), "dup");
			var chain = (await gate.ChainAsync(Reg, "افتح ملف لسالم ثم سجل وصوله"))!;
			var first = await gate.PlanStepAsync(chain[0], chain.Skip(1).ToList(), null);

			var shaped = JsonSerializer.SerializeToElement(await PageAiEndpoints.RunAsync(gate, first.Id));
			Assert.False(shaped.GetProperty("ok").GetBoolean());
			Assert.Equal(JsonValueKind.Null, shaped.GetProperty("next").ValueKind);
			var stopped = shaped.GetProperty("stopped");
			Assert.Equal(1, stopped.GetArrayLength());
			Assert.Equal(2, stopped[0].GetProperty("step").GetInt32());
			Assert.False(string.IsNullOrEmpty(shaped.GetProperty("stopNote").GetString()));
			Assert.Empty(arrive.PlannedFrom);
		}

		[Fact]
		public async Task The_run_door_hands_back_the_next_card_after_a_success()
		{
			var (gate, _, arrive, _, plans) = Build();
			var chain = (await gate.ChainAsync(Reg, "افتح ملف لسالم ثم سجل وصوله"))!;
			var first = await gate.PlanStepAsync(chain[0], chain.Skip(1).ToList(), null);

			var shaped = JsonSerializer.SerializeToElement(await PageAiEndpoints.RunAsync(gate, first.Id));
			Assert.True(shaped.GetProperty("ok").GetBoolean());
			var next = shaped.GetProperty("next");
			Assert.Equal(2, next.GetProperty("step").GetInt32());
			Assert.True(next.GetProperty("ok").GetBoolean());
			Assert.False(string.IsNullOrEmpty(next.GetProperty("planId").GetString()));
			Assert.Equal(0, shaped.GetProperty("stopped").GetArrayLength());
			Assert.Equal(0, arrive.Ran);
			// the last step holds nothing behind it
			Assert.Empty(plans.Held[next.GetProperty("planId").GetString()!].Then);
		}

		[Fact]
		public async Task A_plan_that_is_not_one_of_a_chain_hands_back_nothing()
		{
			var (gate, _, _, _, _) = Build();
			var plan = await gate.PlanAsync(Reg, "افتح ملف لسالم");
			var done = await gate.RunAsync(plan.Id);
			Assert.True(done.Ok);
			Assert.Empty(done.Then);
		}

		// ---- a pick on a step keeps the steps behind it waiting ----------------------------------------

		[Fact]
		public async Task A_pick_on_step_two_keeps_step_three_waiting_and_resumes_the_chain()
		{
			var (gate, _, arrive, _, plans) = Build(out var close);
			var chain = (await gate.ChainAsync(Reg, "افتح ملف لسالم ثم سجل وصول أحمد ثم اقفل الحساب"))!;
			Assert.Equal(3, chain.Count);
			var first = await gate.PlanStepAsync(chain[0], chain.Skip(1).ToList(), null);

			// step 1 runs; step 2 names a shared name, so its card asks for a pick
			var shaped = JsonSerializer.SerializeToElement(await PageAiEndpoints.RunAsync(gate, first.Id));
			var next = shaped.GetProperty("next");
			Assert.False(next.GetProperty("ok").GetBoolean());
			Assert.Equal(2, next.GetProperty("choices").GetArrayLength());
			Assert.Equal(0, shaped.GetProperty("stopped").GetArrayLength());     // NOT stopped
			var waiting = shaped.GetProperty("waiting");
			Assert.Equal(3, Assert.Single(waiting.EnumerateArray()).GetProperty("step").GetInt32());

			// the pick comes back as its own sentence: step 2 is planned with the file number, step 3 still behind it
			var pick = next.GetProperty("choices")[0].GetProperty("Question").GetString()!;
			var resumed = await gate.ResumeAsync(pick);
			Assert.NotNull(resumed);
			Assert.True(resumed!.Ready);
			Assert.Equal(2, resumed.Step!.Number);
			Assert.Equal(Desk, Assert.Single(resumed.Then).Page);
			Assert.EndsWith("MRN-200", arrive.PlannedFrom.Last());

			// step 2 runs, and step 3 comes next — planned only now
			Assert.Empty(close.PlannedFrom);
			var done = await gate.RunAsync(resumed.Id);
			Assert.True(done.Ok);
			Assert.Equal(3, Assert.Single(done.Then).Number);
			var third = await gate.PlanStepAsync(done.Then[0], Array.Empty<PageStep>(), done);
			Assert.True(third.Ready);
			Assert.Single(close.PlannedFrom);
		}

		[Fact]
		public async Task One_pick_continues_the_chain_once_and_the_other_names_on_the_card_stop_being_a_way_in()
		{
			var (gate, _, _, _, _) = Build();
			var chain = (await gate.ChainAsync(Reg, "سجل وصول أحمد ثم افتح ملف لسالم"))!;
			var first = await gate.PlanStepAsync(chain[0], chain.Skip(1).ToList(), null);
			Assert.False(first.Ready);
			Assert.Equal(2, first.Choices.Count);

			Assert.NotNull(await gate.ResumeAsync(first.Choices[0].Question));
			Assert.Null(await gate.ResumeAsync(first.Choices[1].Question));
			Assert.Null(await gate.ResumeAsync(first.Choices[0].Question));
		}

		[Fact]
		public async Task A_sentence_nobody_was_offered_resumes_nothing_and_a_held_pick_never_runs()
		{
			var (gate, _, arrive, _, plans) = Build();
			Assert.Null(await gate.ResumeAsync("سجل وصول أحمد MRN-200"));

			var chain = (await gate.ChainAsync(Reg, "سجل وصول أحمد ثم افتح ملف لسالم"))!;
			await gate.PlanStepAsync(chain[0], chain.Skip(1).ToList(), null);
			var heldId = PageAssistant.ChoiceKey(Assert.IsType<PagePlan>(plans.Held.Values.First()).Choices[0].Question);
			var done = await gate.RunAsync(heldId);         // a browser posting the held key to the run door
			Assert.False(done.Ok);
			Assert.Equal("not_ready", done.Code);
			Assert.Equal(0, arrive.Ran);
		}
	}
}
