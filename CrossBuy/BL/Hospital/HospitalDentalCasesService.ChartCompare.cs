using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	/// Dental phase 1 — chart compare: what changed on a patient's chart between two moments (a read; every rule is
	/// HospitalChartCompareRules').
	public sealed partial class HospitalDentalCasesService
	{
		public async Task<IReadOnlyList<HospitalChartChange>> ChartChangesAsync(BusinessContext ctx, int patientId, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default)
		{
			if (fromUtc >= toUtc || !await Can(ctx, HospitalActions.Read, ct)) return Array.Empty<HospitalChartChange>();
			// every mark that could be on either chart: recorded by the later moment, not taken off before the earlier one
			var marks = await _db.Set<HospitalDentalFinding>().AsNoTracking()
				.Where(f => f.CompanyId == ctx.CompanyId && f.PatientId == patientId && f.RecordedAt <= toUtc && (f.VoidedAt == null || f.VoidedAt > fromUtc))
				.ToListAsync(ct);
			return HospitalChartCompareRules.Compare(marks, fromUtc, toUtc);
		}
	}
}
