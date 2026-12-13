using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// Dental phase 0a: a received lab case becomes the lab's supplier bill, once, and only when it can be.
	public class HospitalDentalLabBillingTests
	{
		static readonly DateTime Got = new(2026, 12, 13, 9, 0, 0);

		[Fact]
		public void A_received_case_with_a_supplier_and_an_account_is_billable()
			=> Assert.Null(HospitalDentalLabBillingRules.BillRefusal(Got, 35m, null, 4, 900));

		[Theory]
		[InlineData(true, false, 35, true, true, HospitalDentalLabBillingRules.AlreadyBilled)]
		[InlineData(false, false, 35, true, true, HospitalDentalLabBillingRules.NotReceived)]
		[InlineData(false, true, 0, true, true, HospitalDentalLabBillingRules.NoCost)]
		[InlineData(false, true, 35, false, true, HospitalDentalLabBillingRules.NoSupplier)]
		[InlineData(false, true, 35, true, false, HospitalDentalLabBillingRules.NoAccount)]
		public void Each_missing_piece_is_named(bool billed, bool received, int cost, bool supplier, bool account, string expected)
			=> Assert.Equal(expected, HospitalDentalLabBillingRules.BillRefusal(received ? Got : null, cost, billed ? 77 : null, supplier ? 4 : null, account ? 900 : null));

		[Fact]
		public void Unbilled_is_received_work_with_a_cost_and_no_bill()
		{
			Assert.True(HospitalDentalLabBillingRules.Unbilled(Got, 35m, null));
			Assert.False(HospitalDentalLabBillingRules.Unbilled(null, 35m, null));    // still at the lab
			Assert.False(HospitalDentalLabBillingRules.Unbilled(Got, 0m, null));      // nothing to owe
			Assert.False(HospitalDentalLabBillingRules.Unbilled(Got, 35m, 77));       // billed
		}

		[Fact]
		public void The_bill_line_names_the_case_and_the_work()
		{
			var c = new HospitalDentalLabCase { CaseNo = "LC-0007", CaseType = "Crown", Teeth = "26", Material = "Zirconia" };
			Assert.Equal("Dental lab LC-0007 · Crown · tooth 26 · Zirconia", HospitalDentalLabBillingRules.LineText(c));
			c.Teeth = null;
			Assert.Equal("Dental lab LC-0007 · Crown · Zirconia", HospitalDentalLabBillingRules.LineText(c));
		}

		[Fact]
		public void The_slice_adds_the_three_columns_it_is_named_for()
		{
			var dir = AppContext.BaseDirectory;
			string? path = null;
			for (var d = new DirectoryInfo(dir); d != null && path == null; d = d.Parent)
			{
				var p = Path.Combine(d.FullName, "CrossBuy", "deploy", "sql", "hospital_dental_p0a_lab_billing.sql");
				if (File.Exists(p)) path = p;
			}
			Assert.NotNull(path);
			var sql = File.ReadAllText(path!);
			Assert.Contains("ALTER TABLE dbo.HospitalDentalLabs ADD VendorId int NULL", sql);
			Assert.Contains("ALTER TABLE dbo.HospitalDentalLabCases ADD PurchaseInvoiceId int NULL", sql);
			Assert.Contains("ALTER TABLE dbo.HospitalBillingSettings ADD DentalLabExpenseAccountId int NULL", sql);
		}
	}
}
