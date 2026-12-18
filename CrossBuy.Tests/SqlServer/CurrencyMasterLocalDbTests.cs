using System.Globalization;
using System.Security.Claims;
using CrossBuy.BL;
using CrossBuy.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;
using D = CrossBuy.Tests.SqlServer.AccountingItem17bDocumentBranchLocalDbTests;

namespace CrossBuy.Tests.SqlServer;

// GAPS §18 0.1 on the developer's own local CrossBuyDB2, over ONE connection inside an outer transaction that is ALWAYS
// rolled back: nothing survives. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
// The currency table is platform data read by every company's rounding. Before: any company's "manage" holder could add
// a currency or change one's decimals (KWD 3 -> 2 cut the fils off every Kuwaiti company). Now: only a platform
// administrator (SuperAdmin / PlatformOps) edits it, and the code and decimals of a currency in use never change.
[Collection(LocalDb2Collection.Name)]
public sealed class CurrencyMasterLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    [SkippableFact]
    public async Task On_local_DB2_only_a_platform_admin_edits_currencies_and_a_currency_in_use_keeps_its_decimals()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        var culture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo("en-US");

        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        var server = (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
        Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);
        // a currency that journal lines are written in: it is in use
        var used = (int)(await LocalDb2.Scalar(conn, null, "SELECT TOP 1 c.ID FROM dbo.Currencies c WHERE c.Code <> N'EGP' AND EXISTS (SELECT 1 FROM dbo.JournalEntryLines l WHERE l.CurrencyId = c.ID) ORDER BY c.ID"))!;
        // Currencies.Code is 3 characters: a code starting with Z that no currency has yet
        var tag = (string)(await LocalDb2.Scalar(conn, null,
            "SELECT TOP 1 N'Z' + CHAR(65 + a.n) + CHAR(65 + b.n) FROM (SELECT TOP 26 ROW_NUMBER() OVER (ORDER BY (SELECT 0)) - 1 n FROM sys.objects) a " +
            "CROSS JOIN (SELECT TOP 26 ROW_NUMBER() OVER (ORDER BY (SELECT 0)) - 1 n FROM sys.objects) b " +
            "WHERE NOT EXISTS (SELECT 1 FROM dbo.Currencies c WHERE c.Code = N'Z' + CHAR(65 + a.n) + CHAR(65 + b.n)) ORDER BY NEWID()"))!;

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, outer, Company);
            var before = await db.Currencies.AsNoTracking().FirstAsync(c => c.ID == used);
            byte otherDp = (byte)(before.DecimalPlaces == 2 ? 3 : 2);

            CurrencyController Controller(params string[] roles)
            {
                var http = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim(ClaimTypes.Name, "t") }.Concat(roles.Select(r => new Claim(ClaimTypes.Role, r))), "test"))
                };
                return new CurrencyController(db, D.Defaults<ICurrencyService>.Create(), D.Defaults<IFxRevaluationService>.Create(),
                    D.Keys.Create(), D.Defaults<CrossBuy.BL.Platform.IRequestCompanyResolver>.Create())
                {
                    ControllerContext = new ControllerContext { HttpContext = http },
                    TempData = new TempDataDictionary(http, D.Defaults<ITempDataProvider>.Create()),
                };
            }
            async Task<(byte dp, string name)> ReadAsync(int id)
            {
                var c = await db.Currencies.AsNoTracking().FirstAsync(x => x.ID == id);
                return (c.DecimalPlaces, c.Name);
            }

            Assert.Contains(used, await CurrencyController.CurrenciesInUseAsync(db));

            // a company manager is not a platform administrator: refused, nothing changes
            var hr = Controller("HrManager", "Admin");
            await hr.SaveCurrency(used, before.Code, before.Symbol, before.Name, before.NameEn, otherDp);
            Assert.StartsWith("Currencies are shared by every company", (string)hr.TempData["AccErr"]!);
            Assert.Equal(before.DecimalPlaces, (await ReadAsync(used)).dp);
            await hr.SaveCurrency(0, tag, null, tag, tag, 2);
            Assert.Equal(0, await db.Currencies.CountAsync(c => c.Code == tag));

            // a platform administrator still cannot change the decimals of a currency in use ...
            var admin = Controller("SuperAdmin");
            await admin.SaveCurrency(used, before.Code, before.Symbol, before.Name, before.NameEn, otherDp);
            Assert.StartsWith(before.Code + " is in use", (string)admin.TempData["AccErr"]!);
            Assert.Equal(before.DecimalPlaces, (await ReadAsync(used)).dp);

            // ... but may rename it,
            var renamer = Controller("SuperAdmin");
            await renamer.SaveCurrency(used, before.Code, before.Symbol, before.Name + " " + tag, before.NameEn, before.DecimalPlaces);
            Assert.Equal("Currency updated", (string)renamer.TempData["AccMsg"]!);
            Assert.Equal(before.Name + " " + tag, (await ReadAsync(used)).name);

            // and add a new currency, whose decimals stay editable while nothing uses it
            var adder = Controller("PlatformOps");
            await adder.SaveCurrency(0, tag, null, tag, tag, 2);
            Assert.Equal("Currency added", (string)adder.TempData["AccMsg"]!);
            var fresh = await db.Currencies.AsNoTracking().FirstAsync(c => c.Code == tag);
            Assert.DoesNotContain(fresh.ID, await CurrencyController.CurrenciesInUseAsync(db));
            var editor = Controller("PlatformOps");
            await editor.SaveCurrency(fresh.ID, tag, null, tag, tag, 3);
            Assert.Equal("Currency updated", (string)editor.TempData["AccMsg"]!);
            Assert.Equal((byte)3, (await ReadAsync(fresh.ID)).dp);
        }
        finally
        {
            await outer.RollbackAsync();
            CultureInfo.CurrentUICulture = culture;
        }

        await using var check = new SqlConnection(cs);
        await check.OpenAsync();
        Assert.Equal(0, (int)(await LocalDb2.Scalar(check, null, $"SELECT COUNT(*) FROM dbo.Currencies WHERE Code = N'{tag}' OR Name LIKE N'% {tag}'"))!);
    }
}
