using CrossBuy.BL;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
	// Tasks hub §10.5: A TASK FROM ANYWHERE (mail first). Views/Shared/_QuickTask.cshtml opens a small form prefilled
	// from the screen it sits on; this endpoint makes an ordinary task through TaskService.SaveAsync (Create gate,
	// the same as the task form). The source travels as a LINK in the description, never as the source's content:
	// the assignee may not be allowed to read that mail, and the mail screen keeps answering that question itself.
	// Only a same-site relative path is accepted as the source, so the description can never carry an outside link.
	public partial class TasksController
	{
		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> QuickCreate(string? title, string? titleEn, int assigneeEmployeeId, DateTime? dueDate,
			string? priority, string? note, string? sourceUrl, string? sourceLabel)
		{
			var gate = await TaskModuleGateAsync(TasksActions.Create);
			if (!gate.Ok) return Json(new { ok = false, errors = new Dictionary<string, string> { ["title"] = T("لا تملك صلاحية إنشاء المهام.", "You may not create tasks.") } });
			var errors = new Dictionary<string, string>(StringComparer.Ordinal);
			string t = (title ?? "").Trim();
			if (t.Length == 0) errors["title"] = T("اكتب عنوان المهمة.", "Write the task title.");
			else if (t.Length > 250) errors["title"] = T("العنوان أطول من 250 حرفًا.", "The title is longer than 250 characters.");
			int me = gate.EmployeeId ?? 0;
			int assignee = assigneeEmployeeId > 0 ? assigneeEmployeeId : me;
			if (assignee <= 0) errors["assigneeEmployeeId"] = T("اختر المكلَّف.", "Choose the assignee.");
			else if (!await _services.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>().Employee
				.AnyAsync(e => e.ID == assignee && e.EmpCompanyID == gate.CompanyId && e.IsActive))
				errors["assigneeEmployeeId"] = T("الموظف غير موجود في هذه الشركة.", "That employee is not in this company.");
			if ((note?.Length ?? 0) > 2000) errors["note"] = T("الملاحظة أطول من 2000 حرف.", "The note is longer than 2000 characters.");
			if (errors.Count > 0) return Json(new { ok = false, errors });

			var lines = new List<string>();
			if (!string.IsNullOrWhiteSpace(note)) lines.Add(note.Trim());
			if (SourceLine(sourceUrl, sourceLabel, T("المصدر: ", "Source: ")) is string srcLine) lines.Add(srcLine);
			var (ok, err, id) = await _tasks.SaveAsync(gate.CompanyId, new TaskSaveInput
			{
				Title = t, TitleEn = string.IsNullOrWhiteSpace(titleEn) ? null : titleEn.Trim(), AssigneeEmployeeId = assignee,
				DueDate = dueDate, Priority = priority ?? "Normal", Description = lines.Count > 0 ? string.Join("\n", lines) : null,
			}, me);
			if (!ok) return Json(new { ok = false, errors = new Dictionary<string, string> { ["title"] = err ?? T("تعذّر الحفظ.", "Could not save.") } });
			return Json(new { ok = true, id, url = "/Tasks/Detail/" + id });
		}

		/// The «Source: label — /path» line a task made from another screen carries (web and mobile). Only a same-site
		/// relative path is accepted, so a description can never carry an outside link; null when there is none.
		internal static string? SourceLine(string? sourceUrl, string? sourceLabel, string prefix)
		{
			string? src = sourceUrl is { Length: > 1 and < 300 } s && s.StartsWith('/') && !s.StartsWith("//") && !s.Contains('\\') ? s : null;
			if (src == null) return null;
			string label = (sourceLabel ?? "").Trim();
			if (label.Length > 200) label = label[..200];
			return prefix + (label.Length > 0 ? label + " — " : "") + src;
		}
	}
}
