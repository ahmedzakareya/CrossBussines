using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	public sealed class HospitalDiagnosisSnomedInput
	{
		/// Its SNOMED CT concept id; empty removes it.
		public string? SnomedCode { get; set; }
	}

	/// Installed: SQL-163 is there. Codes: the active catalogue codes; WithSnomed: those carrying a concept.
	public sealed record HospitalDiagnosisCatalogCounts(bool Installed, int Codes, int WithSnomed);

	/// <summary>
	/// SQL-163 (sg51a) — the hospital's ICD-10 diagnosis catalogue, each code with its SNOMED CT concept id: the hospital's own
	/// ICD-10 -> SNOMED CT map, entered under ITS OWN licence (the product ships no SNOMED code). A diagnosis or problem picked from
	/// the catalogue copies the concept with the code's names, so a later change here never rewrites a record. Edited by whoever
	/// manages the hospital's setup (HospitalActions.Manage, the gate of the catalogue's seed), the screen and its save alike.
	/// A concept is checked as every SNOMED CT code of the hospital is (HospitalSnomed.Refusal), refused in red under its box.
	/// </summary>
	public sealed class HospitalDiagnosisCatalogService
	{
		public const string NoSlice = "The SNOMED CT column of the diagnosis codes is not created yet (SQL-163)";

		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		public HospitalDiagnosisCatalogService(CrossDbContext db, IHospitalAccessService access) { _db = db; _access = access; }

		private static bool Missing(Microsoft.Data.SqlClient.SqlException ex) => ex.Number is 207 or 208;

		public Task<bool> CanEditAsync(BusinessContext ctx, CancellationToken ct) => _access.CanAsync(ctx, HospitalActions.Manage, null, ct);

		/// The active codes, searched by code, either name or concept id; with or without a concept when asked.
		public async Task<(IReadOnlyList<HospitalDiagnosisCode> Rows, int Total)> ListAsync(BusinessContext ctx, string? q, string? coded, int page, int pageSize, CancellationToken ct)
		{
			try
			{
				var query = _db.HospitalDiagnosisCodes.AsNoTracking().Where(c => c.CompanyId == ctx.CompanyId && c.IsActive);
				var s = q?.Trim();
				if (!string.IsNullOrEmpty(s)) query = query.Where(c => c.Code.Contains(s) || c.Name.Contains(s) || c.NameEn.Contains(s) || (c.SnomedCode != null && c.SnomedCode.Contains(s)));
				if (coded == "yes") query = query.Where(c => c.SnomedCode != null);
				else if (coded == "no") query = query.Where(c => c.SnomedCode == null);
				var total = await query.CountAsync(ct);
				var rows = await query.OrderBy(c => c.Code).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
				return (rows, total);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return (Array.Empty<HospitalDiagnosisCode>(), 0); }
		}

		public async Task<HospitalDiagnosisCatalogCounts> CountsAsync(BusinessContext ctx, CancellationToken ct)
		{
			try
			{
				var codes = _db.HospitalDiagnosisCodes.AsNoTracking().Where(c => c.CompanyId == ctx.CompanyId && c.IsActive);
				return new HospitalDiagnosisCatalogCounts(true, await codes.CountAsync(ct), await codes.CountAsync(c => c.SnomedCode != null, ct));
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return new HospitalDiagnosisCatalogCounts(false, 0, 0); }
		}

		/// One code's concept, saved on its own row. Null removes it.
		public async Task<HospitalResult> SaveSnomedAsync(BusinessContext ctx, int id, HospitalDiagnosisSnomedInput input, CancellationToken ct)
		{
			if (!await CanEditAsync(ctx, ct)) return HospitalResult.Fail("forbidden");
			var code = HospitalSnomed.Clean(input?.SnomedCode);
			if (code != null && HospitalSnomed.Refusal(code) is string bad) return HospitalResult.FailAt("snomedCode", bad);
			try
			{
				var row = await _db.HospitalDiagnosisCodes.FirstOrDefaultAsync(c => c.ID == id && c.CompanyId == ctx.CompanyId, ct);
				if (row == null) return HospitalResult.Fail("not_found");
				row.SnomedCode = code;
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success(row.ID);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { _db.ChangeTracker.Clear(); return HospitalResult.Fail(NoSlice); }
		}
	}
}
