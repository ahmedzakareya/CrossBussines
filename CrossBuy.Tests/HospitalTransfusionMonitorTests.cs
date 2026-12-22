using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// SQL-125: watching a transfusion — the BCSH minimum per bag (before the start within the hour, 15 minutes after it,
	// after the end within the hour) and a suspected reaction that stops the bag. Pure: no database.
	public class HospitalTransfusionMonitorTests
	{
		private static readonly DateTime Start = new(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
		private static HospitalTransfusionCheckInput Set(string phase, int? rr = 16, params string[] signs) =>
			new() { Phase = phase, Pulse = 82, SystolicBp = 124, DiastolicBp = 76, TempC = 37.1m, RespRate = rr, Symptoms = signs.ToList() };

		[Fact]
		public void Each_set_holds_what_the_guideline_asks()
		{
			Assert.Null(HospitalTransfusionRules.Refusal(Set(HospitalTransfusionPhase.Before)));
			Assert.Equal(HospitalTransfusionRules.NeedResp, HospitalTransfusionRules.Refusal(Set(HospitalTransfusionPhase.Before, rr: null)));      // respiration before the start
			Assert.Null(HospitalTransfusionRules.Refusal(Set(HospitalTransfusionPhase.Start15, rr: null)));                                         // not at 15 minutes
			Assert.Null(HospitalTransfusionRules.Refusal(Set(HospitalTransfusionPhase.End, rr: null)));                                             // nor after the end
			Assert.Equal(HospitalTransfusionRules.NeedResp, HospitalTransfusionRules.Refusal(Set(HospitalTransfusionPhase.Reaction, null, HospitalTransfusionSymptom.Rash)));
			var noBp = Set(HospitalTransfusionPhase.End); noBp.DiastolicBp = null;
			Assert.Equal(HospitalTransfusionRules.NeedBp, HospitalTransfusionRules.Refusal(noBp));
			var noTemp = Set(HospitalTransfusionPhase.Start15); noTemp.TempC = null;
			Assert.Equal(HospitalTransfusionRules.NeedTemp, HospitalTransfusionRules.Refusal(noTemp));
			var hot = Set(HospitalTransfusionPhase.Start15); hot.TempC = 47m;
			Assert.Equal("Temperature must be 30 to 45 °C", HospitalTransfusionRules.Refusal(hot));                                               // the ward's own ranges
			Assert.Equal(HospitalTransfusionRules.ChoosePhase, HospitalTransfusionRules.Refusal(Set("Later")));
		}

		[Fact]
		public void A_reaction_names_what_the_patient_shows_and_stops_a_running_bag()
		{
			Assert.Equal(HospitalTransfusionRules.NeedSign, HospitalTransfusionRules.Refusal(Set(HospitalTransfusionPhase.Reaction)));
			Assert.Equal(HospitalTransfusionRules.NeedSign, HospitalTransfusionRules.Refusal(Set(HospitalTransfusionPhase.Reaction, 18, "Itch")));
			Assert.Equal(HospitalTransfusionRules.NeedNote, HospitalTransfusionRules.Refusal(Set(HospitalTransfusionPhase.Reaction, 18, HospitalTransfusionSymptom.Other)));
			var ok = Set(HospitalTransfusionPhase.Reaction, 18, HospitalTransfusionSymptom.Shivering, HospitalTransfusionSymptom.Shivering, HospitalTransfusionSymptom.LoinPain);
			Assert.Null(HospitalTransfusionRules.Refusal(ok));
			Assert.Equal(new[] { "Shivering", "LoinPain" }, ok.Symptoms);
			var routine = Set(HospitalTransfusionPhase.Start15, 16, HospitalTransfusionSymptom.Rash);
			Assert.Null(HospitalTransfusionRules.Refusal(routine));
			Assert.Null(routine.Symptoms);                                                                                                          // signs only at a reaction
			Assert.True(HospitalTransfusionRules.Stops(HospitalTransfusionPhase.Reaction, null));
			Assert.False(HospitalTransfusionRules.Stops(HospitalTransfusionPhase.Reaction, Start.AddHours(2)));                                     // already ended: stays as it ended
			Assert.False(HospitalTransfusionRules.Stops(HospitalTransfusionPhase.Start15, null));
		}

		[Fact]
		public void Each_set_is_taken_at_its_time_once()
		{
			var none = Array.Empty<(string, DateTime)>();
			Assert.Null(HospitalTransfusionRules.WhenRefusal(HospitalTransfusionPhase.Before, null, null, none, Start));
			Assert.Equal(HospitalTransfusionRules.AfterStart, HospitalTransfusionRules.WhenRefusal(HospitalTransfusionPhase.Before, Start, null, none, Start.AddMinutes(1)));
			Assert.Equal(HospitalTransfusionRules.Already, HospitalTransfusionRules.WhenRefusal(HospitalTransfusionPhase.Before, null, null, new[] { ("Before", Start.AddMinutes(-30)) }, Start));
			Assert.Null(HospitalTransfusionRules.WhenRefusal(HospitalTransfusionPhase.Before, null, null, new[] { ("Before", Start.AddMinutes(-90)) }, Start));   // an old set no longer counts
			Assert.Equal(HospitalTransfusionRules.StartFirst, HospitalTransfusionRules.WhenRefusal(HospitalTransfusionPhase.Start15, null, null, none, Start));
			Assert.Null(HospitalTransfusionRules.WhenRefusal(HospitalTransfusionPhase.Start15, Start, null, none, Start.AddMinutes(16)));
			Assert.Equal(HospitalTransfusionRules.HasEnded, HospitalTransfusionRules.WhenRefusal(HospitalTransfusionPhase.Start15, Start, Start.AddMinutes(10), none, Start.AddMinutes(16)));
			Assert.Equal(HospitalTransfusionRules.EndFirst, HospitalTransfusionRules.WhenRefusal(HospitalTransfusionPhase.End, Start, null, none, Start.AddHours(2)));
			Assert.Equal(HospitalTransfusionRules.Already, HospitalTransfusionRules.WhenRefusal(HospitalTransfusionPhase.End, Start, Start.AddHours(2), new[] { ("End", Start.AddHours(2.5)) }, Start.AddHours(2.6)));
			Assert.Equal(HospitalTransfusionRules.StartFirst, HospitalTransfusionRules.WhenRefusal(HospitalTransfusionPhase.Reaction, null, null, none, Start));
			Assert.Null(HospitalTransfusionRules.WhenRefusal(HospitalTransfusionPhase.Reaction, Start, null, new[] { ("Reaction", Start.AddMinutes(5)) }, Start.AddMinutes(20)));   // again if it comes again
		}

		public static IEnumerable<object?[]> Plans() => new[]
		{
			// started, ended (minutes from Start), taken, now  →  before | 15 min | after
			new object?[] { null, null, "", -20, "Due|Waiting|Waiting" },
			new object?[] { null, null, "Before@-30", -20, "Done|Waiting|Waiting" },
			new object?[] { 0, null, "Before@-30", 10, "Done|Waiting|Waiting" },
			new object?[] { 0, null, "Before@-75", 10, "Missed|Waiting|Waiting" },     // more than an hour before the start
			new object?[] { 0, null, "", 20, "Missed|Due|Waiting" },
			new object?[] { 0, null, "Before@-10,Start15@16", 90, "Done|Done|Waiting" },
			new object?[] { 0, 150, "Before@-10,Start15@16", 170, "Done|Done|Due" },
			new object?[] { 0, 150, "Before@-10,Start15@16", 211, "Done|Done|Missed" },  // more than an hour after the end
			new object?[] { 0, 150, "Before@-10,Start15@16,End@180", 300, "Done|Done|Done" },
			new object?[] { 0, 10, "Before@-10", 30, "Done|Missed|Due" },               // stopped before 15 minutes: that set can no longer be taken
			new object?[] { 0, 1, "Before@-10", 3, "Done|Missed|Due" },                 // ... even while the fifteenth minute has not come yet
		};

		[Theory, MemberData(nameof(Plans))]
		public void The_board_shows_where_each_set_stands(int? started, int? ended, string taken, int now, string expect)
		{
			DateTime? At(int? m) => m is int x ? Start.AddMinutes(x) : null;
			var t = taken.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('@')).Select(p => (p[0], Start.AddMinutes(int.Parse(p[1]))));
			var plan = HospitalTransfusionRules.Plan(At(started), At(ended), t, Start.AddMinutes(now));
			Assert.Equal(new[] { "Before", "Start15", "End" }, plan.Select(p => p.Phase));
			Assert.Equal(expect, string.Join("|", plan.Select(p => p.State)));
		}

		[Fact]
		public void The_table_and_the_columns_match_their_slice()
		{
			var model = HospitalSliceParity.Model(HospitalBloodBankModel.Configure);
			var sql = HospitalSliceParity.Slice("hospital_transfusion_checks.sql");
			HospitalSliceParity.NamesItsTable(model, sql, typeof(HospitalTransfusionCheck), "HospitalTransfusionChecks");
			HospitalSliceParity.ColumnsMatch(model, sql, typeof(HospitalTransfusionCheck), "HospitalTransfusionChecks");
			Assert.Equal(new[] { "HospitalBloodUnits", "HospitalPatients" }, HospitalSliceParity.CheckedPrerequisites(sql).OrderBy(x => x));
			foreach (var p in HospitalTransfusionPhase.All) Assert.Contains($"'{p}'", sql);
			Assert.Contains("CHECK (Phase <> 'Reaction' OR Symptoms IS NOT NULL)", sql);
			Assert.All(HospitalTransfusionSymptom.All, s => Assert.True(s.Length <= 12));
			Assert.True(string.Join(",", HospitalTransfusionSymptom.All).Length <= 120);   // every sign at once still fits the column
		}
	}
}
