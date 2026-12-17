using CrossBuy.BL;
using CrossBuy.Models.Context.Inventory;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// GAPS §13 0.1 on the developer's own local CrossBuyDB2, over ONE connection inside an outer transaction that is ALWAYS
// rolled back: nothing survives. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
// BinLocation has no CompanyID: its warehouse answers for it. Another company's warehouse and section are made inside
// the transaction (under that company's own scope); the REAL WarehouseService, under company 1's scope, may then
// neither edit nor delete that section, nor add one under that warehouse. Company 1's own section still works.
[Collection(LocalDb2Collection.Name)]
public sealed class InventoryGap13BinTenancyLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    [SkippableFact]
    public async Task On_local_DB2_a_section_of_another_companys_warehouse_cannot_be_edited_deleted_or_added_to()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");

        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);
        var other = await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 CompanyID FROM dbo.Branches WHERE CompanyID <> {Company} ORDER BY CompanyID");
        Skip.If(other is null or DBNull, "no other company on this database");
        var otherCompany = (int)other;
        var ownWh = (int)(await LocalDb2.Scalar(conn, null, $"SELECT TOP 1 ID FROM dbo.Warehouses WHERE CompanyID = {Company} ORDER BY ID"))!;

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            // the other company's warehouse and section, written under ITS scope
            int foreignWh, foreignSec;
            await using (var theirs = LocalDb2.Ctx(conn, outer, otherCompany))
            {
                var wh = new Warehouse { CompanyID = otherCompany, Code = "ZZ-G13-" + Guid.NewGuid().ToString("N")[..6], Name = "ZZ gap 13", NameEn = "ZZ gap 13" };
                theirs.Warehouses.Add(wh); await theirs.SaveChangesAsync();
                var sec = new BinLocation { WarehouseId = wh.ID, Code = "ZZ-SEC", Name = "ZZ", LocationType = "Section", IsActive = true };
                theirs.BinLocations.Add(sec); await theirs.SaveChangesAsync();
                (foreignWh, foreignSec) = (wh.ID, sec.ID);
            }

            await using var db = LocalDb2.Ctx(conn, outer, Company);
            var svc = new WarehouseService(db);

            // delete by id alone was the hole: now refused, and the row is still there
            var del = await svc.DeleteBinLocationAsync(foreignSec);
            Assert.False(del.ok);
            Assert.Equal("Location not found", del.error);
            Assert.Equal(1, (int)(await LocalDb2.Scalar(conn, outer, $"SELECT COUNT(*) FROM dbo.BinLocations WHERE ID = {foreignSec}"))!);

            // edit through the foreign warehouse: refused, unchanged
            var edit = await svc.SaveBinLocationAsync(foreignWh, foreignSec, "HACKED", "x", "Section", null, false);
            Assert.False(edit.ok);
            Assert.Equal("The warehouse was not found", edit.error);
            Assert.Equal("ZZ-SEC", (string)(await LocalDb2.Scalar(conn, outer, $"SELECT Code FROM dbo.BinLocations WHERE ID = {foreignSec}"))!);

            // a new section under the foreign warehouse: refused, nothing added
            var add = await svc.SaveBinLocationAsync(foreignWh, 0, "ZZ-NEW", "x", "Section", null, true);
            Assert.False(add.ok);
            Assert.Equal("The warehouse was not found", add.error);
            Assert.Equal(0, (int)(await LocalDb2.Scalar(conn, outer, $"SELECT COUNT(*) FROM dbo.BinLocations WHERE WarehouseId = {foreignWh} AND Code = N'ZZ-NEW'"))!);

            // a shelf under company 1's own warehouse whose parent is the foreign section: refused
            var shelf = await svc.SaveBinLocationAsync(ownWh, 0, "ZZ-RCK-" + Guid.NewGuid().ToString("N")[..6], "x", "Rack", foreignSec, true);
            Assert.False(shelf.ok);

            // company 1's own section: add, edit, delete all work
            var code = "ZZ-G13-" + Guid.NewGuid().ToString("N")[..6];
            Assert.True((await svc.SaveBinLocationAsync(ownWh, 0, code, "ZZ", "Section", null, true)).ok);
            var ownSec = (int)(await LocalDb2.Scalar(conn, outer, $"SELECT ID FROM dbo.BinLocations WHERE WarehouseId = {ownWh} AND Code = N'{code}'"))!;
            Assert.True((await svc.SaveBinLocationAsync(ownWh, ownSec, code, "ZZ edited", "Section", null, true)).ok);
            Assert.True((await svc.DeleteBinLocationAsync(ownSec)).ok);
            Assert.Equal(0, (int)(await LocalDb2.Scalar(conn, outer, $"SELECT COUNT(*) FROM dbo.BinLocations WHERE ID = {ownSec}"))!);
        }
        finally
        {
            await outer.RollbackAsync();
        }

        // nothing survived, read on a fresh connection
        await using var fresh = new SqlConnection(cs);
        await fresh.OpenAsync();
        Assert.Equal(0, (int)(await LocalDb2.Scalar(fresh, null, "SELECT COUNT(*) FROM dbo.BinLocations WHERE Code LIKE N'ZZ-G13-%' OR Code = N'ZZ-SEC'"))!);
        Assert.Equal(0, (int)(await LocalDb2.Scalar(fresh, null, "SELECT COUNT(*) FROM dbo.Warehouses WHERE Code LIKE N'ZZ-G13-%'"))!);
    }
}
