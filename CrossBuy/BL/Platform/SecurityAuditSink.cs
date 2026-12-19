using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Platform;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CrossBuy.BL.Platform
{
    // GAPS §21 0.11 — the security events that went to ILogger only now also leave a row in SecurityAuditLog, the
    // append-only table of 0.7 (SQL-112: no update, no delete). WHICH events:
    //   · every REFUSED company-isolation bypass, of any kind - rare by design, and exactly what an auditor looks for;
    //   · GRANTED bypasses a PERSON opens: CrossCompanyAdministration and PlatformMonitoring;
    //   · every DENIED grant administration (PlatformGrantWriter).
    // NOT persisted (the log keeps them): PlatformDispatch, PublicCompanyRead and OrgTreeRead grants - the worker and
    // the storefront open them on every cycle and every page, and a table of those would bury the events above -
    // releases, and the grant writer's lost uniqueness races (a race, not a security decision).
    // A row needs a company (CHECK CompanyID > 0): an event with none (a dispatch refused outside any context) stays
    // in the log only.
    //
    // HOW: in a scope of its own, never through the caller's DbContext - saving there would also save whatever the
    // caller had pending. A row that cannot be written is logged as an error and never breaks the caller: the refusal
    // or grant it records has already happened either way.
    public interface ISecurityAuditSink
    {
        void Write(SecurityAuditEntry entry);
    }

    public static class SecurityAuditCategories
    {
        public const string BypassGranted = "BypassGranted", BypassRefused = "BypassRefused", GrantDenied = "GrantDenied";

        public static bool PersistGrant(CompanyBypassKind kind)
            => kind is CompanyBypassKind.CrossCompanyAdministration or CompanyBypassKind.PlatformMonitoring;

        public static string? Clip(string? s, int max) => s is { } v && v.Length > max ? v[..max] : s;

        public static SecurityAuditEntry ForGrant(CompanyBypassGrant g) => new()
        {
            CompanyID = g.ScopeCompanyId ?? 0,
            OccurredAt = g.GrantedAtUtc,
            Category = BypassGranted,
            Scope = g.Kind.ToString(),
            ActorEmployeeId = g.ActorEmployeeId,
            Detail = Clip($"crossCompany={g.AllowsCrossCompany} pinnedCompany={g.PinnedCompanyId} user={g.ActorUserId} correlation={g.CorrelationId}", 1000),
            Reason = Clip(g.Reason, 400),
        };

        public static SecurityAuditEntry ForRefusal(CompanyBypassKind kind, BusinessContext? context, string reason) => new()
        {
            CompanyID = context?.CompanyId ?? 0,
            OccurredAt = DateTime.UtcNow,
            Category = BypassRefused,
            Scope = kind.ToString(),
            ActorEmployeeId = context?.EmployeeId,
            Detail = Clip($"source={context?.Source} refused: {reason}", 1000),
        };

        public static SecurityAuditEntry ForGrantDenied(int companyId, int? actorEmployeeId, string? scope, string? role,
            string adminAction, string reason, string? reasonCode) => new()
        {
            CompanyID = companyId,
            OccurredAt = DateTime.UtcNow,
            Category = GrantDenied,
            Scope = Clip(scope, 40),
            ActorEmployeeId = actorEmployeeId,
            Detail = Clip($"action={adminAction} role={role} code={reasonCode} denied: {reason}", 1000),
        };
    }

    public sealed class SecurityAuditSink : ISecurityAuditSink
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<SecurityAuditSink> _log;
        [ThreadStatic] private static bool _writing;   // a write that itself raises an audit event does not recurse

        public SecurityAuditSink(IServiceScopeFactory scopes, ILogger<SecurityAuditSink> log) { _scopes = scopes; _log = log; }

        public void Write(SecurityAuditEntry entry)
        {
            if (entry.CompanyID <= 0 || _writing) return;
            _writing = true;
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<CrossDbContext>();
                db.SecurityAuditLog.Add(entry);
                db.SaveChanges();
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "SECURITY AUDIT ROW NOT WRITTEN: {Category} {Scope} company {Company} actor {Actor} - {Detail}",
                    entry.Category, entry.Scope, entry.CompanyID, entry.ActorEmployeeId, entry.Detail);
            }
            finally { _writing = false; }
        }
    }
}
