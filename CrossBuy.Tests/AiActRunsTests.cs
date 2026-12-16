using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Platform;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// AI-2 — the durable record of assistant acts. DB-free: the run protocol is driven through the real
	// PageAssistant.RunAsync with a fake record, and the wiring and the company filter are read from the model and
	// the source.
	// =================================================================================================
	public sealed class AiActRunsTests
	{
		// ---- fakes -------------------------------------------------------------------------------------------

		private sealed class FakeRuns : IAiActRunLog
		{
			public long? StartReturns = 41;
			public bool FinishReturns = true;
			public readonly List<AiActRunStart> Started = new();
			public readonly List<(long Id, string Outcome, string? Code, int? Entity, string? Url)> Finished = new();
			public readonly List<(AiActRunStart Start, string Outcome, string? Code)> Recorded = new();

			public Task<long?> StartAsync(AiActRunStart start, CancellationToken ct = default)
			{ Started.Add(start); return Task.FromResult(StartReturns); }

			public Task<bool> FinishAsync(long id, string outcome, string? code, int? entityId, string? entityUrl)
			{ Finished.Add((id, outcome, code, entityId, entityUrl)); return Task.FromResult(FinishReturns); }

			public Task<bool> RecordAsync(AiActRunStart start, string outcome, string? code)
			{ Recorded.Add((start, outcome, code)); return Task.FromResult(true); }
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
			public bool Allow = true;
			public string Scope => "TestMod";
			public IReadOnlyCollection<string> Actions => new[] { "write" };
			public Task<bool> CanAsync(BusinessContext context, string action, PermissionTarget? target = null, CancellationToken cancellationToken = default)
				=> Task.FromResult(Allow);
			public Task<IReadOnlyList<string>> RolesAsync(BusinessContext context, CancellationToken cancellationToken = default)
				=> Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
		}

		private sealed class Plans : IPagePlanStore
		{
			public PagePlan? Held;
			public void Keep(PagePlan plan) => Held = plan;
			public PagePlan? Take(string? planId) { var p = Held; Held = null; return p; }
		}

		private sealed class Act : IPageAction
		{
			public int Ran;
			public Func<PageDone>? Result;
			public bool Throw;
			public string Page => "t.page";
			public string Key => "t.act";
			public string Module => "TestMod";
			public string Action => "write";
			public AskText Title => AskText.Of("إجراء تجريبي", "A test act");
			public AskText Example => AskText.Of("", "");
			public IReadOnlyCollection<string> Keywords => Array.Empty<string>();
			public Task<PagePlan> PlanAsync(string question, AskScope scope, CancellationToken ct = default) => throw new NotSupportedException();
			public Task<PageDone> ExecuteAsync(PagePlan plan, AskScope scope, CancellationToken ct = default)
			{
				Ran++;
				if (Throw) throw new InvalidOperationException("boom");
				return Task.FromResult(Result?.Invoke() ?? new PageDone(true, AskText.Of("تم", "Done"), null, 9001, "/Hospital/Visit/9001"));
			}
		}

		private static PagePlan Plan() => new()
		{
			Id = "p1", Page = "t.page", ActionKey = "t.act",
			Summary = AskText.Of("تسجيل وصول المريض سالم", "Register arrival for Salem"),
			Fields = new[] { new PagePlanField("patient", AskText.Of("المريض", "Patient"), "سالم — MRN-1") },
			Parameters = new Dictionary<string, string?> { ["patientId"] = "15" },
		};

		private static (PageAssistant Gate, FakeRuns Runs, Act Act, Module Module) Build(Action<FakeRuns>? set = null)
		{
			var runs = new FakeRuns();
			set?.Invoke(runs);
			var act = new Act();
			var module = new Module();
			var plans = new Plans { Held = Plan() };
			var gate = new PageAssistant(new Company(), new FixedContext(), Array.Empty<IPageAi>(), new IPageAction[] { act },
				new IModuleAccessService[] { module }, plans, NullLogger<PageAssistant>.Instance, runs: runs);
			return (gate, runs, act, module);
		}

		// ---- the run protocol -----------------------------------------------------------------------------

		[Fact]
		public async Task No_record_no_act_when_the_Running_row_cannot_be_written()
		{
			var (gate, runs, act, _) = Build(r => r.StartReturns = null);
			var done = await gate.RunAsync("p1");
			Assert.False(done.Ok);
			Assert.Equal("audit_unavailable", done.Code);
			Assert.Equal(0, act.Ran);
			Assert.Single(runs.Started);
			Assert.Empty(runs.Finished);
			Assert.Empty(runs.Recorded);   // no second write about a record that just failed
		}

		[Fact]
		public async Task A_run_that_succeeds_is_started_first_then_finished_with_the_record_it_wrote()
		{
			var (gate, runs, act, _) = Build();
			var done = await gate.RunAsync("p1");
			Assert.True(done.Ok);
			Assert.Equal(1, act.Ran);
			var s = Assert.Single(runs.Started);
			Assert.Equal(1, s.CompanyId);
			Assert.Equal(7, s.EmployeeId);
			Assert.Equal("t.act", s.ActKey);
			Assert.Equal(FixedContext.Me.CorrelationId, s.CorrelationId);
			Assert.Contains("تسجيل وصول المريض سالم", s.PlanJson);
			var f = Assert.Single(runs.Finished);
			Assert.Equal((41L, AiActRunOutcome.Ran, (string?)null, (int?)9001, "/Hospital/Visit/9001"), (f.Id, f.Outcome, f.Code, f.Entity, f.Url));
			Assert.Empty(runs.Recorded);
		}

		[Fact]
		public async Task A_failed_finish_keeps_the_result_and_never_undoes_the_act()
		{
			var (gate, runs, act, _) = Build(r => r.FinishReturns = false);
			var done = await gate.RunAsync("p1");
			Assert.True(done.Ok);
			Assert.Equal(1, act.Ran);
			Assert.Single(runs.Finished);   // tried once; the row stays Running as the evidence
		}

		[Fact]
		public async Task A_refusal_by_the_act_finishes_its_row_as_Refused_with_the_code()
		{
			var (gate, runs, act, _) = Build();
			act.Result = () => new PageDone(false, AskText.Of("لا", "No"), "slot_taken");
			await gate.RunAsync("p1");
			var f = Assert.Single(runs.Finished);
			Assert.Equal(AiActRunOutcome.Refused, f.Outcome);
			Assert.Equal("slot_taken", f.Code);
		}

		[Fact]
		public async Task A_refusal_before_the_act_writes_one_finished_row_and_starts_none()
		{
			var (gate, runs, act, module) = Build();
			module.Allow = false;
			var done = await gate.RunAsync("p1");
			Assert.Equal("not_permitted", done.Code);
			Assert.Equal(0, act.Ran);
			Assert.Empty(runs.Started);
			var r = Assert.Single(runs.Recorded);
			Assert.Equal(AiActRunOutcome.Refused, r.Outcome);
			Assert.Equal("not_permitted", r.Code);
			Assert.Equal("t.act", r.Start.ActKey);
		}

		[Fact]
		public async Task An_act_that_throws_is_recorded_as_Error_and_the_exception_goes_on()
		{
			var (gate, runs, act, _) = Build();
			act.Throw = true;
			await Assert.ThrowsAsync<InvalidOperationException>(() => gate.RunAsync("p1"));
			var f = Assert.Single(runs.Finished);
			Assert.Equal(AiActRunOutcome.Error, f.Outcome);
			Assert.Equal("exception", f.Code);
		}

		// ---- how a row reads ------------------------------------------------------------------------------

		[Fact]
		public void A_Running_row_past_the_window_is_not_confirmed_and_never_done()
		{
			var t0 = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);
			Assert.Equal(AiActRunShown.Running, AiActRunState.Of(AiActRunOutcome.Running, t0, t0.AddMinutes(9)));
			Assert.Equal(AiActRunShown.Unconfirmed, AiActRunState.Of(AiActRunOutcome.Running, t0, t0.AddMinutes(11)));
			Assert.Equal(AiActRunShown.Error, AiActRunState.Of(AiActRunOutcome.Error, t0, t0));
			Assert.Equal(AiActRunShown.Ran, AiActRunState.Of(AiActRunOutcome.Ran, t0, t0));
			Assert.Equal(AiActRunShown.Unconfirmed, AiActRunState.Of("anything else", t0, t0));
			Assert.Equal("غير مؤكد — قد يكون نُفّذ", AiActRunState.Said(AiActRunShown.Unconfirmed).Ar);
		}

		[Fact]
		public void Details_need_the_act_screens_read_right_whoever_the_viewer_is()
		{
			Assert.Equal((true, false), AiActRunAccess.Decide(own: false, companyAdmin: true, mayRun: false, mayRead: false));
			Assert.Equal((true, true), AiActRunAccess.Decide(own: false, companyAdmin: true, mayRun: false, mayRead: true));
			Assert.Equal((true, false), AiActRunAccess.Decide(own: true, companyAdmin: false, mayRun: false, mayRead: false));
			Assert.Equal((true, true), AiActRunAccess.Decide(own: false, companyAdmin: false, mayRun: true, mayRead: true));
			Assert.Equal((false, false), AiActRunAccess.Decide(own: false, companyAdmin: false, mayRun: false, mayRead: true));
		}

		[Fact]
		public void The_kept_plan_is_capped_and_drops_replay_values_before_anything_a_person_saw()
		{
			var big = Plan() with
			{
				Fields = Enumerable.Range(0, 80).Select(i => new PagePlanField("f" + i, AskText.Of("حقل " + i, "Field " + i), new string('x', 60))).ToArray(),
			};
			var json = AiActRunPlan.Json(big)!;
			Assert.True(json.Length <= AiActRunPlan.Max);
			Assert.DoesNotContain("patientId", json, StringComparison.Ordinal);
			var (summary, fields) = AiActRunPlan.Read(json);
			Assert.Equal("تسجيل وصول المريض سالم", summary!.Ar);
			Assert.InRange(fields.Count, 1, 79);

			var small = AiActRunPlan.Read(AiActRunPlan.Json(Plan()));
			Assert.Equal("المريض", Assert.Single(small.Fields).Label.Ar);
			Assert.Equal("سالم — MRN-1", small.Fields[0].Value);
		}

		// ---- wiring, filter, log hygiene --------------------------------------------------------------------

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
		public void The_record_writes_in_a_scope_of_its_own_never_the_requests_context()
		{
			// Constructed only from a scope factory: it cannot be handed the request's CrossDbContext, so an act's
			// rollback cannot erase its row and an act's SaveChanges cannot flush one.
			foreach (var c in typeof(SqlAiActRunLog).GetConstructors())
			{
				Assert.DoesNotContain(c.GetParameters(), p => typeof(DbContext).IsAssignableFrom(p.ParameterType));
				Assert.Contains(c.GetParameters(), p => p.ParameterType == typeof(IServiceScopeFactory));
			}
			// A singleton: scope validation refuses a singleton that captures a scoped context.
			Assert.Contains("builder.Services.AddSingleton<CrossBuy.BL.Platform.Ai.IAiActRunLog, CrossBuy.BL.Platform.Ai.SqlAiActRunLog>();",
				Source("Program.cs"), StringComparison.Ordinal);
			var log = Source("BL", "Platform", "Ai", "AiActRuns.cs");
			Assert.Contains("TransactionScopeOption.Suppress", log, StringComparison.Ordinal);
			Assert.Equal(3, CountOf(log, "_scopes.CreateScope()"));
		}

		[Fact]
		public void Every_read_of_the_record_is_held_to_the_resolved_company()
		{
			var mb = new ModelBuilder();
			AiActRunModel.Configure(mb, null);
			var filter = mb.Model.FindEntityType(typeof(AiActRun))!.GetQueryFilter();
			Assert.NotNull(filter);
			var text = filter!.ToString();
			Assert.Contains("CompanyScope", text, StringComparison.Ordinal);
			Assert.Contains("CompanyId", text, StringComparison.Ordinal);
			Assert.Contains("AiActRunModel.Configure(builder, this);", Source("Models", "Context", "CrossDbContext.cs"), StringComparison.Ordinal);
			// and the screen names the company in its own predicate as well
			Assert.Contains("Where(r => r.CompanyId == company)", Source("Controllers", "AiActRunsController.cs"), StringComparison.Ordinal);
		}

		[Fact]
		public void The_confirmed_plan_never_reaches_the_app_log()
		{
			foreach (var f in new[] { Source("BL", "Platform", "Ai", "AiActRuns.cs"), Source("BL", "Platform", "Ai", "PageAssistant.cs"),
				Source("Controllers", "AiActRunsController.cs") })
				foreach (var line in f.Split('\n'))
					if (line.Contains("Log", StringComparison.Ordinal) && line.Contains("(", StringComparison.Ordinal) && !line.TrimStart().StartsWith("//", StringComparison.Ordinal))
						Assert.DoesNotContain("PlanJson", line, StringComparison.Ordinal);
		}

		[Fact]
		public void The_record_is_on_the_platform_menu()
		{
			var item = CrossBuy.Models.Menu.MainMenu.Platform().SelectMany(c => c.Items)
				.SingleOrDefault(i => i.Controller == "AiActRuns");
			Assert.NotNull(item);
			Assert.Equal("سجل أعمال المساعد", item!.LabelAr);
			Assert.Null(item.Perm);
		}

		private static int CountOf(string s, string what)
		{
			int n = 0, i = 0;
			while ((i = s.IndexOf(what, i, StringComparison.Ordinal)) >= 0) { n++; i += what.Length; }
			return n;
		}
	}
}
