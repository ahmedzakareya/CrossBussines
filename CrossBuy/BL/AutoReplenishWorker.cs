using System;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL
{
	// =============================================================================================
	// The scheduled half of suggested purchasing. It owns NO buying rule: it decides WHEN to ask and
	// WHICH companies to ask about, and AutoReplenishService answers (and is the ONLY writer of the
	// purchase orders, through the one procurement writer).
	//
	// Isolation is the platform's, not this worker's — IWorkerCompanyScope for the company list,
	// WorkerCompanyRunner for the per-company loop and failure containment, WorkerScope.ForCompany to
	// bind the DI scope so queries read a resolved company. No `const int CompanyId` can exist here.
	//
	// Each company carries its OWN cadence (AutoReplenishConfig.IntervalHours). The worker polls hourly
	// and does real work for a company only when that company is enabled AND its interval has elapsed
	// since its last run — so a 24h company is touched once a day even though the poll is hourly. The
	// first pass is delayed so startup does not compete with request traffic.
	// =============================================================================================
	public sealed class AutoReplenishWorker : BackgroundService
	{
		private readonly IServiceScopeFactory _scopes;
		private readonly IWorkerGate _gate;
		private readonly CertificationRuntimeState _certification;
		private readonly ILogger<AutoReplenishWorker> _log;

		public AutoReplenishWorker(IServiceScopeFactory scopes, IWorkerGate gate,
			CertificationRuntimeState certification, ILogger<AutoReplenishWorker> log)
		{ _scopes = scopes; _gate = gate; _certification = certification; _log = log; }

		public bool Suppressed => _certification.BackgroundWritersSuppressed;

		protected override async Task ExecuteAsync(CancellationToken stoppingToken)
		{
			// This worker WRITES (it drafts purchase orders). A conformance capture must observe stable
			// data, so it stands down inside a certification runtime, exactly like the document-expiry job.
			if (_certification.BackgroundWritersSuppressed)
			{
				_log.LogInformation("AutoReplenishWorker is suppressed: certification runtime, no background drafting.");
				return;
			}

			try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); }
			catch (TaskCanceledException) { return; }

			// Not safe in two processes at once: two instances could both draft before either stamped
			// LastRunAt. The platform gate is the answer and costs nothing to use.
			if (!await _gate.WaitUntilAllowedAsync(nameof(AutoReplenishWorker), stoppingToken)) return;

			using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
			do
			{
				try
				{
					using var scopeRoot = _scopes.CreateScope();
					var companyScope = scopeRoot.ServiceProvider.GetRequiredService<IWorkerCompanyScope>();

					await WorkerCompanyRunner.ForEachCompanyAsync(companyScope, _log, nameof(AutoReplenishWorker),
						async companyId =>
						{
							using var scope = WorkerScope.ForCompany(_scopes, companyId);
							var svc = scope.ServiceProvider.GetRequiredService<IAutoReplenishService>();

							var cfg = await svc.GetConfigAsync(companyId, stoppingToken);
							if (!cfg.Enabled) return;
							if (cfg.LastRunAt != null && cfg.LastRunAt.Value.AddHours(cfg.IntervalHours) > DateTime.Now) return;

							var res = await svc.GenerateAsync(companyId, cfg.WarehouseId, "auto-replenish", false, stoppingToken);
							if (res.Created > 0 || res.Failed > 0)
								_log.LogInformation(
									"Auto-replenish, company {CompanyId}: {Created} draft PO(s) created, {NoVendor} without a supplier, {Failed} failed",
									companyId, res.Created, res.SkippedNoVendor, res.Failed);
						}, stoppingToken);
				}
				catch (OperationCanceledException) { break; }
				catch (Exception ex) { _log.LogError(ex, "AutoReplenishWorker pass failed; will retry next interval."); }
			}
			while (await timer.WaitForNextTickAsync(stoppingToken));
		}
	}
}
