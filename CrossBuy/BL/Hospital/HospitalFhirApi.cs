using System.Globalization;
using System.Text.Json.Nodes;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL H248 — the FHIR R4 clinical READ API for other systems (a regional record, a specialist system, a data
	// warehouse). A system presents its ClinicalRead interface key; it reads AS the employee the interface acts for:
	// that person's clinical-read right is checked on every call, and a restricted file (H64) stays closed to it unless
	// that person may open it without breaking the glass — a machine never breaks the glass.
	//   Patient (by id, or ?identifier=MRN|national id) · Encounter (the stays) · Observation (verified laboratory
	//   results) · DiagnosticReport (verified laboratory orders and signed imaging reports) · AllergyIntolerance (the
	//   recorded allergies) · MedicationRequest (inpatient medication orders). Searches return a Bundle "searchset".
	// The owner's second review (2026-12-24) added four: Condition (the problem list, ICD-10 when coded) · Procedure (the
	// operations performed or under way; one planned or cancelled was not performed) · Immunization (the doses given) ·
	// Appointment (the clinic bookings, their wall-clock time turned to UTC in the hospital's time zone).
	// Nothing here writes, except the interface's last-used time.
	// ==========================================================================================
	public static class HospitalFhirResources
	{
		public const string Sys = HospitalFhirClaims.Sys;
		private static string Iso(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
		private static string Id(int id) => id.ToString(CultureInfo.InvariantCulture);
		private static JsonObject Ref(string type, int id) => new() { ["reference"] = type + "/" + Id(id) };
		public const string SnomedCt = "http://snomed.info/sct";

		/// A diagnosis's code: ICD-10 first, then its SNOMED CT concept when the hospital recorded one; the text alone when
		/// neither (a written problem without a concept).
		public static JsonObject Diagnosis(string? icd10, string? snomed, string name)
		{
			var coding = new JsonArray();
			if (!string.IsNullOrWhiteSpace(icd10)) coding.Add(new JsonObject { ["system"] = Icd10, ["code"] = icd10.Trim(), ["display"] = name });
			if (!string.IsNullOrWhiteSpace(snomed)) coding.Add(new JsonObject { ["system"] = SnomedCt, ["code"] = snomed.Trim() });
			return coding.Count == 0 ? new JsonObject { ["text"] = name } : new JsonObject { ["coding"] = coding, ["text"] = name };
		}

		private static JsonObject Cc(string system, string code, string? display) =>
			new() { ["coding"] = new JsonArray(new JsonObject { ["system"] = system, ["code"] = code, ["display"] = display }), ["text"] = display ?? code };

		public static JsonObject Patient(HospitalPatient p)
		{
			var ids = new JsonArray(new JsonObject { ["system"] = Sys + "mrn", ["value"] = p.Mrn });
			if (!string.IsNullOrWhiteSpace(p.NationalId)) ids.Add(new JsonObject { ["system"] = "urn:crossbusiness:national-id", ["value"] = p.NationalId });
			var names = new JsonArray(new JsonObject { ["use"] = "official", ["text"] = string.IsNullOrWhiteSpace(p.NameEn) ? p.Name : p.NameEn });
			if (!string.IsNullOrWhiteSpace(p.Name) && p.Name != p.NameEn) names.Add(new JsonObject { ["use"] = "usual", ["text"] = p.Name, ["extension"] = new JsonArray(new JsonObject { ["url"] = "http://hl7.org/fhir/StructureDefinition/language", ["valueCode"] = "ar" }) });
			var o = new JsonObject
			{
				["resourceType"] = "Patient", ["id"] = Id(p.ID), ["identifier"] = ids, ["name"] = names,
				["gender"] = p.Sex == HospitalPatientSex.Female ? "female" : p.Sex == HospitalPatientSex.Male ? "male" : "unknown",
			};
			if (p.BirthDate is DateTime b) o["birthDate"] = b.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
			if (!string.IsNullOrWhiteSpace(p.Phone)) o["telecom"] = new JsonArray(new JsonObject { ["system"] = "phone", ["value"] = p.Phone });
			return o;
		}

		public static JsonObject Encounter(HospitalAdmission a) => new()
		{
			["resourceType"] = "Encounter", ["id"] = Id(a.ID), ["status"] = a.Status == HospitalAdmissionStatus.Active ? "in-progress" : "finished",
			["class"] = new JsonObject { ["system"] = "http://terminology.hl7.org/CodeSystem/v3-ActCode", ["code"] = "IMP", ["display"] = "inpatient encounter" },
			["subject"] = Ref("Patient", a.PatientId),
			["period"] = a.DischargedAt is DateTime d ? new JsonObject { ["start"] = Iso(a.AdmittedAt), ["end"] = Iso(d) } : new JsonObject { ["start"] = Iso(a.AdmittedAt) },
			["reasonCode"] = string.IsNullOrWhiteSpace(a.Diagnosis) ? null : new JsonArray(new JsonObject { ["text"] = a.Diagnosis }),
		};

		public static string? Interpretation(string flag) => flag switch
		{
			HospitalLabFlag.High => "H", HospitalLabFlag.Low => "L", HospitalLabFlag.CriticalHigh => "HH", HospitalLabFlag.CriticalLow => "LL", HospitalLabFlag.Normal => "N", _ => null,
		};

		public static JsonObject Observation(HospitalLabResult r, HospitalLabOrder o, string code, string? loinc = null)
		{
			var obs = new JsonObject
			{
				["resourceType"] = "Observation", ["id"] = Id(r.ID), ["status"] = "final",
				["category"] = new JsonArray(Cc("http://terminology.hl7.org/CodeSystem/observation-category", "laboratory", "Laboratory")),
				["code"] = Cc(Sys + "analyte", code, string.IsNullOrWhiteSpace(r.NameEn) ? r.Name : r.NameEn),
				["subject"] = Ref("Patient", o.PatientId),
				["effectiveDateTime"] = Iso(o.CollectedAt ?? o.OrderedAt), ["issued"] = Iso(o.VerifiedAt ?? o.OrderedAt),
			};
			// H261: the LOINC code first, the local analyte code after it
			if (!string.IsNullOrWhiteSpace(loinc)) obs["code"]!["coding"]!.AsArray().Insert(0, new JsonObject { ["system"] = "http://loinc.org", ["code"] = loinc, ["display"] = string.IsNullOrWhiteSpace(r.NameEn) ? r.Name : r.NameEn });
			if (r.Value is decimal v) obs["valueQuantity"] = new JsonObject { ["value"] = Math.Round(v, r.Decimals), ["unit"] = r.Unit };
			else if (!string.IsNullOrWhiteSpace(r.TextValue)) obs["valueString"] = r.TextValue;
			if (r.RefLow != null || r.RefHigh != null)
			{
				var rr = new JsonObject();
				if (r.RefLow is decimal lo) rr["low"] = new JsonObject { ["value"] = lo, ["unit"] = r.Unit };
				if (r.RefHigh is decimal hi) rr["high"] = new JsonObject { ["value"] = hi, ["unit"] = r.Unit };
				obs["referenceRange"] = new JsonArray(rr);
			}
			if (Interpretation(r.Flag) is string i)
				obs["interpretation"] = new JsonArray(Cc("http://terminology.hl7.org/CodeSystem/v3-ObservationInterpretation", i, null));
			return obs;
		}

		public static JsonObject LabReport(HospitalLabOrder o, IEnumerable<int> resultIds) => new()
		{
			["resourceType"] = "DiagnosticReport", ["id"] = "lab-" + Id(o.ID), ["status"] = "final",
			["category"] = new JsonArray(Cc("http://terminology.hl7.org/CodeSystem/v2-0074", "LAB", "Laboratory")),
			["identifier"] = new JsonArray(new JsonObject { ["system"] = Sys + "accession", ["value"] = o.AccessionNo }),
			["code"] = Cc(Sys + "service", o.Code, string.IsNullOrWhiteSpace(o.NameEn) ? o.Name : o.NameEn),
			["subject"] = Ref("Patient", o.PatientId), ["issued"] = Iso(o.VerifiedAt ?? o.OrderedAt),
			["result"] = new JsonArray(resultIds.Select(id => (JsonNode)Ref("Observation", id)).ToArray()),
		};

		public static JsonObject RadReport(HospitalRadOrder o) => new()
		{
			["resourceType"] = "DiagnosticReport", ["id"] = "rad-" + Id(o.ID), ["status"] = "final",
			["category"] = new JsonArray(Cc("http://terminology.hl7.org/CodeSystem/v2-0074", "RAD", "Radiology")),
			["identifier"] = new JsonArray(new JsonObject { ["system"] = Sys + "accession", ["value"] = o.AccessionNo }),
			["code"] = Cc(Sys + "service", o.Code, string.IsNullOrWhiteSpace(o.NameEn) ? o.Name : o.NameEn),
			["subject"] = Ref("Patient", o.PatientId), ["issued"] = Iso(o.SignedAt ?? o.OrderedAt),
			["conclusion"] = o.ImpressionEn ?? o.Impression,
			["presentedForm"] = new JsonArray(new JsonObject { ["contentType"] = "text/plain", ["data"] = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(((o.FindingsEn ?? o.Findings) ?? "") + "\n\n" + ((o.ImpressionEn ?? o.Impression) ?? ""))) }),
		};

		public static IEnumerable<JsonObject> Allergies(HospitalPatient p) =>
			(p.Allergies ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select((a, i) => new JsonObject
			{
				["resourceType"] = "AllergyIntolerance", ["id"] = Id(p.ID) + "-" + Id(i + 1),
				["clinicalStatus"] = Cc("http://terminology.hl7.org/CodeSystem/allergyintolerance-clinical", "active", "Active"),
				["code"] = new JsonObject { ["text"] = a }, ["patient"] = Ref("Patient", p.ID),
			});

		public static JsonObject MedicationRequest(HospitalMedOrder m)
		{
			var o = new JsonObject
			{
				["resourceType"] = "MedicationRequest", ["id"] = Id(m.ID), ["status"] = m.Status == HospitalMedOrderStatus.Active ? "active" : "stopped", ["intent"] = "order",
				["medicationCodeableConcept"] = new JsonObject { ["text"] = m.Drug }, ["subject"] = Ref("Patient", m.PatientId),
				["authoredOn"] = Iso(m.CreatedAt),
				["dosageInstruction"] = new JsonArray(new JsonObject { ["text"] = m.Dose + " " + m.Route + (m.AsNeeded ? " PRN" : string.IsNullOrWhiteSpace(m.Hours) ? "" : " at " + m.Hours), ["asNeededBoolean"] = m.AsNeeded }),
			};
			// sg93: the stay is the Encounter; an emergency dose's visit is not exported as one, so it names none (never null)
			if (m.AdmissionId is int a) o["encounter"] = Ref("Encounter", a);
			return o;
		}

		public const string Icd10 = "http://hl7.org/fhir/sid/icd-10";

		/// A problem on the list: active until resolved, coded in ICD-10 when the clinician gave the code.
		public static JsonObject Condition(HospitalProblem p)
		{
			string name = string.IsNullOrWhiteSpace(p.NameEn) ? p.Name : p.NameEn!;
			bool active = p.Status != HospitalProblemStatus.Resolved;
			var o = new JsonObject
			{
				["resourceType"] = "Condition", ["id"] = Id(p.ID),
				["clinicalStatus"] = Cc("http://terminology.hl7.org/CodeSystem/condition-clinical", active ? "active" : "resolved", active ? "Active" : "Resolved"),
				["verificationStatus"] = Cc("http://terminology.hl7.org/CodeSystem/condition-ver-status", "confirmed", "Confirmed"),
				["category"] = new JsonArray(Cc("http://terminology.hl7.org/CodeSystem/condition-category", "problem-list-item", "Problem List Item")),
				["code"] = Diagnosis(p.Code, p.SnomedCode, name),
				["subject"] = Ref("Patient", p.PatientId),
				["recordedDate"] = Iso(p.CreatedAt),
			};
			if (p.OnsetDate is DateTime on) o["onsetDateTime"] = on.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
			if (!active && p.ResolvedAt is DateTime r) o["abatementDateTime"] = Iso(r);
			if (!string.IsNullOrWhiteSpace(p.Note)) o["note"] = new JsonArray(new JsonObject { ["text"] = p.Note });
			return o;
		}

		/// SQL-152: a coded diagnosis of a signed discharge summary - an encounter diagnosis of the stay (the principal ranked
		/// 1). Its id is "dx-" + the row, so it never collides with a problem on the list.
		public static JsonObject DischargeCondition(HospitalDischargeDiagnosis d, int patientId, DateTime signedAt)
		{
			string name = string.IsNullOrWhiteSpace(d.NameEn) ? d.Name : d.NameEn;
			return new JsonObject
			{
				["resourceType"] = "Condition", ["id"] = "dx-" + Id(d.ID),
				["clinicalStatus"] = Cc("http://terminology.hl7.org/CodeSystem/condition-clinical", "active", "Active"),
				["verificationStatus"] = Cc("http://terminology.hl7.org/CodeSystem/condition-ver-status", "confirmed", "Confirmed"),
				["category"] = new JsonArray(Cc("http://terminology.hl7.org/CodeSystem/condition-category", "encounter-diagnosis", "Encounter Diagnosis")),
				["code"] = Diagnosis(d.Code, d.SnomedCode, name),
				["subject"] = Ref("Patient", patientId),
				["encounter"] = Ref("Encounter", d.AdmissionId),
				["recordedDate"] = Iso(signedAt),
				["extension"] = new JsonArray(new JsonObject { ["url"] = "http://hl7.org/fhir/StructureDefinition/condition-ranking", ["valueString"] = d.IsPrincipal ? "principal" : "secondary" }),
			};
		}

		/// FHIR's Procedure is a procedure that was done or is being done: a planned or a cancelled case is not one (null).
		public static string? ProcedureStatus(string status) => status switch
		{
			HospitalSurgeryStatus.Done => "completed", HospitalSurgeryStatus.InProgress => "in-progress", _ => null,
		};

		public static JsonObject? Procedure(HospitalSurgery s, string? surgeon)
		{
			if (ProcedureStatus(s.Status) is not string status) return null;
			var o = new JsonObject
			{
				["resourceType"] = "Procedure", ["id"] = Id(s.ID), ["status"] = status,
				["identifier"] = new JsonArray(new JsonObject { ["system"] = Sys + "case", ["value"] = s.CaseNo }),
				["category"] = Cc("http://snomed.info/sct", "387713003", "Surgical procedure"),
				["code"] = Cc(Sys + "service", s.Code, string.IsNullOrWhiteSpace(s.NameEn) ? s.Name : s.NameEn),
				["subject"] = Ref("Patient", s.PatientId),
			};
			if (s.AdmissionId is int a) o["encounter"] = Ref("Encounter", a);
			var start = s.IncisionAt ?? s.StartedAt;
			if (start is DateTime st) o["performedPeriod"] = s.EndedAt is DateTime en && status == "completed" ? new JsonObject { ["start"] = Iso(st), ["end"] = Iso(en) } : new JsonObject { ["start"] = Iso(st) };
			o["performer"] = new JsonArray(new JsonObject
			{
				["function"] = Cc("http://snomed.info/sct", "304292004", "Surgeon"),
				["actor"] = new JsonObject { ["reference"] = "Practitioner/" + Id(s.SurgeonId), ["display"] = surgeon },
			});
			return o;
		}

		/// The HL7 v3 route of administration for each route the immunization record keeps (nasal has no single code: text only).
		public static string? VaccineRoute(string route) => route switch
		{
			HospitalVaccineRoute.IM => "IM", HospitalVaccineRoute.SC => "SQ", HospitalVaccineRoute.ID => "IDINJ", HospitalVaccineRoute.Oral => "PO", _ => null,
		};

		public static JsonObject Immunization(HospitalImmunization i)
		{
			var o = new JsonObject
			{
				["resourceType"] = "Immunization", ["id"] = Id(i.ID), ["status"] = "completed",
				["vaccineCode"] = Cc(Sys + "vaccine", i.Code, string.IsNullOrWhiteSpace(i.NameEn) ? i.Name : i.NameEn),
				["patient"] = Ref("Patient", i.PatientId),
				["occurrenceDateTime"] = Iso(i.GivenAt), ["recorded"] = Iso(i.CreatedAt), ["primarySource"] = true,
				["route"] = VaccineRoute(i.Route) is string rc
					? Cc("http://terminology.hl7.org/CodeSystem/v3-RouteOfAdministration", rc, i.Route)
					: new JsonObject { ["text"] = i.Route },
			};
			if (!string.IsNullOrWhiteSpace(i.Lot)) o["lotNumber"] = i.Lot;
			if (i.LotExpiry is DateTime x) o["expirationDate"] = x.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
			if (!string.IsNullOrWhiteSpace(i.Site)) o["site"] = new JsonObject { ["text"] = i.Site };
			if (i.DoseNo > 0) o["protocolApplied"] = new JsonArray(new JsonObject { ["doseNumberPositiveInt"] = i.DoseNo });
			// R4 keeps a reaction only as a reference to an Observation: the adverse event as written travels as a note
			if (!string.IsNullOrWhiteSpace(i.AdverseEvent)) o["note"] = new JsonArray(new JsonObject { ["text"] = "Adverse event following immunization: " + i.AdverseEvent });
			return o;
		}

		public static string AppointmentStatus(string status) => status switch
		{
			HospitalAppointmentStatus.Booked => "booked",
			HospitalAppointmentStatus.Arrived or HospitalAppointmentStatus.InRoom => "arrived",
			HospitalAppointmentStatus.Done => "fulfilled",
			HospitalAppointmentStatus.NoShow => "noshow",
			HospitalAppointmentStatus.Cancelled => "cancelled",
			_ => "booked",
		};

		/// The clinic keeps a day and a minute on the wall clock; FHIR wants an instant: read it in the hospital's zone.
		public static DateTime AppointmentStartUtc(DateTime day, int minute, TimeZoneInfo zone) =>
			TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(day.Date.AddMinutes(minute), DateTimeKind.Unspecified), zone);

		public static JsonObject Appointment(HospitalAppointment a, string? practitioner, TimeZoneInfo zone)
		{
			var start = AppointmentStartUtc(a.AppointmentDate, a.StartMinute, zone);
			var o = new JsonObject
			{
				["resourceType"] = "Appointment", ["id"] = Id(a.ID), ["status"] = AppointmentStatus(a.Status),
				["appointmentType"] = a.VisitType switch
				{
					HospitalVisitTypes.FollowUp => Cc("http://terminology.hl7.org/CodeSystem/v2-0276", "FOLLOWUP", "A follow up visit from a previous appointment"),
					HospitalVisitTypes.New => Cc("http://terminology.hl7.org/CodeSystem/v2-0276", "ROUTINE", "Routine appointment"),
					_ => new JsonObject { ["text"] = a.VisitType },
				},
				["start"] = Iso(start), ["end"] = Iso(start.AddMinutes(a.DurationMinutes)), ["minutesDuration"] = a.DurationMinutes,
				["created"] = Iso(a.CreatedAt),
				["participant"] = new JsonArray(
					new JsonObject { ["actor"] = Ref("Patient", a.PatientId), ["status"] = "accepted" },
					new JsonObject { ["actor"] = new JsonObject { ["reference"] = "Practitioner/" + Id(a.PractitionerId), ["display"] = practitioner }, ["status"] = "accepted" }),
			};
			if (!string.IsNullOrWhiteSpace(a.Note)) o["comment"] = a.Note;
			return o;
		}

		public static JsonObject Bundle(IEnumerable<JsonObject> resources, string selfUrl)
		{
			var list = resources.ToList();
			return new JsonObject
			{
				["resourceType"] = "Bundle", ["type"] = "searchset", ["total"] = list.Count,
				["link"] = new JsonArray(new JsonObject { ["relation"] = "self", ["url"] = selfUrl }),
				["entry"] = new JsonArray(list.Select(r => (JsonNode)new JsonObject { ["fullUrl"] = r["resourceType"]!.GetValue<string>() + "/" + r["id"]!.GetValue<string>(), ["resource"] = r }).ToArray()),
			};
		}

		public static JsonObject Outcome(string code, string text) => new()
		{
			["resourceType"] = "OperationOutcome",
			["issue"] = new JsonArray(new JsonObject { ["severity"] = "error", ["code"] = code, ["diagnostics"] = text }),
		};
	}

	public sealed class HospitalFhirApiService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		private readonly HospitalRestrictedAccessService _restricted;
		public HospitalFhirApiService(CrossDbContext db, IHospitalAccessService access) { _db = db; _access = access; _restricted = new HospitalRestrictedAccessService(db, access); }

		public Task<bool> MayReadAsync(BusinessContext ctx, CancellationToken ct) => _access.CanAsync(ctx, HospitalActions.ClinicalRead, null, ct);

		/// The patient when this caller may read the file (restricted files open only without breaking the glass).
		public async Task<HospitalPatient?> PatientAsync(BusinessContext ctx, int id, CancellationToken ct = default)
		{
			var p = await _db.HospitalPatients.AsNoTracking().FirstOrDefaultAsync(x => x.ID == id && x.CompanyId == ctx.CompanyId, ct);
			if (p == null) return null;
			var (access, _) = await _restricted.AccessAsync(ctx, p.ID, ctx.EmployeeId, DateTime.UtcNow, ct);
			return access is HospitalFileAccess.Denied or HospitalFileAccess.BreakGlass ? null : p;
		}

		public async Task<IReadOnlyList<HospitalPatient>> FindPatientsAsync(BusinessContext ctx, string? identifier, CancellationToken ct = default)
		{
			var v = (identifier ?? "").Split('|').Last().Trim();
			if (v.Length == 0) return Array.Empty<HospitalPatient>();
			var ids = await _db.HospitalPatients.AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && (p.Mrn == v || p.NationalId == v)).Select(p => p.ID).Take(5).ToListAsync(ct);
			var list = new List<HospitalPatient>();
			foreach (var id in ids) if (await PatientAsync(ctx, id, ct) is HospitalPatient p) list.Add(p);
			return list;
		}

		public async Task<IReadOnlyList<JsonObject>> EncountersAsync(BusinessContext ctx, int patientId, CancellationToken ct = default) =>
			(await _db.HospitalAdmissions.AsNoTracking().Where(a => a.CompanyId == ctx.CompanyId && a.PatientId == patientId).OrderByDescending(a => a.AdmittedAt).Take(100).ToListAsync(ct))
				.Select(HospitalFhirResources.Encounter).ToList();

		private async Task<(List<HospitalLabOrder> Orders, List<HospitalLabResult> Results, Dictionary<int, (string Code, string? Loinc)> Codes)> LabAsync(BusinessContext ctx, int patientId, CancellationToken ct)
		{
			var orders = await _db.Set<HospitalLabOrder>().AsNoTracking().Where(o => o.CompanyId == ctx.CompanyId && o.PatientId == patientId && o.VerifiedAt != null).OrderByDescending(o => o.VerifiedAt).Take(200).ToListAsync(ct);
			var ids = orders.Select(o => o.ID).ToList();
			var results = await _db.Set<HospitalLabResult>().AsNoTracking().Where(r => r.CompanyId == ctx.CompanyId && ids.Contains(r.LabOrderId)).OrderBy(r => r.SortOrder).ToListAsync(ct);
			var aids = results.Select(r => r.AnalyteId).Distinct().ToList();
			var codes = await _db.Set<HospitalLabAnalyte>().AsNoTracking().Where(a => aids.Contains(a.ID)).ToDictionaryAsync(a => a.ID, a => (a.Code, a.Loinc), ct);
			return (orders, results, codes);
		}

		public async Task<IReadOnlyList<JsonObject>> ObservationsAsync(BusinessContext ctx, int patientId, CancellationToken ct = default)
		{
			var (orders, results, codes) = await LabAsync(ctx, patientId, ct);
			var byId = orders.ToDictionary(o => o.ID);
			return results.Select(r => HospitalFhirResources.Observation(r, byId[r.LabOrderId], codes.TryGetValue(r.AnalyteId, out var c) ? c.Code : r.AnalyteId.ToString(CultureInfo.InvariantCulture), codes.TryGetValue(r.AnalyteId, out var l) ? l.Loinc : null)).ToList();
		}

		public async Task<IReadOnlyList<JsonObject>> ReportsAsync(BusinessContext ctx, int patientId, CancellationToken ct = default)
		{
			var (orders, results, _) = await LabAsync(ctx, patientId, ct);
			var list = orders.Select(o => HospitalFhirResources.LabReport(o, results.Where(r => r.LabOrderId == o.ID).Select(r => r.ID))).ToList();
			var rad = await _db.HospitalRadOrders.AsNoTracking().Where(o => o.CompanyId == ctx.CompanyId && o.PatientId == patientId && o.Status == HospitalRadStatus.Signed).OrderByDescending(o => o.SignedAt).Take(100).ToListAsync(ct);
			list.AddRange(rad.Select(HospitalFhirResources.RadReport));
			return list;
		}

		public async Task<IReadOnlyList<JsonObject>> ConditionsAsync(BusinessContext ctx, int patientId, CancellationToken ct = default)
		{
			var list = (await _db.Set<HospitalProblem>().AsNoTracking().Where(p => p.CompanyId == ctx.CompanyId && p.PatientId == patientId).OrderByDescending(p => p.CreatedAt).Take(200).ToListAsync(ct))
				.Select(HospitalFhirResources.Condition).ToList();
			// SQL-152: the coded diagnoses of the patient's signed discharge summaries, as encounter diagnoses of each stay
			try
			{
				var stays = await _db.Set<HospitalDischargeSummary>().AsNoTracking()
					.Where(s => s.CompanyId == ctx.CompanyId && s.PatientId == patientId && s.Status == HospitalDischargeSummaryStatus.Signed && s.SignedAt != null)
					.OrderByDescending(s => s.SignedAt).Take(50).Select(s => new { s.ID, SignedAt = s.SignedAt!.Value }).ToListAsync(ct);
				var ids = stays.Select(s => s.ID).ToList();
				var rows = await _db.Set<HospitalDischargeDiagnosis>().AsNoTracking().Where(d => d.CompanyId == ctx.CompanyId && ids.Contains(d.SummaryId)).ToListAsync(ct);
				foreach (var s in stays)
					list.AddRange(HospitalDischargeCodes.Ordered(rows.Where(r => r.SummaryId == s.ID)).Select(r => HospitalFhirResources.DischargeCondition(r, patientId, s.SignedAt)));
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208) { }   // SQL-152 not installed: the problem list only
			return list;
		}

		private async Task<Dictionary<int, string>> PractitionersAsync(BusinessContext ctx, IEnumerable<int> ids, CancellationToken ct)
		{
			var list = ids.Distinct().ToList();
			return await _db.HospitalPractitioners.AsNoTracking().Where(d => d.CompanyId == ctx.CompanyId && list.Contains(d.ID))
				.ToDictionaryAsync(d => d.ID, d => string.IsNullOrWhiteSpace(d.NameEn) ? d.Name : d.NameEn, ct);
		}

		public async Task<IReadOnlyList<JsonObject>> ProceduresAsync(BusinessContext ctx, int patientId, CancellationToken ct = default)
		{
			var rows = await _db.Set<HospitalSurgery>().AsNoTracking()
				.Where(s => s.CompanyId == ctx.CompanyId && s.PatientId == patientId && (s.Status == HospitalSurgeryStatus.Done || s.Status == HospitalSurgeryStatus.InProgress))
				.OrderByDescending(s => s.CaseDate).Take(200).ToListAsync(ct);
			var names = await PractitionersAsync(ctx, rows.Select(s => s.SurgeonId), ct);
			return rows.Select(s => HospitalFhirResources.Procedure(s, names.GetValueOrDefault(s.SurgeonId))).OfType<JsonObject>().ToList();
		}

		public async Task<IReadOnlyList<JsonObject>> ImmunizationsAsync(BusinessContext ctx, int patientId, CancellationToken ct = default) =>
			(await _db.Set<HospitalImmunization>().AsNoTracking().Where(i => i.CompanyId == ctx.CompanyId && i.PatientId == patientId).OrderByDescending(i => i.GivenAt).Take(200).ToListAsync(ct))
				.Select(HospitalFhirResources.Immunization).ToList();

		public async Task<IReadOnlyList<JsonObject>> AppointmentsAsync(BusinessContext ctx, int patientId, CancellationToken ct = default)
		{
			var rows = await _db.Set<HospitalAppointment>().AsNoTracking().Where(a => a.CompanyId == ctx.CompanyId && a.PatientId == patientId)
				.OrderByDescending(a => a.AppointmentDate).ThenByDescending(a => a.StartMinute).Take(200).ToListAsync(ct);
			var names = await PractitionersAsync(ctx, rows.Select(a => a.PractitionerId), ct);
			return rows.Select(a => HospitalFhirResources.Appointment(a, names.GetValueOrDefault(a.PractitionerId), TimeZoneInfo.Local)).ToList();
		}

		public async Task<IReadOnlyList<JsonObject>> MedicationRequestsAsync(BusinessContext ctx, int patientId, CancellationToken ct = default) =>
			(await _db.Set<HospitalMedOrder>().AsNoTracking().Where(m => m.CompanyId == ctx.CompanyId && m.PatientId == patientId).OrderByDescending(m => m.CreatedAt).Take(200).ToListAsync(ct))
				.Select(HospitalFhirResources.MedicationRequest).ToList();
	}
}
