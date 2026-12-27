using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	/// One charted vital-sign set as the trend shows it: ward time, the values, and the bedside monitor it came from
	/// (null when the nurse entered it by hand). Only sets the nurse accepted are ever charted, so a device reading here
	/// is one a person checked.
	public sealed record HospitalVitalPoint(int Id, DateTime WardAt, int? HeartRate, int? SpO2, int? RespRate, int? Systolic, int? Diastolic, decimal? TempC,
		bool OnOxygen, string? Consciousness, int? News2, string? News2Risk, string? Device);

	/// A patient's latest charted vital signs (newest first, as the table reads) and the monitor behind each, by observation id.
	/// p136: and, apart from them, the patient's own home readings from the portal (newest first). Those are never ward
	/// observations: they are shown as their own section, labelled as home, and never counted in a NEWS2 score.
	/// p137: and the limits the home readings are held to (null where home readings are off), and the patient, for the
	/// doctor's limits form (0 where the trend is shown without one, as in the consultant's record).
	public sealed record HospitalVitalTrend(IReadOnlyList<HospitalObservation> Observations, IReadOnlyDictionary<int, string> Devices,
		IReadOnlyList<HospitalHomeReading>? Home = null)
	{
		public HospitalHomeLimits? HomeLimits { get; init; }
		public int PatientId { get; init; }
		/// What of a home reading is outside the limits (empty without limits).
		public IReadOnlyList<string> OutsideOf(HospitalHomeReading r) => HomeLimits == null ? Array.Empty<string>() : HospitalHomeAlertRules.Outside(HomeLimits, r);
		public static readonly HospitalVitalTrend Empty = new(Array.Empty<HospitalObservation>(), new Dictionary<int, string>());
		public IReadOnlyList<HospitalHomeReading> HomeReadings => Home ?? Array.Empty<HospitalHomeReading>();
		public int FromDevices => Observations.Count(o => Devices.ContainsKey(o.ID));
		public string? DeviceOf(HospitalObservation o) => Devices.TryGetValue(o.ID, out var d) ? d : null;
	}

	/// HOSPITAL device linking — the vital-signs trend shown to the doctor in the patient's file and to the consultant
	/// abroad in the shared record: one chart per sign over the same time line, each point marked by its source.
	public static class HospitalVitalTrendRules
	{
		public const int Take = 50;

		/// The chart's points: oldest first (time runs left to right), in ward time, each with its monitor if any.
		public static IReadOnlyList<HospitalVitalPoint> Points(HospitalVitalTrend t) =>
			t.Observations.OrderBy(o => o.TakenAt).ThenBy(o => o.ID)
				.Select(o => new HospitalVitalPoint(o.ID, HospitalNursingService.UtcToWard(o.TakenAt), o.HeartRate, o.SpO2, o.RespRate, o.SystolicBp, o.DiastolicBp, o.TempC,
					o.OnOxygen, o.Consciousness, o.News2, o.News2Risk, t.DeviceOf(o)))
				.ToList();

		/// The home readings' points, oldest first (time runs left to right), in local time.
		public static IReadOnlyList<HospitalHomePoint> HomePoints(HospitalVitalTrend t) =>
			t.HomeReadings.OrderBy(r => r.MeasuredAt).ThenBy(r => r.ID).Select(HospitalHomeReadingRules.Point).ToList();

		/// The patient's latest charted sets and, for each one a monitor sent and the nurse accepted, that monitor's name;
		/// p136: and the patient's latest home readings, kept apart. The caller has already checked the reader may see the
		/// clinical record (the doctor's clinical-read right, or the consultant's live grant).
		public static async Task<HospitalVitalTrend> LoadAsync(CrossDbContext db, int companyId, int patientId, CancellationToken ct = default)
		{
			var home = await HospitalHomeReadingRules.LatestAsync(db, companyId, patientId, Take, ct);
			var limits = await HospitalHomeAlertService.LimitsAsync(db, companyId, patientId, ct);   // p137
			return (await LoadSetsAsync(db, companyId, patientId, home, ct)) with { HomeLimits = limits, PatientId = patientId };
		}

		private static async Task<HospitalVitalTrend> LoadSetsAsync(CrossDbContext db, int companyId, int patientId, IReadOnlyList<HospitalHomeReading> home, CancellationToken ct)
		{
			var obs = await db.Set<HospitalObservation>().AsNoTracking().Where(o => o.CompanyId == companyId && o.PatientId == patientId)
				.OrderByDescending(o => o.TakenAt).ThenByDescending(o => o.ID).Take(Take).ToListAsync(ct);
			if (obs.Count == 0) return home.Count == 0 ? HospitalVitalTrend.Empty : new(obs, new Dictionary<int, string>(), home);
			var ids = obs.Select(o => o.ID).ToList();
			try
			{
				var from = await db.Set<HospitalDeviceVital>().AsNoTracking()
					.Where(v => v.CompanyId == companyId && v.Status == HospitalDeviceVitalStatus.Accepted && v.ObservationId != null && ids.Contains(v.ObservationId.Value))
					.Select(v => new { Id = v.ObservationId!.Value, v.Device }).ToListAsync(ct);
				return new(obs, from.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First().Device), home);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return new(obs, new Dictionary<int, string>(), home); }   // monitors' slice not applied
		}
	}
}
