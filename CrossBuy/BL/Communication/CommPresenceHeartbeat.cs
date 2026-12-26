using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Hubs;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Chat;
using CrossBuy.Models.Context.Hospital;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Communication
{
	/// <summary>
	/// SQL-186 (p134, Primary 2026-12-26) — keeps presence and call state true in SQL across restarts. A singleton: it
	/// takes only singletons and the scope factory, and makes a scope per run (WorkerScope.ForCompany for each company's
	/// work). Every PresenceRules.Beat (20 s):
	///   · EVERY process: beats its lease (one UPDATE) and touches all its connections (ONE set-based UPDATE), then
	///     rebuilds its presence snapshot of each company (one query each) and announces the people whose state changed;
	///   · ONE process (the worker gate): retires the processes that stopped beating, or said they stopped — every call
	///     side they carried is away from that moment, every ringing call they carried is claimed missed ('restart';
	///     conditional, so it is notified once), and their connections are deleted — then, per company, sweeps calls rung
	///     out (and the four-hour backstop, logged when it fires) and ends every call a side of which was away longer than
	///     PresenceRules.Grace, measured to the moment it went, telling both people ("ended").
	/// On an orderly stop the process retires itself at once. It replaces the calls hub's static timer (the old warden).
	/// Registered in Program.cs and in Stage1DiWiringTests (which never runs: PresenceRulesTests pins the line).
	/// </summary>
	public sealed class CommPresenceHeartbeat : BackgroundService
	{
		private readonly IServiceScopeFactory _scopes;
		private readonly IWorkerGate _gate;
		private readonly CertificationRuntimeState _certification;
		private readonly IRuntimeInstanceInfo _instance;
		private readonly IHubContext<HospitalCallHub> _calls;
		private readonly IHubContext<ChatHub> _chat;
		private readonly ILogger<CommPresenceHeartbeat> _log;

		public CommPresenceHeartbeat(IServiceScopeFactory scopes, IWorkerGate gate, CertificationRuntimeState certification, IRuntimeInstanceInfo instance,
			IHubContext<HospitalCallHub> calls, IHubContext<ChatHub> chat, ILogger<CommPresenceHeartbeat> log)
		{ _scopes = scopes; _gate = gate; _certification = certification; _instance = instance; _calls = calls; _chat = chat; _log = log; }

		protected override async Task ExecuteAsync(CancellationToken stop)
		{
			if (_certification.BackgroundWritersSuppressed) { _log.LogInformation("Presence heartbeat is suppressed: this host is a certification runtime."); return; }
			using var timer = new PeriodicTimer(PresenceRules.Beat);
			do
			{
				try { await TickAsync(stop); }
				catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
				catch (Exception ex) { _log.LogWarning(ex, "Presence heartbeat: the beat failed; the next one tries again."); }
			}
			while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false));
		}

		public override async Task StopAsync(CancellationToken cancellationToken)
		{
			// an orderly stop: this process's call sides are away from now, its ringing calls are missed, its rows go
			try
			{
				using var scope = _scopes.CreateScope();
				var db = scope.ServiceProvider.GetRequiredService<CrossDbContext>();
				var now = DateTime.UtcNow;
				await db.Set<PresenceInstance>().Where(i => i.InstanceId == _instance.InstanceId)
					.ExecuteUpdateAsync(u => u.SetProperty(i => i.StoppedAt, (DateTime?)now), cancellationToken);
				await RetireAsync(db, _instance.InstanceId, now, cancellationToken);
			}
			catch (Exception ex) { _log.LogWarning(ex, "Presence heartbeat: retiring this process at stop failed; the next process retires it after the grace."); }
			await base.StopAsync(cancellationToken);
		}

		private async Task TickAsync(CancellationToken stop)
		{
			var now = DateTime.UtcNow;
			using (var scope = _scopes.CreateScope())
			{
				var db = scope.ServiceProvider.GetRequiredService<CrossDbContext>();
				// the lease: one UPDATE (an INSERT the first time)
				if (await db.Set<PresenceInstance>().Where(i => i.InstanceId == _instance.InstanceId).ExecuteUpdateAsync(u => u.SetProperty(i => i.LastBeatAt, now), stop) == 0)
				{
					db.Add(new PresenceInstance { InstanceId = _instance.InstanceId, Machine = Trim(_instance.MachineName, 100), StartedAt = _instance.StartedAtUtc, LastBeatAt = now });
					await db.SaveChangesAsync(stop);
				}
				// every connection this process carries: ONE set-based UPDATE
				await db.Set<PresenceConnection>().Where(c => c.InstanceId == _instance.InstanceId).ExecuteUpdateAsync(u => u.SetProperty(c => c.LastSeenAt, now), stop);
			}

			// the gated half: one process cleans up for all
			if (await _gate.IsStillAllowedAsync(nameof(CommPresenceHeartbeat), stop))
			{
				using (var scope = _scopes.CreateScope())
				{
					var db = scope.ServiceProvider.GetRequiredService<CrossDbContext>();
					var instances = await db.Set<PresenceInstance>().AsNoTracking().Where(i => i.InstanceId != _instance.InstanceId).ToListAsync(stop);
					foreach (var d in instances.Where(i => PresenceRules.Dead(i.LastBeatAt, i.StoppedAt, now)))
						await RetireAsync(db, d.InstanceId, PresenceRules.GoneAt(d.LastBeatAt, d.StoppedAt), stop);
				}
				using var root = _scopes.CreateScope();
				await WorkerCompanyRunner.ForEachCompanyAsync(root.ServiceProvider.GetRequiredService<IWorkerCompanyScope>(), _log, nameof(CommPresenceHeartbeat),
					async companyId => await CallsOfCompanyAsync(companyId, stop), stop);
			}

			// every process: its snapshots, rebuilt from SQL, and the changes announced
			List<int> companies;
			using (var scope = _scopes.CreateScope())
			{
				var db = scope.ServiceProvider.GetRequiredService<CrossDbContext>();
				var cut = now - PresenceRules.Grace;
				companies = (await db.Set<PresenceConnection>().AsNoTracking().Where(c => c.LastSeenAt >= cut).Select(c => c.CompanyId).Distinct().ToListAsync(stop))
					.Union(CommPresenceStore.Companies).ToList();
			}
			foreach (var co in companies) await RefreshAsync(co, stop);
		}

		/// A dead (or stopping) process: what it carried is settled in SQL, then its rows go.
		private async Task RetireAsync(CrossDbContext db, Guid instanceId, DateTime goneAt, CancellationToken ct)
		{
			var mine = db.Set<PresenceConnection>().Where(c => c.InstanceId == instanceId).Select(c => c.ConnectionId);
			// every answered side it carried is away from the moment it went: three set-based statements
			await db.Set<HospitalCall>().Where(c => c.Status == HospitalCallStatus.Answered && c.CallerAwayAt == null && mine.Contains(c.CallerConnectionId!))
				.ExecuteUpdateAsync(u => u.SetProperty(c => c.CallerAwayAt, (DateTime?)goneAt), ct);
			await db.Set<HospitalCall>().Where(c => c.Status == HospitalCallStatus.Answered && c.CalleeAwayAt == null && mine.Contains(c.CalleeConnectionId!))
				.ExecuteUpdateAsync(u => u.SetProperty(c => c.CalleeAwayAt, (DateTime?)goneAt), ct);
			await db.Set<HospitalCallParticipant>().Where(p => p.AwayAt == null && mine.Contains(p.ConnectionId!)
					&& (p.State == HospitalCallParticipantState.Host || p.State == HospitalCallParticipantState.Joined))
				.ExecuteUpdateAsync(u => u.SetProperty(p => p.AwayAt, (DateTime?)goneAt), ct);
			// every ringing call it carried rang on a screen that is gone: missed, claimed once and notified once
			var ringing = await db.Set<HospitalCall>().AsNoTracking().Where(c => c.Status == HospitalCallStatus.Ringing && !c.IsGroup && mine.Contains(c.CallerConnectionId!))
				.Select(c => new RingLost(c.ID, c.CompanyId, c.CallerEmployeeId, c.CalleeEmployeeId, c.IsVideo)).ToListAsync(ct);
			await ClaimRestartAsync(db, ringing, goneAt, ct);
			int gone = await db.Set<PresenceConnection>().Where(c => c.InstanceId == instanceId).ExecuteDeleteAsync(ct);
			if (instanceId != _instance.InstanceId) await db.Set<PresenceInstance>().Where(i => i.InstanceId == instanceId).ExecuteDeleteAsync(ct);
			if (gone + ringing.Count > 0) _log.LogInformation("Presence heartbeat: process {Instance} retired - {Connections} connection(s), {Ringing} ringing call(s) missed.", instanceId, gone, ringing.Count);
			CommPresenceStore.InvalidateAll();
		}

		/// One company's calls: rung out, the backstop, and every call a side of which has been away past the grace.
		private async Task CallsOfCompanyAsync(int companyId, CancellationToken stop)
		{
			using var scope = WorkerScope.ForCompany(_scopes, companyId);
			var sp = scope.ServiceProvider;
			var db = sp.GetRequiredService<CrossDbContext>();
			var svc = ActivatorUtilities.CreateInstance<HospitalCallService>(sp);
			var now = DateTime.UtcNow;
			// p134b: a ring whose carrying screen is gone - no connection on record, or a process that missed two beats or
			// said it stopped - is claimed BEFORE the sweep, so a ring cut by a restart is a 'restart' missed call with its
			// notice (the sweep would ring it out 60 s after it started as 'no-answer', without one). The claim is the
			// conditional Ringing -> Missed: the sweep after it selects only rows still Ringing, and never notifies.
			var carrierCut = now - PresenceRules.CarrierLost;
			var liveInstances = db.Set<PresenceInstance>().Where(i => i.StoppedAt == null && i.LastBeatAt >= carrierCut).Select(i => i.InstanceId);
			var carried = db.Set<PresenceConnection>().Where(c => liveInstances.Contains(c.InstanceId)).Select(c => c.ConnectionId);
			var lostRings = await db.Set<HospitalCall>().AsNoTracking().Where(c => c.CompanyId == companyId && !c.IsGroup && c.Status == HospitalCallStatus.Ringing
					&& ((c.CallerConnectionId != null && !carried.Contains(c.CallerConnectionId)) || (c.CallerConnectionId == null && c.StartedAt < carrierCut)))
				.Select(c => new RingLost(c.ID, c.CompanyId, c.CallerEmployeeId, c.CalleeEmployeeId, c.IsVideo)).ToListAsync(stop);
			await ClaimRestartAsync(db, lostRings, now, stop);
			var (rungOut, backstop) = await svc.SweepAsync(companyId, now, stop);
			if (backstop > 0) _log.LogWarning("Calls: the four-hour backstop ended {Count} answered call(s) in company {CompanyId} - nothing else had closed them.", backstop, companyId);
			if (rungOut + backstop > 0) CommPresenceStore.Invalidate(companyId);

			var cut = now - PresenceRules.Grace;
			var fresh = db.Set<PresenceConnection>().Where(c => c.LastSeenAt >= cut).Select(c => c.ConnectionId);
			// a side whose connection is gone without a word (no row, or a stale one) is away from now
			await db.Set<HospitalCall>().Where(c => c.CompanyId == companyId && !c.IsGroup && c.Status == HospitalCallStatus.Answered && c.CallerAwayAt == null
					&& (c.CallerConnectionId == null || !fresh.Contains(c.CallerConnectionId)))
				.ExecuteUpdateAsync(u => u.SetProperty(c => c.CallerAwayAt, (DateTime?)now), stop);
			await db.Set<HospitalCall>().Where(c => c.CompanyId == companyId && !c.IsGroup && c.Status == HospitalCallStatus.Answered && c.CalleeAwayAt == null
					&& (c.CalleeConnectionId == null || !fresh.Contains(c.CalleeConnectionId)))
				.ExecuteUpdateAsync(u => u.SetProperty(c => c.CalleeAwayAt, (DateTime?)now), stop);

			var twos = await db.Set<HospitalCall>().AsNoTracking().Where(c => c.CompanyId == companyId && !c.IsGroup && c.Status == HospitalCallStatus.Answered
					&& (c.CallerAwayAt != null || c.CalleeAwayAt != null))
				.Select(c => new { c.ID, c.CallerEmployeeId, c.CalleeEmployeeId, c.CallerAwayAt, c.CalleeAwayAt }).ToListAsync(stop);
			foreach (var c in twos)
			{
				if (PresenceRules.EndAt(c.CallerAwayAt, c.CalleeAwayAt, now) is not DateTime at) continue;
				int away = c.CallerAwayAt == at ? c.CallerEmployeeId : c.CalleeEmployeeId;
				var row = await svc.MoveAsync(companyId, c.ID, away, "drop", null, at, stop);
				if (row == null) continue;
				HospitalCallHub.Forget(c.ID);
				await TellEndedAsync(c.ID, row.Status, row.DurationSeconds, c.CallerEmployeeId, c.CalleeEmployeeId);
				CommPresenceStore.Invalidate(companyId);
				_log.LogInformation("Calls: call {CallId} ended - a side was away from {At:o} past the grace.", c.ID, at);
			}

			// group calls everyone has left without saying so
			var groupIds = await db.Set<HospitalCall>().AsNoTracking().Where(c => c.CompanyId == companyId && c.IsGroup && c.Status == HospitalCallStatus.Answered).Select(c => c.ID).ToListAsync(stop);
			if (groupIds.Count == 0) return;
			await db.Set<HospitalCallParticipant>().Where(p => groupIds.Contains(p.CallId) && p.AwayAt == null
					&& (p.State == HospitalCallParticipantState.Host || p.State == HospitalCallParticipantState.Joined)
					&& (p.ConnectionId == null || !fresh.Contains(p.ConnectionId)))
				.ExecuteUpdateAsync(u => u.SetProperty(p => p.AwayAt, (DateTime?)now), stop);
			var members = await db.Set<HospitalCallParticipant>().AsNoTracking().Where(p => groupIds.Contains(p.CallId)
					&& (p.State == HospitalCallParticipantState.Host || p.State == HospitalCallParticipantState.Joined || p.State == HospitalCallParticipantState.Invited))
				.Select(p => new { p.CallId, p.EmployeeId, p.AwayAt, Rung = p.State == HospitalCallParticipantState.Invited }).ToListAsync(stop);
			var groups = ActivatorUtilities.CreateInstance<HospitalCallGroupService>(sp);
			foreach (var g in members.GroupBy(m => m.CallId))
			{
				if (PresenceRules.GroupEndAt(g.Where(m => !m.Rung).Select(m => m.AwayAt).ToList(), now) is not DateTime at) continue;
				await groups.EndAsync(companyId, g.Key, at, stop);
				HospitalCallHub.Forget(g.Key);
				await TellEndedAsync(g.Key, HospitalCallStatus.Ended, null, g.Where(m => !m.Rung).Select(m => m.EmployeeId).ToArray());
				await TellEndedAsync(g.Key, HospitalCallStatus.Missed, null, g.Where(m => m.Rung).Select(m => m.EmployeeId).ToArray());
				CommPresenceStore.Invalidate(companyId);
				_log.LogInformation("Calls: group call {CallId} ended - everyone was away from {At:o} at the latest.", g.Key, at);
			}
		}

		private sealed record RingLost(int ID, int CompanyId, int CallerEmployeeId, int CalleeEmployeeId, bool IsVideo);

		/// Rings whose screen is gone: each claimed Ringing -> Missed 'restart' by a conditional UPDATE; only the claim that
		/// changed the row (rowcount 1) notifies the person rung and tells both screens - so two processes never notify twice.
		private async Task ClaimRestartAsync(CrossDbContext db, IReadOnlyList<RingLost> rings, DateTime atUtc, CancellationToken ct)
		{
			foreach (var r in rings)
			{
				if (!await CommPresenceStore.ClaimMissedAsync(db, r.ID, atUtc, "restart", ct)) continue;
				using var co = WorkerScope.ForCompany(_scopes, r.CompanyId);
				await HospitalCallHub.NotifyMissedAsync(co.ServiceProvider, r.CompanyId, r.ID, r.CalleeEmployeeId, r.CallerEmployeeId, r.IsVideo, false);
				await TellEndedAsync(r.ID, HospitalCallStatus.Missed, null, r.CallerEmployeeId, r.CalleeEmployeeId);
				CommPresenceStore.Invalidate(r.CompanyId);
				_log.LogInformation("Calls: call {CallId} rang on a screen that is gone (a restart) - missed, notified once.", r.ID);
			}
		}

		/// Both (all) people of a call that ended without them: every tab and phone of theirs closes it.
		private async Task TellEndedAsync(int callId, string status, int? seconds, params int[] employees)
		{
			var msg = new { callId, status, reply = (string?)null, seconds };
			foreach (var e in employees.Distinct())
				try { await _calls.Clients.Group(HospitalCallHub.EmployeeGroup(e)).SendAsync("ended", msg); } catch (Exception) { }
		}

		/// The company's snapshot rebuilt from SQL; whoever changed is announced on both hubs.
		private async Task RefreshAsync(int companyId, CancellationToken stop)
		{
			try
			{
				using var scope = WorkerScope.ForCompany(_scopes, companyId);
				var db = scope.ServiceProvider.GetRequiredService<CrossDbContext>();
				var before = CommPresenceStore.Of(companyId);
				bool push = await PushWake.EnabledAsync(scope.ServiceProvider);
				var after = await CommPresenceStore.EnsureAsync(db, companyId, force: true, push: push, ct: stop);
				if (before == null) return;
				foreach (var e in before.ChatOn.Union(after.ChatOn).Where(e => before.ChatOn.Contains(e) != after.ChatOn.Contains(e)))
					await _chat.Clients.All.SendAsync("presence", new { employeeId = e, online = after.ChatOn.Contains(e) });
				var people = new HashSet<int>(before.CallsOn.Concat(before.Phones).Concat(before.InCall.Keys).Concat(before.Ringing.Keys)
					.Concat(after.CallsOn).Concat(after.Phones).Concat(after.InCall.Keys).Concat(after.Ringing.Keys));
				foreach (var e in people.Where(e => before.StateOf(e) != after.StateOf(e)))
					await _calls.Clients.Group(HospitalCallHub.CompanyGroup(companyId)).SendAsync("presence", new { employeeId = e, state = after.StateOf(e) });
			}
			catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
			catch (Exception ex) { _log.LogWarning(ex, "Presence heartbeat: company {CompanyId}'s snapshot was not rebuilt.", companyId); }
		}

		private static string Trim(string? s, int max) => string.IsNullOrEmpty(s) ? "" : s.Length <= max ? s : s[..max];
	}
}
