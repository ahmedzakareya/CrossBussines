using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL — the restricted-file guard on every screen: WHICH PATIENT a record id belongs to. A screen names the kind of
	// record its id is ([HospitalRecord]); this table turns (kind, id) into the patient, in ONE place, every arm filtered by
	// the company explicitly. An id of another company, or one that does not exist, has no patient here — the guard then
	// lets the action answer its own "not found", so nothing about the record leaks. HospitalScreenGateTests pins an arm
	// for every kind.
	// ==========================================================================================
	public static class HospitalRecordKind
	{
		public const string Patient = "Patient";
		public const string Admission = "Admission";
		public const string Encounter = "Encounter";
		public const string Surgery = "Surgery";
		public const string Pregnancy = "Pregnancy";
		public const string Labour = "Labour";
		public const string Bill = "Bill";
		public const string Consent = "Consent";
		public const string CanvasMark = "CanvasMark";
		public const string CardioStudy = "CardioStudy";
		public const string DentalPlan = "DentalPlan";
		public const string OrthoCase = "OrthoCase";
		public const string OrthoPhoto = "OrthoPhoto";
		public const string DialysisSession = "DialysisSession";
		public const string Estimate = "Estimate";
		public const string SelfIntake = "SelfIntake";
		public const string Appointment = "Appointment";
		public const string LabOrder = "LabOrder";
		public const string RadOrder = "RadOrder";
		public const string RadImage = "RadImage";
		public const string MorgueCase = "MorgueCase";
		public const string MedOrder = "MedOrder";
		public const string ChemoCourse = "ChemoCourse";
		public const string RehabEpisode = "RehabEpisode";
		public const string Preauth = "Preauth";
		public const string PortalThread = "PortalThread";
		public const string FhirMessage = "FhirMessage";
		public const string TeleVisit = "TeleVisit";
		public const string CallRecording = "CallRecording";
		public const string ConsultSession = "ConsultSession";
		public const string ErVisit = "ErVisit";
		public const string DentalSession = "DentalSession";
		// step 2 (the saves)
		public const string Dispense = "Dispense";
		public const string InpatientOrder = "InpatientOrder";
		public const string BillLine = "BillLine";
		public const string Call = "Call";
		public const string ConsultGrant = "ConsultGrant";
		public const string SickLeave = "SickLeave";
		public const string ChemoCycle = "ChemoCycle";

		/// Not a kind of its own: the kind is read from another parameter of the action (an entity code, a survey kind).
		public const string FromParameter = "FromParameter";
	}

	public static class HospitalRecordPatients
	{
		private delegate Task<int?> Resolve(CrossDbContext db, int co, long id, CancellationToken ct);

		private static readonly IReadOnlyDictionary<string, Resolve> Arms = new Dictionary<string, Resolve>(StringComparer.Ordinal)
		{
			[HospitalRecordKind.Patient] = async (db, co, id, ct) => await db.HospitalPatients.AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.ID).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Admission] = async (db, co, id, ct) => await db.HospitalAdmissions.AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Encounter] = async (db, co, id, ct) => await db.HospitalEncounters.AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Surgery] = async (db, co, id, ct) => await db.Set<HospitalSurgery>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Pregnancy] = async (db, co, id, ct) => await db.Set<HospitalPregnancy>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Labour] = async (db, co, id, ct) => await db.Set<HospitalLabour>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Bill] = async (db, co, id, ct) => await db.Set<HospitalBill>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Consent] = async (db, co, id, ct) => await db.Set<HospitalConsent>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.CanvasMark] = async (db, co, id, ct) => await db.Set<HospitalCanvasMark>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.CardioStudy] = async (db, co, id, ct) => await db.Set<HospitalCardioStudy>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.DentalPlan] = async (db, co, id, ct) => await db.Set<HospitalDentalPlan>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.OrthoCase] = async (db, co, id, ct) => await db.Set<HospitalOrthoCase>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.OrthoPhoto] = async (db, co, id, ct) => await (from ph in db.Set<HospitalOrthoPhoto>().AsNoTracking() join c in db.Set<HospitalOrthoCase>().AsNoTracking() on ph.CaseId equals c.ID
				where ph.ID == id && ph.CompanyId == co && c.CompanyId == co select (int?)c.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.DialysisSession] = async (db, co, id, ct) => await db.Set<HospitalDialysisSession>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Estimate] = async (db, co, id, ct) => await db.Set<HospitalEstimate>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.SelfIntake] = async (db, co, id, ct) => await db.Set<HospitalSelfIntake>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Appointment] = async (db, co, id, ct) => await db.HospitalAppointments.AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.LabOrder] = async (db, co, id, ct) => await db.Set<HospitalLabOrder>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.RadOrder] = async (db, co, id, ct) => await db.Set<HospitalRadOrder>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.RadImage] = async (db, co, id, ct) => await (from im in db.Set<HospitalRadImage>().AsNoTracking() join o in db.Set<HospitalRadOrder>().AsNoTracking() on im.RadOrderId equals o.ID
				where im.ID == id && im.CompanyId == co && o.CompanyId == co select (int?)o.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.MorgueCase] = async (db, co, id, ct) => await db.Set<HospitalMorgueCase>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.MedOrder] = async (db, co, id, ct) => await db.Set<HospitalMedOrder>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.ChemoCourse] = async (db, co, id, ct) => await db.Set<HospitalChemoCourse>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.RehabEpisode] = async (db, co, id, ct) => await db.Set<HospitalRehabEpisode>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Preauth] = async (db, co, id, ct) => await db.Set<HospitalPreauth>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.PortalThread] = async (db, co, id, ct) => await db.Set<HospitalPortalThread>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.FhirMessage] = async (db, co, id, ct) => await db.Set<HospitalFhirMessage>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.TeleVisit] = async (db, co, id, ct) => await db.Set<HospitalTeleVisit>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.CallRecording] = async (db, co, id, ct) => await (from r in db.Set<HospitalCallRecording>().AsNoTracking() join c in db.Set<HospitalCall>().AsNoTracking() on r.CallId equals c.ID
				where r.ID == id && r.CompanyId == co && c.CompanyId == co select c.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.ConsultSession] = async (db, co, id, ct) => await (from s in db.Set<HospitalConsultSession>().AsNoTracking() join g in db.Set<HospitalConsultGrant>().AsNoTracking() on s.GrantId equals g.ID
				where s.ID == id && s.CompanyId == co && g.CompanyId == co select (int?)g.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.ErVisit] = async (db, co, id, ct) => await db.Set<HospitalErVisit>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.DentalSession] = async (db, co, id, ct) => await db.Set<HospitalDentalSession>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Dispense] = async (db, co, id, ct) => await db.Set<HospitalDispense>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.InpatientOrder] = async (db, co, id, ct) => await db.Set<HospitalInpatientOrder>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.BillLine] = async (db, co, id, ct) => await (from l in db.Set<HospitalBillLine>().AsNoTracking() join b in db.Set<HospitalBill>().AsNoTracking() on l.BillId equals b.ID
				where l.ID == id && l.CompanyId == co && b.CompanyId == co select (int?)b.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Call] = async (db, co, id, ct) => await db.Set<HospitalCall>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.ConsultGrant] = async (db, co, id, ct) => await db.Set<HospitalConsultGrant>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.SickLeave] = async (db, co, id, ct) => await db.Set<HospitalSickLeave>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.ChemoCycle] = async (db, co, id, ct) => await db.Set<HospitalChemoCycle>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
		};

		/// The kinds this table resolves (HospitalScreenGateTests: one per HospitalRecordKind except FromParameter).
		public static IReadOnlyCollection<string> Kinds => Arms.Keys.ToList();

		/// The kind named by another parameter: a conversation's entity code, or a survey's episode kind. Null = not a
		/// patient's record (a room's conversation), so nothing to guard.
		public static string? KindOf(string? value) => value switch
		{
			EntityRegistry.HospitalPatient => HospitalRecordKind.Patient,
			EntityRegistry.HospitalEncounter => HospitalRecordKind.Encounter,
			EntityRegistry.HospitalLabOrder => HospitalRecordKind.LabOrder,
			EntityRegistry.HospitalRadOrder => HospitalRecordKind.RadOrder,
			EntityRegistry.HospitalBill => HospitalRecordKind.Bill,
			EntityRegistry.HospitalEstimate => HospitalRecordKind.Estimate,
			EntityRegistry.HospitalLabour => HospitalRecordKind.Labour,
			EntityRegistry.HospitalPregnancy => HospitalRecordKind.Pregnancy,
			EntityRegistry.HospitalRehabEpisode => HospitalRecordKind.RehabEpisode,
			EntityRegistry.HospitalMorgueCase => HospitalRecordKind.MorgueCase,
			HospitalSurveyKind.Visit => HospitalRecordKind.Encounter,
			HospitalSurveyKind.Stay => HospitalRecordKind.Admission,
			HospitalSurveyKind.Emergency => HospitalRecordKind.ErVisit,
			HospitalSurveyKind.Dental => HospitalRecordKind.DentalSession,
			_ => null,
		};

		/// The patient a record belongs to, within the company; null when the record is not there (or has no patient).
		public static async Task<int?> OfAsync(CrossDbContext db, int companyId, string kind, long id, CancellationToken ct = default)
		{
			if (companyId <= 0 || id <= 0 || !Arms.TryGetValue(kind, out var arm)) return null;
			try { return await arm(db, companyId, id, ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return null; }   // a module not installed has no record to guard
		}
	}
}
