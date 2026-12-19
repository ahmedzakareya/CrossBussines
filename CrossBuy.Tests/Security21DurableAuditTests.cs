using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Platform;
using CrossBuy.Models.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests;

// GAPS §21 0.11 — refused bypasses, person-opened bypass grants and denied grant administration leave a durable
// SecurityAuditLog row; the per-request and per-cycle grants stay in the log. No database, no host.
public class Security21DurableAuditTests
{
    private sealed class Recording : ISecurityAuditSink
    {
        public readonly List<SecurityAuditEntry> Rows = new();
        public void Write(SecurityAuditEntry entry) => Rows.Add(entry);
    }

    private static CompanyBypassGrant Grant(CompanyBypassKind kind) => new()
    {
        Kind = kind, Reason = "organisation tree node of company 3", ActorEmployeeId = 5, ActorUserId = "u-5",
        ScopeCompanyId = 1, PinnedCompanyId = 3, CorrelationId = Guid.NewGuid(), GrantedAtUtc = new DateTime(2026, 12, 19, 8, 0, 0, DateTimeKind.Utc),
    };

    [Theory]
    [InlineData(CompanyBypassKind.CrossCompanyAdministration, true)]
    [InlineData(CompanyBypassKind.PlatformMonitoring, true)]
    [InlineData(CompanyBypassKind.PlatformDispatch, false)]
    [InlineData(CompanyBypassKind.PublicCompanyRead, false)]
    [InlineData(CompanyBypassKind.OrgTreeRead, false)]
    public void Only_the_grants_a_person_opens_become_rows(CompanyBypassKind kind, bool durable)
    {
        var sink = new Recording();
        new LoggingCompanyBypassAudit(NullLogger<LoggingCompanyBypassAudit>.Instance, sink).Granted(Grant(kind));
        Assert.Equal(durable ? 1 : 0, sink.Rows.Count);
    }

    [Fact]
    public void A_grant_row_names_the_company_the_actor_the_kind_and_the_reason()
    {
        var row = SecurityAuditCategories.ForGrant(Grant(CompanyBypassKind.CrossCompanyAdministration));
        Assert.Equal(1, row.CompanyID);
        Assert.Equal(SecurityAuditCategories.BypassGranted, row.Category);
        Assert.Equal("CrossCompanyAdministration", row.Scope);
        Assert.Equal(5, row.ActorEmployeeId);
        Assert.Contains("pinnedCompany=3", row.Detail);
        Assert.Equal("organisation tree node of company 3", row.Reason);
    }

    [Fact]
    public void Every_refusal_becomes_a_row_and_long_text_is_cut_to_the_column()
    {
        var sink = new Recording();
        var audit = new LoggingCompanyBypassAudit(NullLogger<LoggingCompanyBypassAudit>.Instance, sink);
        var ctx = new BusinessContext { CompanyId = 4, EmployeeId = 9 };
        foreach (var kind in Enum.GetValues<CompanyBypassKind>()) audit.Refused(kind, ctx, new string('r', 3000));
        Assert.Equal(Enum.GetValues<CompanyBypassKind>().Length, sink.Rows.Count);
        Assert.All(sink.Rows, r =>
        {
            Assert.Equal(4, r.CompanyID);
            Assert.Equal(SecurityAuditCategories.BypassRefused, r.Category);
            Assert.Equal(9, r.ActorEmployeeId);
            Assert.True(r.Detail!.Length <= 1000);
            Assert.True(r.Scope!.Length <= 40);
        });
    }

    [Fact]
    public void A_refusal_outside_any_company_is_left_to_the_log()
    {
        // the sink drops a row with no company: the table's CHECK (CompanyID > 0) would refuse it anyway
        var row = SecurityAuditCategories.ForRefusal(CompanyBypassKind.PlatformDispatch, null, "no context");
        Assert.Equal(0, row.CompanyID);
        var sink = new SecurityAuditSink(null!, NullLogger<SecurityAuditSink>.Instance);
        sink.Write(row);   // returns before it needs a scope: no exception from the null factory
    }

    [Fact]
    public void A_denied_grant_administration_becomes_a_row()
    {
        var row = SecurityAuditCategories.ForGrantDenied(2, 7, "Accounting", "ChiefAccountant", "create", "the actor holds no manage right", "NoAuthority");
        Assert.Equal(2, row.CompanyID);
        Assert.Equal(SecurityAuditCategories.GrantDenied, row.Category);
        Assert.Contains("action=create", row.Detail);
        Assert.Contains("code=NoAuthority", row.Detail);

        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "CrossBuy", "CrossBuy.csproj"))) root = root.Parent;
        var writer = File.ReadAllText(Path.Combine(root!.FullName, "CrossBuy", "BL", "Platform", "PlatformGrantWriter.cs"));
        var deny = writer[writer.IndexOf("private Task<PlatformGrantResult> DenyAsync(", StringComparison.Ordinal)..];
        Assert.Contains("_durable?.Write(SecurityAuditCategories.ForGrantDenied(", deny[..deny.IndexOf("return Task.FromResult", StringComparison.Ordinal)]);
        var program = File.ReadAllText(Path.Combine(root.FullName, "CrossBuy", "Program.cs"));
        Assert.Contains("AddSingleton<CrossBuy.BL.Platform.ISecurityAuditSink, CrossBuy.BL.Platform.SecurityAuditSink>()", program);
        Assert.Contains("sp.GetRequiredService<CrossBuy.BL.Platform.ISecurityAuditSink>()", program);
    }
}
