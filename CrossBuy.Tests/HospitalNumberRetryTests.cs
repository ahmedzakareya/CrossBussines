using System;
using System.Linq;
using CrossBuy.BL.Hospital;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static CrossBuy.Tests.Security21PhaseZeroTests;

namespace CrossBuy.Tests
{
	// Load test round 2 (2026-12-29): ten desks writing at once lost 2 registrations and 2 payments to a running-number
	// clash, and signed 8 visits with NO BILL. DB-free: the clash test and source pins on the three number sites.
	public class HospitalNumberRetryTests
	{
		private static DbUpdateException Refusal(string text) => new("save failed", new Exception(text));

		[Fact]
		public void A_clash_is_the_named_unique_index_only()
		{
			var bill = Refusal("Cannot insert duplicate key row in object 'dbo.HospitalBills' with unique index 'UX_HospitalBills_No'.");
			Assert.True(HospitalNumberRetry.IsClash(bill, HospitalNumberRetry.BillNoIndex));
			Assert.False(HospitalNumberRetry.IsClash(bill, HospitalNumberRetry.ReceiptIndex));
			var visit = Refusal("Cannot insert duplicate key row in object 'dbo.HospitalBills' with unique index 'UX_HospitalBills_Encounter'.");
			Assert.False(HospitalNumberRetry.IsClash(visit, HospitalNumberRetry.BillNoIndex));
			Assert.True(HospitalNumberRetry.Attempts >= 8);
		}

		private const string Billing = "CrossBuy/BL/Hospital/HospitalBillingService.cs";

		[Fact]
		public void Every_new_bill_and_receipt_takes_a_new_number_on_a_clash()
		{
			var text = Source.Read(Billing).Replace("\r\n", "\n");
			// three bill openers and one receipt: none saves a new numbered row without the retry
			Assert.Equal(3, Source.Count(text, "await SaveNewBillAsync(ctx, bill, ct)"));
			Assert.Contains("HospitalNumberRetry.SaveAsync(_db, HospitalNumberRetry.ReceiptIndex", text);
			Assert.Contains("HospitalNumberRetry.SaveAsync(_db, HospitalNumberRetry.BillNoIndex", text);
		}

		[Fact]
		public void A_visit_is_never_signed_without_its_bill()
		{
			var body = Source.Body(Billing, "public async Task<HospitalBill?> EncounterBillAsync(").Replace("\r\n", "\n");
			Assert.Contains("if (other == null) throw;", body);
		}

		[Fact]
		public void A_file_number_clash_retries_and_any_other_refusal_is_thrown()
		{
			var text = Source.Read("CrossBuy/BL/Hospital/HospitalPatientService.cs").Replace("\r\n", "\n");
			Assert.Contains("when (attempt < HospitalNumberRetry.Attempts)", text);
			Assert.Contains("if (!HospitalNumberRetry.IsClash(ex, HospitalNumberRetry.MrnIndex)) throw;", text);
		}
	}
}
