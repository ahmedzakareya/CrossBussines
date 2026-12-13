using CrossBuy.Models.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform.Orchestration
{
    // =============================================================================================
    // The FOURTH outbox consumer, and the whole reason the orchestration layer is event-driven.
    //
    // It honours the same contract the other three do:
    //   * it reads COMMITTED events only, in the dispatcher's own scope, after the business
    //     transaction closed, and never touches that transaction;
    //   * it THROWS on failure, so only ITS dispatch row is marked Failed and only it retries. A
    //     consumer that caught everything would turn a lost task into a silent success;
    //   * it is IDEMPOTENT, because a row can be redelivered after a stale claim or a retry.
    //
    // It holds no policy of its own. Deciding is the rules' job and writing is the service's; this
    // is the wire between the outbox and them, which is precisely why it is the only place tasks are
    // created from events and no controller gains a task call.
    // =============================================================================================
    public sealed class TaskOrchestrationConsumer : IBusinessEventConsumer
    {
        private readonly ITaskOrchestrationService _orchestration;
        private readonly ILogger<TaskOrchestrationConsumer>? _log;
        private readonly IServiceScopeFactory? _scopes;

        public TaskOrchestrationConsumer(
            ITaskOrchestrationService orchestration,
            ILogger<TaskOrchestrationConsumer>? log = null,
            IServiceScopeFactory? scopes = null)
        { _orchestration = orchestration; _log = log; _scopes = scopes; }

        public string Consumer => BusinessEventConsumers.TaskOrchestration;

        public async Task HandleAsync(BusinessEventEnvelope envelope, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(envelope);

            // ONE SCOPE PER EVENT, BOUND TO THE EVENT'S COMPANY (Tasks Hub step 4, found end to end).
            //
            // The dispatcher runs every consumer in ONE scope for a batch that spans companies, and it
            // binds no BusinessContext to it. Creating a task never noticed: it is a plain insert. But
            // any rule that MOVES a task (Complete, Start) goes through TaskService.ChangeStatusAsync,
            // which records a Task.* business event, and recording asks the context accessor for the
            // company. In that unbound scope the accessor throws "No company could be resolved", the
            // dispatch row is marked Failed, and the projected task stays open forever. The unit tests
            // never saw it because their fixtures hand the service a ready System context.
            //
            // WorkerScope.ForCompany is the product's own answer for exactly this (every per-company
            // worker uses it): a fresh scope whose context is bound, as a Worker, to this one company,
            // so filters, the write guard and the event recorder all see the right tenant. A consumer
            // built without a scope factory (the unit tests) keeps using the service it was given.
            int company = envelope.Context.CompanyId;
            TaskProjectionResult result;
            if (_scopes != null && company > 0)
            {
                using var scope = WorkerScope.ForCompany(_scopes, company);
                result = await scope.ServiceProvider.GetRequiredService<ITaskOrchestrationService>()
                    .ProjectAsync(envelope, cancellationToken);
            }
            else
            {
                result = await _orchestration.ProjectAsync(envelope, cancellationToken);
            }

            // Ignore is the common answer and a successful one: most business events are not work.
            // It is logged at Debug rather than counted as anything, so the dispatch row is marked
            // Done and never retried.
            if (result.Action == TaskProjectionAction.Ignore)
            {
                _log?.LogDebug("Task orchestration ignored {EventType} ({Reason})",
                    envelope.EventType, result.Reason);
                return;
            }

            _log?.LogInformation(
                "Task orchestration {Action} task {TaskId} from {EventType} in company {Company}{Already}",
                result.Action, result.TaskId, envelope.EventType, envelope.Context.CompanyId,
                result.AlreadyProjected ? " (already projected)" : "");
        }
    }
}
