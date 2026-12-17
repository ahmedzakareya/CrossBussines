using CrossBuy.BL;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests;

// ==========================================================================================
// GAPS §12 PHASE 0.6 (2026-12-17): EQUIPMENT AND LABOUR POSTS ARE ONE TRANSACTION.
// Both used to let JournalEntryService commit the entry on its own and save the "posted" mark after it:
// a failure in between left an entry beside a document still open to post, so the next click posted again.
// Now each claims its document inside a transaction that JournalEntryService joins; nothing commits
// unless both the claim and the entry succeed.
// Labour also stops being post-once: it posts only what the ledger does not yet carry, so hours logged
// after an earlier post are costed, and the entry is dated the last day worked.
// Every outcome is read back from a FRESH context.
// ==========================================================================================
public sealed class ConstructionPhase0AtomicPostTests
{
    private const int CostAcc = 801, SalaryAcc = 802, DepExpenseAcc = 803;

    // A journal that really writes, inside the caller's transaction, and can fail AFTER writing - the case
    // in which an entry used to survive beside an unposted document.
    private sealed class WritingJournal : IJournalEntryService
    {
        private readonly CrossBuy.Models.Context.CrossDbContext _db;
        public bool FailAfterWriting { get; set; }
        public WritingJournal(CrossBuy.Models.Context.CrossDbContext db) { _db = db; }

        public async Task<(bool ok, string? error, JournalEntry? entry)> CreateAndPostAsync(JournalEntryInput input, int? userId)
        {
            await using var tx = await ScopedTx.BeginOrJoinAsync(_db);
            var entry = new JournalEntry
            {
                CompanyID = input.CompanyID, EntryDate = input.EntryDate, JournalType = input.JournalType,
                CurrencyId = input.CurrencyId, SourceType = input.SourceType, SourceId = input.SourceId, Status = "Posted",
            };
            foreach (var l in input.Lines)
                entry.Lines.Add(new JournalEntryLine { AccountId = l.AccountId, Debit = l.Debit, Credit = l.Credit, ProjectId = l.ProjectId });
            _db.JournalEntries.Add(entry);
            await _db.SaveChangesAsync();
            if (FailAfterWriting) return (false, "posting failed", null);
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

    private sealed class TenPerHour : IEmployeeCostService
    {
        public Task<decimal> HourlyCostAsync(int companyId, int employeeId) => Task.FromResult(10m);
    }

    private static async Task<int> SeedAccountsAndProjectAsync(ConstructionTestFixture f)
    {
        var project = await f.SeedProjectAsync();
        project.CostCenterId = 77;
        f.Db.Accounts.AddRange(
            new Account { ID = CostAcc, CompanyID = 1, Code = ProjectLaborService.ProjectCostAccountCode, Name = "cost", IsPostable = true, IsActive = true },
            new Account { ID = SalaryAcc, CompanyID = 1, Code = ProjectLaborService.SalaryAccountCode, Name = "sal", IsPostable = true, IsActive = true },
            new Account { ID = DepExpenseAcc, CompanyID = 1, Code = "530101", Name = "dep", IsPostable = true, IsActive = true });
        await f.Db.SaveChangesAsync();
        return project.ID;
    }

    private static async Task<int> SeedTaskAsync(ConstructionTestFixture f, int projectId, decimal hours, int daysAgo)
    {
        var task = new TaskItem { CompanyId = 1, Title = "Pour slab", EntityType = "Project", EntityId = projectId, CreatedAt = DateTime.UtcNow };
        f.Db.TaskItems.Add(task);
        await f.Db.SaveChangesAsync();
        await LogAsync(f, task.ID, hours, daysAgo);
        return task.ID;
    }

    private static async Task LogAsync(ConstructionTestFixture f, int taskId, decimal hours, int daysAgo)
    {
        f.Db.TimesheetEntries.Add(new TimesheetEntry { CompanyId = 1, TaskId = taskId, EmployeeId = 5, WorkDate = DateTime.Today.AddDays(-daysAgo), Hours = hours });
        await f.Db.SaveChangesAsync();
    }

    private static async Task<List<JournalEntry>> EntriesAsync(ConstructionTestFixture f, string sourceType)
    {
        await using var fresh = f.NewContext();
        return await fresh.JournalEntries.AsNoTracking().Include(e => e.Lines).Where(e => e.SourceType == sourceType).OrderBy(e => e.ID).ToListAsync();
    }

    // ---------------- labour ----------------

    [Fact]
    public async Task A_labour_post_whose_entry_fails_leaves_neither_the_entry_nor_the_claim()
    {
        using var f = new ConstructionTestFixture();
        var projectId = await SeedAccountsAndProjectAsync(f);
        var taskId = await SeedTaskAsync(f, projectId, 10m, 3);
        var je = new WritingJournal(f.Db) { FailAfterWriting = true };

        var (ok, _) = await new ProjectLaborService(f.Db, new TenPerHour(), je).PostTaskLaborAsync(1, taskId, 7);

        Assert.False(ok);
        Assert.Empty(await EntriesAsync(f, "ProjectLabor"));
        await using var fresh = f.NewContext();
        Assert.Null((await fresh.TaskItems.AsNoTracking().SingleAsync(t => t.ID == taskId)).LaborPostedAt);
    }

    [Fact]
    public async Task Hours_logged_after_a_post_are_posted_as_the_remainder_and_nothing_twice()
    {
        using var f = new ConstructionTestFixture();
        var projectId = await SeedAccountsAndProjectAsync(f);
        var taskId = await SeedTaskAsync(f, projectId, 10m, 3);
        var svc = new ProjectLaborService(f.Db, new TenPerHour(), new WritingJournal(f.Db));

        var first = await svc.PostTaskLaborAsync(1, taskId, 7);
        Assert.True(first.ok, first.error);
        await LogAsync(f, taskId, 5m, 1);
        var second = await svc.PostTaskLaborAsync(1, taskId, 7);
        Assert.True(second.ok, second.error);
        var third = await svc.PostTaskLaborAsync(1, taskId, 7);
        Assert.False(third.ok);

        var entries = await EntriesAsync(f, "ProjectLabor");
        Assert.Equal(new[] { 100m, 50m }, entries.Select(e => e.Lines.Where(l => l.AccountId == CostAcc).Sum(l => l.Debit)));
        var row = (await svc.GetProjectLaborAsync(1, projectId)).Single();
        Assert.Equal(150m, row.PostedCost);
        Assert.Equal(0m, row.Unposted);
        Assert.True(row.Posted);
    }

    [Fact]
    public async Task Labour_is_dated_the_last_day_worked_not_the_day_it_is_posted()
    {
        using var f = new ConstructionTestFixture();
        var projectId = await SeedAccountsAndProjectAsync(f);
        var taskId = await SeedTaskAsync(f, projectId, 10m, 6);
        await LogAsync(f, taskId, 2m, 4);

        Assert.True((await new ProjectLaborService(f.Db, new TenPerHour(), new WritingJournal(f.Db)).PostTaskLaborAsync(1, taskId, 7)).ok);

        Assert.Equal(DateTime.Today.AddDays(-4), (await EntriesAsync(f, "ProjectLabor")).Single().EntryDate);
    }

    // ---------------- equipment ----------------

    private static async Task<int> SeedAllocationAsync(ConstructionTestFixture f, int projectId)
    {
        f.Db.FixedAssets.Add(new FixedAsset { ID = 31, CompanyID = 1, Name = "Crane", DepExpenseAccountId = DepExpenseAcc, CostCenterId = 77 });
        var alloc = new EquipmentDepreciationAllocation { CompanyID = 1, ProjectId = projectId, AllocationNo = 1, FixedAssetId = 31, PeriodDate = DateTime.Today, Amount = 300m, Status = "Draft" };
        f.Db.EquipmentDepreciationAllocations.Add(alloc);
        await f.Db.SaveChangesAsync();
        return alloc.ID;
    }

    [Fact]
    public async Task An_equipment_post_whose_entry_fails_leaves_the_allocation_in_draft_and_no_entry()
    {
        using var f = new ConstructionTestFixture();
        var projectId = await SeedAccountsAndProjectAsync(f);
        var id = await SeedAllocationAsync(f, projectId);

        var (ok, _) = await new EquipmentDepreciationService(f.Db, new WritingJournal(f.Db) { FailAfterWriting = true }, null!).PostAsync(1, id, 7);

        Assert.False(ok);
        Assert.Empty(await EntriesAsync(f, "EquipmentDepAllocation"));
        await using var fresh = f.NewContext();
        Assert.Equal("Draft", (await fresh.EquipmentDepreciationAllocations.AsNoTracking().SingleAsync(x => x.ID == id)).Status);
    }

    [Fact]
    public async Task An_equipment_allocation_posts_once_with_its_entry()
    {
        using var f = new ConstructionTestFixture();
        var projectId = await SeedAccountsAndProjectAsync(f);
        var id = await SeedAllocationAsync(f, projectId);
        var svc = new EquipmentDepreciationService(f.Db, new WritingJournal(f.Db), null!);

        Assert.True((await svc.PostAsync(1, id, 7)).ok);
        Assert.False((await svc.PostAsync(1, id, 7)).ok);

        var entry = Assert.Single(await EntriesAsync(f, "EquipmentDepAllocation"));
        await using var fresh = f.NewContext();
        var after = await fresh.EquipmentDepreciationAllocations.AsNoTracking().SingleAsync(x => x.ID == id);
        Assert.Equal("Posted", after.Status);
        Assert.Equal(entry.ID, after.JournalEntryId);
    }
}
