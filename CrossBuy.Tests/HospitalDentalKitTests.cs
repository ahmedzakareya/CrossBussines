using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// Dental phase 0b: a done procedure's kit leaves the dental store once; an undone one comes back, value-exact.
	public class HospitalDentalKitTests
	{
		static readonly DateTime At = new(2026, 12, 13, 10, 0, 0);
		const string Done = HospitalDentalLineStatus.Completed;

		[Fact]
		public void A_done_line_with_a_kit_and_a_store_issues()
			=> Assert.Null(HospitalDentalKitRules.IssueRefusal(Done, null, true, true, 3));

		[Theory]
		[InlineData(Done, true, true, true, 3, HospitalDentalKitRules.AlreadyIssued)]
		[InlineData(HospitalDentalLineStatus.Planned, false, true, true, 3, HospitalDentalKitRules.NotDone)]
		[InlineData(Done, false, false, true, 3, HospitalDentalKitRules.NoKit)]
		[InlineData(Done, false, true, false, 3, HospitalDentalKitRules.NoStore)]
		[InlineData(Done, false, true, true, 0, HospitalDentalKitRules.NoComponents)]
		public void Each_reason_is_named(string status, bool issued, bool kit, bool store, int lines, string expected)
			=> Assert.Equal(expected, HospitalDentalKitRules.IssueRefusal(status, issued ? At : null, kit, store, lines));

		[Fact]
		public void What_left_comes_back_at_the_cost_it_left_at()
		{
			var back = HospitalDentalKitRules.ToReturn(new[]
			{
				(ItemId: 10, WarehouseId: 3, Direction: (short)-1, Qty: 2m, Value: 1.5m),    // gloves: 2 at 0.750
				(ItemId: 11, WarehouseId: 3, Direction: (short)-1, Qty: 1m, Value: 4.125m),  // composite
			});
			Assert.Equal(2, back.Count);
			Assert.Contains(back, b => b.ItemId == 10 && b.Qty == 2m && b.UnitCost == 0.75m);
			Assert.Contains(back, b => b.ItemId == 11 && b.Qty == 1m && b.UnitCost == 4.125m);
		}

		[Fact]
		public void What_already_came_back_is_not_returned_twice()
		{
			var moves = new[]
			{
				(ItemId: 10, WarehouseId: 3, Direction: (short)-1, Qty: 2m, Value: 1.5m),
				(ItemId: 10, WarehouseId: 3, Direction: (short)1, Qty: 2m, Value: 1.5m),     // returned by an earlier undo
				(ItemId: 10, WarehouseId: 3, Direction: (short)-1, Qty: 2m, Value: 1.6m),    // issued again when redone
			};
			var back = HospitalDentalKitRules.ToReturn(moves);
			Assert.Single(back);
			Assert.Equal(2m, back[0].Qty);
			Assert.Equal(0.8m, back[0].UnitCost);   // the second issue's cost, not the first's
			Assert.Empty(HospitalDentalKitRules.ToReturn(moves.Take(2)));
		}

		[Fact]
		public void The_dental_store_is_a_unit_the_slice_allows()
		{
			var s = HospitalSliceParity.Slice("hospital_dental_p0b_kits.sql");
			Assert.Contains("'Dental'", s);
			foreach (var u in HospitalKitUnits.All) Assert.Contains("'" + u + "'", s);   // the rebuilt CHECK keeps every unit before it
			Assert.Contains("ALTER TABLE dbo.HospitalDentalPlanLines ADD KitIssuedAt datetime2 NULL", s);
		}
	}
}
