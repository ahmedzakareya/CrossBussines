using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	public sealed class HospitalSnomedCodeInput
	{
		/// The allergen list item (HospitalAllergenCatalog code, e.g. DRUG-PEN).
		public string? AllergenCode { get; set; }
		/// Its SNOMED CT concept id; empty removes the code.
		public string? SnomedCode { get; set; }
		public bool IsTest { get; set; }
	}

	public sealed class HospitalSnomedMemberInput
	{
		/// The pair's own row (0 for a new pair).
		public int Id { get; set; }
		public string? AllergenCode { get; set; }
		public string? MemberCode { get; set; }
		public string? Term { get; set; }
		public bool IsTest { get; set; }
	}

	public sealed record HospitalSnomedCodeRow(HospitalAllergen Item, string? SnomedCode, bool IsTest);
	/// Installed: SQL-159 is there. Items: the allergen list's size (what Codes is out of).
	public sealed record HospitalSnomedMapCounts(bool Installed, int Codes, int TestCodes, int Pairs, int TestPairs, int Items);

	/// <summary>
	/// SNOMED step 4 — the hospital's own SNOMED CT allergen map (SQL-159), entered under ITS OWN licence: the product ships
	/// no code. Two lists, both per company:
	///   · each allergen list item's code (the 22 items of HospitalAllergenCatalog), so a coded pick at the desk carries it;
	///   · the "falls under" pairs (penicillin -> amoxicillin), searched and paged.
	/// Edited by whoever edits the drug record (HospitalActions.Pharmacy), the screen and its saves alike. Every code is a
	/// well-formed concept id (HospitalSnomed.Refusal), refused in red under its own field. A test row is marked IsTest.
	/// </summary>
	public sealed class HospitalSnomedMapService
	{
		public const string NoSlice = "The SNOMED CT tables are not created yet (SQL-159)";
		public const string ChooseItem = "Choose an allergen from the list";
		public const string SamePair = "A substance cannot fall under itself";
		public const string PairExists = "This pair is already on the list";
		public const string TermTooLong = "The term is longer than 200 characters";

		private readonly CrossDbContext _db;
		private readonly IHospitalAccessService _access;
		public HospitalSnomedMapService(CrossDbContext db, IHospitalAccessService access) { _db = db; _access = access; }

		private static bool Missing(Microsoft.Data.SqlClient.SqlException ex) => ex.Number is 207 or 208;

		public Task<bool> CanEditAsync(BusinessContext ctx, CancellationToken ct) => _access.CanAsync(ctx, HospitalActions.Pharmacy, null, ct);

		/// The screen's figures, for the assistant: the codes and pairs recorded, and how many of each are test rows.
		public async Task<HospitalSnomedMapCounts> CountsAsync(BusinessContext ctx, CancellationToken ct)
		{
			try
			{
				var codes = await _db.Set<HospitalSnomedAllergenCode>().AsNoTracking().Where(m => m.CompanyId == ctx.CompanyId).GroupBy(m => m.IsTest).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
				var pairs = await _db.Set<HospitalSnomedAllergenMember>().AsNoTracking().Where(m => m.CompanyId == ctx.CompanyId).GroupBy(m => m.IsTest).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
				return new HospitalSnomedMapCounts(true, codes.Sum(x => x.N), codes.Where(x => x.Key).Sum(x => x.N), pairs.Sum(x => x.N), pairs.Where(x => x.Key).Sum(x => x.N),
					HospitalAllergenCatalog.All.Count(a => a.Code != HospitalAllergenCatalog.NoKnownAllergy));
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return new HospitalSnomedMapCounts(false, 0, 0, 0, 0, 0); }
		}

		public async Task<IReadOnlyList<HospitalSnomedCodeRow>> CodesAsync(BusinessContext ctx, CancellationToken ct)
		{
			Dictionary<string, HospitalSnomedAllergenCode> map;
			try { map = await _db.Set<HospitalSnomedAllergenCode>().AsNoTracking().Where(m => m.CompanyId == ctx.CompanyId).ToDictionaryAsync(m => m.AllergenCode, ct); }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { map = new(); }
			return HospitalAllergenCatalog.All.Where(a => a.Code != HospitalAllergenCatalog.NoKnownAllergy)
				.Select(a => new HospitalSnomedCodeRow(a, map.GetValueOrDefault(a.Code)?.SnomedCode, map.GetValueOrDefault(a.Code)?.IsTest ?? false)).ToList();
		}

		public async Task<HospitalResult> SaveCodeAsync(BusinessContext ctx, HospitalSnomedCodeInput input, int? employeeId, DateTime nowUtc, CancellationToken ct)
		{
			if (!await CanEditAsync(ctx, ct)) return HospitalResult.Fail("forbidden");
			var item = HospitalAllergenCatalog.Find(input?.AllergenCode?.Trim());
			if (item == null || item.Code == HospitalAllergenCatalog.NoKnownAllergy) return HospitalResult.FailAt("snomedCode", ChooseItem);
			var code = HospitalSnomed.Clean(input!.SnomedCode);
			if (code != null && HospitalSnomed.Refusal(code) is string bad) return HospitalResult.FailAt("snomedCode", bad);
			try
			{
				var row = await _db.Set<HospitalSnomedAllergenCode>().FirstOrDefaultAsync(m => m.CompanyId == ctx.CompanyId && m.AllergenCode == item.Code, ct);
				if (code == null) { if (row != null) _db.Remove(row); }
				else
				{
					if (row == null) { row = new HospitalSnomedAllergenCode { CompanyId = ctx.CompanyId, AllergenCode = item.Code }; _db.Add(row); }
					row.SnomedCode = code; row.IsTest = input.IsTest; row.UpdatedAt = nowUtc; row.UpdatedByEmployeeId = employeeId;
				}
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return HospitalResult.Fail(NoSlice); }
		}

		public async Task<(IReadOnlyList<HospitalSnomedAllergenMember> Rows, int Total)> MembersAsync(BusinessContext ctx, string? q, int page, int pageSize, CancellationToken ct)
		{
			try
			{
				var query = _db.Set<HospitalSnomedAllergenMember>().AsNoTracking().Where(m => m.CompanyId == ctx.CompanyId);
				var s = q?.Trim();
				if (!string.IsNullOrEmpty(s)) query = query.Where(m => m.AllergenCode.Contains(s) || m.MemberCode.Contains(s) || (m.Term != null && m.Term.Contains(s)));
				var total = await query.CountAsync(ct);
				var rows = await query.OrderBy(m => m.AllergenCode).ThenBy(m => m.MemberCode).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
				return (rows, total);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return (Array.Empty<HospitalSnomedAllergenMember>(), 0); }
		}

		public async Task<HospitalResult> SaveMemberAsync(BusinessContext ctx, HospitalSnomedMemberInput input, int? employeeId, DateTime nowUtc, CancellationToken ct)
		{
			if (!await CanEditAsync(ctx, ct)) return HospitalResult.Fail("forbidden");
			if (input == null) return HospitalResult.Fail("not_found");
			var allergen = HospitalSnomed.Clean(input.AllergenCode);
			if (allergen == null) return HospitalResult.FailAt("allergenCode", HospitalSnomed.BadShape);
			if (HospitalSnomed.Refusal(allergen) is string a) return HospitalResult.FailAt("allergenCode", a);
			var member = HospitalSnomed.Clean(input.MemberCode);
			if (member == null) return HospitalResult.FailAt("memberCode", HospitalSnomed.BadShape);
			if (HospitalSnomed.Refusal(member) is string m) return HospitalResult.FailAt("memberCode", m);
			if (member == allergen) return HospitalResult.FailAt("memberCode", SamePair);
			var term = input.Term?.Trim(); if (string.IsNullOrEmpty(term)) term = null;
			if (term?.Length > 200) return HospitalResult.FailAt("term", TermTooLong);
			try
			{
				if (await _db.Set<HospitalSnomedAllergenMember>().AnyAsync(x => x.CompanyId == ctx.CompanyId && x.AllergenCode == allergen && x.MemberCode == member && x.ID != input.Id, ct))
					return HospitalResult.FailAt("memberCode", PairExists);
				HospitalSnomedAllergenMember? row;
				if (input.Id > 0)
				{
					row = await _db.Set<HospitalSnomedAllergenMember>().FirstOrDefaultAsync(x => x.ID == input.Id && x.CompanyId == ctx.CompanyId, ct);
					if (row == null) return HospitalResult.Fail("not_found");
				}
				else { row = new HospitalSnomedAllergenMember { CompanyId = ctx.CompanyId }; _db.Add(row); }
				row.AllergenCode = allergen; row.MemberCode = member; row.Term = term; row.IsTest = input.IsTest; row.UpdatedAt = nowUtc; row.UpdatedByEmployeeId = employeeId;
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success(row.ID);
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return HospitalResult.Fail(NoSlice); }
		}

		public async Task<HospitalResult> RemoveMemberAsync(BusinessContext ctx, int id, CancellationToken ct)
		{
			if (!await CanEditAsync(ctx, ct)) return HospitalResult.Fail("forbidden");
			try
			{
				var row = await _db.Set<HospitalSnomedAllergenMember>().FirstOrDefaultAsync(x => x.ID == id && x.CompanyId == ctx.CompanyId, ct);
				if (row == null) return HospitalResult.Fail("not_found");
				_db.Remove(row);
				await _db.SaveChangesAsync(ct);
				return HospitalResult.Success();
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (Missing(ex)) { return HospitalResult.Fail(NoSlice); }
		}
	}
}
