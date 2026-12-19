using CrossBuy.BL;
using CrossBuy.Controllers.Api;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Context.Inventory;
using Xunit;

namespace CrossBuy.Tests;

// GAPS §19 PHASE 0 (sales reps): who may collect, the item's own tax rate, visits worked on their own day and closed one
// way, and the collection and order paths pinned to one transaction. No database, no host.
public class Section19RepPhase0Tests
{
    private static string Src(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy", "CrossBuy.csproj"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName, "CrossBuy" }.Concat(parts).ToArray()));
    }

    [Theory]
    [InlineData(true, AccountingSettings.RepCollectPay, false, true)]       // "pay" always may (today)
    [InlineData(false, AccountingSettings.RepCollectPay, true, false)]      // default: a route alone is not enough
    [InlineData(false, null, true, false)]                                   // no settings row = the default
    [InlineData(false, AccountingSettings.RepCollectOwnRoute, true, true)]   // the company's choice: his own route
    [InlineData(false, AccountingSettings.RepCollectOwnRoute, false, false)] // ... and only his own route
    public void Who_may_collect_is_pay_or_the_companys_own_route_choice(bool pay, string? choice, bool onRoute, bool expected)
        => Assert.Equal(expected, RepApiController.MayCollect(pay, choice, onRoute));

    [Fact]
    public void An_item_is_taxed_at_its_own_active_vat_rate_and_otherwise_at_the_default()
    {
        var active = new Dictionary<int, decimal> { [3] = 0m, [4] = 5m };
        Assert.Equal(0m, RepApiController.RateFor(3, active, 14m));    // an exempt item stays exempt
        Assert.Equal(5m, RepApiController.RateFor(4, active, 14m));
        Assert.Equal(14m, RepApiController.RateFor(9, active, 14m));   // an inactive or foreign code: the default
        Assert.Equal(14m, RepApiController.RateFor(null, active, 14m));
    }

    [Fact]
    public void A_visit_is_worked_on_its_own_day_with_a_short_grace_after_midnight()
    {
        var day = new DateTime(2026, 12, 19);
        Assert.True(SalesRepRouteService.IsWorkable(day, day.AddHours(15)));
        Assert.True(SalesRepRouteService.IsWorkable(day, day.AddDays(1).AddHours(SalesRepRouteService.GraceHours - 1)));
        Assert.False(SalesRepRouteService.IsWorkable(day, day.AddDays(1).AddHours(SalesRepRouteService.GraceHours)));
        Assert.False(SalesRepRouteService.IsWorkable(day, day.AddDays(2)));
        Assert.False(SalesRepRouteService.IsWorkable(day.AddDays(1), day.AddHours(10)));   // tomorrow's visit, today
        Assert.True(SalesRepRouteService.IsClosed(SalesRepVisit.Done));
        Assert.True(SalesRepRouteService.IsClosed(SalesRepVisit.Skipped));
        Assert.False(SalesRepRouteService.IsClosed(SalesRepVisit.Arrived));
    }

    [Fact]
    public void Collections_and_orders_are_recorded_by_the_server_in_one_transaction()
    {
        var api = Src("Controllers", "Api", "RepApiController.cs");
        // the typed "collected" endpoint writes nothing any more
        var gone = api[api.IndexOf("public async Task<IActionResult> Collected(int id", StringComparison.Ordinal)..];
        gone = gone[..gone.IndexOf("public sealed class CollectDto", StringComparison.Ordinal)];
        Assert.Contains("Status410Gone", gone);
        Assert.DoesNotContain("RecordCollectionAsync", gone);

        string Body(string signature)
        {
            var i = api.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(i > 0, signature);
            var next = api.IndexOf("[Http", i, StringComparison.Ordinal);
            return next > 0 ? api[i..next] : api[i..];
        }
        foreach (var body in new[] { Body("public async Task<IActionResult> Collect("), Body("public async Task<IActionResult> Cheque(") })
        {
            Assert.Contains("CollectRightAsync(dto.CustomerId, ct)", body);
            Assert.Contains("ThresholdRefusalAsync(", body);
            Assert.Contains("ScopedTx.BeginOrJoinAsync(_db)", body);
            Assert.Contains("DateTime.Today", body);
            Assert.True(body.IndexOf("RecordCollectionAsync", StringComparison.Ordinal) < body.IndexOf("tx.CommitAsync()", StringComparison.Ordinal));
        }
        var order = Body("public async Task<IActionResult> Order(");
        Assert.Contains("ReplayAsync(ctx.CompanyId, key, ct)", order);
        Assert.Contains("so.RepEmployeeID = ctx.EmployeeId;", order);
        Assert.Contains("ScopedTx.BeginOrJoinAsync(_db)", order);
        Assert.Contains("CheckWorkableAsync(", order);
        Assert.DoesNotContain("StartsWith(\"1101\")", api);
        Assert.DoesNotContain("Math.Round(net * vat / 100m, 3)", api);

        // the generic receipt door applies the screen's threshold too
        var acc = Src("Controllers", "Api", "AccountingApiController.cs");
        var receipt = acc[acc.IndexOf("public async Task<IActionResult> CreateReceipt(", StringComparison.Ordinal)..];
        receipt = receipt[..receipt.IndexOf("[HttpGet", StringComparison.Ordinal)];
        Assert.Contains("AccountingApproval.NeedsChief(", receipt);
    }
}
