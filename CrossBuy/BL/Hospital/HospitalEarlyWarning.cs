using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL — THE EARLY WARNING SCORE FITS THE PATIENT (second-review item 1, owner «غطي هذا», 2026-12-24). NEWS2 is
	// an adult score: a child's normal pulse of 140 scores as critical, and a pregnant woman's changes are read wrongly.
	// So the scale is chosen from the patient, on every set:
	//   · MEOWS  — pregnant now, or within 42 days of a delivery or a loss (the obstetric chart);
	//   · PEWS   — under 16 years old (Bedside PEWS, by age band); NEWS2 is never worked out for a child;
	//   · NEWS2  — everyone else (and anyone whose birth date is not on file, as before).
	//
	// BEDSIDE PEWS — Parshuram CS et al., "Multicentre validation of the bedside paediatric early warning system score",
	// Crit Care 2011;15:R184 (doi 10.1186/cc10337), Table 1. Seven items, each 0, 1, 2 or 4, total 0–26. Heart rate,
	// systolic pressure and respiration are banded by age (0–<3 months, 3–<12 months, 1–4 years, >4–12 years, >12 years)
	// and were read from the table. Capillary refill (<3 s 0, ≥3 s 4), saturation (>94 0, 91–94 1, ≤90 2) and oxygen
	// (room air 0, any to <4 L/min or <50% 2, ≥4 L/min or ≥50% 4) are the published scoring whose points the readable copy
	// of the table did not print; the paper's 0–26 range agrees with them. Owner 2026-12-30: those five points are the
	// hospital's to set. They are the rule "pews" of the clinical rule register: the values below until a doctor approves others.
	// The paper sets no action thresholds (it tested 7 and 8); the hospital's response is: 0–3 low (4-hourly), 4–6 medium
	// (hourly, the doctor reviews), 7+ high (urgent review).
	//
	// MEOWS — the CEMACH chart validated by Singh S et al., Anaesthesia 2012;67:12-18, as reproduced by Friedman AM,
	// AJP Rep 2018 (PMC5910060) and Singhal et al. 2023 (PMC10040990). Red / yellow: temperature <35 or >38 / 35–36;
	// systolic <90 or >160 / 90–100 or 150–160; diastolic >100 / 90–100; pulse <40 or >120 / 40–50 or 100–120;
	// respiration <10 or >30 / 21–30; SpO₂ <95 / —; consciousness pain or unresponsive / voice (new confusion read as
	// voice). One red or two yellows trigger an urgent review.
	// ==========================================================================================
	/// The five PEWS points a hospital may set (the clinical rule register, rule "pews"), each 0 to 4.
	public sealed record HospitalPewsPoints(int RefillSlow, int SatMid, int SatLow, int OxygenLow, int OxygenHigh)
	{
		public static readonly HospitalPewsPoints Published = new(4, 1, 2, 2, 4);

		/// The approved points of this company, else the published ones.
		public static async Task<HospitalPewsPoints> ForAsync(CrossDbContext db, int companyId, CancellationToken ct)
		{
			var v = await HospitalClinicalRuleCatalog.ValuesAsync(db, companyId, HospitalClinicalRuleCatalog.Pews, ct);
			return new((int)v["pewsRefill"], (int)v["pewsSatMid"], (int)v["pewsSatLow"], (int)v["pewsOxygenLow"], (int)v["pewsOxygenHigh"]);
		}
	}

	public static class HospitalEarlyWarningRules
	{
		public const int ObstetricDays = 42;
		public const int ChildUnderYears = 16;

		/// The scale for this patient on this day: obstetric first, then a child, otherwise NEWS2.
		public static string ScaleFor(DateTime? birthDate, bool obstetric, DateTime today)
		{
			if (obstetric) return HospitalEwsScale.Meows;
			if (birthDate is DateTime b && AgeYears(b, today) < ChildUnderYears) return HospitalEwsScale.Pews;
			return HospitalEwsScale.News2;
		}

		public static int AgeYears(DateTime birth, DateTime today)
		{
			int y = today.Year - birth.Year;
			if (today.Date < birth.Date.AddYears(y)) y--;
			return Math.Max(0, y);
		}

		/// Pregnant now, or within 42 days of the end of a pregnancy (or of a birth recorded without one).
		public static bool Obstetric(bool activePregnancy, DateTime? lastEndedUtc, DateTime nowUtc) =>
			activePregnancy || (lastEndedUtc is DateTime e && e <= nowUtc && (nowUtc - e).TotalDays <= ObstetricDays);

		/// Bedside PEWS age band: 0 under 3 months, 1 under 12 months, 2 one to four years, 3 five to twelve, 4 over twelve.
		public static int Band(DateTime birth, DateTime today)
		{
			var d = birth.Date; var t = today.Date;
			if (t < d.AddMonths(3)) return 0;
			if (t < d.AddMonths(12)) return 1;
			int y = AgeYears(birth, today);
			return y <= 4 ? 2 : y <= 12 ? 3 : 4;
		}

		// (high-4, low-4, high-2, low-2, high-1, low-1) per band: ≥ high scores, ≤ low scores
		private static readonly int[][] HrCut = {
			new[] { 190, 80, 180, 90, 150, 110 }, new[] { 180, 70, 170, 80, 150, 100 }, new[] { 170, 60, 150, 70, 120, 90 },
			new[] { 150, 50, 130, 60, 110, 70 }, new[] { 140, 40, 120, 50, 100, 60 } };
		private static readonly int[][] SbpCut = {
			new[] { 130, 45, 100, 50, 80, 60 }, new[] { 150, 60, 120, 70, 100, 80 }, new[] { 160, 65, 125, 75, 110, 90 },
			new[] { 170, 70, 140, 80, 120, 90 }, new[] { 190, 75, 150, 85, 130, 100 } };
		private static readonly int[][] RrCut = {
			new[] { 91, 15, 81, 19, 61, 29 }, new[] { 81, 15, 71, 19, 51, 24 }, new[] { 71, 12, 61, 15, 41, 19 },
			new[] { 51, 10, 41, 14, 31, 19 }, new[] { 30, 9, 23, 10, 17, 11 } };

		private static int Banded(int v, int[] c) => v >= c[0] || v <= c[1] ? 4 : v >= c[2] || v <= c[3] ? 2 : v >= c[4] || v <= c[5] ? 1 : 0;
		public static int PewsHeart(int hr, int band) => Banded(hr, HrCut[band]);
		public static int PewsSystolic(int sbp, int band) => Banded(sbp, SbpCut[band]);
		public static int PewsResp(int rr, int band) => Banded(rr, RrCut[band]);
		public static int PewsEffort(string effort) => effort switch { HospitalRespEffort.Mild => 1, HospitalRespEffort.Moderate => 2, HospitalRespEffort.Severe => 4, _ => 0 };
		public static int PewsRefill(bool slow, HospitalPewsPoints? p = null) => slow ? (p ?? HospitalPewsPoints.Published).RefillSlow : 0;
		public static int PewsSat(int s, HospitalPewsPoints? p = null) => s > 94 ? 0 : s >= 91 ? (p ?? HospitalPewsPoints.Published).SatMid : (p ?? HospitalPewsPoints.Published).SatLow;
		public static int PewsOxygen(string flow, HospitalPewsPoints? p = null) => flow switch { HospitalOxygenFlow.Low => (p ?? HospitalPewsPoints.Published).OxygenLow, HospitalOxygenFlow.High => (p ?? HospitalPewsPoints.Published).OxygenHigh, _ => 0 };

		/// The Bedside PEWS total, or null while any of the seven items is missing (an incomplete set is not scored).
		public static int? Pews(HospitalObservationInput i, int band, HospitalPewsPoints? p = null)
		{
			if (i.HeartRate is not int hr || i.SystolicBp is not int sbp || i.CapRefillSlow is not bool crt || i.RespRate is not int rr
				|| !HospitalRespEffort.All.Contains(i.RespEffort ?? "") || i.SpO2 is not int sp || !HospitalOxygenFlow.All.Contains(i.OxygenFlow ?? "")) return null;
			return PewsHeart(hr, band) + PewsSystolic(sbp, band) + PewsRefill(crt, p) + PewsResp(rr, band) + PewsEffort(i.RespEffort!) + PewsSat(sp, p) + PewsOxygen(i.OxygenFlow!, p);
		}

		public static string PewsRisk(int total) => total >= 7 ? HospitalNews2Risk.High : total >= 4 ? HospitalNews2Risk.Medium : HospitalNews2Risk.Low;

		/// MEOWS: how many readings fall in the red and in the yellow, or null while any of the seven is missing.
		public static (int Red, int Yellow)? Meows(HospitalObservationInput i)
		{
			if (i.TempC is not decimal t || i.SystolicBp is not int s || i.DiastolicBp is not int d || i.HeartRate is not int hr || i.RespRate is not int rr
				|| i.SpO2 is not int sp || !HospitalConsciousness.All.Contains(i.Consciousness ?? "")) return null;
			int red = 0, yellow = 0;
			void Zone(bool r, bool y) { if (r) red++; else if (y) yellow++; }
			Zone(t < 35m || t > 38m, t <= 36m);
			Zone(s < 90 || s > 160, s <= 100 || s >= 150);
			Zone(d > 100, d >= 90);
			Zone(hr < 40 || hr > 120, hr <= 50 || hr >= 100);
			Zone(rr < 10 || rr > 30, rr >= 21);
			Zone(sp < 95, false);
			Zone(i.Consciousness is HospitalConsciousness.Pain or HospitalConsciousness.Unresponsive, i.Consciousness is HospitalConsciousness.Voice or HospitalConsciousness.Confused);
			return (red, yellow);
		}

		/// One red or two yellows trigger an urgent review.
		public static string MeowsRisk(int red, int yellow) => red >= 1 || yellow >= 2 ? HospitalNews2Risk.High : HospitalNews2Risk.Low;

		/// A PEWS or MEOWS risk that calls for the doctor (NEWS2 keeps its own rule).
		public static bool Escalates(string scale, string risk) => scale == HospitalEwsScale.News2 ? HospitalNews2Rules.Escalates(risk)
			: risk is HospitalNews2Risk.High or HospitalNews2Risk.Medium;

		/// The longest the next PEWS or MEOWS set may wait: a risk that calls for the doctor, an hour; otherwise four.
		public static int HoursToNext(string scale, string risk) => Escalates(scale, risk) ? 1 : 4;

		/// The patients among these read on the obstetric chart now (one query each for pregnancies and births, for a ward).
		public static async Task<HashSet<int>> ObstetricSetAsync(CrossDbContext db, int companyId, IReadOnlyCollection<int> patientIds, DateTime nowUtc, CancellationToken ct)
		{
			var since = nowUtc.AddDays(-ObstetricDays);
			var set = new HashSet<int>();
			if (patientIds.Count == 0) return set;
			try
			{
				set.UnionWith(await db.Set<HospitalPregnancy>().AsNoTracking().Where(p => p.CompanyId == companyId && patientIds.Contains(p.PatientId)
					&& (p.Status == HospitalPregnancyStatus.Active || (p.EndedAt >= since && p.EndedAt <= nowUtc))).Select(p => p.PatientId).ToListAsync(ct));
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { }
			try
			{
				set.UnionWith(await db.Set<HospitalBirth>().AsNoTracking().Where(b => b.CompanyId == companyId && patientIds.Contains(b.MotherPatientId)
					&& b.BornAt >= since && b.BornAt <= nowUtc).Select(b => b.MotherPatientId).ToListAsync(ct));
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { }
			return set;
		}

		/// Whether this patient is read on the obstetric chart: an active pregnancy, or one ended (or a birth) in the last 42 days.
		public static async Task<bool> ObstetricAsync(CrossDbContext db, int companyId, int patientId, DateTime nowUtc, CancellationToken ct)
		{
			var since = nowUtc.AddDays(-ObstetricDays);
			bool active = false; DateTime? ended = null;
			try
			{
				var pr = await db.Set<HospitalPregnancy>().AsNoTracking().Where(p => p.CompanyId == companyId && p.PatientId == patientId
					&& (p.Status == HospitalPregnancyStatus.Active || p.EndedAt >= since)).Select(p => new { p.Status, p.EndedAt }).ToListAsync(ct);
				active = pr.Any(p => p.Status == HospitalPregnancyStatus.Active);
				ended = pr.Where(p => p.EndedAt != null).Select(p => p.EndedAt).Max();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { }
			try
			{
				var born = await db.Set<HospitalBirth>().AsNoTracking().Where(b => b.CompanyId == companyId && b.MotherPatientId == patientId && b.BornAt >= since)
					.Select(b => (DateTime?)b.BornAt).MaxAsync(ct);
				if (born != null && (ended == null || born > ended)) ended = born;
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { }
			return Obstetric(active, ended, nowUtc);
		}
	}
}
