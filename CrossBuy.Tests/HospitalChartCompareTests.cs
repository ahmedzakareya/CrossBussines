using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// Dental phase 1: chart compare's rules. DB-free (no test database: owner's rule).
	public class HospitalChartCompareTests
	{
		private static readonly DateTime From = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc), To = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
		private static DateTime D(int month, int day) => new(2026, month, day, 9, 0, 0, DateTimeKind.Utc);

		private static HospitalDentalFinding M(int id, int tooth, string status, DateTime recorded, string? work = null, string? surfaces = null,
			DateTime? completed = null, DateTime? voided = null, int? planLine = null) =>
			new() { ID = id, Tooth = tooth, Status = status, Work = work, Surfaces = surfaces, RecordedAt = recorded, CompletedAt = completed, VoidedAt = voided, PlanLineId = planLine };

		[Fact]
		public void A_mark_recorded_after_the_first_day_is_added()
		{
			var c = Assert.Single(HospitalChartCompareRules.Compare(new[] { M(1, 16, HospitalDentalMark.Condition, D(10, 5), surfaces: "O") }, From, To));
			Assert.Equal((16, (string?)null, HospitalDentalMark.Condition, D(10, 5)), (c.Tooth, c.Before, c.After, c.At));
		}

		[Fact]
		public void Planned_work_completed_since_shows_its_state_moving()
		{
			// planned in August from a plan, done in November: planned on that day, completed today
			var c = Assert.Single(HospitalChartCompareRules.Compare(new[] {
				M(2, 36, HospitalDentalMark.Completed, D(8, 10), HospitalToothWork.RootCanal, completed: D(11, 20), planLine: 7) }, From, To));
			Assert.Equal((HospitalDentalMark.Planned, HospitalDentalMark.Completed, D(11, 20)), (c.Before, c.After, c.At));
		}

		[Fact]
		public void A_mark_taken_off_since_is_listed_as_removed()
		{
			var c = Assert.Single(HospitalChartCompareRules.Compare(new[] {
				M(3, 46, HospitalDentalMark.Existing, D(7, 1), HospitalToothWork.Crown, voided: D(10, 2)) }, From, To));
			Assert.Equal((HospitalDentalMark.Existing, (string?)null, D(10, 2)), (c.Before, c.After, c.At));
		}

		[Fact]
		public void Unchanged_marks_and_marks_made_and_taken_off_inside_the_interval_are_not_listed()
		{
			var marks = new[] {
				M(4, 11, HospitalDentalMark.Existing, D(6, 1), HospitalToothWork.Crown),                       // the same on both days
				M(5, 21, HospitalDentalMark.Condition, D(9, 10), surfaces: "M", voided: D(9, 11)),              // made in error and taken off
				M(6, 31, HospitalDentalMark.Condition, D(12, 5), surfaces: "D"),                                  // after the later day
				M(7, 41, HospitalDentalMark.Condition, D(5, 1), surfaces: "B", voided: D(8, 1)) };               // gone before the first day
			Assert.Empty(HospitalChartCompareRules.Compare(marks, From, To));
		}

		[Fact]
		public void Work_done_without_a_plan_was_a_condition_on_that_day()
		{
			// recorded as found in July, done in October with no plan line: a condition then, completed now (H180's AsOf)
			var c = Assert.Single(HospitalChartCompareRules.Compare(new[] {
				M(8, 26, HospitalDentalMark.Completed, D(7, 3), HospitalToothWork.Crown, completed: D(10, 9)) }, From, To));
			Assert.Equal((HospitalDentalMark.Condition, HospitalDentalMark.Completed), (c.Before, c.After));
		}

		[Fact]
		public void Changes_come_tooth_by_tooth_then_in_time()
		{
			var list = HospitalChartCompareRules.Compare(new[] {
				M(9, 46, HospitalDentalMark.Condition, D(10, 1), surfaces: "O"), M(10, 16, HospitalDentalMark.Condition, D(11, 1), surfaces: "O"),
				M(11, 16, HospitalDentalMark.Condition, D(9, 15), surfaces: "M") }, From, To);
			Assert.Equal(new[] { 11, 10, 9 }, list.Select(c => c.MarkId));
		}
	}
}
