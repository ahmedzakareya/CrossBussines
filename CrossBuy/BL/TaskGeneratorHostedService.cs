using CrossBuy.BL.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL
{
	// TM-7: periodically runs the auto-task rules (same pattern as CrmReminderHostedService / IntegrityCheckHostedService).
	// Operational only — creates tasks via TaskGeneratorService; touches NO GL/stock. Dedupe is inside the service.
	public class TaskGeneratorHostedService : BackgroundService
	{
		private readonly IServiceScopeFactory _scopes;
		private readonly CrossBuy.BL.Platform.IWorkerGate _gate;
		private readonly CrossBuy.BL.Platform.CertificationRuntimeState _certification;
		private readonly ILogger<TaskGeneratorHostedService> _log;
		public TaskGeneratorHostedService(IServiceScopeFactory scopes, CrossBuy.BL.Platform.IWorkerGate gate,
			CrossBuy.BL.Platform.CertificationRuntimeState certification, ILogger<TaskGeneratorHostedService> log)
			{ _scopes = scopes; _gate = gate; _certification = certification; _log = log; }

		/// Exposed so the suppression is assertable without starting a host. Read-only, side-effect free.
		public bool Suppressed => _certification.BackgroundWritersSuppressed;

		protected override async Task ExecuteAsync(CancellationToken stoppingToken)
		{
			// CERTIFICATION. This worker WRITES (it creates and links task rows), and a conformance capture
			// must observe stable data or two runs of the same page disagree. Suppression lives HERE rather
			// than as a second `if (!certificationRuntime)` around an AddHostedService, because Program.cs
			// deliberately carries exactly one of those (the event dispatcher) and
			// BusinessEventDispatchWorkerCompositionTests asserts it. Suppressing in the worker is also
			// stronger: it holds however the service is composed.
			if (_certification.BackgroundWritersSuppressed)
			{
				_log.LogInformation(
					"TaskGeneratorHostedService is suppressed: this host is a certification runtime, so no background " +
					"writes are performed.");
				return;
			}

			try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch (TaskCanceledException) { return; }

			// Stage 0 Batch B: this worker is NOT safe to run in two processes at once — it would duplicate the
			// records it creates. Only the worker-primary instance proceeds; a standby waits here.
			if (!await _gate.WaitUntilAllowedAsync(nameof(TaskGeneratorHostedService), stoppingToken)) return;
			using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
			do
			{
				// D-16. THE LEASE CAN BE LOST MID-TICK — a dropped connection, a failover, another
				// process taking it. The gate above is asked once at startup, so without this a worker
				// that lost primacy would keep running beside the new primary and duplicate its output.
				//
				// PARK, NEVER RETURN. False means "not right now" and is recoverable; returning would end
				// this BackgroundService for good, so if the process holding the lease later died nothing
				// would reacquire it. Only cancellation ends the loop, which is the false below.
				if (!await _gate.IsStillAllowedAsync(nameof(TaskGeneratorHostedService), stoppingToken))
				{
					if (!await _gate.WaitUntilAllowedAsync(nameof(TaskGeneratorHostedService), stoppingToken)) return;
				}

				try
				{
					using var scopeRoot = _scopes.CreateScope();
					var companyScope = scopeRoot.ServiceProvider.GetRequiredService<IWorkerCompanyScope>();
					await WorkerCompanyRunner.ForEachCompanyAsync(companyScope, _log, nameof(TaskGeneratorHostedService),
						async companyId =>
						{
							// B2: the scope is BOUND to this company, so the query filters read a resolved company instead
								// of nothing. See WorkerScope.ForCompany.
								using var scope = WorkerScope.ForCompany(_scopes, companyId);
							var gen = scope.ServiceProvider.GetRequiredService<ITaskGeneratorService>();
							var summary = await gen.RunAsync(companyId);

							// Tasks hub state reconciles: work that is a STATE, not an event - an open order (§9.32), a discount
							// waiting for a decision (§9.33), a claim batch to send or chase (§9.34), a delivery not yet billed
							// (§9.35), a deal past its close date (§9.36). Each runs in its own try/catch: one failing must never stop the others, rule generation
							// or the overdue sweep. A result equal to its empty value means nothing changed.
							{
								var db = scope.ServiceProvider.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
								var orch = scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationService>();
								var reconciles = new (string Name, Func<Task<object>> Run, object Empty)[]
								{
									("Order follow-ups", async () => await CrossBuy.BL.Platform.Orchestration.OrderFollowUpReconcile.RunAsync(db, orch, companyId, null, stoppingToken),
										new CrossBuy.BL.Platform.Orchestration.OrderFollowUpResult(0, 0, 0)),
									("Discount approvals", async () => await CrossBuy.BL.Platform.Orchestration.CrmDiscountApprovalReconcile.RunAsync(db, orch, companyId, null, stoppingToken),
										new CrossBuy.BL.Platform.Orchestration.CrmDiscountApprovalResult(0, 0)),
									("Claim batches", async () => await CrossBuy.BL.Platform.Orchestration.HospitalClaimBatchReconcile.RunAsync(db, orch, companyId, null, stoppingToken),
										new CrossBuy.BL.Platform.Orchestration.HospitalClaimBatchResult(0, 0)),
									("Delivery invoicing", async () => await CrossBuy.BL.Platform.Orchestration.DeliveryInvoicingReconcile.RunAsync(db, orch, companyId, null, stoppingToken),
										new CrossBuy.BL.Platform.Orchestration.DeliveryInvoicingResult(0, 0)),
									("Deals past close", async () => await CrossBuy.BL.Platform.Orchestration.CrmDealPastCloseReconcile.RunAsync(db, orch, companyId, null, stoppingToken),
										new CrossBuy.BL.Platform.Orchestration.CrmDealPastCloseResult(0, 0)),
									("VAT returns", async () => await CrossBuy.BL.Platform.Orchestration.VatReturnReconcile.RunAsync(db, orch, companyId, null, stoppingToken),
										new CrossBuy.BL.Platform.Orchestration.VatReturnResult(0, 0)),
									("POS sync conflicts", async () => await CrossBuy.BL.Platform.Orchestration.PosSyncConflictReconcile.RunAsync(db, orch, companyId, null, stoppingToken),
										new CrossBuy.BL.Platform.Orchestration.PosSyncConflictResult(0, 0)),
									("Period close", async () => await CrossBuy.BL.Platform.Orchestration.PeriodCloseReconcile.RunAsync(db, orch, companyId, null, stoppingToken),
										new CrossBuy.BL.Platform.Orchestration.PeriodCloseResult(0, 0)),
									("Lead first contact", async () => await CrossBuy.BL.Platform.Orchestration.CrmLeadFirstContactReconcile.RunAsync(db, orch, companyId, null, stoppingToken),
										new CrossBuy.BL.Platform.Orchestration.CrmLeadFirstContactResult(0, 0)),
									("Inbox replies", async () => await CrossBuy.BL.Platform.Orchestration.CrmConversationReplyReconcile.RunAsync(db, orch, companyId, null, stoppingToken),
										new CrossBuy.BL.Platform.Orchestration.CrmConversationReplyResult(0, 0)),
									("Ticket backfill", async () => await CrossBuy.BL.Platform.Orchestration.CrmTicketBackfill.RunAsync(db, orch, companyId, null, stoppingToken), 0),
									("Shifts left open", async () => await CrossBuy.BL.Platform.Orchestration.PosShiftLeftOpenReconcile.RunAsync(db, orch, companyId, null, stoppingToken),
										new CrossBuy.BL.Platform.Orchestration.PosShiftLeftOpenResult(0, 0)),
									("Expiring stock", async () => await CrossBuy.BL.Platform.Orchestration.StockBatchExpiryReconcile.RunAsync(db, orch, companyId, null, stoppingToken),
										new CrossBuy.BL.Platform.Orchestration.StockBatchExpiryResult(0, 0)),
									("Kitchen restocks", async () => await CrossBuy.BL.Platform.Orchestration.KitchenRestockReconcile.RunAsync(db, orch, companyId, null, stoppingToken),
										new CrossBuy.BL.Platform.Orchestration.KitchenRestockResult(0)),
									("Recurring tasks", async () => await CrossBuy.BL.Platform.Orchestration.TaskRecurrenceReconcile.RunAsync(db, orch, companyId, null, stoppingToken),
										new CrossBuy.BL.Platform.Orchestration.TaskRecurrenceResult(0)),
								};
								foreach (var (name, run, empty) in reconciles)
								{
									try
									{
										var result = await run();
										if (!result.Equals(empty))
											_log.LogInformation("{Reconcile} for company {CompanyId}: {Result}", name, companyId, result);
									}
									catch (Exception ex) when (ex is not OperationCanceledException)
									{
										_log.LogWarning(ex, "{Reconcile} reconcile failed for company {CompanyId}", name, companyId);
										db.ChangeTracker.Clear();   // a failed save must not leak into the next reconcile
									}
								}
							}
							int total = summary.Values.Sum();
							if (total > 0)
								_log.LogInformation("Auto-tasks generated for company {CompanyId}: {Total} ({Detail})", companyId, total,
									string.Join(", ", summary.Where(kv => kv.Value > 0).Select(kv => $"{kv.Key}={kv.Value}")));

							// Tasks & Calendar integration (TAB 4) — OVERDUE DETECTION LIVES HERE, and only here.
							//
							// This worker is the single owner: it is already the per-company, gated, timer-driven
							// task-side worker, so overdue detection needs no third timer competing over TaskItems.
							// The sweep is idempotent (its dedup key comes from the task's DUE DATE, not from this
							// tick), so a 15-minute cadence notifies ONCE per missed date.
							//
							// It runs in its OWN try/catch on purpose: a notification failure must never stop TM-7
							// rule generation, which is this worker's primary job.
							try
							{
								var overdue = scope.ServiceProvider
									.GetRequiredService<CrossBuy.BL.TasksCalendar.ITaskOverdueSweepService>();
								var sweep = await overdue.SweepAsync(companyId, stoppingToken);
								if (sweep.Notified > 0)
									_log.LogInformation(
										"Overdue task notifications for company {CompanyId}: {Notified} sent, {Already} already notified, {Examined} examined, {Recorded} business events recorded",
										companyId, sweep.Notified, sweep.AlreadyNotified, sweep.Examined, sweep.EventsRecorded);

								// THE GAP, MADE VISIBLE IN OPERATION. A non-zero count means those tasks were
								// notified but produced NO Task.BecameOverdue event — the bell and the Business
								// Event Monitor still disagree for them. It happens because RecordAsync attributes
								// an event through IBusinessContextAccessor, which resolves only from an HTTP
								// request, and this worker has none (HM-D58). Logged as a WARNING rather than
								// counted silently: a reconciliation gap nobody can see is the defect that was
								// just closed, wearing different clothes.
								if (sweep.EventsSkippedNoContext > 0)
									_log.LogWarning(
										"Overdue sweep for company {CompanyId}: {Skipped} of {Examined} overdue tasks were notified WITHOUT a Task.BecameOverdue business event — no BusinessContext resolves in the worker scope (HM-D58).",
										companyId, sweep.EventsSkippedNoContext, sweep.Examined);
							}
							catch (Exception overdueEx)
							{
								_log.LogError(overdueEx, "Overdue task sweep failed for company {CompanyId}", companyId);
							}
						}, stoppingToken);
				}
				catch (Exception ex) { _log.LogError(ex, "Auto-task generation failed"); }
			}
			while (await timer.WaitForNextTickAsync(stoppingToken));
		}
	}
}
