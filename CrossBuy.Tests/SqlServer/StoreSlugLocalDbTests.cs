using CrossBuy.BL;
using Microsoft.Data.SqlClient;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// GAPS §22 0.4: the storefront's product and category links are the stable code, lower-case, not a per-view encrypted id.
// Read-only, on the developer's own local CrossBuyDB2, inside a transaction that is always rolled back.
// Gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine or database.
[Collection(LocalDb2Collection.Name)]
public sealed class StoreSlugLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    [Fact]
    public void The_slug_is_the_code_in_lower_case_and_nothing_for_a_blank_code()
    {
        Assert.Equal("store-0001", StoreCatalogService.Slug(" STORE-0001 "));
        Assert.Null(StoreCatalogService.Slug("  "));
        Assert.Null(StoreCatalogService.Slug(null));
    }

    [SkippableFact]
    public async Task On_local_DB2_a_product_and_a_category_slug_open_the_same_record_every_time()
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
            var item = (int)(await LocalDb2.Scalar(conn, tx, "SELECT TOP 1 ID FROM dbo.Items WHERE CompanyID = 1 AND StorePublished = 1 AND IsActive = 1 AND SalesPrice > 0 ORDER BY ID") ?? 0);
            var cat = (int)(await LocalDb2.Scalar(conn, tx, "SELECT TOP 1 ID FROM dbo.ItemCategories WHERE CompanyID = 1 AND StoreIcon IS NOT NULL AND Code IS NOT NULL ORDER BY ID") ?? 0);
            var plain = (int)(await LocalDb2.Scalar(conn, tx, "SELECT TOP 1 ID FROM dbo.Items WHERE CompanyID = 1 AND StorePublished = 0 ORDER BY ID") ?? 0);
            Skip.If(item == 0 || cat == 0, "no storefront item or category in company 1");
            var svc = new StoreCatalogService(db, null!, null!, null!);   // the slug reads use the context only

            // product: id -> slug -> the same id, in any letter case; the slug is the code, so it never changes between views
            var slug = await svc.ProductSlugAsync(Company, item);
            Assert.NotNull(slug);
            Assert.Equal(slug, slug!.ToLowerInvariant());
            Assert.Equal(item, await svc.ProductIdBySlugAsync(Company, slug));
            Assert.Equal(item, await svc.ProductIdBySlugAsync(Company, slug.ToUpperInvariant()));
            Assert.Equal(slug, await svc.ProductSlugAsync(Company, item));

            // category the same way
            var cslug = await svc.CategorySlugAsync(Company, cat);
            Assert.NotNull(cslug);
            Assert.Equal(cat, await svc.CategoryIdBySlugAsync(Company, cslug));

            // only a storefront item has a public link: an ordinary inventory code opens nothing, nor does a stranger's company
            if (plain != 0)
            {
                var code = (string)(await LocalDb2.Scalar(conn, tx, "SELECT ItemCode FROM dbo.Items WHERE ID = " + plain))!;
                Assert.Null(await svc.ProductIdBySlugAsync(Company, code.ToLowerInvariant()));
                Assert.Null(await svc.ProductSlugAsync(Company, plain));
            }
            Assert.Null(await svc.ProductIdBySlugAsync(Company, "no-such-code"));

            // an unpriced storefront item has no public link either (§22 0.5); the change is rolled back with the transaction
            await LocalDb2.Scalar(conn, tx, "UPDATE dbo.Items SET SalesPrice = 0 WHERE ID = " + item + "; SELECT 1");
            Assert.Null(await svc.ProductSlugAsync(Company, item));
            Assert.Null(await svc.ProductIdBySlugAsync(Company, slug));
            Assert.Null(await svc.ProductIdBySlugAsync(Company, ""));
            Assert.Null(await svc.ProductIdBySlugAsync(Company, new string('a', 61)));

            // the list pages hand out the same slug
            var (rows, _) = await svc.GetProductsPageAsync(Company, 1, 60);
            Assert.All(rows, r => Assert.Equal(r.Token, r.Token.ToLowerInvariant()));
            Assert.All(rows, r => Assert.False(string.IsNullOrEmpty(r.Token)));

            // unpublishing takes the item off the store at once: no link, not in the list (SQL-118; rolled back)
            await LocalDb2.Scalar(conn, tx, "UPDATE dbo.Items SET SalesPrice = 10, StorePublished = 0 WHERE ID = " + item + "; SELECT 1");
            Assert.Null(await svc.ProductSlugAsync(Company, item));
            Assert.DoesNotContain((await svc.GetProductsPageAsync(Company, 1, 60)).Rows, r => r.Id == item);
            await LocalDb2.Scalar(conn, tx, "UPDATE dbo.Items SET StorePublished = 1 WHERE ID = " + item + "; SELECT 1");
            Assert.Equal(slug, await svc.ProductSlugAsync(Company, item));
        }
        finally { await tx.RollbackAsync(); }
    }
}
