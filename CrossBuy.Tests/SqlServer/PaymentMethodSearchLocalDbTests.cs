using CrossBuy.BL;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// READ-ONLY on the developer's own local CrossBuyDB2 (inside a transaction that is rolled back anyway). Gated by
// CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database; creates nothing. Proves that EF translates the
// receipts/payments search by method NAME to SQL, and that it returns exactly the rows whose code that name names.
[Collection(LocalDb2Collection.Name)]
public sealed class PaymentMethodSearchLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    [SkippableFact]
    public async Task On_local_DB2_searching_a_method_name_finds_the_rows_of_its_code()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");

        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, outer, Company);
            var cash = await db.Receipts.AsNoTracking().CountAsync(r => r.CompanyID == Company && r.Method == "Cash");
            Skip.If(cash == 0, "company 1 has no cash receipt");
            // «نقدا» (as typed, no tanween) finds every cash receipt and nothing else
            var byName = await db.Receipts.AsNoTracking().Where(r => r.CompanyID == Company).Where(PaymentMethodNames.ReceiptTerm("نقدا")).ToListAsync();
            Assert.Equal(cash, byName.Count);
            Assert.All(byName, r => Assert.Equal("Cash", r.Method));
            // the code still works as before
            Assert.Equal(cash, await db.Receipts.AsNoTracking().Where(r => r.CompanyID == Company).Where(PaymentMethodNames.ReceiptTerm("Cash")).CountAsync());

            var cheques = await db.Payments.AsNoTracking().CountAsync(p => p.CompanyID == Company && p.Method == "Cheque");
            Assert.Equal(cheques, await db.Payments.AsNoTracking().Where(p => p.CompanyID == Company).Where(PaymentMethodNames.PaymentTerm("شيك")).CountAsync());
        }
        finally
        {
            await outer.RollbackAsync();
        }
    }
}
