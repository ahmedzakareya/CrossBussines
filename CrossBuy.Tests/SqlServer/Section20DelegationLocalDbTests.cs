using CrossBuy.BL.Hr;
using CrossBuy.Models.Context.Admin;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// GAPS §20 0.1 — a delegation moves a request that is ALREADY waiting to the delegate, on the absent approver's behalf,
// and gives it back when the delegation ends. On the developer's own local CrossBuyDB2, over ONE connection inside an
// outer transaction that is ALWAYS rolled back. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
[Collection(LocalDb2Collection.Name)]
public sealed class Section20DelegationLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    private static async Task<SqlConnection> OpenCheckedAsync(string cs)
    {
        var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);
        return conn;
    }

    [SkippableFact]
    public async Task On_local_DB2_a_delegation_moves_waiting_steps_on_behalf_and_gives_them_back()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = await OpenCheckedAsync(cs!);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, tx, Company);
            var people = await db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == Company && e.IsActive).OrderByDescending(e => e.ID).Select(e => e.ID).Take(3).ToListAsync();
            Assert.Equal(3, people.Count);
            int requester = people[0], approver = people[1], deputy = people[2];
            var leaveType = await db.LeaveTypes.AsNoTracking().OrderBy(t => t.ID).Select(t => t.ID).FirstAsync();
            var today = DateTime.Today;

            var req = new LeaveRequest { EmployeeID = requester, LeaveTypeID = leaveType, StartDate = today.AddDays(10), EndDate = today.AddDays(11), Days = 2,
                Status = 0, CurrentLevel = 1, CurrentApproverEmployeeID = approver, CreatedAt = DateTime.UtcNow, CreatedBy = requester };
            db.LeaveRequests.Add(req);
            await db.SaveChangesAsync();
            db.LeaveApprovalSteps.Add(new LeaveApprovalStep { LeaveRequestID = req.ID, Level = 1, ApproverEmployeeID = approver, Status = 0, CreatedAt = DateTime.UtcNow });
            var del = new ApprovalDelegation { CompanyID = Company, FromEmployeeID = approver, ToEmployeeID = deputy, StartDate = today, EndDate = today.AddDays(3), IsActive = true, CreatedAt = DateTime.UtcNow };
            db.ApprovalDelegations.Add(del);
            await db.SaveChangesAsync();

            // the waiting step moves to the deputy, on the approver's behalf; the request now waits for the deputy
            var r1 = await HrDelegationRouting.SyncAsync(db, Company, today);
            Assert.True(r1.Moved >= 1);
            db.ChangeTracker.Clear();
            var step = await db.LeaveApprovalSteps.AsNoTracking().SingleAsync(s => s.LeaveRequestID == req.ID);
            Assert.Equal((deputy, (int?)approver), (step.ApproverEmployeeID, step.OnBehalfOfEmployeeID));
            Assert.Equal(deputy, await db.LeaveRequests.AsNoTracking().Where(r => r.ID == req.ID).Select(r => r.CurrentApproverEmployeeID).SingleAsync());

            // a second run moves nothing more for this request (idempotent)
            await HrDelegationRouting.SyncAsync(db, Company, today);
            db.ChangeTracker.Clear();
            Assert.Equal(deputy, await db.LeaveApprovalSteps.AsNoTracking().Where(s => s.LeaveRequestID == req.ID).Select(s => s.ApproverEmployeeID).SingleAsync());

            // the delegation ends: the step goes back to its owner and is the owner's own again
            await db.ApprovalDelegations.Where(d => d.ID == del.ID).ExecuteUpdateAsync(u => u.SetProperty(d => d.IsActive, false));
            var r2 = await HrDelegationRouting.SyncAsync(db, Company, today);
            Assert.True(r2.Returned >= 1);
            db.ChangeTracker.Clear();
            step = await db.LeaveApprovalSteps.AsNoTracking().SingleAsync(s => s.LeaveRequestID == req.ID);
            Assert.Equal((approver, (int?)null), (step.ApproverEmployeeID, step.OnBehalfOfEmployeeID));
            Assert.Equal(approver, await db.LeaveRequests.AsNoTracking().Where(r => r.ID == req.ID).Select(r => r.CurrentApproverEmployeeID).SingleAsync());

            // a delegation to the requester never hands them their own request
            db.ApprovalDelegations.Add(new ApprovalDelegation { CompanyID = Company, FromEmployeeID = approver, ToEmployeeID = requester, StartDate = today, EndDate = today, IsActive = true, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            await HrDelegationRouting.SyncAsync(db, Company, today);
            db.ChangeTracker.Clear();
            Assert.Equal(approver, await db.LeaveApprovalSteps.AsNoTracking().Where(s => s.LeaveRequestID == req.ID).Select(s => s.ApproverEmployeeID).SingleAsync());
        }
        finally { await tx.RollbackAsync(); }
    }
}
