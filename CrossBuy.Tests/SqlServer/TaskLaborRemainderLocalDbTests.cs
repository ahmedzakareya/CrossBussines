using CrossBuy.BL;
using CrossBuy.Models.Context.Inventory;
using CrossBuy.Models.Context.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static CrossBuy.Tests.SqlServer.AccountingItem17bDocumentBranchLocalDbTests;

namespace CrossBuy.Tests.SqlServer;

// Gap 14 0.6 on the developer's own local CrossBuyDB2, inside a transaction that is always rolled back (gated by
// CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database; leaves nothing behind; needs tasks_tm4_labor_posts.sql).
// A work-order task posts its labour by REMAINDER: hours logged after a post go out on the next post; nothing new is refused;
// when hours go down, the employee's lines are taken back (through the labour writer's removal, a counter-entry) and the
// record is marked removed, not deleted; a task posted under the old once-only rule, a work order that is not running and a
// post that loses the race are refused before anything is written. The labour writer itself (StockService) is not under
// test: a stand-in writes and removes the labour rows, as the real one does, on the test's transaction.
[Collection(LocalDb2Collection.Name)]
public sealed class TaskLaborRemainderLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    [SkippableFact]
    public async Task On_local_DB2_a_task_posts_its_labour_by_remainder_and_takes_back_what_went_down()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);
        Skip.If(await LocalDb2.Scalar(conn, null, "SELECT OBJECT_ID('dbo.TaskLaborPosts')") is null or DBNull, "tasks_tm4_labor_posts.sql is not applied");
        var wo = await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.ManufWorkOrders WHERE CompanyID = {Company} ORDER BY ID DESC");
        Skip.If(wo is null or DBNull, "company 1 has no work order");
        var people = new List<int>();
        await using (var cmd = new SqlCommand($"SELECT DISTINCT TOP 2 AssigneeEmployeeId FROM dbo.TaskItems WHERE CompanyId = {Company} ORDER BY AssigneeEmployeeId", conn))
        await using (var r = await cmd.ExecuteReaderAsync()) while (await r.ReadAsync()) people.Add(r.GetInt32(0));
        Skip.If(people.Count < 2, "company 1 needs two task assignees");
        int a = people[0], b = people[1], woId = (int)wo!;

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, outer, Company);
            async Task<object?> Q(string sql) => await LocalDb2.Scalar(conn, outer, sql);
            async Task Exec(string sql) { await using var c = new SqlCommand(sql, conn, outer); await c.ExecuteNonQueryAsync(); }
            await Exec($"UPDATE dbo.ManufWorkOrders SET Status = N'Released' WHERE ID = {woId}");

            // the labour writer's stand-in: one labour row per call at 50 an hour; removal deletes the row, as the writer does
            // after its counter-entry
            Func<object?[]?, object?> add = args =>
            {
                var row = new ManufWorkOrderLabor { CompanyID = (int)args![0]!, WorkOrderId = (int)args[1]!, SourceType = "Employee", EmployeeId = (int?)args[3], Hours = (decimal)args[5]!, RatePerHour = 50m, Amount = (decimal)args[5]! * 50m, CreatedAt = DateTime.UtcNow };
                db.ManufWorkOrderLabor.Add(row); db.SaveChanges();
                return Task.FromResult<(bool ok, string? error, int laborId)>((true, null, row.ID));
            };
            Func<object?[]?, object?> remove = args =>
            {
                var row = db.ManufWorkOrderLabor.First(l => l.ID == (int)args![1]!);
                db.ManufWorkOrderLabor.Remove(row); db.SaveChanges();
                return Task.FromResult<(bool ok, string? error)>((true, null));
            };
            Func<Task>? beforeClaim = null;   // runs inside the rate check, i.e. after the reads and before the claim
            var rates = Defaults<IEmployeeCostService>.Create(("HourlyCostAsync", _ => { beforeClaim?.Invoke().GetAwaiter().GetResult(); return Task.FromResult(50m); }));
            var svc = new TaskCostService(db, rates, Defaults<IManufService>.Create(("AddLaborAsync", add), ("RemoveLaborAsync", remove)));

            var task = new TaskItem { CompanyId = Company, Title = "Gap 14 0.6 remainder test", AssigneeEmployeeId = a, CreatedByEmployeeId = a, EntityType = "ManufWorkOrder", EntityId = woId };
            db.TaskItems.Add(task); await db.SaveChangesAsync();
            async Task<int> Log(int emp, decimal hours)
            {
                var e = new TimesheetEntry { CompanyId = Company, TaskId = task.ID, EmployeeId = emp, WorkDate = DateTime.Today, Hours = hours, Source = "Manual", CreatedAt = DateTime.UtcNow };
                db.TimesheetEntries.Add(e); await db.SaveChangesAsync(); return e.ID;
            }
            async Task<decimal> Active(int? emp = null) => (decimal)(await Q($"SELECT ISNULL(SUM(Hours), 0) FROM dbo.TaskLaborPosts WHERE TaskId = {task.ID} AND RemovedAt IS NULL{(emp == null ? "" : $" AND EmployeeId = {emp}")}"))!;
            async Task<decimal> OnWorkOrder() => (decimal)(await Q($"SELECT ISNULL(SUM(l.Hours), 0) FROM dbo.ManufWorkOrderLabor l JOIN dbo.TaskLaborPosts p ON p.LaborId = l.ID WHERE p.TaskId = {task.ID}"))!;
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("en");

            // nothing logged: refused
            Assert.Equal("There are no hours recorded on the task to post", (await svc.PostToWorkOrderAsync(Company, task.ID, "t")).error);

            // first post: 2h of A
            await Log(a, 2m);
            Assert.Equal((true, (string?)null), await svc.PostToWorkOrderAsync(Company, task.ID, "t"));
            Assert.Equal(2m, await Active()); Assert.Equal(2m, await OnWorkOrder());
            Assert.NotNull(await Q($"SELECT LaborPostedAt FROM dbo.TaskItems WHERE ID = {task.ID}") as DateTime?);

            // nothing new: refused (in Arabic too)
            Assert.Equal("Nothing new to post: every hour on the task is already on the work order", (await svc.PostToWorkOrderAsync(Company, task.ID, "t")).error);
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("ar");
            Assert.Equal("لا جديد للترحيل: كل ساعات المهمة على أمر التشغيل", (await svc.PostToWorkOrderAsync(Company, task.ID, "t")).error);
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("en");

            // hours logged after the first post go out as the remainder - the gap this closes
            var late = await Log(a, 3m);
            await Log(b, 1m);
            var cost = await svc.GetTaskCostAsync(Company, task.ID);
            Assert.Equal(2m, cost.PostedHours); Assert.Equal(4m, cost.UnpostedHours);
            Assert.Equal((true, (string?)null), await svc.PostToWorkOrderAsync(Company, task.ID, "t"));
            Assert.Equal(5m, await Active(a)); Assert.Equal(1m, await Active(b)); Assert.Equal(6m, await OnWorkOrder());
            Assert.Equal(3, (int)(await Q($"SELECT COUNT(*) FROM dbo.TaskLaborPosts WHERE TaskId = {task.ID}"))!);

            // hours went down (A's late 3h and all of B's removed): their lines are taken back, the record marked, not deleted
            await Exec($"DELETE FROM dbo.TimesheetEntries WHERE ID = {late} OR (TaskId = {task.ID} AND EmployeeId = {b})");
            Assert.Equal(-4m, (await svc.GetTaskCostAsync(Company, task.ID)).UnpostedHours);
            Assert.Equal((true, (string?)null), await svc.PostToWorkOrderAsync(Company, task.ID, "t"));
            Assert.Equal(2m, await Active(a)); Assert.Equal(0m, await Active(b)); Assert.Equal(2m, await OnWorkOrder());
            Assert.Equal(3, (int)(await Q($"SELECT COUNT(*) FROM dbo.TaskLaborPosts WHERE TaskId = {task.ID}"))!);
            Assert.Equal(2, (int)(await Q($"SELECT COUNT(*) FROM dbo.TaskLaborPosts WHERE TaskId = {task.ID} AND RemovedAt IS NOT NULL AND RemovedBy = N't'"))!);

            // a post that loses the race (another session moved LaborPostedAt after the reads) writes nothing
            await Log(a, 1m);
            beforeClaim = () => Exec($"UPDATE dbo.TaskItems SET LaborPostedAt = DATEADD(second, 5, LaborPostedAt) WHERE ID = {task.ID}");
            Assert.Equal("This task's labour was just posted from another session: open it again", (await svc.PostToWorkOrderAsync(Company, task.ID, "t")).error);
            beforeClaim = null;
            Assert.Equal(2m, await Active(a)); Assert.Equal(2m, await OnWorkOrder());

            // a failure half-way (the writer refuses the SECOND employee): the service returns false without committing, and the
            // caller's rollback leaves nothing - not the first employee's line, not the claim. Proven on a savepoint of the
            // test's transaction, which is where a caller's rollback would take it.
            await Log(b, 2m);
            var failOnB = new TaskCostService(db, Defaults<IEmployeeCostService>.Create(("HourlyCostAsync", _ => Task.FromResult(50m))),
                Defaults<IManufService>.Create(("AddLaborAsync", args => (int?)args![3] == b
                    ? Task.FromResult<(bool ok, string? error, int laborId)>((false, "writer refused", 0)) : add(args)), ("RemoveLaborAsync", remove)));
            var claimBefore = (DateTime)(await Q($"SELECT LaborPostedAt FROM dbo.TaskItems WHERE ID = {task.ID}"))!;
            var laborBefore = (int)(await Q($"SELECT COUNT(*) FROM dbo.ManufWorkOrderLabor WHERE WorkOrderId = {woId}"))!;
            outer.Save("halfway");
            var (fok, ferr) = await failOnB.PostToWorkOrderAsync(Company, task.ID, "t");
            Assert.False(fok); Assert.Contains("writer refused", ferr);
            Assert.True((int)(await Q($"SELECT COUNT(*) FROM dbo.ManufWorkOrderLabor WHERE WorkOrderId = {woId}"))! > laborBefore);   // A's line went out first
            outer.Rollback("halfway");
            db.ChangeTracker.Clear();
            Assert.Equal(laborBefore, (int)(await Q($"SELECT COUNT(*) FROM dbo.ManufWorkOrderLabor WHERE WorkOrderId = {woId}"))!);
            Assert.Equal(claimBefore, (DateTime)(await Q($"SELECT LaborPostedAt FROM dbo.TaskItems WHERE ID = {task.ID}"))!);
            Assert.Equal(2m, await Active(a)); Assert.Equal(0m, await Active(b));
            await Exec($"DELETE FROM dbo.TimesheetEntries WHERE TaskId = {task.ID} AND EmployeeId = {b}");

            // a work order that is not running: refused, nothing written
            await Exec($"UPDATE dbo.ManufWorkOrders SET Status = N'Completed' WHERE ID = {woId}");
            Assert.Equal("Labour can be posted to the work order only after its release and before its completion", (await svc.PostToWorkOrderAsync(Company, task.ID, "t")).error);
            await Exec($"UPDATE dbo.ManufWorkOrders SET Status = N'Released' WHERE ID = {woId}");
            Assert.Equal(2m, await Active(a));

            // posted under the old once-only rule, with no record: refused rather than posting everything a second time
            var old = new TaskItem { CompanyId = Company, Title = "Gap 14 0.6 legacy", AssigneeEmployeeId = a, CreatedByEmployeeId = a, EntityType = "ManufWorkOrder", EntityId = woId, LaborPostedAt = DateTime.UtcNow };
            db.TaskItems.Add(old); await db.SaveChangesAsync();
            db.TimesheetEntries.Add(new TimesheetEntry { CompanyId = Company, TaskId = old.ID, EmployeeId = a, WorkDate = DateTime.Today, Hours = 4m, Source = "Manual", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            Assert.Equal("This task's labour was posted before posting by remainder, with no record of what was posted: add the new hours on the work order directly",
                (await svc.PostToWorkOrderAsync(Company, old.ID, "t")).error);
            Assert.True((await svc.GetTaskCostAsync(Company, old.ID)).PostedBeforeRemainder);
            Assert.Equal(0, (int)(await Q($"SELECT COUNT(*) FROM dbo.TaskLaborPosts WHERE TaskId = {old.ID}"))!);
        }
        finally
        {
            await outer.RollbackAsync();
        }
    }
}
