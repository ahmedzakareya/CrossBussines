using CrossBuy.BL;
using CrossBuy.ViewModel;
using Microsoft.Data.SqlClient;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// GAPS §22 PHASE 1: catalogue search, category, sort, in-stock-only and the stock badge, on the developer's own local
// CrossBuyDB2 inside a transaction that is always rolled back. Gated by CROSSBUY_TEST_LOCAL_DB2.
[Collection(LocalDb2Collection.Name)]
public sealed class StoreCatalogSearchLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    [Theory]
    [InlineData(null, null)] [InlineData(0.0, "out")] [InlineData(-2.0, "out")] [InlineData(1.0, "low")] [InlineData(5.0, "low")] [InlineData(5.5, "in")]
    public void The_badge_follows_the_quantity(double? qty, string? state)
        => Assert.Equal(state, StoreStock.State(qty == null ? null : (decimal)qty.Value));

    [Fact]
    public void An_unknown_sort_falls_back_and_a_long_search_is_cut()
    {
        Assert.Equal("featured", new StoreQuery { Sort = "drop table" }.SortOrDefault);
        Assert.Equal("price-desc", new StoreQuery { Sort = "price-desc" }.SortOrDefault);
        Assert.Equal(60, new StoreQuery { Q = new string('x', 200) }.QOrNull!.Length);
        Assert.Null(new StoreQuery { Q = "   " }.QOrNull);
        Assert.False(new StoreQuery().Filtered);
        Assert.True(new StoreQuery { InStock = true }.Filtered);
    }

    [SkippableFact]
    public async Task On_local_DB2_search_category_sort_and_stock_read_the_published_catalogue()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        Assert.StartsWith(Environment.MachineName, (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, tx, Company);
            var svc = new StoreCatalogService(db, null!, null!, null!);
            var (all, total) = await svc.SearchAsync(Company, new StoreQuery(), 60);
            Skip.If(total < 3, "fewer than 3 published storefront items in company 1");

            // search by code finds exactly that item
            var code = (string)(await LocalDb2.Scalar(conn, tx, "SELECT TOP 1 ItemCode FROM dbo.Items WHERE CompanyID = 1 AND StorePublished = 1 AND IsActive = 1 AND SalesPrice > 0 ORDER BY ID DESC"))!;
            var (byCode, n) = await svc.SearchAsync(Company, new StoreQuery { Q = code });
            Assert.Equal(1, n);
            Assert.Equal(code.ToLowerInvariant(), byCode.Single().Token);
            Assert.Equal(0, (await svc.SearchAsync(Company, new StoreQuery { Q = "zz-no-such-product-zz" })).Total);

            // price sorts are ordered, and both see the same set
            var (asc, _) = await svc.SearchAsync(Company, new StoreQuery { Sort = "price-asc" }, 60);
            var (desc, _) = await svc.SearchAsync(Company, new StoreQuery { Sort = "price-desc" }, 60);
            Assert.Equal(asc.Select(r => r.Price).OrderBy(x => x), asc.Select(r => r.Price));
            Assert.Equal(desc.Select(r => r.Price).OrderByDescending(x => x), desc.Select(r => r.Price));

            // a category slug narrows to that category; an unknown slug matches nothing (not everything)
            var catRow = all.First(r => r.Category != null);
            var catSlug = (string)(await LocalDb2.Scalar(conn, tx, "SELECT LOWER(c.Code) FROM dbo.Items i JOIN dbo.ItemCategories c ON c.ID = i.ItemCategoryId WHERE i.ID = " + catRow.Id))!;
            var (inCat, catTotal) = await svc.SearchAsync(Company, new StoreQuery { Cat = catSlug }, 60);
            if (await svc.CategoryIdBySlugAsync(Company, catSlug) != null)
            {
                Assert.True(catTotal >= 1);
                Assert.All(inCat, r => Assert.Equal(catRow.Category, r.Category));
            }
            Assert.Equal(0, (await svc.SearchAsync(Company, new StoreQuery { Cat = "no-such-cat" })).Total);

            // featured order: the shop's display order comes first (rolled back)
            var last = asc.Last().Id;
            // every other display order is cleared first (rolled back): a shop that already ordered an item first would
            // otherwise tie with this one at 0 and win on its code
            await LocalDb2.Scalar(conn, tx, "UPDATE dbo.Items SET StoreSortOrder = NULL WHERE CompanyID = 1 AND StoreSortOrder IS NOT NULL; UPDATE dbo.Items SET StoreSortOrder = 0 WHERE ID = " + last + "; SELECT 1");
            Assert.Equal(last, (await svc.SearchAsync(Company, new StoreQuery(), 60)).Rows.First().Id);

            // stock: put 3 on hand for one stockable item (rolled back) -> "low" with 3, and in-stock-only keeps it
            var item = (int)(await LocalDb2.Scalar(conn, tx, "SELECT TOP 1 ID FROM dbo.Items WHERE CompanyID = 1 AND StorePublished = 1 AND IsActive = 1 AND SalesPrice > 0 AND ItemType = 'Stockable' AND IsComposite = 0 ORDER BY ID") ?? 0);
            var wh = (int)(await LocalDb2.Scalar(conn, tx, "SELECT TOP 1 ID FROM dbo.Warehouses WHERE CompanyID = 1 ORDER BY ID") ?? 0);
            Skip.If(item == 0 || wh == 0, "no stockable storefront item or warehouse");
            await LocalDb2.Scalar(conn, tx, "DELETE FROM dbo.StockBalances WHERE CompanyID = 1 AND ItemId = " + item + "; SELECT 1");
            var (before, _) = await svc.SearchAsync(Company, new StoreQuery { InStock = true }, 60);
            Assert.DoesNotContain(before, r => r.Id == item);
            await LocalDb2.Scalar(conn, tx, $"INSERT INTO dbo.StockBalances (CompanyID, ItemId, WarehouseId, QtyOnHand, TotalValue, AvgCost) VALUES (1, {item}, {wh}, 3, 0, 0); SELECT 1");
            var (after, _) = await svc.SearchAsync(Company, new StoreQuery { InStock = true }, 60);
            var row = Assert.Single(after, r => r.Id == item);
            Assert.Equal(3m, row.StockQty);
            Assert.Equal("low", row.StockState);
            Assert.All(after, r => Assert.NotEqual("out", r.StockState));
        }
        finally { await tx.RollbackAsync(); }
    }
}
