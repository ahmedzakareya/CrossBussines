using CrossBuy.BL;
using Xunit;

namespace CrossBuy.Tests;

// GAPS §19 PHASE 1 (van sales): which warehouse a phone order comes from. No database, no host.
public class Section19RepVanTests
{
    [Theory]
    [InlineData(null, null, null)]     // no van, nothing asked: the order's own default
    [InlineData(null, 9, 9)]           // the rep's van
    [InlineData(4, 9, 4)]              // the phone named a warehouse: it wins
    [InlineData(0, 9, 9)]              // 0 is "nothing asked"
    [InlineData(4, null, 4)]
    public void A_phone_order_comes_out_of_the_reps_van_unless_another_warehouse_was_named(int? requested, int? van, int? expected) =>
        Assert.Equal(expected, SalesRepVanService.PickWarehouse(requested, van));

    [Fact]
    public void The_van_type_is_a_fixed_code() => Assert.Equal("Van", WarehouseService.VanType);
}
