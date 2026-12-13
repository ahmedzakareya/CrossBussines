using CrossBuy.BL.Hr;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// ==========================================================================================
	// TEAMS ADMINISTRATION — create a team, choose its lead, its members and how it hands out work.
	// Screen: /Tasks/Teams. The CALLER must hold Tasks.Manage in the company (the controller asks
	// TasksAccessService first); this service enforces everything only the data can answer:
	//   * every person named is an ACTIVE employee of the SAME company;
	//   * a name is unique in the company;
	//   * a team holding unclaimed open tasks cannot be switched off, because an inactive team grants
	//     nobody visibility (TaskTeamMembership reads active teams only) and its queue would vanish.
	// Errors are returned PER FIELD so the screen can show each one in red under its own control.
	// ==========================================================================================

	public sealed record TaskTeamPerson(int Id, string Name, string? Photo, string Initials, bool Online);

	/// A task type a team can take over: its queue receives every new task of the type (§9.24).
	public sealed record TaskTeamTypeOption(string Code, string NameAr, string NameEn, string ModuleAr, string ModuleEn, int? TeamId);

	public sealed class TaskTeamRow
	{
		public int Id { get; init; }
		public string NameAr { get; init; } = "";
		public string? NameEn { get; init; }
		public string Mode { get; init; } = TaskTeamAssignModes.None;
		public bool IsActive { get; init; }
		/// §10.12: most open tasks one member may hold before hand-out skips them (null = no cap).
		public int? MaxOpenPerMember { get; init; }
		public TaskTeamPerson? Lead { get; init; }
		public IReadOnlyList<TaskTeamPerson> Members { get; init; } = Array.Empty<TaskTeamPerson>();
		/// Open tasks waiting in the queue with nobody holding them, plus open tasks of the team's types that are not in any
		/// queue yet (they join it on the next sweep, or at once when «وزّع الطابور الآن» is pressed): what the button hands out.
		public int Waiting { get; init; }
		/// Open tasks of this team, held or waiting.
		public int Open { get; init; }
		/// Task types whose new tasks go to this team's queue (TaskTypes.DefaultTeamId).
		public IReadOnlyList<string> TypeCodes { get; init; } = Array.Empty<string>();
	}

	public sealed class TaskTeamSaveInput
	{
		public int Id { get; set; }
		public string? NameAr { get; set; }
		public string? NameEn { get; set; }
		public int? LeadEmployeeId { get; set; }
		public string? Mode { get; set; }
		public bool IsActive { get; set; } = true;
		/// Empty = no cap. 1..500 otherwise (the database refuses anything else: CK_TaskTeams_MaxOpen).
		public string? MaxOpenPerMember { get; set; }
		public List<int>? MemberIds { get; set; }
		public List<string>? TypeCodes { get; set; }
	}

	public sealed class TaskTeamSaveResult
	{
		public bool Ok => Errors.Count == 0;
		public int Id { get; init; }
		/// field name (as the form posts it) → (Arabic, English) message.
		public Dictionary<string, (string Ar, string En)> Errors { get; } = new(StringComparer.Ordinal);
	}

	public interface ITaskTeamAdminService
	{
		Task<(IReadOnlyList<TaskTeamRow> Rows, int Total)> ListAsync(int companyId, string? q, int page, int pageSize, CancellationToken ct = default);
		/// Active employees of the company as pickers show them: photo, initials, online first.
		Task<IReadOnlyList<TaskTeamPerson>> PeopleAsync(int companyId, CancellationToken ct = default);
		Task<TaskTeamSaveResult> SaveAsync(int companyId, TaskTeamSaveInput input, CancellationToken ct = default);
		/// Every task type the company knows (its own rows and the system catalogue), with the team that handles it.
		Task<IReadOnlyList<TaskTeamTypeOption>> TypeOptionsAsync(int companyId, CancellationToken ct = default);
	}

	public sealed class TaskTeamAdminService : ITaskTeamAdminService
	{
		public const int NameMax = 200;
		public const int MaxOpenMin = 1, MaxOpenMax = 500;
		private readonly CrossDbContext _db;
		private readonly Func<int, bool> _isOnline;

		public TaskTeamAdminService(CrossDbContext db) : this(db, CrossBuy.Hubs.ChatHub.IsOnline) { }
		public TaskTeamAdminService(CrossDbContext db, Func<int, bool> isOnline) { _db = db; _isOnline = isOnline; }

		public async Task<(IReadOnlyList<TaskTeamRow> Rows, int Total)> ListAsync(int companyId, string? q, int page, int pageSize, CancellationToken ct = default)
		{
			if (companyId <= 0) return (Array.Empty<TaskTeamRow>(), 0);
			if (page < 1) page = 1;
			if (pageSize < 1 || pageSize > 100) pageSize = 20;

			var teams = _db.TaskTeams.AsNoTracking().Where(t => t.CompanyId == companyId);
			if (!string.IsNullOrWhiteSpace(q))
			{
				var term = q.Trim();
				teams = teams.Where(t => t.NameAr.Contains(term) || (t.NameEn != null && t.NameEn.Contains(term)));
			}
			int total = await teams.CountAsync(ct);
			var page1 = await teams.OrderByDescending(t => t.IsActive).ThenBy(t => t.NameAr)
				.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
			if (page1.Count == 0) return (Array.Empty<TaskTeamRow>(), total);

			var ids = page1.Select(t => t.ID).ToList();
			var members = await _db.TaskTeamMembers.AsNoTracking()
				.Where(m => m.CompanyId == companyId && ids.Contains(m.TeamId))
				.Select(m => new { m.TeamId, m.EmployeeId }).ToListAsync(ct);
			var counts = await _db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.AssigneeTeamId != null && ids.Contains(t.AssigneeTeamId.Value) && t.Status != TaskStatuses.Done)
				.GroupBy(t => t.AssigneeTeamId!.Value)
				.Select(g => new { Team = g.Key, Open = g.Count(), Waiting = g.Count(x => x.AssigneeEmployeeId == 0) })
				.ToDictionaryAsync(x => x.Team, ct);
			var types = await _db.TaskTypes.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.DefaultTeamId != null && ids.Contains(t.DefaultTeamId.Value))
				.Select(t => new { Team = t.DefaultTeamId!.Value, t.Code }).ToListAsync(ct);
			var typeCodes = types.Select(x => x.Code).Distinct().ToList();
			var outside = typeCodes.Count == 0 ? new Dictionary<string, int>() : await _db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.AssigneeEmployeeId == 0 && t.AssigneeTeamId == null && t.Status != TaskStatuses.Done
					&& t.TaskTypeCode != null && typeCodes.Contains(t.TaskTypeCode))
				.GroupBy(t => t.TaskTypeCode!).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, StringComparer.Ordinal, ct);

			var personIds = members.Select(m => m.EmployeeId)
				.Concat(page1.Where(t => t.LeadEmployeeId is > 0).Select(t => t.LeadEmployeeId!.Value)).Distinct().ToList();
			var people = (await PeopleByIdAsync(companyId, personIds, ct));

			var rows = page1.Select(t => new TaskTeamRow
			{
				Id = t.ID, NameAr = t.NameAr, NameEn = t.NameEn, Mode = t.AutoAssignMode, IsActive = t.IsActive, MaxOpenPerMember = t.MaxOpenPerMember,
				Lead = t.LeadEmployeeId is int l && people.TryGetValue(l, out var lp) ? lp : null,
				Members = members.Where(m => m.TeamId == t.ID && people.ContainsKey(m.EmployeeId))
					.Select(m => people[m.EmployeeId])
					.OrderByDescending(p => p.Online).ThenBy(p => p.Name, StringComparer.CurrentCulture).ToList(),
				Open = counts.TryGetValue(t.ID, out var c) ? c.Open : 0,
				Waiting = (counts.TryGetValue(t.ID, out var c2) ? c2.Waiting : 0)
					+ types.Where(x => x.Team == t.ID).Sum(x => outside.TryGetValue(x.Code, out var n) ? n : 0),
				TypeCodes = types.Where(x => x.Team == t.ID).Select(x => x.Code).OrderBy(x => x, StringComparer.Ordinal).ToList(),
			}).ToList();
			return (rows, total);
		}

		public async Task<IReadOnlyList<TaskTeamTypeOption>> TypeOptionsAsync(int companyId, CancellationToken ct = default)
		{
			if (companyId <= 0) return Array.Empty<TaskTeamTypeOption>();
			var rows = await _db.TaskTypes.AsNoTracking().Where(t => t.CompanyId == companyId && t.IsActive)
				.Select(t => new { t.Code, t.NameAr, t.NameEn, t.Module, t.DefaultTeamId }).ToListAsync(ct);
			var all = rows.Select(r => (r.Code, r.NameAr, NameEn: r.NameEn ?? r.NameAr, r.Module, r.DefaultTeamId)).ToList();
			// Catalogue types the company has not met yet are offered too: a team can take a type over
			// before its first task arrives. The row is created on save.
			var known = (await _db.TaskTypes.AsNoTracking().Where(t => t.CompanyId == companyId).Select(t => t.Code).ToListAsync(ct))
				.ToHashSet(StringComparer.Ordinal);
			foreach (var spec in TaskTypeCatalogue.System.Where(sp => !known.Contains(sp.Code)))
				all.Add((spec.Code, spec.NameAr, spec.NameEn, spec.Module, null));
			return all.Select(a =>
			{
				var (mAr, mEn) = TeamProductivity.AreaName(a.Module);
				return new TaskTeamTypeOption(a.Code, a.NameAr, a.NameEn, mAr, mEn, a.DefaultTeamId);
			}).OrderBy(o => o.ModuleEn, StringComparer.Ordinal).ThenBy(o => o.NameEn, StringComparer.Ordinal).ToList();
		}

		public async Task<IReadOnlyList<TaskTeamPerson>> PeopleAsync(int companyId, CancellationToken ct = default)
		{
			if (companyId <= 0) return Array.Empty<TaskTeamPerson>();
			var all = await PeopleByIdAsync(companyId, null, ct);
			return all.Values.OrderByDescending(p => p.Online).ThenBy(p => p.Name, StringComparer.CurrentCulture).ToList();
		}

		private async Task<Dictionary<int, TaskTeamPerson>> PeopleByIdAsync(int companyId, List<int>? ids, CancellationToken ct)
		{
			var q = _db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == companyId && e.IsActive);
			if (ids != null) q = q.Where(e => ids.Contains(e.ID));
			var rows = await q.Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).ToListAsync(ct);
			return rows.ToDictionary(e => e.ID, e => new TaskTeamPerson(e.ID, EmployeeNames.Of(e.FullName, e.FullNameEn),
				PersonTile.Photo(e.ProfileImage), PersonTile.Initials(e.FullName, e.FullNameEn), _isOnline(e.ID)));
		}

		public async Task<TaskTeamSaveResult> SaveAsync(int companyId, TaskTeamSaveInput input, CancellationToken ct = default)
		{
			var errors = new Dictionary<string, (string Ar, string En)>(StringComparer.Ordinal);
			string nameAr = (input.NameAr ?? "").Trim();
			string? nameEn = string.IsNullOrWhiteSpace(input.NameEn) ? null : input.NameEn.Trim();
			var memberIds = (input.MemberIds ?? new()).Where(i => i > 0).Distinct().ToList();
			string mode = input.Mode ?? TaskTeamAssignModes.None;

			if (companyId <= 0)
				return Fail("nameAr", "لم تُحدَّد الشركة.", "The company is not resolved.");

			TaskTeam? team = null;
			if (input.Id > 0)
			{
				team = await _db.TaskTeams.FirstOrDefaultAsync(t => t.ID == input.Id && t.CompanyId == companyId, ct);
				if (team == null) return Fail("nameAr", "الفريق غير موجود.", "The team does not exist.");
			}

			if (nameAr.Length == 0) errors["nameAr"] = ("اسم الفريق بالعربية مطلوب.", "The Arabic team name is required.");
			else if (nameAr.Length > NameMax) errors["nameAr"] = ($"الاسم أطول من {NameMax} حرفًا.", $"The name is longer than {NameMax} characters.");
			else if (await _db.TaskTeams.AsNoTracking().AnyAsync(t => t.CompanyId == companyId && t.ID != input.Id && t.NameAr == nameAr, ct))
				errors["nameAr"] = ("يوجد فريق آخر بهذا الاسم.", "Another team already has this name.");
			if (nameEn is { Length: > NameMax }) errors["nameEn"] = ($"الاسم أطول من {NameMax} حرفًا.", $"The name is longer than {NameMax} characters.");

			var typeCodes = (input.TypeCodes ?? new List<string>()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct(StringComparer.Ordinal).ToList();
			if (typeCodes.Count > 0)
			{
				var known = await _db.TaskTypes.AsNoTracking().Where(t => t.CompanyId == companyId && typeCodes.Contains(t.Code)).Select(t => t.Code).ToListAsync(ct);
				if (typeCodes.Any(c => !known.Contains(c) && TaskTypeCatalogue.Find(c) == null))
					errors["typeCodes"] = ("أحد أنواع المهام غير معروف.", "One of the task types is unknown.");
			}

			int? cap = null;
			string capText = (input.MaxOpenPerMember ?? "").Trim();
			if (capText.Length > 0)
			{
				if (!int.TryParse(capText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var c) || c < MaxOpenMin || c > MaxOpenMax)
					errors["maxOpenPerMember"] = ($"اكتب عددًا صحيحًا من {MaxOpenMin} إلى {MaxOpenMax}، أو اتركه فارغًا بلا حدّ.",
						$"Enter a whole number from {MaxOpenMin} to {MaxOpenMax}, or leave it empty for no cap.");
				else cap = c;
			}

			if (!TaskTeamAssignModes.IsKnown(mode)) errors["mode"] = ("اختر طريقة التوزيع.", "Choose how work is handed out.");

			var named = memberIds.ToList();
			if (input.LeadEmployeeId is > 0) named.Add(input.LeadEmployeeId.Value);
			var valid = await _db.Employee.AsNoTracking()
				.Where(e => e.EmpCompanyID == companyId && e.IsActive && named.Contains(e.ID)).Select(e => e.ID).ToListAsync(ct);
			if (input.LeadEmployeeId is > 0 && !valid.Contains(input.LeadEmployeeId.Value))
				errors["leadEmployeeId"] = ("رئيس الفريق ليس موظفًا نشطًا في هذه الشركة.", "The lead is not an active employee of this company.");
			if (memberIds.Any(id => !valid.Contains(id)))
				errors["memberIds"] = ("أحد الأعضاء ليس موظفًا نشطًا في هذه الشركة.", "A member is not an active employee of this company.");
			else if (memberIds.Count == 0)
				errors["memberIds"] = ("أضف عضوًا واحدًا على الأقل.", "Add at least one member.");

			if (team != null && team.IsActive && !input.IsActive)
			{
				int waiting = await _db.TaskItems.AsNoTracking().CountAsync(t => t.CompanyId == companyId && t.AssigneeTeamId == team.ID
					&& t.AssigneeEmployeeId == 0 && t.Status != TaskStatuses.Done, ct);
				if (waiting > 0)
					errors["isActive"] = ($"في طابور الفريق {waiting} مهمة لم يستلمها أحد؛ وزّعها قبل إيقاف الفريق.",
						$"{waiting} task(s) wait unclaimed in this team's queue; hand them out before switching the team off.");
			}

			if (errors.Count > 0)
			{
				var bad = new TaskTeamSaveResult { Id = input.Id };
				foreach (var kv in errors) bad.Errors[kv.Key] = kv.Value;
				return bad;
			}

			var now = DateTime.UtcNow;
			await using (var tx = await ScopedTx.BeginOrJoinAsync(_db))
			{
				if (team == null)
				{
					team = new TaskTeam { CompanyId = companyId, CreatedAt = now };
					_db.TaskTeams.Add(team);
				}
				team.NameAr = nameAr;
				team.NameEn = nameEn;
				team.LeadEmployeeId = input.LeadEmployeeId is > 0 ? input.LeadEmployeeId : null;
				team.AutoAssignMode = mode;
				team.IsActive = input.IsActive;
				team.MaxOpenPerMember = cap;
				await _db.SaveChangesAsync(ct);

				// Members: replace the set. Rows that stay keep their id and CreatedAt (when they joined).
				var existing = await _db.TaskTeamMembers.Where(m => m.TeamId == team.ID && m.CompanyId == companyId).ToListAsync(ct);
				_db.TaskTeamMembers.RemoveRange(existing.Where(m => !memberIds.Contains(m.EmployeeId)));
				foreach (var id in memberIds.Where(id => existing.All(m => m.EmployeeId != id)))
					_db.TaskTeamMembers.Add(new TaskTeamMember { CompanyId = companyId, TeamId = team.ID, EmployeeId = id, CreatedAt = now });
				// The round-robin cursor may point at someone who just left: harmless, it simply moves on.
				await _db.SaveChangesAsync(ct);

				// Task types this team handles: theirs now, and released by this team when unticked. A type
				// held by another team MOVES here — one type has one queue.
				foreach (var code in typeCodes)
					await TaskTypeCatalogue.EnsureAsync(_db, companyId, code, now, ct);
				int teamId = team.ID;
				await _db.TaskTypes.Where(t => t.CompanyId == companyId && t.DefaultTeamId == teamId && !typeCodes.Contains(t.Code))
					.ExecuteUpdateAsync(u => u.SetProperty(t => t.DefaultTeamId, (int?)null), ct);
				if (typeCodes.Count > 0)
					await _db.TaskTypes.Where(t => t.CompanyId == companyId && typeCodes.Contains(t.Code))
						.ExecuteUpdateAsync(u => u.SetProperty(t => t.DefaultTeamId, (int?)teamId), ct);
				await tx.CommitAsync();
			}
			return new TaskTeamSaveResult { Id = team.ID };
		}

		private static TaskTeamSaveResult Fail(string field, string ar, string en)
		{
			var r = new TaskTeamSaveResult();
			r.Errors[field] = (ar, en);
			return r;
		}
	}
}
