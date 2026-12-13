using CrossBuy.BL;
using Xunit;

namespace CrossBuy.Tests
{
	// =================================================================================================
	// THE RULES THE PURCHASING REPORT COUNTS BY.
	//
	// These are pure predicates on a row, deliberately, so they can be pinned without a database —
	// and they need pinning, because each one encodes a fact about this schema that is NOT obvious
	// from the field it reads:
	//
	//   · "Received" is a STATUS THAT LAGS. PurchaseOrder.Status only reaches "Received" when every
	//     line is complete, so an order with nine of ten cartons in sits at "Approved" and looks
	//     exactly like one where nothing has arrived. Anything that counts "what is still coming"
	//     from the status alone is wrong, and wrong in the direction that hides a problem.
	//
	//   · "Late" is not "old". An order with no expected date can never be late however long it
	//     sits, because there is no date to pass — counting those as late would invent a supplier
	//     failure out of a blank field.
	//
	//   · CouldInvoice mirrors ProcurementService.ConvertToInvoiceAsync. If that writer's
	//     preconditions change and this does not, the report will count orders as ready that the
	//     act then refuses — a plan that passes and then fails, which is the exact trap the
	//     transfer act fell into once already.
	// =================================================================================================
	public sealed class PurchasingBoardRulesTests
	{
		private static PurchOrderRow Row(
			string status = "Approved", decimal ordered = 10, decimal received = 0,
			DateTime? expected = null, bool anyReceipt = false) =>
			new(1, "PO-1", new DateTime(2026, 1, 1), expected,
				7, "مورد", "Supplier", status, 100m, ordered, received, anyReceipt);

		private static readonly DateTime Today = new(2026, 12, 5);

		// ---- what is still coming ----------------------------------------------------------------

		[Fact]
		public void A_half_delivered_order_is_still_open_even_though_its_status_says_approved()
		{
			var r = Row(status: "Approved", ordered: 10, received: 9, anyReceipt: true);
			Assert.True(r.Open);
			Assert.Equal(1m, r.Outstanding);
		}

		[Fact]
		public void An_order_with_every_line_in_is_not_open()
		{
			Assert.False(Row(status: "Received", ordered: 10, received: 10).Open);
			Assert.False(Row(status: "Approved", ordered: 10, received: 10).Open);
		}

		[Theory]
		[InlineData("Cancelled")]
		[InlineData("Closed")]
		public void A_cancelled_or_invoiced_order_is_waiting_on_nobody(string status)
		{
			var r = Row(status: status, ordered: 10, received: 0);
			Assert.False(r.Open);
		}

		// ---- who is late --------------------------------------------------------------------------

		[Fact]
		public void An_order_with_no_delivery_date_is_never_late_however_old()
		{
			var r = Row(expected: null, ordered: 10, received: 0);
			Assert.True(r.Open);
			Assert.False(r.Late(Today));
			Assert.Equal(0, r.DaysLate(Today));
		}

		[Fact]
		public void Late_is_counted_from_the_promised_date()
		{
			var r = Row(expected: new DateTime(2026, 11, 30), ordered: 10, received: 0);
			Assert.True(r.Late(Today));
			Assert.Equal(5, r.DaysLate(Today));
		}

		[Fact]
		public void An_order_due_later_is_not_late()
		{
			Assert.False(Row(expected: new DateTime(2026, 12, 31)).Late(Today));
		}

		[Fact]
		public void A_fully_received_order_past_its_date_is_not_late()
		{
			// It arrived. The date it arrived on is a supplier-performance question, not an
			// outstanding one, and listing it as late would send somebody to chase goods they have.
			var r = Row(status: "Received", ordered: 10, received: 10, expected: new DateTime(2026, 1, 1));
			Assert.False(r.Late(Today));
		}

		// ---- what can become an invoice -------------------------------------------------------------

		[Theory]
		[InlineData("Approved", true)]
		[InlineData("Received", true)]
		[InlineData("Closed", false)]
		[InlineData("Cancelled", false)]
		[InlineData("Draft", false)]
		public void CouldInvoice_matches_the_writers_own_preconditions(string status, bool expected)
		{
			// ProcurementService.ConvertToInvoiceAsync: refuses Closed, refuses Cancelled, and
			// requires "Approved" or "Received". If that list moves, this test is where it is
			// noticed — not in a plan that says "ready" and then fails after the confirmation.
			Assert.Equal(expected, Row(status: status).CouldInvoice);
		}

		[Fact]
		public void Invoiced_and_cancelled_are_distinguished_rather_than_lumped_together()
		{
			// They read very differently to the person asking: one is finished, the other was
			// abandoned, and "no invoiceable order" would be an unhelpful answer to both.
			Assert.True(Row(status: "Closed").Invoiced);
			Assert.False(Row(status: "Closed").Cancelled);
			Assert.True(Row(status: "Cancelled").Cancelled);
			Assert.False(Row(status: "Cancelled").Invoiced);
		}

		// ---- the arithmetic that must not go negative ------------------------------------------------

		[Fact]
		public void Over_receipt_does_not_produce_a_negative_outstanding()
		{
			// Receiving more than was ordered happens — a supplier ships a full carton against a
			// part order. The outstanding quantity is zero, not minus two, and a negative here
			// would subtract from the company's total value still to arrive.
			var r = Row(ordered: 10, received: 12, anyReceipt: true);
			Assert.Equal(0m, r.Outstanding);
		}
	}
}
