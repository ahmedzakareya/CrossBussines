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
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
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
			public readonly List<(long Id, int Company, string Outcome, string? Code, int? Entity, string? Url)> Finished = new();
			public readonly List<(AiActRunStart Start, string Outcome, string? Code)> Recorded = new();

			public Task<long?> StartAsync(AiActRunStart start, CancellationToken ct = default)
			{ Started.Add(start); return Task.FromResult(StartReturns); }

			public Task<bool> FinishAsync(long id, int companyId, string outcome, string? code, int? entityId, string? entityUrl)
			{ Finished.Add((id, companyId, outcome, code, entityId, entityUrl)); return Task.FromResult(FinishReturns); }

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
			Assert.Equal(1, f.Company);   // the ending is written in the act's own company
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
			// every write in a scope bound to the run's company, never a bare one (the company write guard)
			Assert.Equal(0, CountOf(log, "_scopes.CreateScope()"));
			Assert.Equal(2, CountOf(log, "WorkerScope.ForCompany(_scopes, start.CompanyId)"));
			Assert.Equal(1, CountOf(log, "WorkerScope.ForCompany(_scopes, companyId)"));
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

		// ---- the record's own writes and the company write guard (no database) -----------------------------------
		//
		// The record is written in scopes of its own. The guard compares a row's company with its scope's company, so
		// what has to hold is: at the moment of every save, the scope operates as the run's company and the row (its
		// ORIGINAL value, for the ending's stub) names that same company. Measured here on a context that never
		// connects: the real guard runs first, and a second interceptor stops the save before any database and writes
		// down what the guard saw. A company of 0 never gets as far as a scope.

		private sealed class ReachedTheSave : Exception { }

		private sealed class AtTheSave : SaveChangesInterceptor
		{
			public readonly List<(int? Scope, string State, int Row, int Original)> Seen = new();
			private void Look(DbContext? c)
			{
				var db = (CrossDbContext)c!;
				foreach (var e in db.ChangeTracker.Entries<AiActRun>())
					Seen.Add((db.CompanyScope.CompanyId, e.State.ToString(), e.Entity.CompanyId,
						(int)e.Property(nameof(AiActRun.CompanyId)).OriginalValue!));
				throw new ReachedTheSave();
			}
			public override InterceptionResult<int> SavingChanges(DbContextEventData d, InterceptionResult<int> r) { Look(d.Context); return r; }
			public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData d, InterceptionResult<int> r, CancellationToken ct = default)
			{ Look(d.Context); return ValueTask.FromResult(r); }
		}

		/// ForWorker only: it publishes the company to the scope's holder, which is all WorkerScope.ForCompany asks of it.
		private sealed class WorkerContexts : IBusinessContextFactory
		{
			private readonly CompanyScopeHolder _holder;
			public WorkerContexts(CompanyScopeHolder holder) => _holder = holder;
			public BusinessContext ForWorker(int companyId, Guid? correlationId = null)
			{ _holder.Set(companyId, null); return BusinessContext.ForWorker(companyId, correlationId); }
			public Task<BusinessContext> ForHttpAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
			public Task<BusinessContext?> TryForHttpAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
			public BusinessContext ForSystem(int companyId, Guid? correlationId = null) => throw new NotSupportedException();
			public BusinessContext ForExternalPortal(int companyId, string userId, int? portalUserId = null, Guid? correlationId = null) => throw new NotSupportedException();
			public BusinessContext? ScopeBoundContext => null;
			public Task<BusinessContext?> BindEmployeeAsync(int employeeId, int companyId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
			public Task<BusinessContext?> ForEmployeeAsync(int employeeId, int? fallbackCompanyIdForOrphanRow = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		}

		private sealed class Counting : IServiceScopeFactory
		{
			private readonly IServiceScopeFactory _inner;
			public int Created;
			public Counting(IServiceScopeFactory inner) => _inner = inner;
			public IServiceScope CreateScope() { Created++; return _inner.CreateScope(); }
		}

		private sealed class Failures : ILogger<SqlAiActRunLog>
		{
			public readonly List<Exception> Seen = new();
			public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
			public bool IsEnabled(LogLevel logLevel) => true;
			public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> fmt)
			{ if (ex != null) Seen.Add(ex); }
		}

		private static (SqlAiActRunLog Log, AtTheSave Save, Counting Scopes, Failures Failures) GuardedLog()
		{
			var save = new AtTheSave();
			var services = new ServiceCollection();
			services.AddScoped<CompanyScopeHolder>();
			services.AddScoped<ICompanyScopeHolder>(sp => sp.GetRequiredService<CompanyScopeHolder>());
			services.AddScoped<IBusinessContextFactory>(sp => new WorkerContexts(sp.GetRequiredService<CompanyScopeHolder>()));
			services.AddScoped(sp => new CrossDbContext(new DbContextOptionsBuilder<CrossDbContext>()
				.UseSqlServer("Server=none.invalid;Database=none;Connect Timeout=1;TrustServerCertificate=True")
				.AddInterceptors(new CompanyWriteGuardInterceptor(NullLogger<CompanyWriteGuardInterceptor>.Instance), save)
				.Options, sp.GetRequiredService<ICompanyScopeHolder>()));
			var scopes = new Counting(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());
			var failures = new Failures();
			return (new SqlAiActRunLog(scopes, failures), save, scopes, failures);
		}

		private static AiActRunStart StartFor(int company) => new(company, 7, "t.act", "t.page", Guid.NewGuid(), "{}");

		[Fact]
		public async Task Every_write_of_the_record_saves_in_a_scope_operating_as_the_runs_own_company()
		{
			var (log, save, _, failures) = GuardedLog();
			await log.StartAsync(StartFor(5));
			await log.FinishAsync(41, 5, AiActRunOutcome.Ran, null, 9001, "/x/9001");
			await log.RecordAsync(StartFor(5), AiActRunOutcome.Refused, "above_ceiling");

			// all three reached the save past the guard: nothing refused them, nothing else failed
			Assert.Equal(3, failures.Seen.Count);
			Assert.All(failures.Seen, e => Assert.IsType<ReachedTheSave>(e));
			Assert.Equal(new[] { "Added", "Modified", "Added" }, save.Seen.Select(x => x.State).ToArray());
			Assert.All(save.Seen, x => Assert.Equal((5, 5, 5), (x.Scope!.Value, x.Row, x.Original)));
		}

		[Fact]
		public async Task A_company_of_zero_writes_nothing_and_opens_no_scope()
		{
			var (log, save, scopes, _) = GuardedLog();
			Assert.Null(await log.StartAsync(StartFor(0)));
			Assert.False(await log.FinishAsync(41, 0, AiActRunOutcome.Ran, null, null, null));
			Assert.False(await log.RecordAsync(StartFor(0), AiActRunOutcome.Refused, "x"));
			Assert.Equal(0, scopes.Created);
			Assert.Empty(save.Seen);
		}
	}
}
