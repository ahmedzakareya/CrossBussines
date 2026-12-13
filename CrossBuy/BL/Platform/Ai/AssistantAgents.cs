using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Text;
using System.Threading.Tasks;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform.Ai
{
	// =================================================================================================
	// BACKGROUND AGENTS — the assistant notices work, PREPARES it, and hands it to the right person.
	//
	// WHAT AN AGENT IS. A small reader with one question ("which suppliers are past due?", "which of my deals has
	// gone quiet?") and, for each thing it finds, the SENTENCE the person would have typed into the assistant:
	// «ادفع 175 لمورد القرطاسية». The person receives a notification; pressing it opens the screen whose act that
	// sentence belongs to, with the sentence already asked — so they see the ordinary plan and confirm it or not.
	//
	// THE RED LINE: AN AGENT NEVER ACTS. It writes nothing but a notification. Every act it prepares is run by the
	// existing plan → confirm path, in the person's own session, with authority derived again at both steps. A
	// crafted or stale link can do no more than fill the assistant's box.
	//
	// AUTHORITY IS THE ACT'S OWN. An agent names the act its suggestions are for (IPageAction.Key); a recipient
	// gets a suggestion only if THEY hold that act's module action AND the read action of the screen it opens on,
	// asked of the module with THEIR context (IBusinessContextFactory.ForEmployeeAsync — session-free by contract).
	// An agent therefore cannot widen anybody's reach: it can only tell people about work they could already do.
	//
	// MUTABLE. Suggestions carry the notification category "Assistant", which a person can mute in their
	// notification settings like Chat and CRM.
	// =================================================================================================

	/// One thing an agent found, and the instruction it prepared for it.
	/// <param name="ForEmployeeId">The one person it is for (a deal's owner); null = everyone who holds the act.</param>
	/// <param name="Sentence">What the person would say to the assistant — it is asked on the act's screen.</param>
	/// <param name="Key">Stable per finding («vendor:12»): the notification's dedup key, so an unread suggestion
	/// is never sent twice.</param>
	public sealed record AgentFinding(int? ForEmployeeId, AskText Title, AskText Body, AskText Sentence, string Key);

	public interface IAssistantAgent
	{
		/// Stable, e.g. "agent.payables.overdue".
		string Key { get; }
		/// The act its suggestions are for (IPageAction.Key) — whose authority and screen decide everything else.
		string Act { get; }
		AskText Title { get; }
		/// Reads only, in the company's worker scope. Bounded: an agent that finds a thousand things is a report,
		/// not a suggestion, so each one caps what it returns.
		Task<IReadOnlyList<AgentFinding>> FindAsync(int companyId, DateTime today, CancellationToken ct);
	}

	public sealed record AgentRunResult(int Findings, int Sent, int Skipped);

	public interface IAssistantAgentRunner
	{
		/// Every agent, for one company. <paramref name="onlyEmployeeId"/> narrows the recipients to one person
		/// ("check now" for myself); null = everyone the findings are for.
		Task<AgentRunResult> RunAsync(int companyId, int? onlyEmployeeId, CancellationToken ct);

		/// The agents whose act this person holds — what "check now" may run for them.
		Task<IReadOnlyList<IAssistantAgent>> AgentsForAsync(BusinessContext person, CancellationToken ct);
	}

	public sealed class AssistantAgentRunner : IAssistantAgentRunner
	{
		/// A finding meant for "everyone who holds the act" is offered to at most this many people: the agents
		/// read a company, and a company of thousands is asked about through roles, not one by one.
		private const int MaxCandidates = 500;

		private readonly IEnumerable<IAssistantAgent> _agents;
		private readonly IEnumerable<IPageAction> _actions;
		private readonly IEnumerable<IPageAi> _pages;
		private readonly IEnumerable<IModuleAccessService> _modules;
		private readonly IBusinessContextFactory _contexts;
		private readonly INotificationService _notify;
		private readonly CrossDbContext _db;
		private readonly ILogger<AssistantAgentRunner> _log;

		public AssistantAgentRunner(IEnumerable<IAssistantAgent> agents, IEnumerable<IPageAction> actions,
			IEnumerable<IPageAi> pages, IEnumerable<IModuleAccessService> modules, IBusinessContextFactory contexts,
			INotificationService notify, CrossDbContext db, ILogger<AssistantAgentRunner> log)
		{
			_agents = agents; _actions = actions; _pages = pages; _modules = modules;
			_contexts = contexts; _notify = notify; _db = db; _log = log;
		}

		private (IPageAction act, IPageAi page, IModuleAccessService actModule, IModuleAccessService pageModule)? Wiring(IAssistantAgent agent)
		{
			var act = _actions.FirstOrDefault(a => a.Key == agent.Act);
			var page = act == null ? null : _pages.FirstOrDefault(p => p.Page == act.Page);
			var am = act == null ? null : _modules.FirstOrDefault(m => string.Equals(m.Scope, act.Module, StringComparison.OrdinalIgnoreCase));
			var pm = page == null ? null : _modules.FirstOrDefault(m => string.Equals(m.Scope, page.Module, StringComparison.OrdinalIgnoreCase));
			// An agent whose act, screen or module is missing answers nobody — never "no check, so allow".
			if (act == null || page == null || am == null || pm == null || string.IsNullOrEmpty(page.Url)) return null;
			return (act, page, am, pm);
		}

		/// May this person run the act AND read the screen it opens on? The module decides, from their context.
		private static async Task<bool> HoldsAsync(BusinessContext person, (IPageAction act, IPageAi page, IModuleAccessService actModule, IModuleAccessService pageModule) w, CancellationToken ct)
		{
			// self: screens (HR self-service) ask about the person themselves — none of the agents uses one today,
			// and refusing is the safe reading if one ever does without saying so.
			if (PageAuthority.IsSelf(w.act.Action, out _) || PageAuthority.IsSelf(w.page.Action, out _)) return false;
			return await w.actModule.CanAsync(person, w.act.Action, cancellationToken: ct)
				&& await w.pageModule.CanAsync(person, w.page.Action, cancellationToken: ct);
		}

		public async Task<IReadOnlyList<IAssistantAgent>> AgentsForAsync(BusinessContext person, CancellationToken ct)
		{
			var mine = new List<IAssistantAgent>();
			foreach (var agent in _agents)
				if (Wiring(agent) is { } w && await HoldsAsync(person, w, ct)) mine.Add(agent);
			return mine;
		}

		/// <summary>The notification's link: the act's screen, with the sentence for its assistant.</summary>
		/// <remarks>
		/// BOTH LANGUAGES, because it is written before anybody knows which one the reader works in; the panel takes
		/// the half that matches its own (`#ai=<ar>&ai-en=<en>`).
		///
		/// LETTERS TRAVEL AS THEY ARE. Notifications.Url holds 400 characters, and a percent-encoded Arabic letter
		/// is six — a twelve-word sentence did not fit and the notification failed to save. Only what would break the
		/// fragment is encoded (space, &, #, %, …); the browser encodes the rest on its way and the panel decodes it.
		/// Still too long: the English half goes, then the sentence — the link still opens the right screen.
		/// </remarks>
		public static string Link(string screen, AskText sentence, int max = 400)
		{
			var both = screen + "#ai=" + Fragment(sentence.Ar) + "&ai-en=" + Fragment(sentence.En);
			if (both.Length <= max) return both;
			var ar = screen + "#ai=" + Fragment(sentence.Ar);
			return ar.Length <= max ? ar : screen;
		}

		private static string Fragment(string text)
		{
			var sb = new System.Text.StringBuilder(text.Length + 16);
			foreach (var r in text.EnumerateRunes())
			{
				if (Rune.IsLetterOrDigit(r) || r.Value is '-' or '_' or '.' or '~') { sb.Append(r.ToString()); continue; }
				Span<byte> bytes = stackalloc byte[4];
				int n = r.EncodeToUtf8(bytes);
				for (int i = 0; i < n; i++) sb.Append('%').Append(bytes[i].ToString("X2"));
			}
			return sb.ToString();
		}

		public async Task<AgentRunResult> RunAsync(int companyId, int? onlyEmployeeId, CancellationToken ct)
		{
			int found = 0, sent = 0, skipped = 0;
			var people = new Dictionary<int, BusinessContext?>();
			async Task<BusinessContext?> PersonAsync(int id)
			{
				if (!people.TryGetValue(id, out var c))
				{
					c = await _contexts.ForEmployeeAsync(id, companyId, ct);
					// a person of another company is never told about this one's work
					if (c != null && c.CompanyId != companyId) c = null;
					people[id] = c;
				}
				return c;
			}
			List<int>? everyone = null;

			foreach (var agent in _agents)
			{
				var w = Wiring(agent);
				if (w == null) { _log.LogWarning("Agent {Agent} names act {Act}, which is not wired; skipped.", agent.Key, agent.Act); continue; }

				IReadOnlyList<AgentFinding> findings;
				try { findings = await agent.FindAsync(companyId, DateTime.Now.Date, ct); }
				catch (Exception e) when (e is not OperationCanceledException)
				{
					_log.LogError(e, "Agent {Agent} failed for company {Company}.", agent.Key, companyId);
					continue;
				}
				found += findings.Count;
				if (findings.Count == 0) continue;

				var holds = new Dictionary<int, bool>();
				foreach (var f in findings)
				{
					IEnumerable<int> to;
					if (f.ForEmployeeId is int one) to = new[] { one };
					else
					{
						everyone ??= await _db.Employee.AsNoTracking()
							.Where(e => e.EmpCompanyID == companyId && e.IsActive && e.UserId != null)
							.OrderBy(e => e.ID).Select(e => e.ID).Take(MaxCandidates).ToListAsync(ct);
						to = everyone;
					}
					if (onlyEmployeeId is int me) to = to.Where(id => id == me);

					foreach (var id in to)
					{
						if (!holds.TryGetValue(id, out var ok))
						{
							var person = await PersonAsync(id);
							ok = person != null && await HoldsAsync(person, w.Value, ct);
							holds[id] = ok;
						}
						if (!ok) { skipped++; continue; }

						var url = Link(w.Value.page.Url, f.Sentence);
						await _notify.NotifyAsync(id, f.Title.Ar, f.Title.En, f.Body.Ar, f.Body.En,
							NotificationTypes.AiSuggestion, url: url, companyId: companyId,
							dedupKey: $"{agent.Key}:{f.Key}", expiresAt: DateTime.UtcNow.AddDays(3));
						sent++;
					}
				}
			}
			return new AgentRunResult(found, sent, skipped);
		}
	}

	// -------------------------------------------------------------------------------------------------
	// THE SCHEDULE — once a day per company, from eight in the morning (server time).
	// -------------------------------------------------------------------------------------------------
	public sealed class AssistantAgentsHostedService : BackgroundService
	{
		public const int FromHour = 8;

		private readonly IServiceScopeFactory _scopes;
		private readonly IWorkerGate _gate;
		private readonly CertificationRuntimeState _certification;
		private readonly ILogger<AssistantAgentsHostedService> _log;
		private readonly ConcurrentDictionary<int, DateTime> _ranOn = new();

		public AssistantAgentsHostedService(IServiceScopeFactory scopes, IWorkerGate gate,
			CertificationRuntimeState certification, ILogger<AssistantAgentsHostedService> log)
		{ _scopes = scopes; _gate = gate; _certification = certification; _log = log; }

		/// Due when it is past the hour and this company has not been run today. Pure, so it is tested.
		public static bool Due(DateTime now, DateTime? lastRunDay) => now.Hour >= FromHour && lastRunDay != now.Date;

		protected override async Task ExecuteAsync(CancellationToken stoppingToken)
		{
			// Notifications are rows: a certification host writes none.
			if (_certification.BackgroundWritersSuppressed) return;
			try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch (TaskCanceledException) { return; }
			// One instance runs the agents: a second would not duplicate an unread suggestion (dedup key), but it
			// would re-send one the person has already read.
			if (!await _gate.WaitUntilAllowedAsync(nameof(AssistantAgentsHostedService), stoppingToken)) return;

			using var timer = new PeriodicTimer(TimeSpan.FromMinutes(30));
			do
			{
				if (!await _gate.IsStillAllowedAsync(nameof(AssistantAgentsHostedService), stoppingToken))
				{
					if (!await _gate.WaitUntilAllowedAsync(nameof(AssistantAgentsHostedService), stoppingToken)) return;
				}
				try
				{
					using var root = _scopes.CreateScope();
					var companies = root.ServiceProvider.GetRequiredService<IWorkerCompanyScope>();
					await WorkerCompanyRunner.ForEachCompanyAsync(companies, _log, nameof(AssistantAgentsHostedService),
						async companyId =>
						{
							var now = DateTime.Now;
							if (!Due(now, _ranOn.TryGetValue(companyId, out var d) ? d : null)) return;
							using var scope = WorkerScope.ForCompany(_scopes, companyId);
							var r = await scope.ServiceProvider.GetRequiredService<IAssistantAgentRunner>().RunAsync(companyId, null, stoppingToken);
							_ranOn[companyId] = now.Date;
							if (r.Findings > 0)
								_log.LogInformation("Assistant agents for company {Company}: {Found} found, {Sent} suggestions sent.", companyId, r.Findings, r.Sent);
						}, stoppingToken);
				}
				catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
				catch (Exception ex) { _log.LogError(ex, "Assistant agents failed"); }
			}
			while (await timer.WaitForNextTickAsync(stoppingToken));
		}
	}
}
