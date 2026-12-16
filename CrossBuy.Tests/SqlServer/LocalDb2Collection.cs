using Xunit;

namespace CrossBuy.Tests.SqlServer;

// The tests that write to the local CrossBuyDB2 (CROSSBUY_TEST_LOCAL_DB2) run one after another. Each holds its rows in an
// open transaction until it rolls back, and they reach the same plain accounts of company 1; side by side, one waits out
// the other's LOCK_TIMEOUT and fails for a reason that is not its own.
[CollectionDefinition(Name)]
public sealed class LocalDb2Collection
{
    public const string Name = "Local CrossBuyDB2, one at a time";
}
