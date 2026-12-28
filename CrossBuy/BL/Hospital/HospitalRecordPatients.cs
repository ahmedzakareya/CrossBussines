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
		// step 2b, batch 1
		public const string ConsultRequest = "ConsultRequest";
		public const string CheckinGap = "CheckinGap";
		public const string CarePlanItem = "CarePlanItem";
		public const string Problem = "Problem";
		public const string CharityGrant = "CharityGrant";
		public const string InfectionCase = "InfectionCase";
		public const string Isolation = "Isolation";
		public const string DenialWork = "DenialWork";
		public const string DentalFinding = "DentalFinding";
		public const string Implant = "Implant";
		public const string DentalLabCase = "DentalLabCase";
		public const string DentalRecall = "DentalRecall";
		public const string DialysisPlan = "DialysisPlan";
		public const string Endoscopy = "Endoscopy";
		public const string IcuInfusion = "IcuInfusion";
		public const string IcuDevice = "IcuDevice";
		public const string Immunization = "Immunization";
		public const string ImmunoCourse = "ImmunoCourse";
		public const string ImmunoDose = "ImmunoDose";
		public const string Incident = "Incident";
		public const string PatientHandover = "PatientHandover";
		public const string PathCase = "PathCase";
		public const string Representative = "Representative";
		public const string PharmacyIntervention = "PharmacyIntervention";
		public const string PortalAccount = "PortalAccount";
		public const string PatientPolicy = "PatientPolicy";
		public const string PortalRequest = "PortalRequest";
		public const string PortalRefill = "PortalRefill";
		public const string Questionnaire = "Questionnaire";
		public const string RadFollowUp = "RadFollowUp";
		public const string Referral = "Referral";
		public const string RehabGoal = "RehabGoal";
		public const string Restraint = "Restraint";
		public const string TransfusionRequest = "TransfusionRequest";
		public const string Birth = "Birth";
		public const string Death = "Death";
		public const string DeskHandoff = "DeskHandoff";
		public const string Claim = "Claim";
		public const string ClaimLine = "ClaimLine";
		public const string DentalPhase = "DentalPhase";
		public const string DentalLine = "DentalLine";
		public const string OrthoCeph = "OrthoCeph";
		public const string BloodUnit = "BloodUnit";
		public const string MilkBag = "MilkBag";   // sg115: a bag of breast milk is its baby's record

		/// Not a kind of its own: the kind is read from another parameter of the action (an entity code, a survey kind).
		// step 2b, batch 2
		public const string CanvasSheet = "CanvasSheet";
		public const string RootCanal = "RootCanal";
		public const string SmsMessage = "SmsMessage";
		public const string DisruptionPatient = "DisruptionPatient";
		public const string SurveyResponse = "SurveyResponse";
		public const string Compounding = "Compounding";
		public const string DeviceAlarm = "DeviceAlarm";
		public const string DeviceVital = "DeviceVital";
		public const string FormularyRequest = "FormularyRequest";
		public const string Deposit = "Deposit";
		public const string Unidentified = "Unidentified";
		public const string MedDelivery = "MedDelivery";
		public const string NerveStudy = "NerveStudy";
		public const string DiseaseReport = "DiseaseReport";
		public const string NursingTask = "NursingTask";
		public const string EwsAlert = "EwsAlert";   // sg32
		public const string PortalBooking = "PortalBooking";
		public const string PortalOffer = "PortalOffer";
		public const string InvasiveDevice = "InvasiveDevice";
		public const string MedReconLine = "MedReconLine";
		public const string RehabSession = "RehabSession";
		public const string SurveillanceAlert = "SurveillanceAlert";
		public const string FluidEntry = "FluidEntry";
		public const string DentalDiscount = "DentalDiscount";
		public const string ErPathway = "ErPathway";
		public const string ConsultOpinion = "ConsultOpinion";
		public const string LabAlert = "LabAlert";
		public const string DeviceMessage = "DeviceMessage";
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
			[HospitalRecordKind.ConsultRequest] = async (db, co, id, ct) => await db.Set<HospitalConsultRequest>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.CheckinGap] = async (db, co, id, ct) => await db.Set<HospitalCheckinGap>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.CarePlanItem] = async (db, co, id, ct) => await db.Set<HospitalCarePlanItem>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Problem] = async (db, co, id, ct) => await db.Set<HospitalProblem>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.CharityGrant] = async (db, co, id, ct) => await db.Set<HospitalCharityGrant>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.InfectionCase] = async (db, co, id, ct) => await db.Set<HospitalInfectionCase>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Isolation] = async (db, co, id, ct) => await db.Set<HospitalIsolation>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.DenialWork] = async (db, co, id, ct) => await db.Set<HospitalDenialWork>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.DentalFinding] = async (db, co, id, ct) => await db.Set<HospitalDentalFinding>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Implant] = async (db, co, id, ct) => await db.Set<HospitalImplant>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.DentalLabCase] = async (db, co, id, ct) => await db.Set<HospitalDentalLabCase>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.DentalRecall] = async (db, co, id, ct) => await db.Set<HospitalDentalRecall>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.DialysisPlan] = async (db, co, id, ct) => await db.Set<HospitalDialysisPlan>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Endoscopy] = async (db, co, id, ct) => await db.Set<HospitalEndoscopy>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.IcuInfusion] = async (db, co, id, ct) => await db.Set<HospitalIcuInfusion>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.IcuDevice] = async (db, co, id, ct) => await db.Set<HospitalIcuDevice>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Immunization] = async (db, co, id, ct) => await db.Set<HospitalImmunization>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.ImmunoCourse] = async (db, co, id, ct) => await db.Set<HospitalImmunoCourse>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.ImmunoDose] = async (db, co, id, ct) => await db.Set<HospitalImmunoDose>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Incident] = async (db, co, id, ct) => await db.Set<HospitalIncident>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.PatientHandover] = async (db, co, id, ct) => await db.Set<HospitalPatientHandover>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.PathCase] = async (db, co, id, ct) => await db.Set<HospitalPathCase>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Representative] = async (db, co, id, ct) => await db.Set<HospitalPatientRepresentative>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.PharmacyIntervention] = async (db, co, id, ct) => await db.Set<HospitalPharmacyIntervention>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.PortalAccount] = async (db, co, id, ct) => await db.Set<HospitalPortalAccount>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.PatientPolicy] = async (db, co, id, ct) => await db.Set<HospitalPatientPolicy>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.PortalRequest] = async (db, co, id, ct) => await db.Set<HospitalPortalRequest>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.PortalRefill] = async (db, co, id, ct) => await db.Set<HospitalPortalRefill>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Questionnaire] = async (db, co, id, ct) => await db.Set<HospitalQuestionnaire>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.RadFollowUp] = async (db, co, id, ct) => await db.Set<HospitalRadFollowUp>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Referral] = async (db, co, id, ct) => await db.Set<HospitalReferral>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.RehabGoal] = async (db, co, id, ct) => await db.Set<HospitalRehabGoal>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Restraint] = async (db, co, id, ct) => await db.Set<HospitalRestraint>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.TransfusionRequest] = async (db, co, id, ct) => await db.Set<HospitalTransfusionRequest>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Birth] = async (db, co, id, ct) => await db.Set<HospitalBirth>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.MotherPatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Death] = async (db, co, id, ct) => await db.Set<HospitalDeath>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.DeskHandoff] = async (db, co, id, ct) => await db.Set<HospitalDeskHandoff>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Claim] = async (db, co, id, ct) => await db.Set<HospitalClaim>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.ClaimLine] = async (db, co, id, ct) => await (from l in db.Set<HospitalClaimLine>().AsNoTracking() join c in db.Set<HospitalClaim>().AsNoTracking() on l.ClaimId equals c.ID
				where l.ID == id && l.CompanyId == co && c.CompanyId == co select (int?)c.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.DentalPhase] = async (db, co, id, ct) => await (from ph in db.Set<HospitalDentalPlanPhase>().AsNoTracking() join pl in db.Set<HospitalDentalPlan>().AsNoTracking() on ph.PlanId equals pl.ID
				where ph.ID == id && ph.CompanyId == co && pl.CompanyId == co select (int?)pl.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.DentalLine] = async (db, co, id, ct) => await (from ln in db.Set<HospitalDentalPlanLine>().AsNoTracking() join pl in db.Set<HospitalDentalPlan>().AsNoTracking() on ln.PlanId equals pl.ID
				where ln.ID == id && ln.CompanyId == co && pl.CompanyId == co select (int?)pl.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.OrthoCeph] = async (db, co, id, ct) => await (from ce in db.Set<HospitalOrthoCeph>().AsNoTracking() join c in db.Set<HospitalOrthoCase>().AsNoTracking() on ce.CaseId equals c.ID
				where ce.ID == id && ce.CompanyId == co && c.CompanyId == co select (int?)c.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.BloodUnit] = async (db, co, id, ct) => await (from u in db.Set<HospitalBloodUnit>().AsNoTracking() join r in db.Set<HospitalTransfusionRequest>().AsNoTracking() on u.RequestId equals (int?)r.ID
				where u.ID == id && u.CompanyId == co && r.CompanyId == co select (int?)r.PatientId).FirstOrDefaultAsync(ct),
			// sg115: a milk bag is fed to its baby, so the baby's file is the one it opens
			[HospitalRecordKind.MilkBag] = async (db, co, id, ct) => await db.Set<HospitalMilkBag>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.BabyPatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.CanvasSheet] = async (db, co, id, ct) => await db.Set<HospitalCanvasSheet>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.RootCanal] = async (db, co, id, ct) => await db.Set<HospitalRootCanalRecord>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.SmsMessage] = async (db, co, id, ct) => await db.Set<HospitalSmsMessage>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.DisruptionPatient] = async (db, co, id, ct) => await db.Set<HospitalDisruptionPatient>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.SurveyResponse] = async (db, co, id, ct) => await db.Set<HospitalSurveyResponse>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Compounding] = async (db, co, id, ct) => await db.Set<HospitalCompounding>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.DeviceAlarm] = async (db, co, id, ct) => await db.Set<HospitalDeviceAlarm>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.DeviceVital] = async (db, co, id, ct) => await db.Set<HospitalDeviceVital>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.FormularyRequest] = async (db, co, id, ct) => await db.Set<HospitalFormularyRequest>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Deposit] = async (db, co, id, ct) => await db.Set<HospitalPatientDeposit>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.Unidentified] = async (db, co, id, ct) => await db.Set<HospitalUnidentified>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.MedDelivery] = async (db, co, id, ct) => await db.Set<HospitalMedDelivery>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.NerveStudy] = async (db, co, id, ct) => await db.Set<HospitalNerveStudy>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.DiseaseReport] = async (db, co, id, ct) => await db.Set<HospitalDiseaseReport>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.EwsAlert] = async (db, co, id, ct) => await db.Set<HospitalEwsAlert>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.NursingTask] = async (db, co, id, ct) => await db.Set<HospitalNursingTask>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.PortalBooking] = async (db, co, id, ct) => await db.Set<HospitalPortalBooking>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.PortalOffer] = async (db, co, id, ct) => await db.Set<HospitalPortalOffer>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.InvasiveDevice] = async (db, co, id, ct) => await db.Set<HospitalInvasiveDevice>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.MedReconLine] = async (db, co, id, ct) => await db.Set<HospitalMedReconLine>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.RehabSession] = async (db, co, id, ct) => await db.Set<HospitalRehabSession>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.SurveillanceAlert] = async (db, co, id, ct) => await db.Set<HospitalSurveillanceAlert>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.FluidEntry] = async (db, co, id, ct) => await db.Set<HospitalFluidEntry>().AsNoTracking().Where(x => x.ID == id && x.CompanyId == co).Select(x => (int?)x.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.DentalDiscount] = async (db, co, id, ct) => await (from d in db.Set<HospitalDentalDiscount>().AsNoTracking() join pl in db.Set<HospitalDentalPlan>().AsNoTracking() on d.PlanId equals pl.ID
				where d.ID == id && d.CompanyId == co && pl.CompanyId == co select (int?)pl.PatientId).FirstOrDefaultAsync(ct),
			// a pathway names its patient once known; before that, the emergency visit it runs on does
			[HospitalRecordKind.ErPathway] = async (db, co, id, ct) => await (from pw in db.Set<HospitalErPathway>().AsNoTracking() join v in db.Set<HospitalErVisit>().AsNoTracking() on pw.ErVisitId equals v.ID
				where pw.ID == id && pw.CompanyId == co && v.CompanyId == co select pw.PatientId ?? v.PatientId).FirstOrDefaultAsync(ct),
			[HospitalRecordKind.ConsultOpinion] = async (db, co, id, ct) => await (from o in db.Set<HospitalConsultOpinion>().AsNoTracking() join g in db.Set<HospitalConsultGrant>().AsNoTracking() on o.GrantId equals g.ID
				where o.ID == id && o.CompanyId == co && g.CompanyId == co select (int?)g.PatientId).FirstOrDefaultAsync(ct),
			// a critical-result alert belongs to the lab or the imaging order it was raised on
			[HospitalRecordKind.LabAlert] = async (db, co, id, ct) => await db.Set<HospitalLabCriticalAlert>().AsNoTracking().Where(a => a.ID == id && a.CompanyId == co)
				.Select(a => a.LabOrderId != null
					? db.Set<HospitalLabOrder>().Where(o => o.ID == a.LabOrderId && o.CompanyId == co).Select(o => (int?)o.PatientId).FirstOrDefault()
					: db.Set<HospitalRadOrder>().Where(o => o.ID == a.RadOrderId && o.CompanyId == co).Select(o => (int?)o.PatientId).FirstOrDefault()).FirstOrDefaultAsync(ct),
			// an analyser message is a patient's once it is matched to an order; unmatched, it has no patient
			[HospitalRecordKind.DeviceMessage] = async (db, co, id, ct) => await (from m in db.Set<HospitalDeviceMessage>().AsNoTracking() join o in db.Set<HospitalLabOrder>().AsNoTracking() on m.LabOrderId equals (int?)o.ID
				where m.ID == id && m.CompanyId == co && o.CompanyId == co select (int?)o.PatientId).FirstOrDefaultAsync(ct),
		};

		/// The kinds this table resolves (HospitalScreenGateTests: one per HospitalRecordKind except FromParameter).
		public static IReadOnlyCollection<string> Kinds => Arms.Keys.ToList();

		/// The kind named by another parameter: a conversation's entity code, a survey's episode kind, an addendum's
		/// subject, a result's kind, a session's kind. Null = not a patient's record (a room's conversation), so nothing
		/// to guard - except on an action marked KnownKind, where the guard refuses it. CASE IS IGNORED: an action that matches its kind ignoring case (an addendum's
		/// subject) would otherwise save on a spelling the guard did not know; one that matches exactly only refuses
		/// what the guard checked. A duplicate name fails the type's start, not quietly.
		private static readonly IReadOnlyDictionary<string, string> KindNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
		{
			{ EntityRegistry.HospitalPatient, HospitalRecordKind.Patient },
			{ EntityRegistry.HospitalEncounter, HospitalRecordKind.Encounter },
			{ EntityRegistry.HospitalLabOrder, HospitalRecordKind.LabOrder },
			{ EntityRegistry.HospitalRadOrder, HospitalRecordKind.RadOrder },
			{ EntityRegistry.HospitalBill, HospitalRecordKind.Bill },
			{ EntityRegistry.HospitalEstimate, HospitalRecordKind.Estimate },
			{ EntityRegistry.HospitalLabour, HospitalRecordKind.Labour },
			{ EntityRegistry.HospitalPregnancy, HospitalRecordKind.Pregnancy },
			{ EntityRegistry.HospitalRehabEpisode, HospitalRecordKind.RehabEpisode },
			{ EntityRegistry.HospitalMorgueCase, HospitalRecordKind.MorgueCase },
			{ HospitalSurveyKind.Visit, HospitalRecordKind.Encounter },
			{ HospitalSurveyKind.Stay, HospitalRecordKind.Admission },
			{ HospitalSurveyKind.Emergency, HospitalRecordKind.ErVisit },
			{ HospitalSurveyKind.Dental, HospitalRecordKind.DentalSession },
			// an addendum's subject (Encounter, Labour and DentalSession are the kinds' own names)
			{ HospitalAddendumSubject.Encounter, HospitalRecordKind.Encounter },
			{ HospitalAddendumSubject.Canvas, HospitalRecordKind.CanvasSheet },
			{ HospitalAddendumSubject.Labour, HospitalRecordKind.Labour },
			{ HospitalAddendumSubject.DentalSession, HospitalRecordKind.DentalSession },
			// a result reviewed or handed on
			{ HospitalResultKind.Lab, HospitalRecordKind.LabOrder },
			{ HospitalResultKind.Rad, HospitalRecordKind.RadOrder },
			// a result released to the portal (its Lab is the result kind's own name)
			{ HospitalPortalResultSource.Radiology, HospitalRecordKind.RadOrder },
			// a session charged or given its kit (the charge kinds and the kit units share these names)
			{ HospitalSessionKinds.Dialysis, HospitalRecordKind.DialysisSession },
			{ HospitalSessionKinds.Chemo, HospitalRecordKind.ChemoCycle },
			{ HospitalSessionKinds.Physio, HospitalRecordKind.RehabSession },
		};

		/// <summary>See KindNames.</summary>
		public static string? KindOf(string? value) => value != null && KindNames.TryGetValue(value, out var k) ? k : null;

		/// The patient a record belongs to, within the company; null when the record is not there (or has no patient).
		public static async Task<int?> OfAsync(CrossDbContext db, int companyId, string kind, long id, CancellationToken ct = default)
		{
			if (companyId <= 0 || id <= 0 || !Arms.TryGetValue(kind, out var arm)) return null;
			try { return await arm(db, companyId, id, ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return null; }   // a module not installed has no record to guard
		}
	}
}
