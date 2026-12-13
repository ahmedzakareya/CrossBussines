using CrossBuy.BL.Hr;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.TasksHub;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// Tasks Hub screen (/Tasks/Hub), design step 6. Every number on it comes from
	// ITaskHubReadService.WorkAsync, the same authorized, bounded read the page assistant uses.
	// This action resolves the caller's list authority (null = refusal) and then only shapes rows and
	// adds faces. It never widens what the caller can see.
	public partial class TasksController
	{
		public sealed record TaskHubFace(string? Photo, string Initials, bool Online);

		// A task's link to a construction daily site report. The report's page lives under its project, which
		// the registry's {id} route cannot carry, so this finds the project (in the caller's company only) and
		// hands over. Authorization is the destination's own (ProjectPerm SiteReportRead).
		[HttpGet("Tasks/SiteReport/{id:int}")]
		public async Task<IActionResult> SiteReport(int id, CancellationToken ct = default)
		{
			var authorizer = _services.GetRequiredService<CrossBuy.BL.ITaskReadAuthorizer>();
			var authorization = await authorizer.ForListAsync(ct);
			if (authorization is null || authorization.Context.CompanyId <= 0) return PermissionRefusedView();
			var db = _services.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			int? projectId = await db.Set<CrossBuy.Models.Context.Construction.ConstructionDailySiteReport>().AsNoTracking()
				.Where(r => r.ID == id && r.CompanyID == authorization.Context.CompanyId).Select(r => (int?)r.ProjectId).FirstOrDefaultAsync(ct);
			return projectId == null ? NotFound() : Redirect($"/Project/DailySiteReports?projectId={projectId}&reportId={id}");
		}

		[HttpGet]
		public async Task<IActionResult> Hub([FromQuery] TaskHubFilters? f, CancellationToken ct = default)
		{
			var authorizer = _services.GetRequiredService<CrossBuy.BL.ITaskReadAuthorizer>();
			var authorization = await authorizer.ForListAsync(ct);
			if (authorization is null || authorization.Context.CompanyId <= 0) return PermissionRefusedView();

			var filters = (f ?? new TaskHubFilters()).Normalised();
			int companyId = authorization.Context.CompanyId;
			var now = DateTime.UtcNow;
			var read = _services.GetRequiredService<ITaskHubReadService>();
			var scope = new AskScope { CompanyId = companyId };
			var env = await read.WorkAsync(scope, now.AddDays(-filters.Days), now, ct);
			var activity = await read.ActivityAsync(scope, now.AddDays(-filters.Days), now, ct);
			// Each served task's platform tags, in ONE query (§10 #2): the screen filters, searches and shows them.
			var tagRows = await _services.GetRequiredService<CrossBuy.BL.Platform.ITagService>()
				.GetTagsForEntitiesAsync(companyId, CrossBuy.BL.Platform.EntityRegistry.Task, env.Rows.Select(r => r.TaskId).Distinct().ToList(), ct);
			var tags = tagRows.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<TaskHubTag>)kv.Value.Select(t => new TaskHubTag(t.ID, t.Name)).ToList());
			var model = TaskHubScreen.Build(env, filters, now, activity, tags);

			// Faces for everyone the page shows. One query, limited to this company's employees.
			var ids = model.Rows.Select(r => r.AssigneeEmployeeId).Concat(model.People.Select(p => (int?)p.EmployeeId))
				.Concat(model.Activity.Select(a => (int?)a.ActorEmployeeId))
				.Where(i => i is > 0).Select(i => i!.Value).Distinct().ToList();
			var db = _services.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>();
			var faces = (await db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == companyId && ids.Contains(e.ID))
					.Select(e => new { e.ID, e.FullName, e.FullNameEn, e.ProfileImage }).ToListAsync(ct))
				.ToDictionary(e => e.ID, e => new TaskHubFace(PersonTile.Photo(e.ProfileImage), PersonTile.Initials(e.FullName, e.FullNameEn),
					CrossBuy.Hubs.ChatHub.IsOnline(e.ID)));

			ViewBag.SidebarMenu = CrossBuy.Models.Menu.MainMenu.Tasks();
			ViewBag.Faces = faces;
			ViewBag.MyTeams = authorization.CallerTeamIds;
			ViewBag.MeId = authorization.CallerEmployeeId;
			return View(model);
		}
	}
}
