using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	/// A person as a screen shows them: the name in both languages and the photo (null = initials on the brand tint).
	public sealed record HospitalFace(string? Name, string? NameEn, string? Photo);

	/// The owner's standing rule: wherever a screen names a member of staff, it shows their photo. The photo is the
	/// employee's profile image — a doctor's is the one of the employee the practitioner record is linked to.
	public static class HospitalFaces
	{
		public static async Task<Dictionary<int, HospitalFace>> OfEmployeesAsync(CrossDbContext db, int companyId, IEnumerable<int?> ids, CancellationToken ct = default)
		{
			var want = ids.Where(i => i != null).Select(i => i!.Value).Distinct().ToList();
			if (want.Count == 0) return new();
			var emps = await db.Employee.AsNoTracking().Where(e => want.Contains(e.ID) && e.EmpCompanyID == companyId).Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).ToListAsync(ct);
			// sg110c: an employee whose name is written in Latin letters only (a visiting consultant set up in English) shows in
			// Arabic by the Arabic name on their practitioner record, when there is one; the English name stays theirs
			var latinOnly = emps.Where(e => !HasArabic(e.FullName)).Select(e => (int?)e.ID).ToList();
			var arabic = latinOnly.Count == 0 ? new Dictionary<int, string>()
				: (await db.HospitalPractitioners.AsNoTracking().Where(p => p.CompanyId == companyId && latinOnly.Contains(p.EmployeeId)).Select(p => new { p.EmployeeId, p.Name }).ToListAsync(ct))
					.Where(p => p.EmployeeId != null && HasArabic(p.Name)).GroupBy(p => p.EmployeeId!.Value).ToDictionary(g => g.Key, g => g.First().Name);
			return emps.ToDictionary(e => e.ID, e => FaceOf(e.FullName, e.FullNameEn, CrossBuy.BL.Platform.EmployeePhotos.Web(e.ProfileImage), arabic.GetValueOrDefault(e.ID)));
		}

		/// sg110c: an employee's face. linkedPractitionerName is the name on the practitioner record whose EmployeeId IS this
		/// employee (never a match by name); it is used only when the employee's own name has no Arabic letter and it has one.
		/// No practitioner, or an employee already named in Arabic: their own names, unchanged.
		public static HospitalFace FaceOf(string? fullName, string? fullNameEn, string? photo, string? linkedPractitionerName) =>
			!HasArabic(fullName) && HasArabic(linkedPractitionerName)
				? new HospitalFace(linkedPractitionerName, fullNameEn ?? fullName, photo)
				: new HospitalFace(fullName, fullNameEn, photo);

		/// sg110c: whether a name has an Arabic letter (a name in Latin letters only is not an Arabic name).
		public static bool HasArabic(string? s) => s != null && s.Any(c => c >= '\u0600' && c <= '\u06FF' && !(c >= '\u0660' && c <= '\u0669'));

		/// Practitioners by id: their own names, the photo of the employee they are.
		public static async Task<Dictionary<int, HospitalFace>> OfPractitionersAsync(CrossDbContext db, int companyId, IEnumerable<int?> ids, CancellationToken ct = default)
		{
			var want = ids.Where(i => i != null).Select(i => i!.Value).Distinct().ToList();
			if (want.Count == 0) return new();
			var docs = await db.HospitalPractitioners.AsNoTracking().Where(p => want.Contains(p.ID) && p.CompanyId == companyId).Select(p => new { p.ID, p.Name, p.NameEn, p.EmployeeId }).ToListAsync(ct);
			var emps = await OfEmployeesAsync(db, companyId, docs.Select(d => d.EmployeeId), ct);
			return docs.ToDictionary(d => d.ID, d => new HospitalFace(d.Name, d.NameEn, d.EmployeeId is int e ? emps.GetValueOrDefault(e)?.Photo : null));
		}
	}
}
