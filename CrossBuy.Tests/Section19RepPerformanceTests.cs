using CrossBuy.BL;
using CrossBuy.Models.Context.Inventory;
using Xunit;
using static CrossBuy.BL.SalesRepRouteService;

namespace CrossBuy.Tests;

// GAPS §19 PHASE 1 (rep KPIs): the pure performance calculation, and the rule that a cancelled order counts for
// nothing on the board, on the phone or in the figures. No database, no host.
public class Section19RepPerformanceTests
{
    private static readonly DateTime D1 = new(2026, 12, 1), D2 = new(2026, 12, 2);

    [Fact]
    public void Figures_follow_the_visits_and_the_live_orders()
    {
        var visits = new[]
        {
            new PerfVisit(SalesRepVisit.Done, 10, 5m, D1),
            new PerfVisit(SalesRepVisit.Done, 11, 0m, D1),      // its order was cancelled: not in the live list
            new PerfVisit(SalesRepVisit.Done, null, 2m, D2),
            new PerfVisit(SalesRepVisit.Skipped, null, 0m, D2),
            new PerfVisit(SalesRepVisit.Planned, null, 0m, D2),
        };
        var live = new[] { new PerfOrder(10, 300m, 4), new PerfOrder(12, 100m, 2) };   // 12 carries the rep, no visit
        var r = Compute(7, "Rep", null, visits, live, 250m);

        Assert.Equal(5, r.Planned); Assert.Equal(3, r.Done); Assert.Equal(1, r.Skipped); Assert.Equal(1, r.Open);
        Assert.Equal(1, r.Productive);
        Assert.Equal(33.3m, r.StrikeRate);
        Assert.Equal(60m, r.Compliance);
        Assert.Equal(2, r.Orders); Assert.Equal(400m, r.OrderValue);
        Assert.Equal(3m, r.LinesPerOrder); Assert.Equal(200m, r.DropSize);
        Assert.Equal(7m, r.Collected);
        Assert.Equal(500m, r.Target);              // two days with visits
        Assert.Equal(80m, r.Achievement);
    }

    [Fact]
    public void Nothing_to_divide_by_shows_no_figure_rather_than_zero()
    {
        var r = Compute(7, "Rep", null, Array.Empty<PerfVisit>(), Array.Empty<PerfOrder>(), 0m);
        Assert.Null(r.StrikeRate); Assert.Null(r.Compliance); Assert.Null(r.LinesPerOrder); Assert.Null(r.DropSize); Assert.Null(r.Achievement);
    }

    [Fact]
    public void A_cancelled_order_is_worth_nothing_to_its_visit()
    {
        var live = new Dictionary<int, decimal> { [10] = 300m };
        Assert.Equal(300m, Achieved(new SalesRepVisit { SalesOrderID = 10, OrderTotal = 300m }, live));
        Assert.Equal(0m, Achieved(new SalesRepVisit { SalesOrderID = 11, OrderTotal = 250m }, live));
        Assert.Equal(0m, Achieved(new SalesRepVisit { SalesOrderID = null }, live));
    }

    [Fact]
    public void The_board_and_the_phone_count_live_orders_only()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy", "CrossBuy.csproj"))) dir = dir.Parent;
        var svc = File.ReadAllText(Path.Combine(dir!.FullName, "CrossBuy", "BL", "SalesRepRouteService.cs"));
        var api = File.ReadAllText(Path.Combine(dir.FullName, "CrossBuy", "Controllers", "Api", "RepApiController.cs"));
        Assert.Contains("v.ArrivedAt, Achieved(v, live)", svc);
        Assert.Contains("achieved = visits.Sum(v => SalesRepRouteService.Achieved(v, live))", api);
        Assert.DoesNotContain("achieved = visits.Sum(v => v.OrderTotal)", api);
    }

    [Theory]
    [InlineData("Approved", false, "customer withdrew", null)]
    [InlineData("Cancelled", false, "customer withdrew", "The sales order is already cancelled")]
    [InlineData("Closed", false, "customer withdrew", "The sales order has already been converted to an invoice")]
    [InlineData("Approved", true, "customer withdrew", SellingService.CancelDeliveredRefusal)]
    [InlineData("Approved", false, "  no  ", SellingService.CancelReasonRefusal)]
    [InlineData("Approved", false, null, SellingService.CancelReasonRefusal)]
    public void A_sales_order_is_cancelled_only_before_goods_leave_and_with_a_reason(string status, bool delivered, string? reason, string? refusal)
    {
        Assert.Equal(refusal, SellingService.CancelRefusal(status, delivered, reason));
        Assert.Equal(SellingService.CancelReasonRefusal, SellingService.CancelRefusal("Approved", false, new string('x', 401)));
    }

    [Fact]
    public void Cancelling_writes_the_reason_to_the_conversation_in_the_same_transaction_and_blocks_delivery()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy", "CrossBuy.csproj"))) dir = dir.Parent;
        var ctl = File.ReadAllText(Path.Combine(dir!.FullName, "CrossBuy", "Controllers", "InventoryController.cs"));
        var sell = File.ReadAllText(Path.Combine(dir.FullName, "CrossBuy", "BL", "SellingService.cs"));
        var at = ctl.IndexOf("public async Task<IActionResult> CancelSalesOrder(", StringComparison.Ordinal);
        Assert.True(at > 0);
        var body = ctl.Substring(at, ctl.IndexOf("Deliveries()", at, StringComparison.Ordinal) - at);
        var head = ctl.Substring(Math.Max(0, at - 200), 200);
        Assert.Contains("[ValidateAntiForgeryToken]", head);
        Assert.Contains("[InvPerm(\"doc\")]", head);
        var tx = body.IndexOf("ScopedTx.BeginOrJoinAsync", StringComparison.Ordinal);
        var cancel = body.IndexOf("CancelSalesOrderAsync", StringComparison.Ordinal);
        var comment = body.IndexOf("Comments.AddAsync", StringComparison.Ordinal);
        var commit = body.IndexOf("tx.CommitAsync", StringComparison.Ordinal);
        Assert.True(tx > 0 && tx < cancel && cancel < comment && comment < commit);
        Assert.Contains("\"A cancelled sales order cannot be delivered\"", sell);
    }
}
