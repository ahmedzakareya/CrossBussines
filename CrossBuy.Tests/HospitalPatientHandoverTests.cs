using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	/// SQL-131: the structured patient handover (I-PASS) - the outgoing nurse writes it, a nurse of the next shift accepts
	/// it by saying back what they took over. DATABASE-FREE: the rules, the model and the slice.
	public sealed class HospitalPatientHandoverTests
	{
		private const int Giver = 40, Taker = 41;
		private static readonly DateTime Day22 = new(2026, 12, 22);

		private static HospitalPatientHandover Given(string shift = HospitalShift.Day) => new()
		{ ID = 1, ShiftDate = Day22, Shift = shift, Severity = HospitalHandoverSeverity.Watcher, Summary = "Day 2 after appendectomy", Contingency = "Fever above 38.5: call the surgeon", GivenByEmployeeId = Giver };

		[Fact]
		public void A_handover_needs_the_severity_and_the_summary()
		{
			Assert.Equal(HospitalHandoverRules.ChooseSeverity, HospitalHandoverRules.Refusal(null, "x", "y"));
			Assert.Equal(HospitalHandoverRules.ChooseSeverity, HospitalHandoverRules.Refusal("Dying", "x", "y"));
			Assert.Equal(HospitalHandoverRules.WriteSummary, HospitalHandoverRules.Refusal(HospitalHandoverSeverity.Stable, "  ", null));
			Assert.Null(HospitalHandoverRules.Refusal(HospitalHandoverSeverity.Stable, "Comfortable, eating", null));
		}

		[Theory]
		[InlineData(HospitalHandoverSeverity.Watcher)]
		[InlineData(HospitalHandoverSeverity.Unstable)]
		public void A_patient_on_watch_or_unstable_needs_the_plan_if_they_worsen(string severity)
		{
			Assert.Equal(HospitalHandoverRules.WriteContingency, HospitalHandoverRules.Refusal(severity, "Summary", null));
			Assert.Equal(HospitalHandoverRules.WriteContingency, HospitalHandoverRules.Refusal(severity, "Summary", " "));
			Assert.Null(HospitalHandoverRules.Refusal(severity, "Summary", "Call the doctor on call"));
		}

		[Fact]
		public void Once_accepted_the_handover_is_the_record_and_cannot_change()
		{
			var h = Given();
			Assert.Null(HospitalHandoverRules.EditRefusal(null));
			Assert.Null(HospitalHandoverRules.EditRefusal(h));
			h.AcceptedAt = Day22.AddHours(15); h.Synthesis = "Watching the temperature";
			Assert.Equal(HospitalHandoverRules.Accepted, HospitalHandoverRules.EditRefusal(h));
		}

		[Fact]
		public void The_next_shift_accepts_it_once_in_its_own_words_and_never_the_giver()
		{
			var h = Given(HospitalShift.Day);
			Assert.Equal(HospitalHandoverRules.NotGiven, HospitalHandoverRules.AcceptRefusal(null, Taker, "x", Day22, HospitalShift.Evening));
			Assert.Equal(HospitalHandoverRules.OwnHandover, HospitalHandoverRules.AcceptRefusal(h, Giver, "x", Day22, HospitalShift.Evening));
			Assert.Equal(HospitalHandoverRules.WriteSynthesis, HospitalHandoverRules.AcceptRefusal(h, Taker, " ", Day22, HospitalShift.Evening));
			Assert.Null(HospitalHandoverRules.AcceptRefusal(h, Taker, "Watching the temperature", Day22, HospitalShift.Evening));
			h.AcceptedAt = Day22.AddHours(15); h.Synthesis = "Watching the temperature";
			Assert.Equal(HospitalHandoverRules.Accepted, HospitalHandoverRules.AcceptRefusal(h, Taker, "again", Day22, HospitalShift.Evening));
		}

		[Fact]
		public void Only_the_shift_that_follows_accepts_it()
		{
			var h = Given(HospitalShift.Day);
			Assert.Equal(HospitalHandoverRules.NotNextShift, HospitalHandoverRules.AcceptRefusal(h, Taker, "x", Day22, HospitalShift.Day));      // its own shift
			Assert.Equal(HospitalHandoverRules.NotNextShift, HospitalHandoverRules.AcceptRefusal(h, Taker, "x", Day22, HospitalShift.Night));    // a shift later
			Assert.Equal(HospitalHandoverRules.NotNextShift, HospitalHandoverRules.AcceptRefusal(h, Taker, "x", Day22.AddDays(1), HospitalShift.Evening));
			var night = Given(HospitalShift.Night);
			Assert.Null(HospitalHandoverRules.AcceptRefusal(night, Taker, "x", Day22.AddDays(1), HospitalShift.Day));   // the night of the 22nd hands over to the day of the 23rd
		}

		[Fact]
		public void The_shift_before_each_shift()
		{
			Assert.Equal((Day22.AddDays(-1), HospitalShift.Night), HospitalHandoverRules.Previous(Day22, HospitalShift.Day));
			Assert.Equal((Day22, HospitalShift.Day), HospitalHandoverRules.Previous(Day22, HospitalShift.Evening));
			Assert.Equal((Day22, HospitalShift.Evening), HospitalHandoverRules.Previous(Day22, HospitalShift.Night));
		}

		// ---- the model against its slice ----

		private static string Sql => HospitalSliceParity.Slice("hospital_patient_handover.sql");   // read when a slice test runs
		private static Microsoft.EntityFrameworkCore.Metadata.IModel Model() => HospitalSliceParity.Model(HospitalNursingModel.Configure);

		[Fact]
		public void The_model_reads_the_table_its_slice_creates_column_for_column()
		{
			HospitalSliceParity.NamesItsTable(Model(), Sql, typeof(HospitalPatientHandover), "HospitalPatientHandovers");
			HospitalSliceParity.ColumnsMatch(Model(), Sql, typeof(HospitalPatientHandover), "HospitalPatientHandovers");
		}

		[Fact]
		public void One_handover_per_patient_per_shift_in_model_and_slice()
		{
			var ix = Model().FindEntityType(typeof(HospitalPatientHandover))!.GetIndexes().Single(i => i.GetDatabaseName() == "UX_HospitalPatientHandovers_Shift");
			Assert.True(ix.IsUnique);
			Assert.Equal("CompanyId,AdmissionId,ShiftDate,Shift", string.Join(",", ix.Properties.Select(p => p.Name)));
			Assert.Contains("CREATE UNIQUE INDEX UX_HospitalPatientHandovers_Shift ON dbo.HospitalPatientHandovers (CompanyId, AdmissionId, ShiftDate, Shift);", Sql);
		}

		[Fact]
		public void The_slice_allows_only_the_known_shifts_and_severities_and_checks_its_prerequisites()
		{
			Assert.Contains("CHECK (Shift IN ('Day','Evening','Night'))", Sql);
			Assert.Contains($"CHECK (Severity IN ('{string.Join("','", HospitalHandoverSeverity.All)}'))", Sql);
			Assert.Contains("THROW 52761", Sql);
			HospitalSliceParity.CheckedPrerequisites(Sql);
		}
	}
}
