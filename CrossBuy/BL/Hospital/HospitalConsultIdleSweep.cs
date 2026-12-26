using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Hospital;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Hospital
{
	/// SQL-182 (p129, Primary 2026-12-26) — the second closer of a remote exam nobody is in. The first is the next poll or
	/// set-up message (HospitalConsultSessionService.SettleAsync); a room BOTH sides left sends neither, so every five minutes
	/// this sweep ends, in each company, every live session nobody was in for the company's idle limit
	/// (HospitalConsultSessionRules.IsIdle), with the reason 'idle' and no other; the grant's end stays with the next poll or
	/// message. A singleton: it takes only the scope factory (no scoped service) and makes one scope per company, bound to
	/// that company as a worker (WorkerScope.ForCompany) before anything is read. No query filter is bypassed, and nothing
	/// is charged. One instance runs (the worker gate); a certification host runs none. Registered in Program.cs;
	/// HospitalConsultIdleTests pins that line, since Stage1DiWiringTests never runs.
	public sealed class HospitalConsultIdleSweep : BackgroundService
	{
		private readonly IServiceScopeFactory _scopes;
		private readonly IWorkerGate _gate;
		private readonly CertificationRuntimeState _certification;
		private readonly ILogger<HospitalConsultIdleSweep> _log;

		public HospitalConsultIdleSweep(IServiceScopeFactory scopes, IWorkerGate gate, CertificationRuntimeState certification, ILogger<HospitalConsultIdleSweep> log)
		{ _scopes = scopes; _gate = gate; _certification = certification; _log = log; }

		protected override async Task ExecuteAsync(CancellationToken stop)
		{
			if (_certification.BackgroundWritersSuppressed) { _log.LogInformation("Remote exam idle sweep is suppressed: this host is a certification runtime."); return; }
			try { await Task.Delay(TimeSpan.FromMinutes(1), stop); } catch (TaskCanceledException) { return; }
			if (!await _gate.WaitUntilAllowedAsync(nameof(HospitalConsultIdleSweep), stop)) return;
			using var timer = new PeriodicTimer(HospitalConsultSessionIdle.SweepEvery);
			do
			{
				// the lease can be lost mid-run: park until it is ours again, never return (only cancellation ends a worker)
				if (!await _gate.IsStillAllowedAsync(nameof(HospitalConsultIdleSweep), stop))
				{
					if (!await _gate.WaitUntilAllowedAsync(nameof(HospitalConsultIdleSweep), stop)) return;
				}
				try
				{
					using var root = _scopes.CreateScope();
					await WorkerCompanyRunner.ForEachCompanyAsync(root.ServiceProvider.GetRequiredService<IWorkerCompanyScope>(), _log, nameof(HospitalConsultIdleSweep),
						async companyId => await RunCompanyAsync(companyId, stop), stop);
				}
				catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
				catch (Exception ex) { _log.LogError(ex, "Remote exam idle sweep: the run failed."); }
			}
			while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false));
		}

		private async Task RunCompanyAsync(int companyId, CancellationToken stop)
		{
			using var scope = WorkerScope.ForCompany(_scopes, companyId);
			try
			{
				int n = await ActivatorUtilities.CreateInstance<HospitalConsultSessionService>(scope.ServiceProvider).CloseStaleAsync(companyId, DateTime.UtcNow, stop);
				if (n > 0) _log.LogInformation("Remote exam idle sweep: company {CompanyId} - {Count} exam(s) ended.", companyId, n);
			}
			catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
			catch (Exception ex) { _log.LogError(ex, "Remote exam idle sweep failed for company {CompanyId}.", companyId); }
		}
	}
}
