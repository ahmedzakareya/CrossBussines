using System.Data.Common;
using System.Reflection;
using CrossBuy.BL;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// SYSTEM-GAPS-MASTER §15 0.2 - an edit to a task must RAISE Task.Updated, not merely be able to describe it. The
// DB-free tests pin the field diff and the publisher; this one runs the real TaskService.SaveAsync and watches what it
// publishes. It runs against the developer's own local CrossBuyDB2 (owner policy: no new databases), on ONE connection
// inside an outer transaction that is ALWAYS rolled back, so nothing it does survives. Gated by CROSSBUY_TEST_LOCAL_DB2;
// refuses any server that is not this computer and any other database name.
[Collection(LocalDb2Collection.Name)]
public sealed class TaskSaveAuditLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";

    [SkippableFact]
    public async Task On_local_DB2_saving_a_title_change_raises_Task_Updated_naming_the_title_and_leaves_nothing_behind()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");

        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await Scalar(conn, null, "SELECT DB_NAME()"))!);

        var row = await Scalar(conn, null, "SELECT TOP 1 ID FROM dbo.TaskItems WHERE Status NOT IN (N'Deleted', N'Done') AND AssigneeEmployeeId > 0 AND IsScheduled = 0 ORDER BY ID DESC");
        Skip.If(row == null, "local CrossBuyDB2 has no open task to edit");
        int taskId = (int)row!;
        var titleBefore = (string)(await Scalar(conn, null, $"SELECT Title FROM dbo.TaskItems WHERE ID = {taskId}"))!;

        await using (var outer = (SqlTransaction)await conn.BeginTransactionAsync())
        {
            await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();

            await using var db = Ctx(conn, outer);
            var t = await db.TaskItems.AsNoTracking().SingleAsync(x => x.ID == taskId);
            var publisher = Recorder<CrossBuy.BL.TasksCalendar.ITaskCalendarEventPublisher>.Create(out var published);
            var notify = Recorder<CrossBuy.BL.TasksCalendar.ITaskNotificationService>.Create(out _);
            var service = new TaskService(db, publisher, notify);

            var input = new TaskSaveInput
            {
                Id = t.ID, Title = titleBefore + " (§15 probe)", TitleEn = t.TitleEn, Description = t.Description,
                AssigneeEmployeeId = t.AssigneeEmployeeId, Priority = t.Priority, DueDate = t.DueDate,
                EstimatedHours = t.EstimatedHours, ProgressPct = t.ProgressPct, Category = t.Category,
                EntityType = t.EntityType, EntityId = t.EntityId, IsBillable = t.IsBillable, BillRate = t.BillRate,
                CustomerId = t.CustomerId,
            };
            var (ok, error, _) = await service.SaveAsync(t.CompanyId, input, t.AssigneeEmployeeId);
            Assert.True(ok, error);

            var updated = Assert.Single(published, p => p.Method == "TaskUpdatedAsync");
            var fields = Assert.IsAssignableFrom<IEnumerable<string>>(updated.Args[1]);
            Assert.Contains(TaskEditAudit.Title, fields);
            Assert.DoesNotContain(published, p => p.Method == "TaskPriorityChangedAsync");   // the priority did not change

            outer.Rollback();
        }
        Assert.Equal(titleBefore, (string)(await Scalar(conn, null, $"SELECT Title FROM dbo.TaskItems WHERE ID = {taskId}"))!);
    }

    private static CrossDbContext Ctx(DbConnection conn, DbTransaction tx)
    {
        var db = new CrossDbContext(new DbContextOptionsBuilder<CrossDbContext>().UseSqlServer(conn).Options,
            new CrossBuy.BL.Platform.CompanyScopeHolder());
        db.Database.UseTransaction(tx);
        return db;
    }

    private static async Task<object?> Scalar(SqlConnection c, SqlTransaction? t, string sql)
    {
        await using var cmd = new SqlCommand(sql, c, t);
        var v = await cmd.ExecuteScalarAsync();
        return v is DBNull ? null : v;
    }

    // Any interface, every call recorded and answered with a completed task (or a default result).
    public class Recorder<T> : DispatchProxy where T : class
    {
        private List<(string Method, object?[] Args)> _calls = new();

        public static T Create(out List<(string Method, object?[] Args)> calls)
        {
            var proxy = Create<T, Recorder<T>>();
            calls = ((Recorder<T>)(object)proxy)._calls;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            _calls.Add((method!.Name, args ?? Array.Empty<object?>()));
            var rt = method.ReturnType;
            if (rt == typeof(Task)) return Task.CompletedTask;
            if (rt.IsGenericType && rt.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var arg = rt.GetGenericArguments()[0];
                var value = arg.IsValueType ? Activator.CreateInstance(arg) : null;
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(arg).Invoke(null, new[] { value });
            }
            return rt == typeof(void) ? null : (rt.IsValueType ? Activator.CreateInstance(rt) : null);
        }
    }
}
