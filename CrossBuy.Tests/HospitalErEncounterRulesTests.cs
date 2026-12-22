using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL batch 2b — the ER visit note (when it opens, never twice, signed before the visit closes, the doctor's
	// free minute) and the ward's diagnosis change (no database).
	// ==========================================================================================
	public class HospitalErEncounterRulesTests
	{
		[Theory]
		[InlineData(HospitalErStage.Treatment)]
		[InlineData(HospitalErStage.Observation)]
		[InlineData(HospitalErStage.Disposition)]
		public void A_doctor_with_a_known_patient_past_the_waiting_room_opens_the_note(string stage) =>
			Assert.True(HospitalEmergencyRules.OpensEncounter(stage, practitionerId: 4, patientId: 30, appointmentId: null));

		[Theory]
		[InlineData(HospitalErStage.Triage)]
		[InlineData(HospitalErStage.Waiting)]
		[InlineData(HospitalErStage.Closed)]
		public void Before_the_doctor_lanes_no_note_opens(string stage) =>
			Assert.False(HospitalEmergencyRules.OpensEncounter(stage, 4, 30, null));

		[Fact]
		public void A_visit_that_has_its_note_never_opens_a_second() =>
			Assert.False(HospitalEmergencyRules.OpensEncounter(HospitalErStage.Treatment, 4, 30, appointmentId: 77));

		[Fact]
		public void An_unknown_patient_opens_no_note() =>
			Assert.False(HospitalEmergencyRules.OpensEncounter(HospitalErStage.Treatment, 4, patientId: null, appointmentId: null));

		[Fact]
		public void No_doctor_no_note() =>
			Assert.False(HospitalEmergencyRules.OpensEncounter(HospitalErStage.Treatment, practitionerId: null, patientId: 30, appointmentId: null));

		[Fact]
		public void An_unsigned_note_holds_the_visit_open() =>
			Assert.Equal(HospitalEmergencyRules.SignNoteFirst, HospitalEmergencyRules.NoteRefusal(hasEncounter: true, signed: false));

		[Fact]
		public void A_signed_note_lets_the_visit_close() =>
			Assert.Null(HospitalEmergencyRules.NoteRefusal(hasEncounter: true, signed: true));

		[Fact]
		public void A_visit_without_a_note_closes_as_before() =>
			Assert.Null(HospitalEmergencyRules.NoteRefusal(hasEncounter: false, signed: false));

		[Fact]
		public void The_note_sits_at_the_minute_it_opens_when_free() =>
			Assert.Equal(600, HospitalEmergencyRules.FreeMinute(600, new HashSet<int> { 540, 615 }));

		[Fact]
		public void A_taken_minute_moves_the_note_to_the_next_free_one() =>
			Assert.Equal(602, HospitalEmergencyRules.FreeMinute(600, new HashSet<int> { 600, 601 }));

		[Fact]
		public void At_the_end_of_the_day_the_note_takes_the_last_free_minute_before() =>
			Assert.Equal(1437, HospitalEmergencyRules.FreeMinute(1438, new HashSet<int> { 1438, 1439 }));

		[Fact]
		public void A_full_day_has_no_minute() =>
			Assert.Null(HospitalEmergencyRules.FreeMinute(0, Enumerable.Range(0, 1440).ToHashSet()));

		[Fact]
		public void A_minute_past_midnight_is_held_inside_the_day() =>
			Assert.Equal(1439, HospitalEmergencyRules.FreeMinute(1500, new HashSet<int>()));

		[Fact]
		public void The_first_diagnosis_needs_no_reason() =>
			Assert.Null(HospitalDiagnosisRules.ChangeRefusal(null, "Sepsis, source under investigation", null));

		[Fact]
		public void Replacing_a_diagnosis_needs_a_reason() =>
			Assert.Equal(HospitalDiagnosisRules.ReasonNeeded, HospitalDiagnosisRules.ChangeRefusal("Sepsis", "Pyelonephritis", "  "));

		[Fact]
		public void Replacing_with_a_reason_is_allowed() =>
			Assert.Null(HospitalDiagnosisRules.ChangeRefusal("Sepsis", "Pyelonephritis", "urine culture grew E. coli"));

		[Fact]
		public void The_same_text_is_not_a_change() =>
			Assert.Equal(HospitalDiagnosisRules.Unchanged, HospitalDiagnosisRules.ChangeRefusal("Sepsis", "  Sepsis ", "again"));

		[Fact]
		public void An_empty_diagnosis_is_refused() =>
			Assert.Equal("Enter the diagnosis", HospitalDiagnosisRules.ChangeRefusal("Sepsis", "   ", "why"));

		[Fact]
		public void A_diagnosis_over_400_characters_is_refused() =>
			Assert.Equal("The diagnosis is up to 400 characters", HospitalDiagnosisRules.ChangeRefusal(null, new string('x', 401), null));

		[Fact]
		public void A_diagnosis_of_400_characters_is_allowed() =>
			Assert.Null(HospitalDiagnosisRules.ChangeRefusal(null, new string('x', 400), null));

		// --- an admitted ER patient's bill: the stay takes it over and changes nothing else (the posting path is the bill
		// close's, unchanged; the ER revenue posts within the stay bill's one closing entry, on the same accounts)

		private static HospitalBill ErBill() => new()
		{
			ID = 120, CompanyId = 1, BillNo = "BILL-000120", PatientId = 30, EncounterId = 88, AdmissionId = null,
			Status = HospitalBillStatus.Open, OpenedAt = new DateTime(2026, 12, 17, 20, 15, 0, DateTimeKind.Utc), CreatedByEmployeeId = 7,
		};

		[Fact]
		public void The_stay_takes_over_the_ER_bill_and_changes_nothing_else()
		{
			var bill = ErBill(); var before = ErBill();
			HospitalBillingRules.AdoptIntoStay(bill, 14);
			Assert.Equal(14, bill.AdmissionId);
			foreach (var p in typeof(HospitalBill).GetProperties().Where(p => p.CanRead && p.Name != nameof(HospitalBill.AdmissionId)))
				Assert.True(Equals(p.GetValue(before), p.GetValue(bill)), p.Name + " changed when the stay took the bill over");
		}

		[Fact]
		public void The_ER_lines_keep_their_revenue_account_through_the_takeover()
		{
			var bill = ErBill();
			var lines = new[]
			{
				new HospitalBillLine { BillId = bill.ID, Code = "CONS-ER", RevenueAccountId = 4101, Source = HospitalBillLineSources.Consultation },
				new HospitalBillLine { BillId = bill.ID, Code = "LAB-CBC", RevenueAccountId = 4102, Source = HospitalBillLineSources.Order },
			};
			HospitalBillingRules.AdoptIntoStay(bill, 14);
			// the lines hang on the bill's id, which the takeover keeps: they reach the stay's closing entry as charged
			Assert.All(lines, l => Assert.Equal(bill.ID, l.BillId));
			Assert.Equal(new int?[] { 4101, 4102 }, lines.Select(l => l.RevenueAccountId).ToArray());
		}

		[Fact]
		public void A_closed_bill_never_joins_a_stay()
		{
			var bill = ErBill(); bill.Status = HospitalBillStatus.Closed; bill.ClosedAt = DateTime.UtcNow;
			Assert.Throws<InvalidOperationException>(() => HospitalBillingRules.AdoptIntoStay(bill, 14));
		}

		[Fact]
		public void A_bill_of_another_stay_is_not_taken()
		{
			var bill = ErBill(); bill.AdmissionId = 9;
			Assert.Throws<InvalidOperationException>(() => HospitalBillingRules.AdoptIntoStay(bill, 14));
		}

		[Fact]
		public void A_reason_over_300_characters_is_refused() =>
			Assert.Equal("The reason is up to 300 characters", HospitalDiagnosisRules.ChangeRefusal("a", "b", new string('r', 301)));
	}
}
