using System.Globalization;
using CrossBuy.BL;
using CrossBuy.Models.Context.Accounting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// GAPS §18 0.3 on the developer's own local CrossBuyDB2, over ONE connection inside an outer transaction that is ALWAYS
// rolled back: nothing survives. Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
// Rates were rounded to 4 places through the EGP pivot (USD->KWD 0.30705 became 0.3071) although every rate column
// stores 8, and a missing rate type silently took the newest rate of ANY type, so a request could be priced at a Buy or
// a Sell rate. Now a rate keeps 8 places, a missing type falls back to the Central rate only (logged), and with no
// Central rate either the conversion is refused, naming the currency, the type and the date.
[Collection(LocalDb2Collection.Name)]
public sealed class CurrencyRatePrecisionLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    private sealed class Warnings : ILogger<CurrencyService>
    {
        public readonly List<string> Lines = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> f)
        { if (level == LogLevel.Warning) Lines.Add(f(state, ex)); }
    }

    [SkippableFact]
    public async Task On_local_DB2_a_rate_keeps_8_places_and_a_missing_type_falls_back_to_Central_only()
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
        // two free 3-letter codes starting with Q (Currencies.Code is 3 characters)
        async Task<string> FreeCode(string not) => (string)(await LocalDb2.Scalar(conn, null,
            "SELECT TOP 1 N'Q' + CHAR(65 + a.n) + CHAR(65 + b.n) FROM (SELECT TOP 26 ROW_NUMBER() OVER (ORDER BY (SELECT 0)) - 1 n FROM sys.objects) a " +
            "CROSS JOIN (SELECT TOP 26 ROW_NUMBER() OVER (ORDER BY (SELECT 0)) - 1 n FROM sys.objects) b " +
            $"WHERE NOT EXISTS (SELECT 1 FROM dbo.Currencies c WHERE c.Code = N'Q' + CHAR(65 + a.n) + CHAR(65 + b.n)) AND N'Q' + CHAR(65 + a.n) + CHAR(65 + b.n) <> N'{not}' ORDER BY NEWID()"))!;
        var withCentral = await FreeCode("");
        var noCentral = await FreeCode(withCentral);

        await using var outer = (SqlTransaction)await conn.BeginTransactionAsync();
        await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", conn, outer)) await cmd.ExecuteNonQueryAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, outer, Company);
            var egp = await db.Currencies.AsNoTracking().Where(c => c.Code == "EGP").Select(c => c.ID).FirstAsync();
            var a = new Currency { Code = withCentral, Name = withCentral, NameEn = withCentral, DecimalPlaces = 2 };
            var b = new Currency { Code = noCentral, Name = noCentral, NameEn = noCentral, DecimalPlaces = 2 };
            db.Currencies.AddRange(a, b); await db.SaveChangesAsync();
            var day = new DateTime(2031, 6, 30);
            db.ExchangeRates.AddRange(
                // the newest rates are Buy and Sell: the old fallback took the newest of ANY type
                new ExchangeRate { CurrencyId = a.ID, RateDate = day, RateType = "Buy", Rate = 0.11111111m },
                new ExchangeRate { CurrencyId = a.ID, RateDate = day.AddDays(-1), RateType = "Sell", Rate = 0.22222222m },
                new ExchangeRate { CurrencyId = a.ID, RateDate = day.AddDays(-2), RateType = "Central", Rate = 0.30705123m },
                new ExchangeRate { CurrencyId = b.ID, RateDate = day, RateType = "Buy", Rate = 0.4m },
                new ExchangeRate { CurrencyId = b.ID, RateDate = day, RateType = "Sell", Rate = 0.5m });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var log = new Warnings();
            var currency = new CurrencyService(db, log);

            // the rate keeps its 8 places through the pivot (was 0.3071)
            var (baseAmount, rate) = await currency.ToBaseAsync(1_000_000m, a.ID, egp, day, "Central");
            Assert.Equal(0.30705123m, rate);
            Assert.Equal(307051.23m, baseAmount);
            Assert.Empty(log.Lines);
            // the same rounding the receipt and payment allocations store
            Assert.Equal(0.30705123m, CurrencyService.RoundRate(0.307051234m));

            // a type that has no rate falls back to Central, never to the newer Buy or Sell, and says so in the log
            var (r1, f1) = await currency.GetRateToEgpAsync(a.ID, day, "Standard");
            Assert.True(f1);
            Assert.Equal(0.30705123m, r1);
            Assert.Single(log.Lines);
            Assert.Contains("Standard", log.Lines[0]);
            // a type that HAS a rate keeps its own
            Assert.Equal(0.11111111m, (await currency.GetRateToEgpAsync(a.ID, day, "Buy")).rate);
            Assert.Equal(0.22222222m, (await currency.GetRateToEgpAsync(a.ID, day, "Sell")).rate);
            Assert.Single(log.Lines);

            // no Central rate either: Buy and Sell are never taken for another type, and the conversion is refused
            var (r2, f2) = await currency.GetRateToEgpAsync(b.ID, day, "Standard");
            Assert.False(f2);
            Assert.Equal(0m, r2);
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => currency.ToBaseAsync(10m, b.ID, egp, day, "Standard"));
            Assert.Equal($"There is no exchange rate for {noCentral} of type Standard (nor a Central rate) on or before 2031-06-30. Enter the rate in Accounting first.", refused.Message);
            CultureInfo.CurrentUICulture = new CultureInfo("ar");
            var refusedAr = await Assert.ThrowsAsync<InvalidOperationException>(() => currency.ToBaseAsync(10m, b.ID, egp, day, "Standard"));
            Assert.StartsWith($"لا يوجد سعر صرف للعملة {noCentral} من النوع Standard", refusedAr.Message);
        }
        finally
        {
            await outer.RollbackAsync();
            CultureInfo.CurrentUICulture = culture;
        }

        await using var check = new SqlConnection(cs);
        await check.OpenAsync();
        Assert.Equal(0, (int)(await LocalDb2.Scalar(check, null, $"SELECT COUNT(*) FROM dbo.Currencies WHERE Code IN (N'{withCentral}', N'{noCentral}')"))!);
    }
}
