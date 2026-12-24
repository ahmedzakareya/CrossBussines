using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// The background agents tell people about work; they never decide who may do it. These pin the three ways that
	// could go wrong: a suggestion reaching somebody who does not hold the act, reaching another company's
	// employee, or being sent for an act that is not wired at all.
	public class AssistantAgentsTests
	{
		private const int Company = 1;

		private sealed class OneFinding : IAssistantAgent
		{
			private readonly string _act; private readonly int? _for;
			public OneFinding(string act, int? forEmployee) { _act = act; _for = forEmployee; }
			public string Key => "agent.test";
			public string Act => _act;
			public AskText Title => AskText.Of("اختبار", "Test");
			public Task<IReadOnlyList<AgentFinding>> FindAsync(int companyId, DateTime today, CancellationToken ct) =>
				Task.FromResult<IReadOnlyList<AgentFinding>>(new[]
				{
					new AgentFinding(_for, AskText.Of("ع", "t"), AskText.Of("ن", "b"), AskText.Of("ادفع 10 للمورد س", "Pay 10 to supplier S"), "vendor:1"),
				});
		}

		/// Accounting answers yes only for the employees it was told hold the right.
		private sealed class Accounting : IModuleAccessService
		{
			private readonly HashSet<int> _pay;
			public Accounting(params int[] pay) { _pay = new HashSet<int>(pay); }
			public string Scope => EntityRegistry.ScopeAccounting;
			public IReadOnlyCollection<string> Actions => new[] { "read", "pay" };
			public Task<bool> CanAsync(BusinessContext c, string action, PermissionTarget? target = null, CancellationToken cancellationToken = default)
				=> Task.FromResult(action == "read" || (action == "pay" && c.EmployeeId is int e && _pay.Contains(e)));
			public Task<IReadOnlyList<string>> RolesAsync(BusinessContext c, CancellationToken cancellationToken = default)
				=> Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
		}

		private sealed class People : IBusinessContextFactory
		{
			private readonly Dictionary<int, int> _companyOf;
			public People(Dictionary<int, int> companyOf) { _companyOf = companyOf; }
			public Task<BusinessContext?> BindEmployeeAsync(int employeeId, int companyId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
			public Task<BusinessContext?> ForEmployeeAsync(int employeeId, int? fallbackCompanyIdForOrphanRow = null, CancellationToken cancellationToken = default)
				=> Task.FromResult(_companyOf.TryGetValue(employeeId, out var co)
					? new BusinessContext { CompanyId = co, EmployeeId = employeeId, Source = BusinessContextSource.Integration }
					: null);
			public Task<BusinessContext> ForHttpAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
			public Task<BusinessContext?> TryForHttpAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
			public BusinessContext ForWorker(int companyId, Guid? correlationId = null) => throw new NotSupportedException();
			public BusinessContext ForSystem(int companyId, Guid? correlationId = null) => throw new NotSupportedException();
			public BusinessContext ForExternalPortal(int companyId, string userId, int? portalUserId = null, Guid? correlationId = null) => throw new NotSupportedException();
			public BusinessContext? ScopeBoundContext => null;
		}

		private sealed class Sent : INotificationService
		{
			public readonly List<(int to, string? url, string? dedup, string type)> Rows = new();
			public Task NotifyAsync(int recipientEmployeeId, string? titleAr, string? titleEn, string? bodyAr, string? bodyEn,
				string type, int? refId = null, string? url = null, int? companyId = null, int? actorEmployeeId = null,
				string? priority = null, string? category = null, string? dedupKey = null, DateTime? expiresAt = null,
				string? icon = null, string? entityType = null, int? entityId = null)
			{ Rows.Add((recipientEmployeeId, url, dedupKey, type)); return Task.CompletedTask; }
			public Task<int> NotifyRoleAsync(int companyId, string scope, string[] roles, string? titleAr, string? titleEn,
				string? bodyAr, string? bodyEn, string type, int? refId = null, int? exceptEmployeeId = null) => Task.FromResult(0);
		}

		private static (AssistantAgentRunner runner, Sent sent) Runner(IAssistantAgent agent, Accounting accounting, Dictionary<int, int> people)
		{
			var sent = new Sent();
			var runner = new AssistantAgentRunner(new[] { agent }, PageAiInstances.All<IPageAction>(), PageAiInstances.All<IPageAi>(),
				new IModuleAccessService[] { accounting }, new People(people), sent, null!, NullLogger<AssistantAgentRunner>.Instance);
			return (runner, sent);
		}

		[Fact]
		public async Task A_suggestion_reaches_only_someone_who_holds_the_act()
		{
			var (holder, _) = Runner(new OneFinding("acc.payment", 7), new Accounting(7), new() { [7] = Company });
			var (other, sentToOther) = Runner(new OneFinding("acc.payment", 8), new Accounting(7), new() { [8] = Company });

			var r = await holder.RunAsync(Company, null, default);
			Assert.Equal(1, r.Sent);

			var refused = await other.RunAsync(Company, null, default);
			Assert.Equal(0, refused.Sent);
			Assert.Empty(sentToOther.Rows);
		}

		[Fact]
		public async Task The_link_opens_the_acts_own_screen_with_the_sentence_in_both_languages()
		{
			var (runner, sent) = Runner(new OneFinding("acc.payment", 7), new Accounting(7), new() { [7] = Company });
			await runner.RunAsync(Company, null, default);

			var row = Assert.Single(sent.Rows);
			Assert.StartsWith("/Accounting/Payments#ai=", row.url);
			Assert.Contains("&ai-en=Pay%2010%20to%20supplier%20S", row.url);
			Assert.Contains("#ai=ادفع%2010%20للمورد%20س", row.url);   // letters as they are: the column holds 400
			Assert.Equal("agent.test:vendor:1", row.dedup);
			Assert.Equal(NotificationTypes.AiSuggestion, row.type);
		}

		[Fact]
		public async Task Another_companys_employee_is_never_told()
		{
			var (runner, sent) = Runner(new OneFinding("acc.payment", 7), new Accounting(7), new() { [7] = 2 });
			await runner.RunAsync(Company, null, default);
			Assert.Empty(sent.Rows);
		}

		[Fact]
		public async Task Check_now_reaches_the_caller_alone()
		{
			var (runner, sent) = Runner(new OneFinding("acc.payment", 7), new Accounting(7, 9), new() { [7] = Company, [9] = Company });
			await runner.RunAsync(Company, onlyEmployeeId: 9, default);
			Assert.Empty(sent.Rows);   // the finding is for 7; 9 asked, and is told nothing that is 7's
		}

		[Fact]
		public async Task An_agent_naming_an_act_that_does_not_exist_answers_nobody()
		{
			var (runner, sent) = Runner(new OneFinding("no.such.act", 7), new Accounting(7), new() { [7] = Company });
			var r = await runner.RunAsync(Company, null, default);
			Assert.Equal(0, r.Sent);
			Assert.Empty(sent.Rows);
		}

		[Fact]
		public void A_link_too_long_for_the_column_drops_the_english_half_then_the_sentence()
		{
			var longAr = string.Join(" ", Enumerable.Repeat("كلمة", 40));      // 277 once its spaces are encoded
			var link = AssistantAgentRunner.Link("/Crm/Opportunities", AskText.Of(longAr, longAr));
			Assert.True(link.Length <= 400);
			Assert.Contains("#ai=", link);
			Assert.DoesNotContain("&ai-en=", link);
			Assert.Equal("/Crm/Opportunities", AssistantAgentRunner.Link("/Crm/Opportunities", AskText.Of(longAr + longAr, "x")));
		}

		[Theory]
		[InlineData(7, null, false)]    // before eight
		[InlineData(8, null, true)]
		[InlineData(9, 0, false)]       // already ran today
		[InlineData(9, -1, true)]       // ran yesterday
		public void Runs_once_a_day_from_eight(int hour, int? ranDaysAgo, bool due)
		{
			var now = new DateTime(2026, 12, 10, hour, 15, 0);
			Assert.Equal(due, AssistantAgentsHostedService.Due(now, ranDaysAgo is int d ? now.Date.AddDays(d) : null));
		}

		[Fact]
		public void Every_built_in_agent_names_a_real_act()
		{
			var acts = PageAiInstances.All<IPageAction>().Select(a => a.Key).ToHashSet();
			foreach (var agent in new IAssistantAgent[]
			{
				new CrossBuy.BL.Platform.Ai.Agents.PayablesOverdueAgent(null!, null!),
				new CrossBuy.BL.Platform.Ai.Agents.CrmIdleDealsAgent(null!),
			})
				Assert.Contains(agent.Act, acts);
		}
	}
}
