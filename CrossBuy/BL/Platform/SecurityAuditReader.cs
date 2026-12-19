using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform
{
	// ==========================================================================================
	// GAPS §21 — THE SECURITY LOG SCREEN. dbo.SecurityAuditLog (SQL-112, append-only) has been written since §21 0.7:
	// role grants and removals, refused bypasses, denied grant administration, password resets, ended sessions and, since
	// §20 0.2, every change to an approval control. Until now nobody could read it without SQL. This is the read: one
	// company (the signed-in one, never a parameter), newest first, searchable (detail, reason, scope, address, a person's
	// name) and filterable by kind and date, paged. Read-only: the table refuses updates and deletes, and so does this.
	// Who may open it is decided by the caller (the platform administration gate), not here.
	// ==========================================================================================
	public sealed class SecurityAuditReader
	{
		public const int MaxPageSize = 100;
		private readonly CrossDbContext _db;
		public SecurityAuditReader(CrossDbContext db) => _db = db;

		public sealed record Row(long Id, DateTime OccurredAt, string Category, string? Scope, int? ActorId, string? Actor, string? ActorEn, string? ActorPhoto,
			int? SubjectId, string? Subject, string? SubjectEn, string? Detail, string? Reason, string? Ip);

		/// The kinds the table holds, with what each means, in both languages. An unknown kind shows as its own code.
		public static readonly IReadOnlyDictionary<string, (string Ar, string En)> Kinds = new Dictionary<string, (string, string)>
		{
			["ControlChanged"] = ("تغيير ضابط اعتماد", "Approval control changed"),
			["RoleGranted"] = ("منح دور", "Role granted"),
			["RoleRemoved"] = ("سحب دور", "Role removed"),
			["GrantDenied"] = ("رفض إدارة صلاحية", "Grant administration refused"),
			["BypassGranted"] = ("فتح وصول عابر للشركات", "Cross-company access opened"),
			["BypassRefused"] = ("رفض وصول عابر للشركات", "Cross-company access refused"),
			["PasswordReset"] = ("إعادة تعيين كلمة مرور", "Password reset"),
			["SessionsEnded"] = ("إنهاء جلسات", "Sessions ended"),
		};

		public static (string Ar, string En) KindName(string category) =>
			Kinds.TryGetValue(category, out var k) ? k : (category, category);

		/// Clamp a page request: page ≥ 1, size 1..MaxPageSize (default 25).
		public static (int Page, int Size) Clamp(int page, int size) => (Math.Max(1, page), size is < 1 or > MaxPageSize ? 25 : size);

		public async Task<(List<Row> Rows, int Total)> ListAsync(int companyId, string? q, string? kind, DateTime? from, DateTime? to,
			int page, int size, CancellationToken ct = default)
		{
			if (companyId <= 0) return (new(), 0);
			(page, size) = Clamp(page, size);
			var rows = _db.SecurityAuditLog.AsNoTracking().Where(e => e.CompanyID == companyId);
			if (!string.IsNullOrWhiteSpace(kind)) rows = rows.Where(e => e.Category == kind);
			if (from is DateTime f) rows = rows.Where(e => e.OccurredAt >= f.Date);
			if (to is DateTime t) { var end = t.Date.AddDays(1); rows = rows.Where(e => e.OccurredAt < end); }
			if (!string.IsNullOrWhiteSpace(q))
			{
				var s = q.Trim();
				var people = _db.Employee.Where(e => e.EmpCompanyID == companyId && (e.FullName.Contains(s) || (e.FullNameEn != null && e.FullNameEn.Contains(s)))).Select(e => e.ID);
				rows = rows.Where(e => (e.Detail != null && e.Detail.Contains(s)) || (e.Reason != null && e.Reason.Contains(s)) || (e.Scope != null && e.Scope.Contains(s))
					|| (e.IpAddress != null && e.IpAddress.Contains(s)) || e.Category.Contains(s)
					|| (e.ActorEmployeeId != null && people.Contains(e.ActorEmployeeId.Value)) || (e.SubjectEmployeeId != null && people.Contains(e.SubjectEmployeeId.Value)));
			}
			var total = await rows.CountAsync(ct);
			var list = await (from e in rows.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.ID).Skip((page - 1) * size).Take(size)
							  join a in _db.Employee on e.ActorEmployeeId equals a.ID into aj
							  from a in aj.DefaultIfEmpty()
							  join b in _db.Employee on e.SubjectEmployeeId equals b.ID into bj
							  from b in bj.DefaultIfEmpty()
							  select new Row(e.ID, e.OccurredAt, e.Category, e.Scope, e.ActorEmployeeId, a != null ? a.FullName : null, a != null ? a.FullNameEn : null,
								  a != null ? a.ProfileImage : null, e.SubjectEmployeeId, b != null ? b.FullName : null, b != null ? b.FullNameEn : null,
								  e.Detail, e.Reason, e.IpAddress)).ToListAsync(ct);
			// the join can reorder: put the page back newest first
			return (list.OrderByDescending(r => r.OccurredAt).ThenByDescending(r => r.Id).ToList(), total);
		}

		/// The kinds this company's log actually holds, for the filter.
		public async Task<List<string>> KindsPresentAsync(int companyId, CancellationToken ct = default) =>
			companyId <= 0 ? new() : await _db.SecurityAuditLog.AsNoTracking().Where(e => e.CompanyID == companyId).Select(e => e.Category).Distinct().OrderBy(c => c).ToListAsync(ct);
	}
}
