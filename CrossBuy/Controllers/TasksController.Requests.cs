using CrossBuy.BL;
using CrossBuy.BL.TasksHub;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// Tasks hub §10.15: REQUEST FORMS.
	//   · /Tasks/RequestService — any employee who uses Tasks (module Read) asks for a type a manager opened, and follows their
	//     own requests. The OPEN TYPE is the control: a request can only name a type with IsRequestable on, and the task it
	//     raises goes to that type's team through orchestration, never to a person the requester picks.
	//   · /Tasks/RequestTypes — company-wide setup (Tasks.Manage, like teams, skills, fields and stages): which types are
	//     open to staff, which to customers too, and the hint line under each.
	public partial class TasksController
	{
		private ITaskRequestService RequestSvc => _services.GetRequiredService<ITaskRequestService>();

		// Named RequestService, not Request: «Request» is the controller's own HTTP request property.
		[HttpGet]
		public async Task<IActionResult> RequestService(string? type, string? q, int page = 1, int? id = null, CancellationToken ct = default)
		{
			var gate = await TaskModuleGateAsync(TasksActions.Read);
			if (!gate.Ok) return PermissionRefusedView();
			const int pageSize = 10;
			var types = await RequestSvc.TypesAsync(gate.CompanyId, portal: false, ct);
			var (rows, total) = await RequestSvc.MineAsync(gate.CompanyId, gate.EmployeeId ?? 0, null, id is > 0 ? "#" + id : q, page, pageSize, ct);
			int pages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
			ViewBag.SidebarMenu = CrossBuy.Models.Menu.MainMenu.Tasks();
			ViewBag.Types = types;
			ViewBag.Type = types.Any(t => t.Code == type) ? type : null;
			ViewBag.Rows = rows; ViewBag.Total = total; ViewBag.Q = id is > 0 ? "#" + id : q;
			ViewBag.Page = Math.Min(Math.Max(1, page), pages); ViewBag.Pages = pages;
			ViewBag.CanManage = (await TaskManageGateAsync()).Ok;
			return View();
		}

		/// The fields a task of this type will carry, for the form to draw before the task exists. Module Read, and only for
		/// a type that is open to requests — the endpoint does not describe the company's other types.
		[HttpGet]
		public async Task<IActionResult> RequestFields(string? type, CancellationToken ct = default)
		{
			var gate = await TaskModuleGateAsync(TasksActions.Read);
			if (!gate.Ok) return Forbid();
			var open = await RequestSvc.TypesAsync(gate.CompanyId, portal: false, ct);
			var t = open.FirstOrDefault(x => x.Code == type);
			if (t == null) return Json(new { ok = false, fields = Array.Empty<object>() });
			bool ar = IsArabicUi();
			var fields = await FieldSvc.ForTypeAsync(gate.CompanyId, t.Code, ct);
			return Json(new
			{
				ok = true,
				hint = ar ? t.HintAr : t.HintEn,
				fields = fields.Select(f => new
				{
					id = f.Id, label = ar ? f.Label : DisplayName.Or(f.LabelEn, f.Label), type = f.FieldType, required = f.Required,
					options = TaskFieldService.OptionsOf(f.Options),
					optionsShown = ar || string.IsNullOrWhiteSpace(f.OptionsEn) ? TaskFieldService.OptionsOf(f.Options) : TaskFieldService.OptionsOf(f.OptionsEn),
				}),
			});
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SubmitRequest(string? typeCode, string? subject, string? details, CancellationToken ct = default)
		{
			var gate = await TaskModuleGateAsync(TasksActions.Read);
			if (!gate.Ok) return Forbid();
			bool ar = IsArabicUi();
			// Field values arrive as f{fieldId}; anything else in the form is ignored.
			var fields = new Dictionary<int, string?>();
			foreach (var kv in Request.Form)
				if (kv.Key.Length > 1 && kv.Key[0] == 'f' && int.TryParse(kv.Key.AsSpan(1), out var fid) && fid > 0)
					fields[fid] = kv.Value.ToString();
			var r = await RequestSvc.SubmitInternalAsync(gate.CompanyId, gate.EmployeeId ?? 0,
				new TaskRequestInput { TypeCode = typeCode, Subject = subject, Details = details, Fields = fields }, ct);
			return Json(new { ok = r.Ok, requestId = r.RequestId, taskId = r.TaskId, errors = Localize(r.Errors, ar) });
		}

		[HttpGet]
		public async Task<IActionResult> RequestTypes(string? q, int page = 1, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return PermissionRefusedView();
			const int pageSize = 20;
			var (rows, total) = await RequestSvc.SettingsAsync(gate.CompanyId, q, page, pageSize, ct);
			int pages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
			ViewBag.SidebarMenu = CrossBuy.Models.Menu.MainMenu.Tasks();
			ViewBag.Rows = rows; ViewBag.Total = total; ViewBag.Q = q;
			ViewBag.Page = Math.Min(Math.Max(1, page), pages); ViewBag.Pages = pages;
			return View();
		}

		[HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> SaveRequestType(string? code, bool isRequestable, bool isPortalRequestable, string? hintAr, string? hintEn, string? standardMinutes, CancellationToken ct = default)
		{
			var gate = await TaskManageGateAsync();
			if (!gate.Ok) return Forbid();
			// Empty = no standard time; anything that is not a whole number is refused under the field, not silently dropped.
			int? std = null;
			if (!string.IsNullOrWhiteSpace(standardMinutes))
			{
				if (!int.TryParse(standardMinutes.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n))
					return Json(new { ok = false, errors = new Dictionary<string, string> { ["standardMinutes"] = T("اكتب عدد الدقائق رقمًا صحيحًا.", "Enter the minutes as a whole number.") } });
				std = n;
			}
			var r = await RequestSvc.SaveSettingAsync(gate.CompanyId, code ?? "", isRequestable, isPortalRequestable, hintAr, hintEn, ct, std, setStandard: true);
			return Json(new { ok = r.Ok, errors = Localize(r.Errors, IsArabicUi()) });
		}
	}
}
