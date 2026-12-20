using CrossBuy.BL;
using CrossBuy.Models.Context.Inventory;
using Microsoft.Data.SqlClient;
using Xunit;

namespace CrossBuy.Tests.SqlServer;

// GAPS §22 PHASE 1: the online store's cart and cash-on-delivery order (StoreOrderService, SQL-119). The pure rules run
// everywhere; the database half runs on the developer's own local CrossBuyDB2 inside a transaction that is always rolled
// back, gated by CROSSBUY_TEST_LOCAL_DB2.
[Collection(LocalDb2Collection.Name)]
public sealed class StoreOrderLocalDbTests
{
    private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
    private const int Company = 1;

    [Theory]
    [InlineData("+965 5000 1234", "+96550001234")] [InlineData("(02) 2345-6789", "0223456789")] [InlineData("12345678", "12345678")]
    [InlineData("123456", null)] [InlineData("1234567890123456", null)] [InlineData("55 12 ab 34", null)] [InlineData("12+345678", null)]
    [InlineData("++96550001234", null)] [InlineData("   ", null)]
    public void A_phone_is_seven_to_fifteen_digits_with_an_optional_leading_plus(string raw, string? expected)
        => Assert.Equal(expected, StoreOrderService.NormalisePhone(raw));

    [Fact]
    public void Each_missing_or_bad_field_is_refused_by_its_own_name()
    {
        var empty = StoreOrderService.Validate(new StoreCheckoutInput());
        Assert.Equal(new[] { "AddressLine", "City", "Country", "CustomerName", "Phone" }, empty.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.All(empty.Values, v => Assert.Equal(StoreOrderService.ErrRequired, v));

        var bad = StoreOrderService.Validate(new StoreCheckoutInput
        {
            CustomerName = new string('a', StoreOrderService.MaxNameLength + 1), Phone = "12", Email = "not-an-email", Country = "US",
            City = "Kuwait City", AddressLine = "Block 1", Notes = new string('n', StoreOrderService.MaxNotesLength + 1),
        });
        Assert.Equal(StoreOrderService.ErrTooLong, bad["CustomerName"]);
        Assert.Equal(StoreOrderService.ErrPhone, bad["Phone"]);
        Assert.Equal(StoreOrderService.ErrEmail, bad["Email"]);
        Assert.Equal(StoreOrderService.ErrCountry, bad["Country"]);
        Assert.Equal(StoreOrderService.ErrTooLong, bad["Notes"]);
        Assert.False(bad.ContainsKey("City"));

        Assert.Empty(StoreOrderService.Validate(Good("k")));
        // the slice's CK_StoreOrders_Country holds exactly the countries the form offers
        Assert.Equal(new[] { "KW", "SA", "AE", "BH", "QA", "OM", "EG" }, StoreOrderService.Countries);
    }

    [Fact]
    public void An_unreadable_cart_is_an_empty_cart_not_an_error()
    {
        Assert.Empty(CrossBuy.Controllers.StoreController.ParseCart(null));
        Assert.Empty(CrossBuy.Controllers.StoreController.ParseCart("{not json"));
        Assert.Empty(CrossBuy.Controllers.StoreController.ParseCart("[" + new string(' ', 9000) + "]"));
        var two = CrossBuy.Controllers.StoreController.ParseCart("[{\"slug\":\"store-0005\",\"qty\":2},{\"Slug\":\"store-0002\",\"Qty\":1}]");
        Assert.Equal(new[] { "store-0005", "store-0002" }, two.Select(l => l.Slug));
        Assert.Equal(new[] { 2m, 1m }, two.Select(l => l.Qty));
    }

    [Fact]
    public void The_guest_checkout_is_declared_anonymous_by_design_and_checks_its_token()
    {
        var post = typeof(CrossBuy.Controllers.StoreController).GetMethods()
            .Single(m => m.Name == "Checkout" && m.GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.HttpPostAttribute), false).Length > 0);
        var why = (CrossBuy.Models.Platform.AnonymousByDesignAttribute)post.GetCustomAttributes(typeof(CrossBuy.Models.Platform.AnonymousByDesignAttribute), false).Single();
        Assert.Contains("web-order intake", why.Reason);
        Assert.NotEmpty(post.GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.ValidateAntiForgeryTokenAttribute), false));
    }

    [Fact]
    public void A_line_with_no_item_is_billed_once_and_never_holds_the_order_open()
    {
        // The delivery fee rides on the sales order as a line with no item. These are the four places that had to learn
        // that such a line never ships (SellingService) and is not goods (SellingBoardService).
        var sell = Src("BL", "SellingService.cs");
        Assert.Contains("so.Status = so.Lines.Where(x => x.ItemId != null).All(x => x.DeliveredQty >= x.Qty) ? \"Delivered\" : \"Approved\";", sell);
        Assert.Contains("decimal ordered = so.Lines.Where(x => x.ItemId != null).Sum(x => x.Qty);", sell);
        Assert.Contains("if (deliveries.All(d => d.InvoiceId == null))", sell);
        Assert.Contains("foreach (var l in so.Lines.Where(x => x.ItemId == null && x.Qty > 0).OrderBy(x => x.LineNo))", sell);
        var board = Src("BL", "SellingBoardService.cs");
        Assert.Contains(".Where(l => ids.Contains(l.SalesOrderId) && l.ItemId != null)", board);
        Assert.Contains(".Where(l => l.SalesOrderId == id && l.ItemId != null)", board);
    }

    [SkippableFact]
    public async Task On_local_DB2_the_cart_is_priced_by_the_server_and_one_checkout_places_one_order()
    {
        var cs = Environment.GetEnvironmentVariable(Variable);
        Skip.If(string.IsNullOrWhiteSpace(cs), Variable + " is not set");
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        Assert.StartsWith(Environment.MachineName, (string)(await LocalDb2.Scalar(conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(conn, null, "SELECT DB_NAME()"))!);
        Skip.If(await LocalDb2.Scalar(conn, null, "SELECT OBJECT_ID('dbo.StoreOrders')") is DBNull, "SQL-119 is not applied");
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
        try
        {
            await using var db = LocalDb2.Ctx(conn, tx, Company);
            var currency = new CurrencyService(db);
            var svc = new StoreOrderService(db, currency, new CurrencyRounding(db, currency, null!), null!, null!);

            // two published stockable items, with NO stock and no tax code (all rolled back)
            var ids = new List<int>();
            await using (var cmd = new SqlCommand("SELECT TOP 2 ID FROM dbo.Items WHERE CompanyID = 1 AND StorePublished = 1 AND IsActive = 1 AND SalesPrice > 0 AND ItemType = 'Stockable' AND IsComposite = 0 ORDER BY ID", conn, tx))
            await using (var r = await cmd.ExecuteReaderAsync()) while (await r.ReadAsync()) ids.Add(r.GetInt32(0));
            Skip.If(ids.Count < 2, "fewer than 2 published stockable storefront items in company 1");
            var idList = string.Join(",", ids);
            await LocalDb2.Scalar(conn, tx, $"DELETE FROM dbo.StockBalances WHERE CompanyID = 1 AND ItemId IN ({idList}); UPDATE dbo.Items SET DefaultTaxCodeId = NULL WHERE ID IN ({idList}); " +
                "DELETE FROM dbo.StoreSettings WHERE CompanyID = 1; INSERT dbo.StoreSettings (CompanyID, ShippingFee, FreeShippingFrom, SellOutOfStock, MaxQtyPerLine) VALUES (1, 1.5, 100000, 0, 10); SELECT 1");
            var slugs = new List<string>();
            foreach (var id in ids) slugs.Add(((string)(await LocalDb2.Scalar(conn, tx, "SELECT LOWER(ItemCode) FROM dbo.Items WHERE ID = " + id))!));
            var prices = new List<decimal>();
            foreach (var id in ids) prices.Add((decimal)(await LocalDb2.Scalar(conn, tx, "SELECT SalesPrice FROM dbo.Items WHERE ID = " + id))!);

            // no stock and the store does not sell beyond it: refused per line, and the cart cannot be ordered
            var cart = await svc.PriceCartAsync(Company, new[] { L(slugs[0], 2), L(slugs[1], 1) });
            Assert.False(cart.Ok);
            Assert.All(cart.Lines, l => Assert.Equal(StoreOrderService.ErrOutOfStock, l.Error));

            // the store takes orders beyond stock: priced from the catalogue, the fee added, the same product added up
            await LocalDb2.Scalar(conn, tx, "UPDATE dbo.StoreSettings SET SellOutOfStock = 1 WHERE CompanyID = 1; SELECT 1");
            db.ChangeTracker.Clear();
            cart = await svc.PriceCartAsync(Company, new[] { L(slugs[0], 1), L(slugs[1], 1), L(slugs[0].ToUpperInvariant(), 1), L("zz-no-such-item", 1) });
            Assert.True(cart.Ok, string.Join("; ", cart.Lines.Select(l => l.Error)));
            Assert.Equal(new[] { "zz-no-such-item" }, cart.Gone);
            Assert.Equal(new[] { 2m, 1m }, cart.Lines.Select(l => l.Qty));
            Assert.Equal(prices[0] * 2 + prices[1], cart.SubTotal);
            Assert.Equal(1.5m, cart.ShippingFee);
            Assert.Equal(cart.SubTotal + cart.TaxTotal + 1.5m, cart.GrandTotal);

            // quantity rules: whole numbers, at most the store's maximum
            var q = await svc.PriceCartAsync(Company, new[] { L(slugs[0], 1.5m), L(slugs[1], 11) });
            Assert.Equal(StoreOrderService.ErrQtyWhole, q.Lines[0].Error);
            Assert.Equal(StoreOrderService.ErrQtyMax, q.Lines[1].Error);
            Assert.Equal("10", q.Lines[1].ErrorArg);
            Assert.Equal(StoreOrderService.ErrCartEmpty, (await svc.PriceCartAsync(Company, Array.Empty<StoreCartLineInput>())).Error);

            // free delivery once the goods reach the threshold
            await LocalDb2.Scalar(conn, tx, "UPDATE dbo.StoreSettings SET FreeShippingFrom = 1 WHERE CompanyID = 1; SELECT 1");
            db.ChangeTracker.Clear();
            Assert.Equal(0m, (await svc.PriceCartAsync(Company, new[] { L(slugs[0], 1) })).ShippingFee);

            // an unpublished product leaves the cart
            await LocalDb2.Scalar(conn, tx, $"UPDATE dbo.Items SET StorePublished = 0 WHERE ID = {ids[1]}; SELECT 1");
            db.ChangeTracker.Clear();
            Assert.Equal(new[] { slugs[1] }, (await svc.PriceCartAsync(Company, new[] { L(slugs[0], 1), L(slugs[1], 1) })).Gone);

            // placing: a refused form writes nothing
            var before = (int)(await LocalDb2.Scalar(conn, tx, "SELECT COUNT(*) FROM dbo.StoreOrders"))!;
            var key = "test-" + Guid.NewGuid().ToString("N");
            var refused = await svc.PlaceAsync(Company, new StoreCheckoutInput { ClientKey = key, Lines = { L(slugs[0], 1) } });
            Assert.False(refused.Ok);
            Assert.Equal(StoreOrderService.ErrRequired, refused.FieldErrors["Phone"]);
            Assert.Equal(StoreOrderService.ErrCheckout, (await svc.PlaceAsync(Company, Good("bad key!"))).Error);
            Assert.Equal(before, (int)(await LocalDb2.Scalar(conn, tx, "SELECT COUNT(*) FROM dbo.StoreOrders"))!);

            // placed: the price is the catalogue's, whatever the browser says; the number follows the ID
            var input = Good(key); input.Lines.Add(L(slugs[0], 3));
            var placed = await svc.PlaceAsync(Company, input);
            Assert.True(placed.Ok, placed.Error);
            Assert.False(placed.Repeated);
            Assert.Matches("^WEB-\\d{5,}$", placed.OrderNo);
            Assert.Matches("^[0-9a-f]{32}$", placed.PublicKey);
            var saved = await svc.GetByPublicKeyAsync(Company, placed.PublicKey);
            Assert.NotNull(saved);
            Assert.Equal(StoreOrderStatus.New, saved!.Status);
            Assert.Equal("+96550001234", saved.Phone);
            Assert.Equal(prices[0] * 3, saved.SubTotal);
            Assert.Equal(prices[0], saved.Lines.Single().UnitPrice);
            Assert.Equal(saved.SubTotal + saved.TaxTotal + saved.ShippingFee, saved.GrandTotal);

            // the same checkout again (a double click, a resend) is the same order, and nothing is added
            var again = await svc.PlaceAsync(Company, Good(key));
            Assert.True(again.Ok && again.Repeated);
            Assert.Equal(placed.PublicKey, again.PublicKey);
            Assert.Equal(before + 1, (int)(await LocalDb2.Scalar(conn, tx, "SELECT COUNT(*) FROM dbo.StoreOrders"))!);

            // the shopper's link opens only that order, only in its company
            Assert.Null(await svc.GetByPublicKeyAsync(Company, new string('0', 32)));
            Assert.Null(await svc.GetByPublicKeyAsync(Company, "WEB-00001"));
            Assert.Null(await svc.GetByPublicKeyAsync(Company + 999, placed.PublicKey));

            // staff: a rejection needs a reason, and an order is decided once
            Assert.Equal(StoreOrderService.ErrReason, (await svc.RejectAsync(Company, saved.ID, "  ", "tester")).error);
            Assert.True((await svc.RejectAsync(Company, saved.ID, "Out of the delivery area", "tester")).ok);
            Assert.Equal(StoreOrderService.ErrDecided, (await svc.RejectAsync(Company, saved.ID, "again", "tester")).error);
            Assert.Equal(StoreOrderService.ErrDecided, (await svc.AcceptAsync(Company, saved.ID, null, "tester")).error);
            Assert.Equal(StoreOrderService.ErrNotFound, (await svc.AcceptAsync(Company + 999, saved.ID, null, "tester")).error);
            Assert.Equal("Out of the delivery area", (string)(await LocalDb2.Scalar(conn, tx, "SELECT RejectReason FROM dbo.StoreOrders WHERE ID = " + saved.ID))!);

            // the staff list finds it by phone and by number
            Assert.Equal(saved.ID, svc.Search(Company, "96550001234", null).Single(r => r.Id == saved.ID).Id);
            Assert.Contains(svc.Search(Company, placed.OrderNo, StoreOrderStatus.Rejected), r => r.Id == saved.ID);
            Assert.DoesNotContain(svc.Search(Company, placed.OrderNo, StoreOrderStatus.New), r => r.Id == saved.ID);
        }
        finally { await tx.RollbackAsync(); }
    }

    private static StoreCartLineInput L(string slug, decimal qty) => new() { Slug = slug, Qty = qty };

    private static StoreCheckoutInput Good(string key) => new()
    {
        ClientKey = key, CustomerName = "Test Shopper", Phone = "+965 5000 1234", Email = "shopper@example.com",
        Country = "kw", City = "Kuwait City", Area = "Salmiya", AddressLine = "Street 5, building 12", Notes = "Ring twice",
    };

    private static string Src(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "CrossBuy", "CrossBuy.csproj"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(new[] { dir!, "CrossBuy" }.Concat(parts).ToArray())).Replace("\r\n", "\n");
    }
}
