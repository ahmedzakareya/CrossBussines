using CrossBuy.BL.Hr;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// ==========================================================================================
	// SKILL-BASED ROUTING (docs/CrossBuy_Tasks_Hub_Design.md §10.10; owner 2026-12-12 «تمام ابدا»).
	//
	// "Who can do this type of task?" is answered from what the system ALREADY records, so nobody keeps a
	// skills list by hand:
	//   1. EXPERIENCE — the person's finished tasks of the same type in the last year: how many, and how
	//      many by their due time. Read live from TaskItems.
	//   2. TRAINING  — a course linked to the type (TaskTypeCourses) that the person COMPLETED
	//      (TrainingEnrollments, HR's own table; read only).
	//   3. APPRAISAL — the latest submitted appraisal score (0..100). Its criteria are general («الجودة»,
	//      «الإنتاجية»), so it never qualifies anyone; it only breaks a tie.
	//   4. THE MANAGER'S WORD (TaskSkills) overrides the rest: Qualified makes a person fit with no record;
	//      Excluded keeps the type away from them whatever their record says.
	//
	// QUALIFIED = the manager said so, or (not excluded and (did the type before, or completed a linked course)).
	//
	// THE PICK (team mode «حسب المهارة»), in this order:
	//   * never an excluded member;
	//   * the qualified members, when any; else every member not excluded (a queue must not stall because
	//     the type is new: someone has to do it first, and that is how experience starts);
	//   * online first (house rule), then the fewest open tasks, then the best experience score, then the
	//     appraisal, then the lowest id (deterministic).
	//
	// LEVELS AND EXPIRY (§10.12, slice 006; owner 2026-12-13 «اشتغل علي نقاط الضعف»):
	//   * a person's LEVEL for a type is 1 مبتدئ / 2 متمكّن / 3 خبير. The manager's Level, on a Qualified word, wins;
	//     otherwise it is derived from the record: ≥ ExpertDone finished with ≥ ExpertOnTimePct% on time → خبير;
	//     ≥ ProficientDone finished → متمكّن; any other qualified person → مبتدئ. Not qualified = level 0.
	//   * the manager's word may carry ValidUntil (a date): after it the word is ignored as if never given.
	//   * a course link may carry ValidMonths: a completion older than that no longer qualifies (a lapsed licence).
	//   * a type may require MinSkillLevel: the qualified pool keeps only people at or above it, and when NOBODY in the
	//     team reaches it the task is NOT handed to a weaker member — it waits in the team queue for the manager.
	//   * among the pool the order stays: online, least load; then the higher level, then the experience score.
	// A task with no type falls back to least load. Every read is scoped to the company; nothing is written here
	// except the manager's word and the course links, each validated against the same company.
	// ==========================================================================================

	public sealed record SkillFit(
		int EmployeeId,
		int Done,
		int OnTime,
		string? CourseTitle,
		string? Stance,
		string? StanceNote,
		decimal? Appraisal,
		bool Qualified,
		double Score)
	{
		/// 0 = not qualified; else TaskSkillLevels (1..3).
		public int Level { get; init; }
		/// True when the level is the manager's word, not derived from the record.
		public bool LevelByManager { get; init; }
		/// The date the manager's word lapses on (inclusive), when it has one.
		public DateTime? StanceValidUntil { get; init; }
		/// The manager's word exists but its date has passed, so it is ignored.
		public bool StanceExpired { get; init; }
		/// A linked course was completed but its validity has run out.
		public string? LapsedCourseTitle { get; init; }
		/// The share of finished tasks done by their due time, 0..100; null with no finished task.
		public int? OnTimePct => Done > 0 ? (int)Math.Round(100.0 * OnTime / Done) : null;
	}

	public sealed record SkillPersonRow(int EmployeeId, string Name, string? Photo, string Initials, bool Active, SkillFit Fit, bool TeamMember);

	public sealed record SkillTypeRow(string Code, string NameAr, string NameEn, string Module, int? TeamId, string? TeamNameAr, string? TeamNameEn,
		string TeamMode, int Qualified, int Excluded, int Courses)
	{
		/// §10.12: the least level this type needs (TaskSkillLevels), null = any.
		public int? MinSkillLevel { get; init; }
	}

	public sealed record SkillCourseRow(int CourseId, string Title, string? TitleEn, bool Linked, int Completed)
	{
		/// §10.12: months a completion qualifies for (null = for good).
		public int? ValidMonths { get; init; }
	}

	public sealed class TaskSkillWriteResult
	{
		public bool Ok => Errors.Count == 0;
		public Dictionary<string, (string Ar, string En)> Errors { get; } = new(StringComparer.Ordinal);
		internal static TaskSkillWriteResult Fail(string field, string ar, string en) { var r = new TaskSkillWriteResult(); r.Errors[field] = (ar, en); return r; }
	}

	/// The pure part: who fits, and whom to pick. Static so the assignment service, the queue sweep and the
	/// task orchestration all use ONE rule without a service dependency between them.
	public static class TaskSkillRouting
	{
		public const int ExperienceWindowDays = 365;
		/// How many finished tasks of a type are read per pick at most (the newest).
		public const int MaxHistoryRows = 5000;
		public const int ExpertDone = 20, ExpertOnTimePct = 80, ProficientDone = 5;

		/// The level the record alone earns (no manager's word): see the header.
		public static int DerivedLevel(bool qualified, int done, int onTime)
		{
			if (!qualified) return 0;
			if (done >= ExpertDone && 100 * onTime >= ExpertOnTimePct * done) return TaskSkillLevels.Expert;
			if (done >= ProficientDone) return TaskSkillLevels.Proficient;
			return TaskSkillLevels.Beginner;
		}

		public static async Task<Dictionary<int, SkillFit>> FitAsync(CrossDbContext db, int companyId, string typeCode, IReadOnlyCollection<int> employeeIds, CancellationToken ct = default)
		{
			var result = new Dictionary<int, SkillFit>();
			var ids = employeeIds.Where(i => i > 0).Distinct().ToList();
			if (companyId <= 0 || string.IsNullOrWhiteSpace(typeCode) || ids.Count == 0) return result;
			var since = DateTime.UtcNow.AddDays(-ExperienceWindowDays);

			// 1. experience: finished tasks of the type, newest first. Due dates are the company's wall clock and
			//    completion is UTC, so on-time is judged with completion turned to local time.
			var done = await db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.TaskTypeCode == typeCode && t.Status == TaskStatuses.Done
					&& t.CompletedAt != null && t.CompletedAt >= since && ids.Contains(t.AssigneeEmployeeId))
				.OrderByDescending(t => t.CompletedAt).Take(MaxHistoryRows)
				.Select(t => new { t.AssigneeEmployeeId, t.CompletedAt, t.DueDate })
				.ToListAsync(ct);
			var exp = done.GroupBy(x => x.AssigneeEmployeeId).ToDictionary(g => g.Key, g => (
				Done: g.Count(),
				OnTime: g.Count(x => x.DueDate == null || DateTime.SpecifyKind(x.CompletedAt!.Value, DateTimeKind.Utc).ToLocalTime() <= x.DueDate.Value)));

			// 2. training: a completed enrolment in a course linked to the type, still within the link's validity
			//    (ValidMonths from CompletedAt; a completion with no date cannot prove it is recent, so it lapses).
			var courses = await db.TaskTypeCourses.AsNoTracking()
				.Where(c => c.CompanyId == companyId && c.TaskTypeCode == typeCode)
				.Join(db.TrainingCourses.AsNoTracking().Where(c => c.CompanyID == companyId), l => l.CourseId, c => c.ID, (l, c) => new { c.ID, c.Title, l.ValidMonths })
				.ToListAsync(ct);
			var courseIds = courses.Select(c => c.ID).ToList();
			var enrolments = await db.TrainingEnrollments.AsNoTracking()
				.Where(e => courseIds.Count > 0 && e.CompanyID == companyId && e.Status == "Completed" && courseIds.Contains(e.CourseId) && ids.Contains(e.EmployeeID))
				.Select(e => new { e.EmployeeID, e.CourseId, e.CompletedAt }).ToListAsync(ct);
			var nowUtc = DateTime.UtcNow;
			bool StillValid(int courseId, DateTime? completedAt)
			{
				var link = courses.First(c => c.ID == courseId);
				return link.ValidMonths is not int months || (completedAt is DateTime at && at.AddMonths(months) >= nowUtc);
			}
			var trained = enrolments.Where(e => StillValid(e.CourseId, e.CompletedAt))
				.GroupBy(e => e.EmployeeID).ToDictionary(g => g.Key, g => courses.First(c => c.ID == g.First().CourseId).Title);
			var lapsed = enrolments.Where(e => !StillValid(e.CourseId, e.CompletedAt))
				.GroupBy(e => e.EmployeeID).ToDictionary(g => g.Key, g => courses.First(c => c.ID == g.First().CourseId).Title);

			// 3. appraisal: the latest submitted one per person.
			var appraisals = (await db.Appraisals.AsNoTracking()
				.Where(a => a.CompanyID == companyId && a.Status >= 1 && ids.Contains(a.EmployeeID))
				.Select(a => new { a.EmployeeID, a.TotalScore, At = a.SubmittedAt ?? a.CreatedAt, a.ID }).ToListAsync(ct))
				.GroupBy(a => a.EmployeeID).ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.At).ThenByDescending(a => a.ID).First().TotalScore);

			// 4. the manager's word.
			var stances = await db.TaskSkills.AsNoTracking()
				.Where(s => s.CompanyId == companyId && s.TaskTypeCode == typeCode && ids.Contains(s.EmployeeId))
				.ToDictionaryAsync(s => s.EmployeeId, ct);

			// ValidUntil is a calendar date in the company's wall clock: the word holds through that whole day.
			var today = DateTime.Now.Date;
			foreach (var id in ids)
			{
				exp.TryGetValue(id, out var e);
				trained.TryGetValue(id, out var course);
				lapsed.TryGetValue(id, out var lapsedCourse);
				stances.TryGetValue(id, out var raw);
				bool stanceExpired = raw?.ValidUntil is DateTime until && until.Date < today;
				var st = stanceExpired ? null : raw;
				decimal? appraisal = appraisals.TryGetValue(id, out var a) ? a : null;
				bool excluded = st?.Stance == TaskSkillStances.Excluded;
				bool byManager = st?.Stance == TaskSkillStances.Qualified;
				bool qualified = !excluded && (byManager || e.Done > 0 || course != null);
				double score = excluded ? 0 : e.Done * (e.Done > 0 ? 0.5 + 0.5 * e.OnTime / e.Done : 0)
					+ (course != null ? 3 : 0) + (byManager ? 5 : 0);
				bool managerLevel = byManager && TaskSkillLevels.IsKnown(st!.Level);
				int level = managerLevel ? st!.Level!.Value : DerivedLevel(qualified, e.Done, e.OnTime);
				result[id] = new SkillFit(id, e.Done, e.OnTime, course, raw?.Stance, raw?.Note, appraisal, qualified, Math.Round(score, 2))
				{
					Level = level, LevelByManager = managerLevel, StanceValidUntil = raw?.ValidUntil, StanceExpired = stanceExpired,
					LapsedCourseTitle = course == null ? lapsedCourse : null,
				};
			}
			return result;
		}

		/// The member to give a task of this type to, or null (nobody eligible: everyone is excluded, or no members).
		public static async Task<int?> PickAsync(CrossDbContext db, int companyId, string? typeCode, IReadOnlyList<int> members, Func<int, bool> isOnline, CancellationToken ct = default)
		{
			if (members.Count == 0) return null;
			var load = await db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.Status != TaskStatuses.Done && members.Contains(t.AssigneeEmployeeId))
				.GroupBy(t => t.AssigneeEmployeeId).Select(g => new { Id = g.Key, N = g.Count() })
				.ToDictionaryAsync(x => x.Id, x => x.N, ct);
			int Load(int id) => load.TryGetValue(id, out var n) ? n : 0;

			if (string.IsNullOrWhiteSpace(typeCode))
			{
				var online0 = members.Where(isOnline).ToList();
				return (online0.Count > 0 ? online0 : members).OrderBy(Load).ThenBy(id => id).First();
			}

			var fit = await FitAsync(db, companyId, typeCode!, members, ct);
			// An expired word is no word: only a CURRENT exclusion keeps a person away.
			bool Excluded(int id) => fit.TryGetValue(id, out var f) && f.Stance == TaskSkillStances.Excluded && !f.StanceExpired;
			var candidates = members.Where(id => !Excluded(id)).ToList();
			if (candidates.Count == 0) return null;
			int minLevel = await db.TaskTypes.AsNoTracking().Where(t => t.CompanyId == companyId && t.Code == typeCode)
				.Select(t => t.MinSkillLevel).FirstOrDefaultAsync(ct) ?? 0;
			int LevelOf(int id) => fit.TryGetValue(id, out var f) ? f.Level : 0;
			var qualified = candidates.Where(id => fit.TryGetValue(id, out var f) && f.Qualified && f.Level >= minLevel).ToList();
			// With a minimum level the task never goes to someone below it: nobody fit = it waits for the manager.
			if (minLevel > 0 && qualified.Count == 0) return null;
			var set = qualified.Count > 0 ? qualified : candidates;
			var online = set.Where(isOnline).ToList();
			var pool = online.Count > 0 ? online : set;
			return pool
				.OrderBy(Load)
				.ThenByDescending(LevelOf)
				.ThenByDescending(id => fit.TryGetValue(id, out var f) ? f.Score : 0)
				.ThenByDescending(id => fit.TryGetValue(id, out var f) ? f.Appraisal ?? 0 : 0)
				.ThenBy(id => id)
				.First();
		}

		/// Active members of a team of this company (the same rule the other modes use: a lead is not a member).
		public static Task<List<int>> MembersAsync(CrossDbContext db, int companyId, int teamId, CancellationToken ct = default) =>
			db.TaskTeamMembers.AsNoTracking()
				.Where(m => m.TeamId == teamId && m.CompanyId == companyId)
				.Join(db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == companyId && e.IsActive), m => m.EmployeeId, e => e.ID, (m, e) => m.EmployeeId)
				.Distinct().OrderBy(id => id).ToListAsync(ct);
	}

	public interface ITaskSkillService
	{
		/// Task types of the company with their team, its mode, and how many people are marked/linked.
		Task<List<SkillTypeRow>> TypesAsync(int companyId, CancellationToken ct = default);

		/// The people who matter for one type: the members of its team, anyone who did it in the last year, anyone the
		/// manager marked, anyone who completed a linked course. Best fit first. Searchable by name, paged.
		Task<(List<SkillPersonRow> Rows, int Total)> PeopleAsync(int companyId, string typeCode, string? q, int page, int pageSize, bool isAr, Func<int, bool> isOnline, CancellationToken ct = default);

		/// The company's active training courses, the linked ones first, with how many completed each.
		Task<List<SkillCourseRow>> CoursesAsync(int companyId, string typeCode, CancellationToken ct = default);

		/// The manager's word: Qualified, Excluded, or null to clear it. level (1..3, Qualified only) and validUntil are optional.
		Task<TaskSkillWriteResult> SetStanceAsync(int companyId, string typeCode, int employeeId, string? stance, string? note, int actorEmployeeId,
			int? level = null, DateTime? validUntil = null, CancellationToken ct = default);

		/// Link or unlink a training course to a type; validMonths (1..120, null = for good) applies to a linked course.
		Task<TaskSkillWriteResult> SetCourseAsync(int companyId, string typeCode, int courseId, bool linked, int actorEmployeeId,
			int? validMonths = null, CancellationToken ct = default);

		/// §10.12: the least level a type's tasks need (1..3), or null for any.
		Task<TaskSkillWriteResult> SetMinLevelAsync(int companyId, string typeCode, int? minLevel, CancellationToken ct = default);
	}

	public sealed class TaskSkillService : ITaskSkillService
	{
		public const int MaxPageSize = 50;
		private readonly CrossDbContext _db;
		public TaskSkillService(CrossDbContext db) { _db = db; }

		public async Task<List<SkillTypeRow>> TypesAsync(int companyId, CancellationToken ct = default)
		{
			if (companyId <= 0) return new();
			var types = await _db.TaskTypes.AsNoTracking().Where(t => t.CompanyId == companyId && t.IsActive)
				.OrderBy(t => t.Module).ThenBy(t => t.NameAr)
				.Select(t => new { t.Code, t.NameAr, t.NameEn, t.Module, t.DefaultTeamId, t.MinSkillLevel }).ToListAsync(ct);
			var teams = await _db.TaskTeams.AsNoTracking().Where(t => t.CompanyId == companyId)
				.ToDictionaryAsync(t => t.ID, t => new { t.NameAr, t.NameEn, t.AutoAssignMode }, ct);
			var marks = await _db.TaskSkills.AsNoTracking().Where(s => s.CompanyId == companyId)
				.GroupBy(s => new { s.TaskTypeCode, s.Stance }).Select(g => new { g.Key.TaskTypeCode, g.Key.Stance, N = g.Count() }).ToListAsync(ct);
			var links = await _db.TaskTypeCourses.AsNoTracking().Where(c => c.CompanyId == companyId)
				.GroupBy(c => c.TaskTypeCode).Select(g => new { Code = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Code, x => x.N, ct);
			return types.Select(t =>
			{
				var team = t.DefaultTeamId is int id && teams.TryGetValue(id, out var tm) ? tm : null;
				return new SkillTypeRow(t.Code, t.NameAr, t.NameEn ?? t.NameAr, t.Module, t.DefaultTeamId, team?.NameAr, team?.NameEn ?? team?.NameAr,
					team?.AutoAssignMode ?? TaskTeamAssignModes.None,
					marks.Where(m => m.TaskTypeCode == t.Code && m.Stance == TaskSkillStances.Qualified).Sum(m => m.N),
					marks.Where(m => m.TaskTypeCode == t.Code && m.Stance == TaskSkillStances.Excluded).Sum(m => m.N),
					links.TryGetValue(t.Code, out var n) ? n : 0) { MinSkillLevel = t.MinSkillLevel };
			}).ToList();
		}

		public async Task<(List<SkillPersonRow> Rows, int Total)> PeopleAsync(int companyId, string typeCode, string? q, int page, int pageSize, bool isAr, Func<int, bool> isOnline, CancellationToken ct = default)
		{
			if (companyId <= 0 || string.IsNullOrWhiteSpace(typeCode)) return (new(), 0);
			pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
			page = Math.Max(1, page);
			var type = await _db.TaskTypes.AsNoTracking().FirstOrDefaultAsync(t => t.CompanyId == companyId && t.Code == typeCode, ct);
			if (type == null) return (new(), 0);
			var since = DateTime.UtcNow.AddDays(-TaskSkillRouting.ExperienceWindowDays);

			var members = type.DefaultTeamId is int team ? await TaskSkillRouting.MembersAsync(_db, companyId, team, ct) : new List<int>();
			var did = await _db.TaskItems.AsNoTracking()
				.Where(t => t.CompanyId == companyId && t.TaskTypeCode == typeCode && t.Status == TaskStatuses.Done && t.CompletedAt >= since && t.AssigneeEmployeeId > 0)
				.Select(t => t.AssigneeEmployeeId).Distinct().ToListAsync(ct);
			var marked = await _db.TaskSkills.AsNoTracking().Where(s => s.CompanyId == companyId && s.TaskTypeCode == typeCode).Select(s => s.EmployeeId).ToListAsync(ct);
			var courseIds = await _db.TaskTypeCourses.AsNoTracking().Where(c => c.CompanyId == companyId && c.TaskTypeCode == typeCode).Select(c => c.CourseId).ToListAsync(ct);
			var trained = courseIds.Count == 0 ? new List<int>() : await _db.TrainingEnrollments.AsNoTracking()
				.Where(e => e.CompanyID == companyId && e.Status == "Completed" && courseIds.Contains(e.CourseId)).Select(e => e.EmployeeID).Distinct().ToListAsync(ct);
			var ids = members.Concat(did).Concat(marked).Concat(trained).Distinct().ToList();

			var people = await _db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == companyId && ids.Contains(e.ID))
				.Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage, e.IsActive }).ToListAsync(ct);
			string? term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
			if (term != null)
				people = people.Where(p => (p.FullName ?? "").Contains(term, StringComparison.CurrentCultureIgnoreCase)
					|| (p.FullNameEn ?? "").Contains(term, StringComparison.CurrentCultureIgnoreCase)).ToList();

			var fit = await TaskSkillRouting.FitAsync(_db, companyId, typeCode, people.Select(p => p.ID).ToList(), ct);
			var memberSet = members.ToHashSet();
			var rows = people.Select(p => new SkillPersonRow(p.ID,
					isAr ? (p.FullName ?? p.FullNameEn ?? "") : (p.FullNameEn ?? p.FullName ?? ""),
					PersonTile.Photo(p.ProfileImage), PersonTile.Initials(p.FullName, p.FullNameEn), p.IsActive, fit[p.ID], memberSet.Contains(p.ID)))
				.OrderBy(r => r.Fit.Stance == TaskSkillStances.Excluded && !r.Fit.StanceExpired)
				.ThenByDescending(r => r.Fit.Qualified)
				.ThenByDescending(r => r.Fit.Level)
				.ThenByDescending(r => r.Fit.Score)
				.ThenByDescending(r => isOnline(r.EmployeeId))
				.ThenBy(r => r.Name)
				.ToList();
			return (rows.Skip((page - 1) * pageSize).Take(pageSize).ToList(), rows.Count);
		}

		public async Task<List<SkillCourseRow>> CoursesAsync(int companyId, string typeCode, CancellationToken ct = default)
		{
			if (companyId <= 0 || string.IsNullOrWhiteSpace(typeCode)) return new();
			var links = await _db.TaskTypeCourses.AsNoTracking().Where(c => c.CompanyId == companyId && c.TaskTypeCode == typeCode)
				.Select(c => new { c.CourseId, c.ValidMonths }).ToListAsync(ct);
			var linked = links.Select(l => l.CourseId).ToHashSet();
			var courses = await _db.TrainingCourses.AsNoTracking().Where(c => c.CompanyID == companyId && (c.IsActive || linked.Contains(c.ID)))
				.Select(c => new { c.ID, c.Title, c.TitleEn }).ToListAsync(ct);
			var ids = courses.Select(c => c.ID).ToList();
			var completed = await _db.TrainingEnrollments.AsNoTracking()
				.Where(e => e.CompanyID == companyId && e.Status == "Completed" && ids.Contains(e.CourseId))
				.GroupBy(e => e.CourseId).Select(g => new { Id = g.Key, N = g.Select(x => x.EmployeeID).Distinct().Count() })
				.ToDictionaryAsync(x => x.Id, x => x.N, ct);
			return courses.Select(c => new SkillCourseRow(c.ID, c.Title, c.TitleEn, linked.Contains(c.ID), completed.TryGetValue(c.ID, out var n) ? n : 0)
				{ ValidMonths = links.FirstOrDefault(l => l.CourseId == c.ID)?.ValidMonths })
				.OrderByDescending(c => c.Linked).ThenBy(c => c.Title).ToList();
		}

		private Task<bool> TypeExistsAsync(int companyId, string typeCode, CancellationToken ct) =>
			_db.TaskTypes.AsNoTracking().AnyAsync(t => t.CompanyId == companyId && t.Code == typeCode, ct);

		public const int CourseMonthsMax = 120;

		public async Task<TaskSkillWriteResult> SetStanceAsync(int companyId, string typeCode, int employeeId, string? stance, string? note, int actorEmployeeId,
			int? level = null, DateTime? validUntil = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return TaskSkillWriteResult.Fail("form", "لم تُحدَّد الشركة.", "The company is not resolved.");
			if (string.IsNullOrWhiteSpace(typeCode) || !await TypeExistsAsync(companyId, typeCode, ct))
				return TaskSkillWriteResult.Fail("type", "نوع المهمة غير موجود.", "The task type does not exist.");
			if (stance != null && !TaskSkillStances.IsKnown(stance))
				return TaskSkillWriteResult.Fail("stance", "اختر: مؤهل أو مستبعد.", "Choose qualified or excluded.");
			if (!await _db.Employee.AsNoTracking().AnyAsync(e => e.ID == employeeId && e.EmpCompanyID == companyId, ct))
				return TaskSkillWriteResult.Fail("employeeId", "الموظف غير موجود في هذه الشركة.", "That employee is not in this company.");
			string? text = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
			if (text is { Length: > 300 }) return TaskSkillWriteResult.Fail("note", "الملاحظة أطول من 300 حرف.", "The note is longer than 300 characters.");
			if (level != null && !TaskSkillLevels.IsKnown(level))
				return TaskSkillWriteResult.Fail("level", "اختر المستوى: مبتدئ أو متمكّن أو خبير.", "Choose the level: beginner, proficient or expert.");
			if (level != null && stance != TaskSkillStances.Qualified)
				return TaskSkillWriteResult.Fail("level", "المستوى يُحدَّد للمؤهَّل فقط.", "A level is set only for a qualified person.");
			// The date is the company's calendar day; a word that lapses before today would be ignored the moment it is saved.
			if (validUntil is DateTime vu && vu.Date < DateTime.Now.Date)
				return TaskSkillWriteResult.Fail("validUntil", "تاريخ انتهاء الصلاحية مضى؛ اختر اليوم أو بعده.", "The expiry date has passed; choose today or later.");

			var row = await _db.TaskSkills.FirstOrDefaultAsync(s => s.CompanyId == companyId && s.TaskTypeCode == typeCode && s.EmployeeId == employeeId, ct);
			if (stance == null)
			{
				if (row != null) { _db.TaskSkills.Remove(row); await _db.SaveChangesAsync(ct); }
				return new TaskSkillWriteResult();
			}
			if (row == null)
			{
				row = new TaskSkill { CompanyId = companyId, TaskTypeCode = typeCode, EmployeeId = employeeId };
				_db.TaskSkills.Add(row);
			}
			row.Stance = stance;
			row.Note = text;
			row.Level = level is int l ? (byte)l : null;
			row.ValidUntil = validUntil?.Date;
			row.SetByEmployeeId = actorEmployeeId;
			row.SetAt = DateTime.UtcNow;
			await _db.SaveChangesAsync(ct);
			return new TaskSkillWriteResult();
		}

		public async Task<TaskSkillWriteResult> SetCourseAsync(int companyId, string typeCode, int courseId, bool linked, int actorEmployeeId,
			int? validMonths = null, CancellationToken ct = default)
		{
			if (companyId <= 0) return TaskSkillWriteResult.Fail("form", "لم تُحدَّد الشركة.", "The company is not resolved.");
			if (string.IsNullOrWhiteSpace(typeCode) || !await TypeExistsAsync(companyId, typeCode, ct))
				return TaskSkillWriteResult.Fail("type", "نوع المهمة غير موجود.", "The task type does not exist.");
			if (!await _db.TrainingCourses.AsNoTracking().AnyAsync(c => c.ID == courseId && c.CompanyID == companyId, ct))
				return TaskSkillWriteResult.Fail("courseId", "الدورة غير موجودة في هذه الشركة.", "That course is not in this company.");
			if (linked && validMonths is int vm && (vm < 1 || vm > CourseMonthsMax))
				return TaskSkillWriteResult.Fail("validMonths", $"مدة الصلاحية من 1 إلى {CourseMonthsMax} شهرًا، أو فارغة لتبقى دائمًا.", $"Validity is 1 to {CourseMonthsMax} months, or empty for good.");
			var row = await _db.TaskTypeCourses.FirstOrDefaultAsync(c => c.CompanyId == companyId && c.TaskTypeCode == typeCode && c.CourseId == courseId, ct);
			if (linked && row == null)
				_db.TaskTypeCourses.Add(new TaskTypeCourse { CompanyId = companyId, TaskTypeCode = typeCode, CourseId = courseId, ValidMonths = validMonths, CreatedByEmployeeId = actorEmployeeId, CreatedAt = DateTime.UtcNow });
			else if (linked && row != null && row.ValidMonths != validMonths)
				row.ValidMonths = validMonths;
			else if (!linked && row != null)
				_db.TaskTypeCourses.Remove(row);
			else return new TaskSkillWriteResult();
			await _db.SaveChangesAsync(ct);
			return new TaskSkillWriteResult();
		}

		public async Task<TaskSkillWriteResult> SetMinLevelAsync(int companyId, string typeCode, int? minLevel, CancellationToken ct = default)
		{
			if (companyId <= 0) return TaskSkillWriteResult.Fail("form", "لم تُحدَّد الشركة.", "The company is not resolved.");
			if (minLevel != null && !TaskSkillLevels.IsKnown(minLevel))
				return TaskSkillWriteResult.Fail("minLevel", "اختر المستوى: مبتدئ أو متمكّن أو خبير، أو «أي مستوى».", "Choose beginner, proficient or expert, or «any level».");
			var type = string.IsNullOrWhiteSpace(typeCode) ? null : await _db.TaskTypes.FirstOrDefaultAsync(t => t.CompanyId == companyId && t.Code == typeCode, ct);
			if (type == null) return TaskSkillWriteResult.Fail("type", "نوع المهمة غير موجود.", "The task type does not exist.");
			byte? value = minLevel is int m ? (byte)m : null;
			if (type.MinSkillLevel == value) return new TaskSkillWriteResult();
			type.MinSkillLevel = value;
			await _db.SaveChangesAsync(ct);
			return new TaskSkillWriteResult();
		}
	}
}
