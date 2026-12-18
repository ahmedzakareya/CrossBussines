using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests.Hr
{
	// ============================================================================================
	// §8 PHASE 0 item 4 (2026-12-17): the payroll entry recorded no poster. AccountingController passed userId: null to
	// the payroll post, disbursement and remittance, so the journal's CreatedBy and the PayrollPosted event's
	// ByEmployeeId were empty. Pinned on the source: no payroll money action may pass a null user again.
	// ============================================================================================
	public class HrPayrollPosterRecordedTests
	{
		private static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "Controllers"))) d = d.Parent;
			Assert.NotNull(d);
			return d!.FullName;
		}

		private static string Controller() => File.ReadAllText(Path.Combine(Root(), "CrossBuy", "Controllers", "AccountingController.cs"));

		[Theory]
		[InlineData("PostPayrollRunAsync")] [InlineData("DisbursePayrollAsync")] [InlineData("RemitStatutoryAsync")] [InlineData("ReversePayrollRunAsync")]
		public void Every_payroll_money_action_passes_the_signed_in_employee(string call)
		{
			var calls = Regex.Matches(Controller(), @"_posting\." + call + @"\(([^;]*)\);");
			Assert.NotEmpty(calls);
			foreach (Match m in calls)
			{
				Assert.DoesNotMatch(@",\s*null\s*$", m.Groups[1].Value);
				Assert.Contains("_access.CurrentEmployeeId()", m.Groups[1].Value);
			}
		}
	}
}
