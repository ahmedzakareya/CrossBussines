using CrossBuy.BL;
using Xunit;

namespace CrossBuy.Tests;

// GAPS §19 PHASE 1: the rep's daily cash handover, its pure rule. No database, no host.
public class Section19RepCashHandoverTests
{
    private static readonly IReadOnlySet<int> Receiving = new HashSet<int> { 4, 1051 };

    [Theory]
    [InlineData(100.0, 100.0, 4, null, null)]                 // all of it
    [InlineData(100.0, 60.0, 4, "short by 40", null)]          // a shortage stays on the box
    [InlineData(100.0, 0.0, 4, null, "amount")]
    [InlineData(100.0, null, 4, null, "amount")]
    [InlineData(100.0, 100.001, 4, null, "amount")]          // more than the rep holds
    [InlineData(100.0, 50.0, 1053, null, "toAccountId")]       // not a receiving account (e.g. another rep's box)
    [InlineData(100.0, 50.0, null, null, "toAccountId")]
    public void The_handover_rule(double balance, double? counted, int? to, string? notes, string? field)
    {
        var r = RepCashHandoverService.Check((decimal)balance, counted == null ? null : (decimal)counted, to, Receiving, notes);
        Assert.Equal(field, r?.Field);
    }

    [Fact]
    public void Notes_over_200_characters_are_refused_under_their_field()
    {
        Assert.Equal("notes", RepCashHandoverService.Check(10m, 5m, 4, Receiving, new string('x', 201))?.Field);
        Assert.Equal(RepCashHandoverService.AmountOverBalance, RepCashHandoverService.Check(10m, 11m, 4, Receiving, null)?.Message);
    }

    [Fact]
    public void Receiving_posts_through_the_existing_cash_transfer_and_the_screens_are_guarded()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy", "CrossBuy.csproj"))) dir = dir.Parent;
        var svc = File.ReadAllText(Path.Combine(dir!.FullName, "CrossBuy", "BL", "RepCashHandoverService.cs"));
        var ctl = File.ReadAllText(Path.Combine(dir.FullName, "CrossBuy", "Controllers", "AccountingController.RepCash.cs"));
        var acc = File.ReadAllText(Path.Combine(dir.FullName, "CrossBuy", "Controllers", "AccountingController.cs"));
        Assert.Contains("banks.TransferAsync(", svc);                       // one writer: the existing transfer
        Assert.DoesNotContain("JournalEntries.Add", svc);
        Assert.Contains("[AccPerm(\"pay\")]", ctl);
        Assert.Contains("[ValidateAntiForgeryToken]", ctl);
        var at = acc.IndexOf("public async Task<IActionResult> SetCashBoxCustodian(", StringComparison.Ordinal);
        Assert.True(at > 0);
        var head = acc.Substring(at - 200, 200);
        Assert.Contains("[ValidateAntiForgeryToken]", head);
        Assert.Contains("AccPerm(\"manage\")", head);
    }
}
