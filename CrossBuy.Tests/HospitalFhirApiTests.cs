using System.Text.Json.Nodes;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL H248 — the FHIR R4 clinical read API's resources. What must never happen: a patient without the MRN; a
	// stay shown finished while open; a result without its value, range or interpretation; a report without its
	// accession; an allergy list lost line by line; a search bundle whose count disagrees with its entries.
	// ==========================================================================================
	public class HospitalFhirApiTests
	{
		private static readonly HospitalPatient P = new() { ID = 25, Mrn = "MRN-25", Name = "سارة علي", NameEn = "Sara Ali", Sex = HospitalPatientSex.Female, BirthDate = new DateTime(1990, 3, 4), Allergies = "Penicillin\nLatex", Phone = "+96550000000" };

		[Fact]
		public void A_patient_carries_identifiers_both_names_and_demographics()
		{
			var r = HospitalFhirResources.Patient(P);
			Assert.Equal("25", r["id"]!.GetValue<string>());
			Assert.Equal("MRN-25", r["identifier"]![0]!["value"]!.GetValue<string>());
			Assert.Equal("Sara Ali", r["name"]![0]!["text"]!.GetValue<string>());
			Assert.Equal("سارة علي", r["name"]![1]!["text"]!.GetValue<string>());
			Assert.Equal("female", r["gender"]!.GetValue<string>());
			Assert.Equal("1990-03-04", r["birthDate"]!.GetValue<string>());
		}

		[Fact]
		public void A_stay_is_in_progress_until_discharged()
		{
			var a = new HospitalAdmission { ID = 11, PatientId = 25, Status = HospitalAdmissionStatus.Active, AdmittedAt = new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc), Diagnosis = "Pneumonia" };
			var e = HospitalFhirResources.Encounter(a);
			Assert.Equal("in-progress", e["status"]!.GetValue<string>());
			Assert.Equal("IMP", e["class"]!["code"]!.GetValue<string>());
			Assert.Equal("2026-11-20T08:00:00Z", e["period"]!["start"]!.GetValue<string>());
			Assert.Null(e["period"]!["end"]);
			a.Status = HospitalAdmissionStatus.Discharged; a.DischargedAt = new DateTime(2026, 11, 23, 10, 0, 0, DateTimeKind.Utc);
			Assert.Equal("finished", HospitalFhirResources.Encounter(a)["status"]!.GetValue<string>());
		}

		[Fact]
		public void A_result_carries_value_range_and_interpretation()
		{
			var o = new HospitalLabOrder { ID = 40, PatientId = 25, AccessionNo = "LAB-000040", Code = "BMP", Name = "لوحة", NameEn = "Basic panel", OrderedAt = new DateTime(2026, 11, 23, 6, 0, 0), CollectedAt = new DateTime(2026, 11, 23, 7, 0, 0), VerifiedAt = new DateTime(2026, 11, 23, 9, 0, 0) };
			var r = new HospitalLabResult { ID = 401, LabOrderId = 40, Name = "بوتاسيوم", NameEn = "Potassium", Unit = "mmol/L", Value = 6.234m, Decimals = 1, RefLow = 3.5m, RefHigh = 5.1m, Flag = HospitalLabFlag.CriticalHigh };
			var obs = HospitalFhirResources.Observation(r, o, "K");
			Assert.Equal(6.2m, obs["valueQuantity"]!["value"]!.GetValue<decimal>());
			Assert.Equal(5.1m, obs["referenceRange"]![0]!["high"]!["value"]!.GetValue<decimal>());
			Assert.Equal("HH", obs["interpretation"]![0]!["coding"]![0]!["code"]!.GetValue<string>());
			Assert.Equal("K", obs["code"]!["coding"]![0]!["code"]!.GetValue<string>());
			var rep = HospitalFhirResources.LabReport(o, new[] { 401 });
			Assert.Equal("LAB-000040", rep["identifier"]![0]!["value"]!.GetValue<string>());
			Assert.Equal("Observation/401", rep["result"]![0]!["reference"]!.GetValue<string>());
		}

		[Fact]
		public void Allergies_are_one_resource_per_line_and_a_bundle_counts_its_entries()
		{
			var al = HospitalFhirResources.Allergies(P).ToList();
			Assert.Equal(2, al.Count);
			Assert.Equal("Latex", al[1]["code"]!["text"]!.GetValue<string>());
			var b = HospitalFhirResources.Bundle(al, "/x");
			Assert.Equal(2, b["total"]!.GetValue<int>());
			Assert.Equal("AllergyIntolerance/25-1", b["entry"]![0]!["fullUrl"]!.GetValue<string>());
			Assert.Equal("searchset", b["type"]!.GetValue<string>());
		}

		[Fact]
		public void A_medication_request_says_its_dose_route_and_status()
		{
			var m = new HospitalMedOrder { ID = 9, PatientId = 25, AdmissionId = 11, Drug = "Ceftriaxone 2 g", Dose = "2 g", Route = HospitalMedRoute.Intravenous, Hours = "08", Status = HospitalMedOrderStatus.Stopped, CreatedAt = new DateTime(2026, 11, 20) };
			var r = HospitalFhirResources.MedicationRequest(m);
			Assert.Equal("stopped", r["status"]!.GetValue<string>());
			Assert.Equal("2 g IV at 08", r["dosageInstruction"]![0]!["text"]!.GetValue<string>());
			Assert.Equal("Encounter/11", r["encounter"]!["reference"]!.GetValue<string>());
		}

		// ---------------- the owner's second review: Condition, Procedure, Immunization, Appointment ----------------

		[Fact]
		public void A_problem_is_a_condition_coded_in_icd10_when_coded()
		{
			var pr = new HospitalProblem { ID = 7, PatientId = 25, Code = " E11.9 ", Name = "سكري", NameEn = "Type 2 diabetes", Status = HospitalProblemStatus.Active, OnsetDate = new DateTime(2019, 5, 1), CreatedAt = new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc) };
			var c = HospitalFhirResources.Condition(pr);
			Assert.Equal("active", c["clinicalStatus"]!["coding"]![0]!["code"]!.GetValue<string>());
			Assert.Equal(HospitalFhirResources.Icd10, c["code"]!["coding"]![0]!["system"]!.GetValue<string>());
			Assert.Equal("E11.9", c["code"]!["coding"]![0]!["code"]!.GetValue<string>());
			Assert.Equal("problem-list-item", c["category"]![0]!["coding"]![0]!["code"]!.GetValue<string>());
			Assert.Equal("2019-05-01", c["onsetDateTime"]!.GetValue<string>());
			Assert.Null(c["abatementDateTime"]);
			pr.Code = null; pr.NameEn = null; pr.Status = HospitalProblemStatus.Resolved; pr.ResolvedAt = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
			c = HospitalFhirResources.Condition(pr);
			Assert.Null(c["code"]!["coding"]);   // no code given: text only, never an empty ICD-10 coding
			Assert.Equal("سكري", c["code"]!["text"]!.GetValue<string>());
			Assert.Equal("resolved", c["clinicalStatus"]!["coding"]![0]!["code"]!.GetValue<string>());
			Assert.Equal("2026-12-01T09:00:00Z", c["abatementDateTime"]!.GetValue<string>());
		}

		[Fact]
		public void Only_an_operation_done_or_under_way_is_a_procedure()
		{
			var s = new HospitalSurgery { ID = 3, CaseNo = "OR-000003", PatientId = 25, AdmissionId = 11, Code = "47562", Name = "استئصال", NameEn = "Laparoscopic cholecystectomy", SurgeonId = 4,
				Status = HospitalSurgeryStatus.Done, StartedAt = new DateTime(2026, 12, 2, 7, 0, 0, DateTimeKind.Utc), IncisionAt = new DateTime(2026, 12, 2, 7, 20, 0, DateTimeKind.Utc), EndedAt = new DateTime(2026, 12, 2, 8, 30, 0, DateTimeKind.Utc) };
			var r = HospitalFhirResources.Procedure(s, "Dr Omar")!;
			Assert.Equal("completed", r["status"]!.GetValue<string>());
			Assert.Equal("OR-000003", r["identifier"]![0]!["value"]!.GetValue<string>());
			Assert.Equal("2026-12-02T07:20:00Z", r["performedPeriod"]!["start"]!.GetValue<string>());   // from the incision
			Assert.Equal("2026-12-02T08:30:00Z", r["performedPeriod"]!["end"]!.GetValue<string>());
			Assert.Equal("Practitioner/4", r["performer"]![0]!["actor"]!["reference"]!.GetValue<string>());
			Assert.Equal("Encounter/11", r["encounter"]!["reference"]!.GetValue<string>());
			s.Status = HospitalSurgeryStatus.InProgress;
			Assert.Equal("in-progress", HospitalFhirResources.Procedure(s, null)!["status"]!.GetValue<string>());
			Assert.Null(HospitalFhirResources.Procedure(s, null)!["performedPeriod"]!["end"]);
			foreach (var st in new[] { HospitalSurgeryStatus.Planned, HospitalSurgeryStatus.Cancelled })
			{
				s.Status = st;
				Assert.Null(HospitalFhirResources.Procedure(s, null));
			}
		}

		[Fact]
		public void A_dose_carries_its_lot_route_dose_number_and_adverse_event()
		{
			var i = new HospitalImmunization { ID = 12, PatientId = 25, Code = "PENTA", Name = "الخماسي", NameEn = "Pentavalent", DoseNo = 2, GivenAt = new DateTime(2026, 12, 3, 6, 0, 0, DateTimeKind.Utc),
				Lot = "L123", LotExpiry = new DateTime(2027, 6, 30), Site = "Left thigh", Route = HospitalVaccineRoute.IM, AdverseEvent = "Fever 38.2", CreatedAt = new DateTime(2026, 12, 3, 6, 5, 0, DateTimeKind.Utc) };
			var r = HospitalFhirResources.Immunization(i);
			Assert.Equal("completed", r["status"]!.GetValue<string>());
			Assert.Equal("L123", r["lotNumber"]!.GetValue<string>());
			Assert.Equal("2027-06-30", r["expirationDate"]!.GetValue<string>());
			Assert.Equal("IM", r["route"]!["coding"]![0]!["code"]!.GetValue<string>());
			Assert.Equal(2, r["protocolApplied"]![0]!["doseNumberPositiveInt"]!.GetValue<int>());
			Assert.Contains("Fever 38.2", r["note"]![0]!["text"]!.GetValue<string>());
			Assert.Equal(new[] { "IM", "SQ", "IDINJ", "PO", null }, HospitalVaccineRoute.All.Select(HospitalFhirResources.VaccineRoute));
			i.Route = HospitalVaccineRoute.Nasal;
			Assert.Equal("Nasal", HospitalFhirResources.Immunization(i)["route"]!["text"]!.GetValue<string>());
		}

		[Fact]
		public void An_appointment_is_an_instant_in_the_hospitals_zone()
		{
			var kuwait = TimeZoneInfo.CreateCustomTimeZone("UTC+3", TimeSpan.FromHours(3), "UTC+3", "UTC+3");
			var a = new HospitalAppointment { ID = 30, PatientId = 25, PractitionerId = 4, AppointmentDate = new DateTime(2026, 12, 28), StartMinute = 9 * 60 + 30, DurationMinutes = 15,
				VisitType = HospitalVisitTypes.FollowUp, Status = HospitalAppointmentStatus.Booked, CreatedAt = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc) };
			var r = HospitalFhirResources.Appointment(a, "Dr Omar", kuwait);
			Assert.Equal("2026-12-28T06:30:00Z", r["start"]!.GetValue<string>());   // 09:30 on the clinic's clock
			Assert.Equal("2026-12-28T06:45:00Z", r["end"]!.GetValue<string>());
			Assert.Equal("FOLLOWUP", r["appointmentType"]!["coding"]![0]!["code"]!.GetValue<string>());
			Assert.Equal(2, r["participant"]!.AsArray().Count);
			Assert.Equal(new[] { "booked", "arrived", "arrived", "fulfilled", "noshow", "cancelled" }, HospitalAppointmentStatus.All.Select(HospitalFhirResources.AppointmentStatus));
		}

		[Fact]
		public void The_capability_statement_and_the_search_route_name_the_same_types()
		{
			Assert.Equal(10, CrossBuy.Controllers.HospitalFhirApiRoutes.Types.Count);
			var route = typeof(CrossBuy.Controllers.HospitalFhirApiController).GetMethod("Search")!
				.GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.HttpGetAttribute), false).Cast<Microsoft.AspNetCore.Mvc.HttpGetAttribute>().Single().Template!;
			foreach (var t in CrossBuy.Controllers.HospitalFhirApiRoutes.Types.Where(t => t != "Patient")) Assert.Contains("|" + t + "|", "|" + route.Split("^(")[1].Split(")$")[0] + "|");
		}

		[Fact]
		public void The_four_new_types_are_read_only_through_the_guarded_search()
		{
			// no new door: the controller still has only its four actions, and every searched type (the four new ones too)
			// goes through Search, which opens the interface key, checks clinical-read and the restricted file BEFORE it reads
			var actions = typeof(CrossBuy.Controllers.HospitalFhirApiController).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)
				.Select(m => m.Name).OrderBy(n => n).ToArray();
			Assert.Equal(new[] { "Metadata", "Patient", "PatientSearch", "Search" }, actions);
			string? src = null;
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && src == null; d = d.Parent)
			{
				var f = Path.Combine(d.FullName, "CrossBuy", "Controllers", "HospitalFhirApiController.cs");
				if (File.Exists(f)) src = File.ReadAllText(f);
			}
			Assert.NotNull(src);
			var body = src![src.IndexOf("public async Task<IActionResult> Search(", StringComparison.Ordinal)..];
			int open = body.IndexOf("await OpenAsync(code, ct)", StringComparison.Ordinal), unauth = body.IndexOf("return Unauthorized();", StringComparison.Ordinal),
				patient = body.IndexOf("await Api.PatientAsync(ctx, id, ct)", StringComparison.Ordinal), read = body.IndexOf("type switch", StringComparison.Ordinal);
			Assert.True(open >= 0 && open < unauth && unauth < patient && patient < read, "Search must open the key, refuse, and check the file before it reads");
			foreach (var call in new[] { "ConditionsAsync", "ProceduresAsync", "ImmunizationsAsync", "AppointmentsAsync" }) Assert.True(body.IndexOf(call, StringComparison.Ordinal) > read);
		}
	}
}
