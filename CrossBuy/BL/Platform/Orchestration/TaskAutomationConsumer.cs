using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform.Orchestration
{
	// =============================================================================================
	// The FIFTH outbox consumer (Tasks hub §10.17, no-code automation rules).
	//
	// It exists apart from TaskOrchestrationConsumer on purpose: that one NEVER consumes Task.* events, so
	// one projection cannot produce the next. Automation is exactly the opposite — it reacts to what happens
	// to tasks — so it gets its own dispatch row, its own retries and its own loop guard
	// (TaskAutomationService: once per rule and task per window, a cap per task, UNIQUE (rule, event)).
	//
	// Same contract as the other four: committed events only, its own scope bound to the event's company
	// (WorkerScope.ForCompany — a rule's status action records Task.* events, which needs a bound context),
	// THROW on an infrastructure failure so only its row retries, idempotent on redelivery.
	// Every event that is not a Task.* event a rule listens to returns at once, before any query.
	// =============================================================================================
	public sealed class TaskAutomationConsumer : IBusinessEventConsumer
	{
		private readonly ITaskAutomationService _automation;
		private readonly IServiceScopeFactory? _scopes;
		private readonly ILogger<TaskAutomationConsumer>? _log;

		public TaskAutomationConsumer(ITaskAutomationService automation, ILogger<TaskAutomationConsumer>? log = null,
			IServiceScopeFactory? scopes = null)
		{ _automation = automation; _log = log; _scopes = scopes; }

		public string Consumer => BusinessEventConsumers.TaskAutomation;

		public async Task HandleAsync(BusinessEventEnvelope envelope, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(envelope);
			if (!string.Equals(envelope.Entity.Code, EntityRegistry.Task, StringComparison.Ordinal)) return;
			string? trigger = TaskAutomationService.TriggerFor(envelope.EventType);
			if (trigger == null) return;
			int company = envelope.Context.CompanyId;
			if (company <= 0 || envelope.Entity.Id <= 0) return;

			var e = new TaskAutomationEvent(company, envelope.Entity.Id, trigger, envelope.EventType, envelope.EventUid);
			int acted;
			if (_scopes != null)
			{
				using var scope = WorkerScope.ForCompany(_scopes, company);
				acted = await scope.ServiceProvider.GetRequiredService<ITaskAutomationService>().RunForEventAsync(e, cancellationToken);
			}
			else acted = await _automation.RunForEventAsync(e, cancellationToken);

			if (acted > 0)
				_log?.LogInformation("Task automation: {Count} rule(s) acted on task {TaskId} after {EventType} in company {Company}",
					acted, e.TaskId, e.EventType, company);
		}
	}
}
