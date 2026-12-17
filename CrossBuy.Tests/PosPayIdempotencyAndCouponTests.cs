using CrossBuy.BL;
using CrossBuy.Models.Context.Pos;
using Xunit;

namespace CrossBuy.Tests
{
	// SYSTEM-GAPS-MASTER §11 0.1 and 0.2 (owner's yes, 2026-12-16). DB-free: no test here opens a connection.
	//   0.1 - a multi-tender pay re-checks "is the order still open" INSIDE its transaction under an update lock, and
	//         carries the lane's pay token, so two pays of one order post one invoice.
	//   0.2 - the invoice lines carry the coupon's share of each line, so revenue + VAT equals what the order charged.
	// The lock itself (a second UPDLOCK on the same row waits) was proved separately on local CrossBuyDB2 inside a
	// rolled-back transaction; these tests pin the code that uses it.
	public class PosPayIdempotencyAndCouponTests
	{
		// ---- 0.2: the coupon reaches the invoice ----------------------------------------------------------------

		[Fact]
		public void The_invoice_discount_is_the_line_discount_plus_its_coupon_share()
		{
			var l = new PosOrderLine { Qty = 2, UnitPrice = 5m, DiscountAmount = 1m, CouponDiscount = 0.75m };
			Assert.Equal(1.75m, PosOrderService.InvoiceDiscountOf(l));
		}

		[Fact]
		public void A_line_without_a_coupon_invoices_its_own_discount_unchanged()
		{
			var l = new PosOrderLine { Qty = 3, UnitPrice = 2m, DiscountAmount = 0.5m, CouponDiscount = 0m };
			Assert.Equal(0.5m, PosOrderService.InvoiceDiscountOf(l));
		}

		// The order total exactly as RecomputeAsync prices it, and the invoice exactly as ReceivableService builds it
		// (line net = Qty*UnitPrice - DiscountAmount, VAT per line), both at 3 decimals (KWD).
		private static decimal R(decimal v) => Math.Round(v, 3, MidpointRounding.AwayFromZero);

		private static decimal OrderGrand(IEnumerable<PosOrderLine> lines)
		{
			decimal sub = 0, tax = 0;
			foreach (var l in lines) { var net = R(l.Qty * l.UnitPrice - l.DiscountAmount - l.CouponDiscount); sub += net; tax += R(net * l.TaxRate / 100m); }
			return sub + tax;
		}

		private static (decimal revenue, decimal vat) Invoice(IEnumerable<PosOrderLine> lines, Func<PosOrderLine, decimal> discountOf)
		{
			decimal revenue = 0, vat = 0;
			foreach (var l in lines) { var net = R(l.Qty * l.UnitPrice - discountOf(l)); revenue += net; vat += R(net * l.TaxRate / 100m); }
			return (revenue, vat);
		}

		private static List<PosOrderLine> CouponBasket() => new()
		{
			new PosOrderLine { Qty = 2, UnitPrice = 1.250m, DiscountAmount = 0m,    CouponDiscount = 0.333m, TaxRate = 5m },
			new PosOrderLine { Qty = 1, UnitPrice = 3.900m, DiscountAmount = 0.200m, CouponDiscount = 0.667m, TaxRate = 5m },
			new PosOrderLine { Qty = 3, UnitPrice = 0.450m, DiscountAmount = 0m,    CouponDiscount = 0m,     TaxRate = 0m },
		};

		[Fact]
		public void A_couponed_basket_posts_revenue_plus_vat_equal_to_the_order_total()
		{
			var basket = CouponBasket();
			var (revenue, vat) = Invoice(basket, PosOrderService.InvoiceDiscountOf);
			Assert.Equal(OrderGrand(basket), revenue + vat);
		}

		[Fact]
		public void Without_the_coupon_share_the_invoice_overstates_the_sale()
		{
			// The defect this closes: the old call passed DiscountAmount alone, so the invoice came out larger than
			// the tenders that were meant to settle it.
			var basket = CouponBasket();
			var (revenue, vat) = Invoice(basket, l => l.DiscountAmount);
			Assert.True(revenue + vat > OrderGrand(basket));
		}

		[Fact]
		public void Both_full_pay_paths_build_invoice_lines_with_the_coupon_share()
		{
			var src = PosSource.Code("BL", "PosOrderService.cs");
			foreach (var method in new[] { "PayAsync(", "PayTendersAsync(" })
			{
				var body = PosSource.BodyOf(src, "public async Task<(bool ok, string? error, int? invoiceId)> " + method);
				Assert.Contains("AppendSaleLinesAsync(", body);
				Assert.Contains("InvoiceDiscountOf(l)", body);
				Assert.DoesNotContain("l.Qty, l.DiscountAmount, revenue", body);
			}
		}

		// ---- 0.2 follow-on: split bills and returns (owner's yes, 2026-12-16) -------------------------------------

		// One bill as PaySplitByItemAsync prices it (BillGrand, no service charge): each allocated quantity carries its
		// pro-rated share of the line's discount.
		private static decimal BillGrand(IEnumerable<(PosOrderLine l, decimal qty)> bill, Func<PosOrderLine, decimal, decimal> discOf)
		{
			decimal sub = 0, tax = 0;
			foreach (var (l, qty) in bill) { var net = R(qty * l.UnitPrice - discOf(l, qty)); sub += net; tax += R(net * l.TaxRate / 100m); }
			return R(sub + tax);
		}

		private static decimal Shared(PosOrderLine l, decimal qty) => PosOrderService.ProRatedInvoiceDiscount(l, qty, R);

		private static List<List<(PosOrderLine, decimal)>> SplitInTwo(List<PosOrderLine> b) => new()
		{
			new() { (b[0], 1m), (b[1], 1m) },
			new() { (b[0], 1m), (b[2], 3m) },
		};

		[Fact]
		public void A_split_paid_coupon_basket_bills_the_order_total_with_only_a_rounding_residual()
		{
			// PaySplitByItemAsync puts (order total - sum of bills) on the largest bill as a «Rounding adjustment».
			// With the coupon carried, that residual is pure rounding: at most a fils per line.
			var basket = CouponBasket();
			var residual = OrderGrand(basket) - SplitInTwo(basket).Sum(b => BillGrand(b, Shared));
			Assert.True(Math.Abs(residual) <= 0.003m, $"residual {residual}");
		}

		[Fact]
		public void Without_the_coupon_share_a_split_hides_the_coupon_in_a_fake_rounding_line()
		{
			var basket = CouponBasket();
			var residual = OrderGrand(basket) - SplitInTwo(basket).Sum(b => BillGrand(b, (l, q) => R(l.DiscountAmount * q / l.Qty)));
			Assert.True(residual < -0.5m, $"residual {residual}");   // about the coupon plus its VAT
		}

		[Fact]
		public void Returning_a_whole_couponed_sale_refunds_no_more_than_was_paid()
		{
			var basket = CouponBasket();
			var refund = BillGrand(basket.Select(l => (l, l.Qty)), Shared);
			Assert.Equal(OrderGrand(basket), refund);
		}

		[Fact]
		public void Returning_a_couponed_sale_one_unit_at_a_time_never_refunds_more_than_was_paid()
		{
			var basket = CouponBasket();
			decimal refunded = 0;
			foreach (var l in basket) for (int i = 0; i < (int)l.Qty; i++) refunded += BillGrand(new[] { (l, 1m) }, Shared);
			Assert.True(refunded <= OrderGrand(basket) + 0.003m, $"refunded {refunded} of {OrderGrand(basket)}");
		}

		[Fact]
		public void The_pro_rated_share_includes_the_coupon()
		{
			var l = new PosOrderLine { Qty = 4, UnitPrice = 1m, DiscountAmount = 0.4m, CouponDiscount = 0.8m };
			Assert.Equal(0.3m, PosOrderService.ProRatedInvoiceDiscount(l, 1m, R));
		}

		[Fact]
		public void Split_bills_take_their_share_through_the_coupon_aware_helper()
		{
			var split = PosSource.BodyOf(PosSource.Code("BL", "PosOrderService.cs"),
				"public async Task<(bool ok, string? error, List<int> invoiceIds)> PaySplitByItemAsync(");
			Assert.Equal(2, split.Split("ProRatedInvoiceDiscount(l, a.Qty, R)").Length - 1);   // the bill price and the invoice line
			Assert.DoesNotContain("l.DiscountAmount * a.Qty", split);
		}

		[Fact]
		public void Returns_take_their_share_through_the_coupon_aware_helper()
		{
			var ret = PosSource.BodyOf(PosSource.Code("BL", "PosOrderService.cs"),
				"public async Task<(bool ok, string? error, int? returnId)> ReturnOrderLinesAsync(");
			Assert.Contains("ProRatedInvoiceDiscount(l, a.Qty, R)", ret);
			Assert.DoesNotContain("l.DiscountAmount * a.Qty", ret);
		}

		// ---- 0.1: one pay per order -------------------------------------------------------------------------------

		[Fact]
		public void The_claim_takes_an_update_lock_on_that_order_row_only()
		{
			var sql = PosPayLock.ClaimSql(4711);
			Assert.Contains("dbo.PosOrders WITH (UPDLOCK, ROWLOCK)", sql.Format);
			Assert.Equal(1, sql.ArgumentCount);
			Assert.Equal(4711, sql.GetArgument(0));     // a parameter, never spliced into the text
			Assert.DoesNotContain("4711", sql.Format);
		}

		[Fact]
		public void The_open_check_runs_inside_the_transaction_before_the_invoice_is_built()
		{
			var body = PosSource.BodyOf(PosSource.Code("BL", "PosOrderService.cs"),
				"public async Task<(bool ok, string? error, int? invoiceId)> PayTendersAsync(");
			int tx = body.IndexOf("ScopedTx.BeginOrJoinAsync(", StringComparison.Ordinal);
			int claim = body.IndexOf("ClaimOpenOrderAsync(", StringComparison.Ordinal);
			int invoice = body.IndexOf("CreateSalesInvoiceAsync(", StringComparison.Ordinal);
			Assert.True(tx > 0, "no transaction");
			Assert.True(claim > tx, "the open check must run inside the transaction");
			Assert.True(invoice > claim, "the open check must run before the invoice is built");
		}

		[Fact]
		public void The_claim_reads_the_status_fresh_after_taking_the_lock()
		{
			var body = PosSource.BodyOf(PosSource.Code("BL", "PosOrderService.cs"), "private async Task<bool> ClaimOpenOrderAsync(");
			int lockAt = body.IndexOf("PosPayLock.ClaimSql(", StringComparison.Ordinal);
			int readAt = body.IndexOf("AsNoTracking()", StringComparison.Ordinal);
			Assert.True(lockAt > 0 && readAt > lockAt, "lock first, then an untracked status read");
			Assert.Contains("== \"Open\"", body);
		}

		[Fact]
		public void The_pay_token_row_is_written_inside_the_transaction_and_a_duplicate_returns_the_winner()
		{
			var body = PosSource.BodyOf(PosSource.Code("BL", "PosOrderService.cs"),
				"public async Task<(bool ok, string? error, int? invoiceId)> PayTendersAsync(");
			int add = body.IndexOf("HyperPayTokens.Add(", StringComparison.Ordinal);
			int commit = body.IndexOf("tx.CommitAsync(", StringComparison.Ordinal);
			Assert.True(add > body.IndexOf("CreateSalesInvoiceAsync(", StringComparison.Ordinal) && add < commit);
			Assert.Contains("IsHyperPayTokenDuplicate(ex)", body);
			Assert.True(body.IndexOf("PriorPayAsync(", StringComparison.Ordinal) < body.IndexOf("ScopedTx.BeginOrJoinAsync(", StringComparison.Ordinal),
				"a resubmit with a known token answers before any work starts");
		}

		[Fact]
		public void Both_hyper_lane_pays_pass_the_lane_token()
		{
			var body = PosSource.BodyOf(PosSource.Code("Controllers", "HyperPosController.cs"), "public async Task<IActionResult> Pay(");
			var calls = body.Split("PayTendersAsync(").Skip(1).Select(c => c[..c.IndexOf(';')]).ToList();
			Assert.Equal(2, calls.Count);
			Assert.All(calls, c => Assert.Contains("idempotencyToken: CrossBuy.BL.PosPayLock.TokenOf(payToken)", c));
		}

		[Theory]
		[InlineData(null, null)]
		[InlineData("", null)]
		[InlineData("   ", null)]
		[InlineData(" 7f3c9a2e-0b41-4d6f-9c1e-2a5b8d0e6f13 ", "7f3c9a2e-0b41-4d6f-9c1e-2a5b8d0e6f13")]
		public void A_token_is_trimmed_and_blank_means_none(string? raw, string? expected)
			=> Assert.Equal(expected, PosPayLock.TokenOf(raw));

		[Fact]
		public void A_token_the_column_cannot_hold_is_dropped_not_truncated()
		{
			Assert.Equal(new string('a', 64), PosPayLock.TokenOf(new string('a', 64)));
			Assert.Null(PosPayLock.TokenOf(new string('a', 65)));
		}
	}

	// Reads the CrossBuy source the tests were built against: the nearest folder above the test binary that holds
	// CrossBuy/<path> (the repository root in the tree). Comment lines are stripped so prose about a call can never satisfy an assertion about the call.
	internal static class PosSource
	{
		public static string Code(params string[] path)
		{
			var rel = Path.Combine(new[] { "CrossBuy" }.Concat(path).ToArray());
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, rel))) dir = dir.Parent;
			Assert.NotNull(dir);
			var text = File.ReadAllText(Path.Combine(dir!.FullName, rel));
			return string.Join("\n", text.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
		}

		// From the signature to the next member declaration at the same indentation (tab-indented class members).
		public static string BodyOf(string source, string signature)
		{
			int start = source.IndexOf(signature, StringComparison.Ordinal);
			Assert.True(start >= 0, signature + " not found");
			var next = System.Text.RegularExpressions.Regex.Match(source[(start + signature.Length)..], @"\n\t\t(public|private|internal|protected) ");
			return next.Success ? source.Substring(start, signature.Length + next.Index) : source[start..];
		}
	}
}
