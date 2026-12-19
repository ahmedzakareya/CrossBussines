using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Platform;
using CrossBuy.Models.Platform;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// Q8 — per-module role enforcement as a company setting (owner 2026-12-18: a policy choice becomes a setting; this one
// belongs to platform security alone and every change is kept). Runs on the developer's own local CrossBuyDB2 over ONE
// connection inside an outer transaction that is ALWAYS rolled back. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other
// machine or database. The REAL writer, the REAL PlatformRoleDirectory and the REAL BootstrapAccessPolicyReader run.
[Collection(LocalDb2Collection.Name)]
public sealed class ModuleRoleEnforcementLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    private sealed class Identity : IPlatformAdminIdentity
    {
        private readonly string[] _roles;
        public Identity(params string[] roles) => _roles = roles;
        public Task<IReadOnlyList<string>> RolesAsync(string userId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(_roles);
    }

    // A base-class module (open by default) and a policy-reader module (refused by default), with their real vocabularies.
    private sealed class BaseModule : ModuleAccessServiceBase
    {
        public BaseModule(IPlatformRoleDirectory roles) : base(roles, NullLogger.Instance) { }
        public override string Scope => EntityRegistry.ScopeHr;
        public override IReadOnlyCollection<string> Actions => CrossBuy.BL.HrActions.All;
        public bool? LastBootstrapOpen;
        protected override Task<bool> EvaluateAsync(BusinessContext context, string action, PermissionTarget? target,
            IReadOnlyList<RoleGrant> grants, bool bootstrapOpen, CancellationToken cancellationToken)
        { LastBootstrapOpen = bootstrapOpen; return Task.FromResult(bootstrapOpen); }
    }

    private sealed class ReaderModule : IModuleAccessService
    {
        public string Scope => EntityRegistry.ScopeAccounting;
        public IReadOnlyCollection<string> Actions { get; } = new[] { "read", "post", "pay", "manage" };
        public Task<bool> CanAsync(BusinessContext context, string action, PermissionTarget? target = null, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<IReadOnlyList<string>> RolesAsync(BusinessContext context, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    private static async Task<SqlConnection> OpenCheckedAsync(string cs)
    {
        var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);
        return conn;
    }

    private static async Task<BusinessContext> ActorAsync(SqlConnection conn, SqlTransaction tx) => new()
    {
        CompanyId = Company,
        EmployeeId = (int)(await LocalDb2.Scalar(conn, tx, $"SELECT TOP 1 ID FROM dbo.Employee WHERE EmpCompanyID = {Company} AND IsActive = 1 ORDER BY ID"))!,
        UserId = "q8-test-user",
        Source = BusinessContextSource.Http,
    };

    private static (ModuleRoleEnforcement writer, PlatformRoleDirectory directory, BaseModule hr) Build(
        CrossBuy.Models.Context.CrossDbContext db, IPlatformAdminIdentity identity)
    {
        var directory = new PlatformRoleDirectory(db, NullLogger<PlatformRoleDirectory>.Instance);
        var hr = new BaseModule(directory);
        var writer = new ModuleRoleEnforcement(db, new IModuleAccessService[] { hr, new ReaderModule() }, identity,
            NullLogger<ModuleRoleEnforcement>.Instance);
        return (writer, directory, hr);
    }

    [SkippableFact]
    public async Task On_local_DB2_only_platform_security_may_change_the_mode_and_a_reason_is_required()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = await OpenCheckedAsync(cs!);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, tx, Company);
            var actor = await ActorAsync(conn, tx);

            // A company administrator is NOT platform security: he may not switch his own company's enforcement.
            var (companyAdmin, _, _) = Build(db, new Identity("Admin", "Administrator"));
            Assert.Null(await companyAdmin.ReadAsync(actor));
            var (field, error) = await companyAdmin.SetAsync(actor, EntityRegistry.ScopeHr, ModuleRoleModes.Enforced, "tightening HR before go-live");
            Assert.Equal("Mode", field);
            Assert.NotNull(error);

            var (writer, _, _) = Build(db, new Identity("SuperAdmin"));
            Assert.Equal("Reason", (await writer.SetAsync(actor, EntityRegistry.ScopeHr, ModuleRoleModes.Enforced, "  ")).Field);
            Assert.Equal("Scope", (await writer.SetAsync(actor, EntityRegistry.ScopePos, ModuleRoleModes.Enforced, "POS is never governed here")).Field);
            Assert.Equal("Mode", (await writer.SetAsync(actor, EntityRegistry.ScopeHr, "Sometimes", "not a mode at all")).Field);

            var n = (int)(await LocalDb2.Scalar(conn, tx, $"SELECT COUNT(*) FROM dbo.BootstrapAccessPolicies WHERE CompanyID = {Company} AND SourceSystem = N'PolicyWriter'"))!;
            Assert.Equal(0, n);
        }
        finally { await tx.RollbackAsync(); }
    }

    // HR is a base-class module: open until roles are configured by default. "Roles required" closes it for a company with
    // no HR grant; switching back reopens it; every change stays in the table with its author and reason.
    [SkippableFact]
    public async Task On_local_DB2_roles_required_closes_a_base_module_and_open_reopens_it_with_the_history_kept()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = await OpenCheckedAsync(cs!);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
        try
        {
            // inside the outer transaction: no HR grant in this company, so the module's bootstrap path is the one decided
            await LocalDb2.Scalar(conn, tx, $"UPDATE dbo.PlatformRoleAssignments SET IsActive = 0 WHERE CompanyID = {Company} AND Scope = N'Hr'");
            await LocalDb2.Scalar(conn, tx, $"DELETE dbo.BootstrapAccessPolicies WHERE CompanyID = {Company} AND Scope IN (N'Hr', N'Accounting')");
            await using var db = LocalDb2.Ctx(conn, tx, Company);
            var actor = await ActorAsync(conn, tx);
            var (writer, directory, hr) = Build(db, new Identity("PlatformOps"));

            var before = (await writer.ReadAsync(actor))!.Single(s => s.Scope == EntityRegistry.ScopeHr);
            Assert.Equal(ModuleRoleModes.Open, before.Mode);
            Assert.True(before.IsDefault);
            Assert.True(await hr.CanAsync(actor, "read"));
            Assert.True(hr.LastBootstrapOpen);

            Assert.Equal((null, null), await writer.SetAsync(actor, EntityRegistry.ScopeHr, ModuleRoleModes.Enforced, "HR goes live with roles"));
            Assert.True(await directory.EnforcedAsync(Company, EntityRegistry.ScopeHr));
            Assert.False(await hr.CanAsync(actor, "read"));
            Assert.False(hr.LastBootstrapOpen);
            var after = (await writer.ReadAsync(actor))!.Single(s => s.Scope == EntityRegistry.ScopeHr);
            Assert.Equal(ModuleRoleModes.Enforced, after.Mode);
            Assert.Equal(actor.EmployeeId, after.ChangedBy);
            Assert.Equal("HR goes live with roles", after.Reason);
            Assert.Equal(CrossBuy.BL.HrActions.All.Count,
                (int)(await LocalDb2.Scalar(conn, tx, $"SELECT COUNT(*) FROM dbo.BootstrapAccessPolicies WHERE CompanyID = {Company} AND Scope = N'Hr' AND IsActive = 1 AND State = N'Disabled'"))!);
            Assert.Equal("Mode", (await writer.SetAsync(actor, EntityRegistry.ScopeHr, ModuleRoleModes.Enforced, "the same mode again")).Field);

            Assert.Equal((null, null), await writer.SetAsync(actor, EntityRegistry.ScopeHr, ModuleRoleModes.Open, "back to open for the pilot"));
            Assert.False(await directory.EnforcedAsync(Company, EntityRegistry.ScopeHr));
            Assert.True(await hr.CanAsync(actor, "read"));

            // nothing deleted: the enforced rows are superseded history, and the history lists both changes, newest first
            Assert.Equal(CrossBuy.BL.HrActions.All.Count,
                (int)(await LocalDb2.Scalar(conn, tx, $"SELECT COUNT(*) FROM dbo.BootstrapAccessPolicies WHERE CompanyID = {Company} AND Scope = N'Hr' AND IsActive = 0 AND State = N'Disabled' AND UpdatedBy = {actor.EmployeeId}"))!);
            var history = await writer.HistoryAsync(actor);
            Assert.Equal(new[] { ModuleRoleModes.Open, ModuleRoleModes.Enforced }, history.Take(2).Select(h => h.Mode).ToArray());
            Assert.Equal("back to open for the pilot", history[0].Reason);
        }
        finally { await tx.RollbackAsync(); }
    }

    // Accounting asks the policy reader: refused by default. "Open" lets its ordinary actions through the reader, but a
    // Never-Bootstrap-Open action (post, pay, manage) gets no row and stays refused.
    [SkippableFact]
    public async Task On_local_DB2_open_lets_a_policy_module_read_but_never_opens_a_protected_action()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = await OpenCheckedAsync(cs!);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
        try
        {
            await LocalDb2.Scalar(conn, tx, $"DELETE dbo.BootstrapAccessPolicies WHERE CompanyID = {Company} AND Scope = N'Accounting'");
            await using var db = LocalDb2.Ctx(conn, tx, Company);
            var actor = await ActorAsync(conn, tx);
            var (writer, _, _) = Build(db, new Identity("SuperAdmin"));
            var reader = new BootstrapAccessPolicyReader(db, NullLogger<BootstrapAccessPolicyReader>.Instance);

            var before = (await writer.ReadAsync(actor))!.Single(s => s.Scope == EntityRegistry.ScopeAccounting);
            Assert.Equal(ModuleRoleModes.Enforced, before.Mode);
            Assert.True(before.IsDefault);
            Assert.False((await reader.ResolveDecisionAsync(actor, "Accounting", "read")).IsAllowed);

            Assert.Equal((null, null), await writer.SetAsync(actor, EntityRegistry.ScopeAccounting, ModuleRoleModes.Open, "pilot company without roles yet"));
            Assert.True((await reader.ResolveDecisionAsync(actor, "Accounting", "read")).IsAllowed);
            foreach (var never in new[] { "post", "pay", "manage" })
                Assert.False((await reader.ResolveDecisionAsync(actor, "Accounting", never)).IsAllowed);
            Assert.Equal(0, (int)(await LocalDb2.Scalar(conn, tx, $"SELECT COUNT(*) FROM dbo.BootstrapAccessPolicies WHERE CompanyID = {Company} AND Scope = N'Accounting' AND ActionCode IN (N'post', N'pay', N'manage') AND IsActive = 1"))!);

            Assert.Equal((null, null), await writer.SetAsync(actor, EntityRegistry.ScopeAccounting, ModuleRoleModes.Enforced, "roles assigned, close it"));
            Assert.False((await reader.ResolveDecisionAsync(actor, "Accounting", "read")).IsAllowed);
        }
        finally { await tx.RollbackAsync(); }
    }
}
