using CrossBuy.BL;
using CrossBuy.Controllers;
using CrossBuy.Models.Context.Accounting;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests;

// ==========================================================================================
// GAPS §12 PHASE 0.7 (2026-12-17): RETENTION RELEASE CANNOT OVER-RELEASE, AND A BAD AMOUNT IS REFUSED.
//   - The release reads the balance and posts inside ONE transaction, after locking the project row, so two
//     releases at the same moment cannot both pass the check (SQL Server; pinned at the source below,
//     because the in-memory SQLite host has a single writer and cannot race).
//   - An amount that does not parse is refused instead of being bound to 0.
//   - The three money actions record the signed-in employee on the entry (it was null).
// ==========================================================================================
public sealed class ConstructionPhase0RetentionReleaseTests
{
    private const int Cash = 901, Retention = 902;

    [Theory]
    [InlineData("1500.25", 1500.25)]
    [InlineData(" 12 ", 12)]
    [InlineData("-5", -5)]   // parsed; the service refuses anything not above zero
    public void A_dot_decimal_amount_parses(string text, double expected)
        => Assert.Equal((decimal)expected, ProjectController.ParseAmount(text));

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("1,5")]      // not fifteen
    [InlineData("1٫5")]      // the Arabic decimal separator is not what the number input posts
    public void Anything_else_is_refused_rather_than_read_as_zero(string? text)
        => Assert.Null(ProjectController.ParseAmount(text));

    [Fact]
    public async Task A_release_cannot_take_more_than_the_retention_held()
    {
        using var f = new ConstructionTestFixture();
        var project = await f.SeedProjectAsync();
        f.Db.Accounts.AddRange(
            new Account { ID = Cash, CompanyID = 1, Code = "110101", Name = "cash", IsPostable = true, IsActive = true },
            new Account { ID = Retention, CompanyID = 1, Code = ContractService.RetentionAccountCode, Name = "ret", IsPostable = true, IsActive = true });
        // 100 held: the debit a posted certificate leaves on the retention account.
        var held = new JournalEntry { CompanyID = 1, EntryDate = DateTime.Today, Status = "Posted", SourceType = "Seed" };
        held.Lines.Add(new JournalEntryLine { AccountId = Retention, Debit = 100m, ProjectId = project.ID });
        f.Db.JournalEntries.Add(held);
        await f.Db.SaveChangesAsync();
        var svc = new ContractService(f.Db, new WritingJournal(f.Db));

        var first = await svc.ReleaseRetentionAsync(1, project.ID, 60m, Cash, DateTime.Today, 7);
        var second = await svc.ReleaseRetentionAsync(1, project.ID, 60m, Cash, DateTime.Today, 7);

        Assert.True(first.ok, first.error);
        Assert.False(second.ok);
        await using var fresh = f.NewContext();
        Assert.Single(await fresh.JournalEntries.AsNoTracking().Where(e => e.SourceType == "RetentionRelease").ToListAsync());
        Assert.Equal(40m, (await new ContractService(fresh, new WritingJournal(fresh)).GetSummaryAsync(1, project.ID)).RetentionBalance);
    }

    [Theory]
    [InlineData("ReceiveAdvance")]
    [InlineData("ReleaseRetention")]
    [InlineData("ReleaseSubRetention")]
    public void Each_money_action_refuses_a_bad_amount_and_records_the_signed_in_employee(string action)
    {
        var body = Body(Path.Combine("CrossBuy", "Controllers", "ProjectController.cs"), $"public async Task<IActionResult> {action}(");
        Assert.Contains("ParseAmount(amount) is not decimal amt", body);
        Assert.Contains("ContractService.InvalidAmountRefused", body);
        Assert.DoesNotContain("decimal.TryParse", body);
        Assert.Contains("gate.ActorEmployeeId);", body);
    }

    [Theory]
    [InlineData("ReleaseRetentionAsync", "GetSummaryAsync(companyId, projectId)")]
    [InlineData("ReleaseSubRetentionAsync", "SubRetentionBalanceAsync(companyId, projectId)")]
    public void Each_release_locks_the_project_before_reading_the_balance_and_commits_with_the_entry(string method, string balanceRead)
    {
        var body = Body(Path.Combine("CrossBuy", "BL", "ContractService.cs"), $"public async Task<(bool ok, string? error, int? entryId)> {method}(");
        int tx = body.IndexOf("ScopedTx.BeginOrJoinAsync", StringComparison.Ordinal);
        int lockAt = body.IndexOf("await LockProjectAsync(companyId, projectId);", StringComparison.Ordinal);
        int read = body.IndexOf(balanceRead, StringComparison.Ordinal);
        Assert.True(tx > 0 && lockAt > tx && read > lockAt, $"{method}: transaction, then lock, then balance read");
        Assert.Contains("if (ok) await tx.CommitAsync();", body);
    }

    private static string Body(string relative, string signature)
    {
        var source = File.ReadAllText(Path.Combine(Root(), relative)).Replace("\r\n", "\n");
        int start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature + " not found");
        int next = source.IndexOf("\n\t\tpublic ", start + signature.Length, StringComparison.Ordinal);
        return next < 0 ? source[start..] : source[start..next];
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy", "CrossBuy.csproj"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private sealed class WritingJournal : IJournalEntryService
    {
        private readonly CrossBuy.Models.Context.CrossDbContext _db;
        public WritingJournal(CrossBuy.Models.Context.CrossDbContext db) { _db = db; }
        public async Task<(bool ok, string? error, JournalEntry? entry)> CreateAndPostAsync(JournalEntryInput input, int? userId)
        {
            await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
            var entry = new JournalEntry { CompanyID = input.CompanyID, EntryDate = input.EntryDate, CurrencyId = input.CurrencyId,
                SourceType = input.SourceType, SourceId = input.SourceId, Status = "Posted", PostedBy = userId };
            foreach (var l in input.Lines)
                entry.Lines.Add(new JournalEntryLine { AccountId = l.AccountId, Debit = l.Debit, Credit = l.Credit, ProjectId = l.ProjectId });
            _db.JournalEntries.Add(entry);
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            return (true, null, entry);
        }
        private static Exception No([System.Runtime.CompilerServices.CallerMemberName] string m = "")
            => new NotImplementedException($"Not expected: IJournalEntryService.{m}.");
        public Task<(bool ok, string? error, JournalEntry? entry)> CreateDraftAsync(JournalEntryInput input, int? userId) => throw No();
        public Task<(bool ok, string? error)> PostAsync(int entryId, int? userId) => throw No();
        public Task<(bool ok, string? error, JournalEntry? entry)> CreateAndPostNoTxAsync(JournalEntryInput input, int? userId) => throw No();
        public Task<(bool ok, string? error, int? reversalId)> ReverseAsync(int entryId, int? userId, string? reason) => throw No();
        public Task<(bool ok, string? error)> UpdateDraftAsync(int entryId, int companyId, JournalEntryInput input, int? userId) => throw No();
        public Task<(bool ok, string? error)> DeleteDraftAsync(int entryId, int companyId, int? userId) => throw No();
    }
}
