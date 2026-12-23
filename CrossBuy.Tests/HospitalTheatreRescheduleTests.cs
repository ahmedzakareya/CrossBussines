using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL — case four: a planned case moves to another theatre, day or time, with no database. Only a planned case
	// moves, with a reason, somewhere it is not already; the move's line says when, from where to where, who and why,
	// and a long note keeps its newest line. (The booking's own checks a move runs again are HospitalTheatreTests'.)
	// ==========================================================================================
	public class HospitalTheatreRescheduleTests
	{
		private static readonly DateTime Day = new(2026, 12, 23);
		private static readonly (int, DateTime, int, int) From = (15, Day, 810, 90);

		[Theory]
		[InlineData(HospitalSurgeryStatus.InProgress)]
		[InlineData(HospitalSurgeryStatus.Done)]
		[InlineData(HospitalSurgeryStatus.Cancelled)]
		public void Only_a_planned_case_moves(string status) =>
			Assert.Equal(HospitalTheatreRules.MoveOnlyPlanned, HospitalTheatreRules.RescheduleRefusal(status, From, (16, Day, 870, 90), "OR1 is occupied"));

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("   ")]
		public void A_move_says_why(string? reason) =>
			Assert.Equal(HospitalTheatreRules.MoveNeedsReason, HospitalTheatreRules.RescheduleRefusal(HospitalSurgeryStatus.Planned, From, (16, Day, 870, 90), reason));

		[Fact]
		public void The_same_place_and_time_is_not_a_move() =>
			Assert.Equal(HospitalTheatreRules.MoveSameSlot, HospitalTheatreRules.RescheduleRefusal(HospitalSurgeryStatus.Planned, From, (15, Day.AddHours(9), 810, 90), "why"));

		[Theory]
		[InlineData(16, 0, 810, 90)]    // another theatre
		[InlineData(15, 1, 810, 90)]    // another day
		[InlineData(15, 0, 870, 90)]    // another time
		[InlineData(15, 0, 810, 120)]   // a longer list
		public void Any_change_of_place_or_time_moves(int room, int days, int start, int minutes) =>
			Assert.Null(HospitalTheatreRules.RescheduleRefusal(HospitalSurgeryStatus.Planned, From, (room, Day.AddDays(days), start, minutes), "OR1 is occupied"));

		[Fact]
		public void The_line_says_when_from_where_to_where_who_and_why()
		{
			var line = HospitalTheatreRules.MoveLine(new DateTime(2026, 12, 23, 14, 40, 0), "OR1", Day, 810, "OR2", Day, 885, "Ahmed Zakarya", " OR1 is occupied ");
			Assert.Equal("⇄ 2026-12-23 14:40 · OR1 2026-12-23 13:30 → OR2 2026-12-23 14:45 · Ahmed Zakarya · OR1 is occupied", line);
			Assert.DoesNotContain("· ·", HospitalTheatreRules.MoveLine(Day, "OR1", Day, 0, "OR2", Day, 60, null, "why"));
		}

		[Theory]
		[InlineData(0, "00:00")]
		[InlineData(65, "01:05")]
		[InlineData(1439, "23:59")]
		public void A_minute_of_the_day_reads_as_a_clock(int minute, string clock) => Assert.Equal(clock, HospitalTheatreRules.Clock(minute));

		[Fact]
		public void The_note_keeps_what_it_had_and_its_newest_line()
		{
			Assert.Equal("line", HospitalTheatreRules.AppendNote(null, "line"));
			Assert.Equal("fasting from midnight\nline", HospitalTheatreRules.AppendNote("fasting from midnight  ", "line"));
			var full = HospitalTheatreRules.AppendNote(new string('x', 995), "the newest line", 1000);
			Assert.Equal(1000, full.Length);
			Assert.EndsWith("\nthe newest line", full);
		}
	}
}
