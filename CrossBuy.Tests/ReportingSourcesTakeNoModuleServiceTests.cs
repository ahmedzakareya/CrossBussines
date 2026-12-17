using CrossBuy.BL.Reporting;
using CrossBuy.Models.Context;
using Xunit;

namespace CrossBuy.Tests
{
	// HyperDatasets.cs: a reporting data source that injects a module service makes the whole reporting pack unbuildable on
	// its own (ReportingDiWiringTests builds the pack alone). Three Accounting sources did: IssuedCheque and the income
	// statement by branch took ICurrencyRounding, the lease schedule took ILeaseService. They now take the context only:
	// amounts go out raw for the Viewer to round, and the lease schedule reads its own tables. DB-free: reflection only.
	public class ReportingSourcesTakeNoModuleServiceTests
	{
		[Theory]
		[InlineData(typeof(IssuedChequeDataSource))]
		[InlineData(typeof(BranchIncomeStatementDataSource))]
		[InlineData(typeof(LeaseScheduleDataSource))]
		public void The_accounting_source_takes_the_context_and_nothing_else(Type source)
		{
			var ctors = source.GetConstructors();
			Assert.Single(ctors);
			Assert.Equal(new[] { typeof(CrossDbContext) }, ctors[0].GetParameters().Select(p => p.ParameterType).ToArray());
		}
	}
}
