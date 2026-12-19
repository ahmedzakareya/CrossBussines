using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Platform;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using CrossBuy.BL.Platform.Ai;

namespace CrossBuy.BL.Platform
{
    // =============================================================================================
    // Q8 — PER-MODULE ROLE ENFORCEMENT, A COMPANY SETTING THE PLATFORM ADMINISTRATOR OWNS.
    //
    // Two mechanisms decide what a module does for a company that has configured NO role for it:
    //
    //   · ModuleAccessServiceBase modules (HR, Hospital, Projects, Tasks, Calendar, Communication) are
    //     OPEN until a role is configured — the code default, written into the base class.
    //   · Accounting, CRM and Inventory ask IBootstrapAccessPolicyReader, which REFUSES without a policy
    //     row — so with an empty table they already require roles.
    //
    // This writer makes that choice a setting per company and module, with two values:
    //
    //   · Open      — "open until roles are configured". Never-Bootstrap-Open actions stay closed.
    //   · Enforced  — "roles required". Nobody acts in the module without a role.
    //
    // With no row written by this writer, each module keeps today's behaviour (its DefaultMode).
    //
    // STORAGE: BootstrapAccessPolicies, one row per action, SourceSystem = PolicyWriter. Rows are never
    // deleted: a change supersedes the active rows (IsActive = false, UpdatedBy/UpdatedAt) and writes new
    // ones carrying who, when and why. The table is the audit trail, as its own design states.
    //
    //   · Enforced writes a Disabled row for EVERY action of the module. The base class reads
    //     IPlatformRoleDirectory.EnforcedAsync (an active Disabled PolicyWriter row) and stops being
    //     bootstrap-open; the policy reader already refuses a Disabled row.
    //   · Open writes an ExplicitlyAllowed row for every action that is NOT Never-Bootstrap-Open. The policy
    //     reader honours it; the base class is open by default and ignores it. A Never action gets no row.
    //
    // AUTHORITY: platform security only (GrantAdminIdentityRoles.PlatformSecurity), in the actor's own
    // resolved company. A company administrator may not switch his own company's enforcement off.
    // =============================================================================================
    public static class ModuleRoleModes
    {
        public const string Open = "Open";
        public const string Enforced = "Enforced";
        public static readonly IReadOnlyList<string> All = new[] { Open, Enforced };
        public static bool IsKnown(string? mode) => mode != null && All.Contains(mode, StringComparer.Ordinal);
    }

    public sealed record ModuleRoleSetting(
        string Scope, string Mode, string DefaultMode, bool IsDefault, IReadOnlyList<string> Actions,
        IReadOnlyList<string> NeverOpenActions, DateTime? ChangedAt, int? ChangedBy, string? Reason);

    public sealed record ModuleRoleChange(
        string Scope, string Mode, DateTime At, int? By, string? Reason);

    public interface IModuleRoleEnforcement
    {
        /// <summary>One line per module, in the actor's company. Null when the actor is not a platform administrator.</summary>
        Task<IReadOnlyList<ModuleRoleSetting>?> ReadAsync(BusinessContext actor, CancellationToken ct = default);

        /// <summary>The latest changes this writer made in the actor's company, newest first.</summary>
        Task<IReadOnlyList<ModuleRoleChange>> HistoryAsync(BusinessContext actor, int take = 20, CancellationToken ct = default);

        /// <summary>(null, null) on success; otherwise the field the refusal belongs under and its reason.</summary>
        Task<(string? Field, AskText? Error)> SetAsync(
            BusinessContext actor, string? scope, string? mode, string? reason, CancellationToken ct = default);
    }

    public sealed class ModuleRoleEnforcement : IModuleRoleEnforcement
    {
        private readonly CrossDbContext _db;
        private readonly IEnumerable<IModuleAccessService> _modules;
        private readonly IPlatformAdminIdentity _identity;
        private readonly ILogger<ModuleRoleEnforcement> _log;

        public ModuleRoleEnforcement(CrossDbContext db, IEnumerable<IModuleAccessService> modules,
            IPlatformAdminIdentity identity, ILogger<ModuleRoleEnforcement> log)
        { _db = db; _modules = modules; _identity = identity; _log = log; }

        /// <summary>
        /// The modules this setting governs: every registered access service except POS (BranchUserRoles,
        /// no bootstrap) and the scope-less platform provider. First registration of a scope wins.
        /// </summary>
        private IReadOnlyList<IModuleAccessService> Modules() => _modules
            .Where(m => !string.IsNullOrWhiteSpace(m.Scope)
                     && m.Scope != EntityRegistry.ScopeNone
                     && m.Scope != EntityRegistry.ScopePos
                     && EntityRegistry.IsKnownScope(m.Scope))
            .GroupBy(m => m.Scope, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(m => m.Scope, StringComparer.Ordinal)
            .ToList();

        /// <summary>Today's behaviour with no row from this writer: the base class is open, the policy reader refuses.</summary>
        public static string DefaultModeOf(IModuleAccessService module) =>
            module is ModuleAccessServiceBase ? ModuleRoleModes.Open : ModuleRoleModes.Enforced;

        private async Task<bool> IsPlatformAdminAsync(BusinessContext? actor, CancellationToken ct)
        {
            if (actor is not { CompanyId: > 0, EmployeeId: > 0 } || actor.IsExternalPortal || actor.IsSystem
                || actor.Source == BusinessContextSource.Worker || string.IsNullOrWhiteSpace(actor.UserId)) return false;
            var held = await _identity.RolesAsync(actor.UserId, ct);
            return held.Any(r => GrantAdminIdentityRoles.PlatformSecurity.Contains(r, StringComparer.Ordinal));
        }

        public async Task<IReadOnlyList<ModuleRoleSetting>?> ReadAsync(BusinessContext actor, CancellationToken ct = default)
        {
            if (!await IsPlatformAdminAsync(actor, ct)) return null;
            int co = actor.CompanyId;
            var rows = await _db.BootstrapAccessPolicies.AsNoTracking()
                .Where(p => p.CompanyID == co && p.IsActive && p.SourceSystem == BootstrapPolicySources.PolicyWriter)
                .ToListAsync(ct);

            var list = new List<ModuleRoleSetting>();
            foreach (var m in Modules())
            {
                var mine = rows.Where(r => r.Scope == m.Scope).ToList();
                string def = DefaultModeOf(m);
                string mode = mine.Count == 0 ? def
                    : mine.Any(r => r.State == BootstrapPolicyStates.Disabled) ? ModuleRoleModes.Enforced : ModuleRoleModes.Open;
                var last = mine.OrderByDescending(r => r.CreatedAt).FirstOrDefault();
                list.Add(new ModuleRoleSetting(m.Scope, mode, def, mine.Count == 0, m.Actions.ToList(),
                    m.Actions.Where(a => NeverBootstrapOpen.Contains(m.Scope, a)).ToList(),
                    last?.CreatedAt, last?.CreatedBy, last?.Reason));
            }
            return list;
        }

        public async Task<IReadOnlyList<ModuleRoleChange>> HistoryAsync(BusinessContext actor, int take = 20, CancellationToken ct = default)
        {
            if (!await IsPlatformAdminAsync(actor, ct)) return Array.Empty<ModuleRoleChange>();
            int co = actor.CompanyId;
            // One change = one (scope, CreatedAt) batch of rows. MigrationBatchId groups them.
            var rows = await _db.BootstrapAccessPolicies.AsNoTracking()
                .Where(p => p.CompanyID == co && p.SourceSystem == BootstrapPolicySources.PolicyWriter)
                .OrderByDescending(p => p.ID).Take(take * 40)
                .Select(p => new { p.Scope, p.State, p.CreatedAt, p.CreatedBy, p.Reason, p.MigrationBatchId })
                .ToListAsync(ct);
            return rows.GroupBy(r => r.MigrationBatchId)
                .Select(g => g.First())
                .Select(r => new ModuleRoleChange(r.Scope,
                    r.State == BootstrapPolicyStates.Disabled ? ModuleRoleModes.Enforced : ModuleRoleModes.Open,
                    r.CreatedAt, r.CreatedBy, r.Reason))
                .Take(take).ToList();
        }

        public async Task<(string? Field, AskText? Error)> SetAsync(
            BusinessContext actor, string? scope, string? mode, string? reason, CancellationToken ct = default)
        {
            if (!await IsPlatformAdminAsync(actor, ct))
                return ("Mode", AskText.Of("هذا الإعداد لمدير أمن المنصة وحده.", "Only a platform security administrator may change this setting."));

            var module = Modules().FirstOrDefault(m => string.Equals(m.Scope, scope, StringComparison.Ordinal));
            if (module == null)
                return ("Scope", AskText.Of("اختر وحدة من القائمة.", "Choose a module from the list."));
            if (!ModuleRoleModes.IsKnown(mode))
                return ("Mode", AskText.Of("اختر «مفتوحة حتى تُهيَّأ الأدوار» أو «الأدوار إلزامية».",
                    "Choose «Open until roles are configured» or «Roles required»."));
            reason = (reason ?? "").Trim();
            if (reason.Length < 5)
                return ("Reason", AskText.Of("اكتب سبب التغيير (خمسة أحرف على الأقل)؛ يُحفظ في السجل.",
                    "Write the reason for the change (at least five characters); it is kept in the record."));
            if (reason.Length > 400)
                return ("Reason", AskText.Of("السبب أطول من 400 حرف.", "The reason is longer than 400 characters."));

            int co = actor.CompanyId;
            var current = (await ReadAsync(actor, ct))!.First(s => s.Scope == module.Scope);
            if (current.Mode == mode && !current.IsDefault)
                return ("Mode", AskText.Of("الوحدة على هذا الوضع أصلًا.", "The module is already in this mode."));

            await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
            var now = DateTime.UtcNow;

            // Supersede EVERY active row of this module and company, whoever wrote it: the filtered unique
            // index allows one active row per action, and the new decision must be the one that is read.
            var active = await _db.BootstrapAccessPolicies
                .Where(p => p.CompanyID == co && p.Scope == module.Scope && p.IsActive)
                .ToListAsync(ct);
            foreach (var r in active)
            {
                r.IsActive = false;
                r.UpdatedAt = now;
                r.UpdatedBy = actor.EmployeeId;
            }
            await _db.SaveChangesAsync(ct);   // before the inserts: the unique index is on active rows

            var batch = Guid.NewGuid();
            foreach (var action in module.Actions)
            {
                bool never = NeverBootstrapOpen.Contains(module.Scope, action);
                if (mode == ModuleRoleModes.Open && never) continue;
                var row = new BootstrapAccessPolicy
                {
                    CompanyID = co,
                    Scope = module.Scope,
                    ActionCode = action,
                    State = mode == ModuleRoleModes.Enforced ? BootstrapPolicyStates.Disabled : BootstrapPolicyStates.ExplicitlyAllowed,
                    Reason = reason,
                    EnabledAt = now,
                    EnabledBy = actor.EmployeeId,
                    CreatedAt = now,
                    CreatedBy = actor.EmployeeId,
                    SourceSystem = BootstrapPolicySources.PolicyWriter,
                    MigrationBatchId = batch,
                    IsActive = true,
                };
                var errors = row.Validate();
                if (errors.Count > 0)
                    throw new InvalidOperationException($"Policy row for {module.Scope}.{action} is invalid: {string.Join(" ", errors)}");
                _db.BootstrapAccessPolicies.Add(row);
            }
            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync();

            _log.LogWarning(
                "MODULE ROLE ENFORCEMENT: company {Company} module {Scope} set to {Mode} by employee {Actor} " +
                "(was {Was}; {Superseded} rows superseded; batch {Batch}). Reason: {Reason}",
                co, module.Scope, mode, actor.EmployeeId, current.Mode, active.Count, batch, reason);
            return (null, null);
        }
    }
}
