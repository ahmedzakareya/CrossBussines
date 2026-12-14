using System;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Documents
{
    // =============================================================================================
    // The periodic half of document expiry. It owns NO rule and NO date arithmetic: it decides WHEN to
    // ask and WHICH companies to ask about, and DocumentExpiryProjection answers.
    //
    // Every isolation decision here is the platform's, not this worker's - IWorkerCompanyScope for the
    // company list, WorkerCompanyRunner for the per-company loop and failure containment,
    // WorkerScope.ForCompany to bind the DI scope so the query filters read a resolved company. There
    // is no `const int CompanyId = 1` in this file, and the shared runner is what guarantees there
    // cannot be: it has no fallback, so a host with no companies processes nothing, loudly.
    //
    // ONCE A DAY, not every fifteen minutes. Expiry moves at the speed of the calendar: the state of a
    // document changes when the DATE changes, so a shorter period would re-ask a question whose answer
    // cannot have moved, and the deduplication would silently absorb every extra run. The first pass is
    // delayed so startup is not competing with request traffic.
    // =============================================================================================
    public sealed class DocumentExpiryHostedService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly IWorkerGate _gate;
        private readonly CertificationRuntimeState _certification;
        private readonly ILogger<DocumentExpiryHostedService> _log;

        public DocumentExpiryHostedService(IServiceScopeFactory scopes, IWorkerGate gate,
            CertificationRuntimeState certification, ILogger<DocumentExpiryHostedService> log)
        { _scopes = scopes; _gate = gate; _certification = certification; _log = log; }

        /// Exposed so the suppression is assertable without starting a host. Read-only, side-effect free.
        public bool Suppressed => _certification.BackgroundWritersSuppressed;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // CERTIFICATION. This worker WRITES - it creates task rows and records events - and a
            // conformance capture must observe stable data or two runs of the same page disagree.
            // Suppression lives here rather than around the registration, which is both stronger (it
            // holds however the service is composed) and consistent with the task generator.
            if (_certification.BackgroundWritersSuppressed)
            {
                _log.LogInformation(
                    "DocumentExpiryHostedService is suppressed: this host is a certification runtime, so no " +
                    "background writes are performed.");
                return;
            }

            try { await Task.Delay(TimeSpan.FromMinutes(3), stoppingToken); }
            catch (TaskCanceledException) { return; }

            // NOT SAFE IN TWO PROCESSES AT ONCE. The projection is idempotent per (document, expiry
            // date), but two instances racing the same key would both see "not yet logged" before
            // either wrote, and create the task twice. The gate is the platform's answer to that and
            // costs nothing to use.
            if (!await _gate.WaitUntilAllowedAsync(nameof(DocumentExpiryHostedService), stoppingToken)) return;

            using var timer = new PeriodicTimer(TimeSpan.FromHours(24));
            do
            {
                try
                {
                    using var scopeRoot = _scopes.CreateScope();
                    var companyScope = scopeRoot.ServiceProvider.GetRequiredService<IWorkerCompanyScope>();

                    await WorkerCompanyRunner.ForEachCompanyAsync(companyScope, _log,
                        nameof(DocumentExpiryHostedService),
                        async companyId =>
                        {
                            // Bound to THIS company before anything in the scope runs a query.
                            using var scope = WorkerScope.ForCompany(_scopes, companyId);
                            var projection = scope.ServiceProvider.GetRequiredService<IDocumentExpiryProjection>();
                            var summary = await projection.RunAsync(companyId, stoppingToken);

                            if (summary.TasksCreated > 0 || summary.Truncated)
                                _log.LogInformation(
                                    "Document expiry, company {CompanyId}: {Examined} examined, {Created} task(s) " +
                                    "created, {Raised} event(s), {Skipped} skipped{Truncated}",
                                    companyId, summary.Examined, summary.TasksCreated, summary.EventsRaised,
                                    summary.Skipped,
                                    summary.Truncated
                                        ? $" — CAPPED at {DocumentExpiryProjection.MaxPerRun}; the remainder is picked up next run"
                                        : string.Empty);

                            // HR2 (2026-11-08): the HR tables' expiring documents and contracts, by the same design
                            // (one task per instrument and expiry date, due on the expiry). Its own try: an HR fault
                            // must not cost the platform documents their run, nor the reverse.
                            try
                            {
                                var hr = ActivatorUtilities.CreateInstance<CrossBuy.BL.Hr.HrExpiryFollowUp>(scope.ServiceProvider);
                                var hrSummary = await hr.RunAsync(companyId, stoppingToken);
                                if (hrSummary.TasksCreated > 0)
                                    _log.LogInformation("HR document expiry, company {CompanyId}: {Created} task(s) created of {Examined}",
                                        companyId, hrSummary.TasksCreated, hrSummary.Examined);
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                _log.LogError(ex, "HR document expiry follow-up failed for company {CompanyId}", companyId);
                            }

                            // Accounting Phase 1 item 12: expiring letters of guarantee and credit, by the same design.
                            // Its own try, for the same reason as HR's.
                            try
                            {
                                var bi = ActivatorUtilities.CreateInstance<CrossBuy.BL.BankInstrumentExpiryFollowUp>(scope.ServiceProvider);
                                var biSummary = await bi.RunAsync(companyId, stoppingToken);
                                if (biSummary.TasksCreated > 0)
                                    _log.LogInformation("Bank letter expiry, company {CompanyId}: {Created} task(s) created of {Examined}",
                                        companyId, biSummary.TasksCreated, biSummary.Examined);
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                _log.LogError(ex, "Bank letter expiry follow-up failed for company {CompanyId}", companyId);
                            }

                            // Accounting Phase 1 item 10: every open cheque (ours and the customers') due within the
                            // reminder days becomes one task, due on its date. Its own try, for the same reason as HR's.
                            try
                            {
                                var cd = ActivatorUtilities.CreateInstance<CrossBuy.BL.ChequeDueFollowUp>(scope.ServiceProvider);
                                var cdSummary = await cd.RunAsync(companyId, stoppingToken);
                                if (cdSummary.TasksCreated > 0)
                                    _log.LogInformation("Cheque due dates, company {CompanyId}: {Created} task(s) created of {Examined}",
                                        companyId, cdSummary.TasksCreated, cdSummary.Examined);
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                _log.LogError(ex, "Cheque due-date follow-up failed for company {CompanyId}", companyId);
                            }

                            // Accounting Phase 1 item 14: payment reminders, only for a company that turned automatic
                            // sending on (off by default); otherwise it reads the settings and stops. Its own try, as above.
                            try
                            {
                                var dn = ActivatorUtilities.CreateInstance<CrossBuy.BL.DunningFollowUp>(scope.ServiceProvider);
                                var dnSummary = await dn.RunAsync(companyId, stoppingToken);
                                if (dnSummary is { Customers: > 0 })
                                    _log.LogInformation("Payment reminders, company {CompanyId}: {Customers} customer(s), {Emails} email(s), {Texts} text(s), {Failed} failed",
                                        companyId, dnSummary.Customers, dnSummary.Emails, dnSummary.Texts, dnSummary.Failed);
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                _log.LogError(ex, "Payment reminder follow-up failed for company {CompanyId}", companyId);
                            }
                        },
                        stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;   // shutdown
                }
                catch (Exception ex)
                {
                    // One bad tick must not end the worker for the life of the process.
                    _log.LogError(ex, "DocumentExpiryHostedService tick failed; the next tick will retry.");
                }
            }
            while (await SafeWaitAsync(timer, stoppingToken));
        }

        private static async Task<bool> SafeWaitAsync(PeriodicTimer timer, CancellationToken ct)
        {
            try { return await timer.WaitForNextTickAsync(ct); }
            catch (OperationCanceledException) { return false; }
        }
    }
}
