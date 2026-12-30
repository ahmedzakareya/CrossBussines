using System.Text.Json;
using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// SQL-205 (owner 2026-12-30) — the drawer is counted blind and closed by a supervisor.
	//
	// What must never happen: the cashier seeing, on a screen or in an answer, what the drawer should hold; a supervisor
	// seeing it before the count; a cashier closing their own shift, or a supervisor reviewing their own; a difference closed
	// with no reason, posted before the close or posted twice; money landing on a counted drawer; a count edited; the next
	// cashier being told what was left; a drawer taken by someone it was not left to, or twice.
	// ==========================================================================================
	public class HospitalCashierShiftTests
	{
		private static Dictionary<decimal, int> Notes(params (decimal D, int N)[] x) => x.ToDictionary(v => v.D, v => v.N);
		private static string Src(params string[] f)
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) { var p = Path.Combine(new[] { d.FullName, "CrossBuy" }.Concat(f).ToArray()); if (File.Exists(p)) return File.ReadAllText(p).Replace("\r\n", "\n"); }
			throw new FileNotFoundException(f[^1]);
		}
		private static string Service => Src("BL", "Hospital", "HospitalCashierShiftService.cs");
		private static string Body(string src, string from) { int a = src.IndexOf(from, StringComparison.Ordinal); Assert.True(a >= 0, from); int b = src.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal); return src[a..(b < 0 ? src.Length : b)]; }

		[Theory]
		[InlineData(HospitalShiftStatus.Open, false, false)]
		[InlineData(HospitalShiftStatus.Recount, false, false)]   // counted again: blind for the supervisor's own eyes too
		[InlineData(HospitalShiftStatus.Counted, false, true)]
		[InlineData(HospitalShiftStatus.Closed, false, true)]
		[InlineData(HospitalShiftStatus.Counted, true, false)]    // never one's own shift
		[InlineData(HospitalShiftStatus.Closed, true, false)]
		public void The_amounts_are_seen_only_after_the_count_and_never_on_ones_own_shift(string status, bool own, bool seen) => Assert.Equal(seen, HospitalShiftRules.AmountsSeen(status, own));

		[Fact]
		public void A_count_is_taken_once_and_its_leftover_is_within_it_and_has_a_taker()
		{
			var notes = Notes((20m, 3), (5m, 1), (1m, 4));
			Assert.Equal(69m, HospitalShiftRules.Total(notes));
			Assert.Null(HospitalShiftRules.RefuseCount(HospitalShiftStatus.Open, notes));
			Assert.Null(HospitalShiftRules.RefuseCount(HospitalShiftStatus.Recount, notes));
			Assert.Equal("This drawer is counted already: the supervisor reviews it", HospitalShiftRules.RefuseCount(HospitalShiftStatus.Counted, notes)!.Error);
			Assert.Equal("This shift is already closed", HospitalShiftRules.RefuseCount(HospitalShiftStatus.Closed, notes)!.Error);
			Assert.Equal("A count cannot be negative", HospitalShiftRules.RefuseCount(HospitalShiftStatus.Open, Notes((20m, -1)))!.Error);
			Assert.Equal("leftInDrawer", HospitalShiftRules.RefuseLeft(69.5m, 69m, 8)!.Field);
			Assert.Equal("leftInDrawer", HospitalShiftRules.RefuseLeft(-1m, 69m, 8)!.Field);
			Assert.Equal("handoverTo", HospitalShiftRules.RefuseLeft(20m, 69m, null)!.Field);
			Assert.Null(HospitalShiftRules.RefuseLeft(20m, 69m, 8));
			Assert.Null(HospitalShiftRules.RefuseLeft(0m, 69m, null));
			Assert.Equal((HospitalShiftCountKind.Cashier, HospitalShiftCountKind.Recount, HospitalShiftCountKind.Supervisor),
				(HospitalShiftRules.CountKind(HospitalShiftStatus.Open, true), HospitalShiftRules.CountKind(HospitalShiftStatus.Recount, true), HospitalShiftRules.CountKind(HospitalShiftStatus.Open, false)));
		}

		[Fact]
		public void A_supervisor_reviews_a_counted_shift_that_is_not_their_own()
		{
			Assert.Null(HospitalShiftRules.RefuseReview(HospitalShiftStatus.Counted, false));
			Assert.Equal("Another supervisor reviews and closes your own shift", HospitalShiftRules.RefuseReview(HospitalShiftStatus.Counted, true)!.Error);
			Assert.Equal("The drawer is not counted yet", HospitalShiftRules.RefuseReview(HospitalShiftStatus.Open, false)!.Error);
			Assert.Equal("The drawer is not counted yet", HospitalShiftRules.RefuseReview(HospitalShiftStatus.Recount, false)!.Error);
			Assert.Equal("This shift is already closed", HospitalShiftRules.RefuseReview(HospitalShiftStatus.Closed, false)!.Error);
		}

		[Fact]
		public void A_difference_needs_a_reason_and_posts_balanced_with_the_gap_found_at_the_take_over()
		{
			Assert.Equal((-1.125m, -1.125m), HospitalShiftRules.Difference(69m, 70.125m, null));
			Assert.Equal((0m, -2m), HospitalShiftRules.Difference(18m, 18m, -2m));
			Assert.Null(HospitalShiftRules.RefuseReason(0m, null, null));
			Assert.Equal("reason", HospitalShiftRules.RefuseReason(-1m, null, " ")!.Field);
			Assert.Equal("reason", HospitalShiftRules.RefuseReason(0m, -2m, null)!.Field);
			Assert.Equal("reason", HospitalShiftRules.RefuseReason(2m, -2m, null)!.Field);   // the two cancel out: still two differences
			Assert.Null(HospitalShiftRules.RefuseReason(-1m, null, "a wrong change"));
			Assert.Empty(HospitalShiftRules.Lines(0m, 101, 107));
			Assert.Equal(new[] { (107, 1.125m, 0m), (101, 0m, 1.125m) }, HospitalShiftRules.Lines(-1.125m, 101, 107).Select(l => (l.AccountId, l.Debit, l.Credit)).ToArray());
			Assert.Equal(new[] { (101, 10m, 0m), (107, 0m, 10m) }, HospitalShiftRules.Lines(10m, 101, 107).Select(l => (l.AccountId, l.Debit, l.Credit)).ToArray());
		}

		[Fact]
		public void What_the_cashier_is_given_has_no_field_for_the_cash_or_the_expected_amount()
		{
			string[] Names(Type t) => t.GetProperties().Select(p => p.Name).ToArray();
			Assert.Equal(new[] { "Id", "Desk", "CashierEmployeeId", "Status", "OpenedAt", "RecountNote", "NonCash", "CashReceipts", "Receipts" }, Names(typeof(HospitalShiftFace)));
			Assert.Equal(typeof(int), typeof(HospitalShiftFace).GetProperty("CashReceipts")!.PropertyType);   // a number of receipts, not an amount
			Assert.Equal(new[] { "ShiftId", "Desk", "FromEmployeeId", "CountedAt" }, Names(typeof(HospitalWaitingDrawer)));   // whose and when, never how much
			Assert.Contains("s.ByMethod.Where(m => m.Key != HospitalPaymentMethods.Cash)", Src("BL", "Hospital", "HospitalBillingService.cs"), StringComparison.Ordinal);
			var mine = Service[Service.IndexOf("public async Task<IReadOnlyList<HospitalCashierShift>> MineAsync(", StringComparison.Ordinal)..]; mine = mine[..mine.IndexOf(".ToListAsync(ct);", StringComparison.Ordinal)];
			foreach (var leak in new[] { "ExpectedCash", "Variance", "FloatVariance", "LeftInDrawer" }) Assert.DoesNotContain(leak, mine, StringComparison.Ordinal);
		}

		[Fact]
		public void Money_and_the_count_exclude_each_other_and_every_door_is_guarded()
		{
			static int Times(string s) => s.Split("HospitalShiftGuard.HoldOpenAsync(").Length - 1;
			Assert.Equal((1, 3, 1), (Times(Src("BL", "Hospital", "HospitalBillingService.cs")), Times(Src("BL", "Hospital", "HospitalDepositService.cs")), Times(Src("BL", "Hospital", "HospitalDispenseReturnService.cs"))));
			Assert.Contains("BeginTransactionAsync(ct);\n\t\t\tif (!await HospitalShiftGuard.HoldOpenAsync(", Src("BL", "Hospital", "HospitalBillingService.cs"), StringComparison.Ordinal);
			// the count and the close change the row only from the state they read
			Assert.Contains("x.ID == s.ID && x.Status == s.Status).ExecuteUpdateAsync(", Body(Service, "public async Task<HospitalResult> CountAsync("), StringComparison.Ordinal);
			Assert.Contains("x.Status == HospitalShiftStatus.Counted && x.CountedCash == s.CountedCash).ExecuteUpdateAsync(", Body(Service, "public async Task<HospitalResult> CloseAsync("), StringComparison.Ordinal);
		}

		[Fact]
		public void The_waiting_drawers_query_translates_and_asks_for_my_untaken_drawers_only()
		{
			using var db = new CrossDbContext(new DbContextOptionsBuilder<CrossDbContext>().UseSqlServer("Server=none.invalid;Database=none").Options);   // translated only: never opened
			var waiting = typeof(HospitalBillingService).GetMethod("Waiting", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
			var sql = ((IQueryable<HospitalCashierShift>)waiting.Invoke(null, new object[] { db.HospitalCashierShifts.Where(s => s.CompanyId == 1), 8 })!).ToQueryString();
			foreach (var part in new[] { "[HandoverToEmployeeId]", "[LeftInDrawer]", "NOT EXISTS (", "[TakenFromShiftId]" }) Assert.Contains(part, sql, StringComparison.Ordinal);
		}

		[Fact]
		public void The_supervisor_role_is_its_own_and_the_collection_report_is_theirs()
		{
			var a = Src("BL", "Hospital", "HospitalAccessService.cs");
			Assert.Contains("HospitalActions.CashSupervise => admin || cashSupervisor,", a, StringComparison.Ordinal);
			Assert.Contains("HospitalActions.Bill => admin || staff || reception || cashier,", a, StringComparison.Ordinal);   // it takes no money
			Assert.Contains("bool clinical = admin || staff || doctor || labTech || radiographer || pharmacist || nurse;", a, StringComparison.Ordinal);
			Assert.Contains(HospitalActions.CashSupervise, HospitalActions.All);
			Assert.Contains(HospitalRoles.HospitalCashSupervisor, HospitalRoles.All);
			Assert.Contains("HospitalReportPermissions.Cash => HospitalActions.CashSupervise,", Src("BL", "Reporting", "HospitalDocumentSources.cs"), StringComparison.Ordinal);
		}

		[Fact]
		public void The_cashiers_pages_carry_no_expected_amount_and_the_cashier_page_needs_the_cashiers_permission()
		{
			foreach (var f in new[] { "Cashier.cshtml", "_DrawerCount.cshtml", "_DeskHandover.cshtml", "FrontDesk.cshtml" })
			{
				var v = Src("Views", "Hospital", f);
				foreach (var leak in new[] { "shift.Expected", ".ExpectedCash", ".Variance", ".FloatVariance", "data-expected", "CashVariance", "CashExpected", "ByMethod", "LeftInDrawer)" })
					Assert.False(v.Contains(leak, StringComparison.Ordinal), f + " carries " + leak);
			}
			var c = Src("Controllers", "HospitalController.Billing.cs");
			Assert.Contains("[HttpGet(\"Cashier\")]\n\t\t[HospitalPerm(HospitalActions.Bill)]", c.Replace("\r\n", "\n"), StringComparison.Ordinal);
			Assert.Contains("[HttpGet(\"CashierReview\")]\n\t\t[HospitalPerm(HospitalActions.CashSupervise)]", c.Replace("\r\n", "\n"), StringComparison.Ordinal);
		}

		[Fact]
		public void The_tables_are_read_in_the_shape_their_slices_create()
		{
			var model = HospitalSliceParity.Model(HospitalBillingModel.Configure);
			var sql = HospitalSliceParity.Slice("hospital_h6_billing.sql") + Environment.NewLine + HospitalSliceParity.Slice("hospital_cashier_shift_review.sql");
			HospitalSliceParity.ColumnsMatch(model, sql, typeof(HospitalCashierShift), "HospitalCashierShifts");
			HospitalSliceParity.NamesItsTable(model, sql, typeof(HospitalShiftCount), "HospitalShiftCounts");
			HospitalSliceParity.ColumnsMatch(model, sql, typeof(HospitalShiftCount), "HospitalShiftCounts");
		}
	}
}
