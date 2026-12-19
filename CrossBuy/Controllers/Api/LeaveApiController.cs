using System.Security.Claims;
using CrossBuy.BL;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Admin;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers.Api
{
	[ApiController]
	[Route("api/leave")]
	[Produces("application/json")]
	[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
	public class LeaveApiController : ControllerBase
	{
		private readonly IEmployeeService _employeeService;
		private readonly CrossDbContext _context;
		private readonly ILeaveDashboardService _dashboard;
		private readonly ILeaveWorkflowService _workflow;
		private readonly CrossBuy.BL.IHrAccessService _hrAccess;
		private readonly CrossBuy.BL.Platform.IBusinessContextAccessor _businessContexts;

		public LeaveApiController(CrossBuy.BL.IHrAccessService hrAccess,
			CrossBuy.BL.Platform.IBusinessContextAccessor businessContexts,
			IEmployeeService employeeService, CrossDbContext context,
			ILeaveDashboardService dashboard, ILeaveWorkflowService workflow)
		{
			_hrAccess = hrAccess;
			_businessContexts = businessContexts;
			_employeeService = employeeService;
			_context = context;
			_dashboard = dashboard;
			_workflow = workflow;
		}

		private string? CurrentUserId => User.FindFirstValue(ClaimTypes.NameIdentifier);

		private static readonly string[] StatusAr = { "معلّق", "موافَق عليه", "مرفوض", "أُعيد للمراجعة" };
		private static readonly string[] StatusEn = { "Pending", "Approved", "Rejected", "Returned for review" };

		// names of all approvers referenced by the given requests' steps
		private async Task<Dictionary<int, (string? ar, string? en)>> ApproverNamesAsync(IEnumerable<LeaveRequest> reqs)
		{
			var ids = reqs.SelectMany(r => r.ApprovalSteps.SelectMany(s => s.OnBehalfOfEmployeeID is int ob ? new[] { s.ApproverEmployeeID, ob } : new[] { s.ApproverEmployeeID }))
				.Concat(reqs.Where(r => r.SubstituteEmployeeID.HasValue).Select(r => r.SubstituteEmployeeID!.Value)).Distinct().ToList();
			if (ids.Count == 0) return new();
			var rows = await _context.Employee.AsNoTracking()
				.Where(e => ids.Contains(e.ID))
				.Select(e => new { e.ID, e.FullName, e.FullNameEn })
				.ToListAsync();
			return rows.ToDictionary(x => x.ID, x => (ar: (string?)x.FullName, en: (string?)x.FullNameEn));
		}

		private object MapRequest(LeaveRequest r, Dictionary<int, (string? ar, string? en)>? names = null,
			string? empAr = null, string? empEn = null) => new
		{
			id = r.ID,
			employeeId = r.EmployeeID,
			employeeNameAr = empAr,
			employeeNameEn = empEn,
			leaveTypeId = r.LeaveTypeID,
			leaveTypeAr = r.LeaveType?.NameAr,
			leaveTypeEn = r.LeaveType?.NameEn,
			startDate = r.StartDate,
			endDate = r.EndDate,
			days = r.Days,
			reason = r.Reason,
			status = r.Status,
			statusAr = r.Status >= 0 && r.Status < StatusAr.Length ? StatusAr[r.Status] : null,
			statusEn = r.Status >= 0 && r.Status < StatusEn.Length ? StatusEn[r.Status] : null,
			decisionAt = r.DecisionAt,
			decisionNote = r.DecisionNote,
			createdAt = r.CreatedAt,
			substituteId = r.SubstituteEmployeeID,
			substituteAr = r.SubstituteEmployeeID.HasValue && names != null && names.TryGetValue(r.SubstituteEmployeeID.Value, out var sb) ? sb.ar : null,
			substituteEn = r.SubstituteEmployeeID.HasValue && names != null && names.TryGetValue(r.SubstituteEmployeeID.Value, out var sb2) ? sb2.en : null,
			// multi-level approval chain
			currentLevel = r.CurrentLevel,
			totalLevels = r.ApprovalSteps?.Count ?? 0,
			approvals = (r.ApprovalSteps ?? new List<LeaveApprovalStep>())
				.OrderBy(s => s.Level)
				.Select(s => new
				{
					level = s.Level,
					status = s.Status,
					statusAr = s.Status >= 0 && s.Status < StatusAr.Length ? StatusAr[s.Status] : null,
					statusEn = s.Status >= 0 && s.Status < StatusEn.Length ? StatusEn[s.Status] : null,
					approverAr = names != null && names.TryGetValue(s.ApproverEmployeeID, out var n) ? n.ar : null,
					approverEn = names != null && names.TryGetValue(s.ApproverEmployeeID, out var n2) ? n2.en : null,
					// GAPS §20 0.1: set when a delegate holds or decided the step for someone
					onBehalfOfAr = s.OnBehalfOfEmployeeID is int ob && names != null && names.TryGetValue(ob, out var o1) ? o1.ar : null,
					onBehalfOfEn = s.OnBehalfOfEmployeeID is int ob2 && names != null && names.TryGetValue(ob2, out var o2) ? o2.en ?? o2.ar : null,
					decisionAt = s.DecisionAt,
					note = s.DecisionNote,
				}).ToList()
		};

		// GET /api/leave/types — leave types for the request form dropdown
		[HttpGet("types")]
		public async Task<IActionResult> Types()
		{
			var types = await _context.LeaveTypes.AsNoTracking()
				.Select(t => new { id = t.ID, nameAr = t.NameAr, nameEn = t.NameEn })
				.ToListAsync();
			return Ok(new { success = true, data = types });
		}

		// GET /api/leave/workdays — which weekdays are work days for the current employee
		// days[] indexed by DayOfWeek (0=Sunday … 6=Saturday). restricted=false means any day allowed.
		[HttpGet("workdays")]
		public async Task<IActionResult> WorkDays()
		{
			var emp = await _employeeService.GetEmployeeByUserIdAsync(CurrentUserId ?? "");
			if (emp == null) return NotFound(new { success = false, message = "Employee not found" });

			var flags = await _dashboard.WorkDayFlagsAsync(emp.ID);
			if (flags == null)
				return Ok(new { success = true, restricted = false, days = new[] { true, true, true, true, true, true, true } });

			return Ok(new { success = true, restricted = !flags.All(f => f), days = flags });
		}

		// GET /api/leave/my — my own leave requests (newest first)
		[HttpGet("my")]
		public async Task<IActionResult> My()
		{
			var emp = await _employeeService.GetEmployeeByUserIdAsync(CurrentUserId ?? "");
			if (emp == null) return NotFound(new { success = false, message = "Employee not found" });

			var list = await _context.LeaveRequests.AsNoTracking()
				.Include(r => r.LeaveType)
				.Include(r => r.ApprovalSteps)
				.Where(r => r.EmployeeID == emp.ID)
				.OrderByDescending(r => r.ID)
				.ToListAsync();

			var names = await ApproverNamesAsync(list);
			return Ok(new { success = true, data = list.Select(r => MapRequest(r, names)) });
		}

		// POST /api/leave — create a new leave request (builds the multi-level approval chain)
		[HttpPost]
		public async Task<IActionResult> Create([FromBody] CreateLeaveDto dto)
		{
			var emp = await _employeeService.GetEmployeeByUserIdAsync(CurrentUserId ?? "");
			if (emp == null) return NotFound(new { success = false, message = "Employee not found" });
			if (dto == null) return BadRequest(new { success = false, message = "Invalid data" });

			// SELF-SERVICE, on the API path. `employee-request` is self-only by construction in
			// HrAccessService — no role widens it and a null subject refuses — so the subject is taken
			// from the resolved BusinessContext and the DTO carries no employee identifier at all. There
			// is nothing on CreateLeaveDto a caller could use to raise leave for somebody else, and that
			// absence is the design rather than an omission.
			var ctx = await _businessContexts.TryGetCurrentAsync(HttpContext.RequestAborted);
			if (ctx is not { CompanyId: > 0 } || ctx.EmployeeId is not > 0)
				return NotFound(new { success = false, message = "Not authorised" });

			bool maySubmit = await _hrAccess.CanAsync(
				ctx, CrossBuy.BL.HrActions.EmployeeRequest,
				CrossBuy.Models.Platform.PermissionTarget.ForSubjectEmployee(ctx.EmployeeId.Value, ctx.CompanyId),
				HttpContext.RequestAborted);
			if (!maySubmit) return NotFound(new { success = false, message = "Not authorised" });

			// HR3: this JSON endpoint carries no file, so a type whose policy requires a medical certificate is refused here
			// with the reason, rather than created without the evidence the policy demands.
			if ((await new CrossBuy.BL.Hr.HrLeaveEligibility(_context).CertificateTypesAsync(ctx.EmployeeId.Value)).Contains(dto.LeaveTypeID))
				return BadRequest(new { success = false, message = CrossBuy.BL.Hr.HrLeaveEligibility.CertificateMissing.Text });

			// the colleague who covers: optional, and only an active colleague of the same company who is not the requester
			if (dto.SubstituteEmployeeID is int sub)
			{
				bool valid = sub != ctx.EmployeeId.Value && await _context.Employee.AsNoTracking()
					.AnyAsync(e => e.ID == sub && e.EmpCompanyID == ctx.CompanyId && e.IsActive, HttpContext.RequestAborted);
				if (!valid) return BadRequest(new { success = false, message = "The substitute must be an active colleague in your company." });
			}

			var (ok, error, req) = await _workflow.CreateAsync(ctx.EmployeeId.Value, dto.LeaveTypeID, dto.StartDate, dto.EndDate, dto.Reason);
			if (!ok) return BadRequest(new { success = false, message = error });
			if (dto.SubstituteEmployeeID is int chosen)
				await _context.LeaveRequests.Where(r => r.ID == req!.ID).ExecuteUpdateAsync(s => s.SetProperty(r => r.SubstituteEmployeeID, chosen), HttpContext.RequestAborted);

			return Ok(new { success = true, data = new { id = req!.ID, days = req.Days, status = req.Status, currentLevel = req.CurrentLevel } });
		}

		// GET /api/leave/pending — requests awaiting MY approval at the current level
		[HttpGet("pending")]
		public async Task<IActionResult> Pending()
		{
			var emp = await _employeeService.GetEmployeeByUserIdAsync(CurrentUserId ?? "");
			if (emp == null) return NotFound(new { success = false, message = "Employee not found" });

			var list = await _context.LeaveRequests.AsNoTracking()
				.Include(r => r.LeaveType)
				.Include(r => r.Employee)
				.Include(r => r.ApprovalSteps)
				.Where(r => r.Status == 0 && r.CurrentApproverEmployeeID == emp.ID)
				.OrderByDescending(r => r.ID)
				.ToListAsync();

			var names = await ApproverNamesAsync(list);
			return Ok(new
			{
				success = true,
				data = list.Select(r => MapRequest(r, names, r.Employee?.FullName, r.Employee?.FullNameEn))
			});
		}

		// POST /api/leave/{id}/decision — approve or reject the current level (manager only)
		[HttpPost("{id:int}/decision")]
		public async Task<IActionResult> Decision(int id, [FromBody] DecisionDto dto)
		{
			var emp = await _employeeService.GetEmployeeByUserIdAsync(CurrentUserId ?? "");
			if (emp == null) return NotFound(new { success = false, message = "Employee not found" });
			if (dto == null || (dto.Approve != true && dto.Approve != false))
				return BadRequest(new { success = false, message = "Invalid decision" });

			// MANAGERIAL APPROVAL, so it gets the approval authority — deliberately NOT the same treatment
			// as Create directly above, which is self-service. `leave-approve` is record-level: it is never
			// granted by a role, and HrAccessService requires the caller to be a manager of the SUBJECT
			// through the company-intersected hierarchy and refuses self-approval. This is the same gate
			// PeopleController.DecideLeave applies to the browser path; the mobile/API path had none.
			var hrContext = await _businessContexts.TryGetCurrentAsync(HttpContext.RequestAborted);
			if (hrContext == null) return NotFound(new { success = false, message = "Not authorised" });

			// The subject comes from the request ROW. A posted id is only ever a lookup key.
			int? subjectEmployeeId = await _context.LeaveRequests.AsNoTracking()
				.Where(r => r.ID == id).Select(r => (int?)r.EmployeeID)
				.FirstOrDefaultAsync(HttpContext.RequestAborted);

			// A request that does not exist and one this caller may not decide answer identically, so the
			// endpoint cannot be used to probe which request ids exist.
			if (subjectEmployeeId == null) return NotFound(new { success = false, message = "Not authorised" });

			bool mayDecide = await _hrAccess.CanAsync(
				hrContext, CrossBuy.BL.HrActions.LeaveApprove,
				CrossBuy.Models.Platform.PermissionTarget.ForSubjectEmployee(subjectEmployeeId.Value, hrContext.CompanyId),
				HttpContext.RequestAborted)
				// or it is the caller's TURN: an HR final approver, a delegate or an escalation target holds the current step
				// without managing the subject (HrApprovalTurn — the workflow placed them there; nothing else is widened).
				|| (hrContext.EmployeeId is int me && await CrossBuy.BL.Hr.HrApprovalTurn.HoldsLeaveTurnAsync(_context, id, me, hrContext.CompanyId, HttpContext.RequestAborted));
			if (!mayDecide) return NotFound(new { success = false, message = "Not authorised" });

			var (ok, error) = await _workflow.DecideAsync(id, emp.ID, dto.Approve == true, dto.Note);
			if (!ok) return BadRequest(new { success = false, message = error });
			return Ok(new { success = true });
		}

		public class CreateLeaveDto
		{
			public int LeaveTypeID { get; set; }
			public DateTime StartDate { get; set; }
			public DateTime EndDate { get; set; }
			public string? Reason { get; set; }
			public int? SubstituteEmployeeID { get; set; }   // optional: who covers during the leave
		}

		// GET /api/leave/colleagues?q= — who may cover my leave: active colleagues of my company (name and photo only),
		// my own department first. The same self-service permission as raising the request.
		[HttpGet("colleagues")]
		public async Task<IActionResult> Colleagues(string? q = null)
		{
			var ctx = await _businessContexts.TryGetCurrentAsync(HttpContext.RequestAborted);
			if (ctx is not { CompanyId: > 0 } || ctx.EmployeeId is not > 0) return NotFound(new { success = false, message = "Not authorised" });
			if (!await _hrAccess.CanAsync(ctx, CrossBuy.BL.HrActions.EmployeeRequest,
					CrossBuy.Models.Platform.PermissionTarget.ForSubjectEmployee(ctx.EmployeeId.Value, ctx.CompanyId), HttpContext.RequestAborted))
				return NotFound(new { success = false, message = "Not authorised" });
			var me = ctx.EmployeeId.Value;
			var myDept = await _context.Employee.AsNoTracking().Where(e => e.ID == me).Select(e => e.DepartmentID).FirstOrDefaultAsync(HttpContext.RequestAborted);
			var term = (q ?? "").Trim();
			var rows = await _context.Employee.AsNoTracking()
				.Where(e => e.EmpCompanyID == ctx.CompanyId && e.IsActive && e.ID != me)
				.Where(e => term == "" || e.FullName.Contains(term) || (e.FullNameEn != null && e.FullNameEn.Contains(term)))
				.OrderByDescending(e => myDept != null && e.DepartmentID == myDept).ThenBy(e => e.FullName)
				.Take(30)
				.Select(e => new { id = e.ID, nameAr = e.FullName, nameEn = e.FullNameEn, image = e.ProfileImage, sameDepartment = myDept != null && e.DepartmentID == myDept })
				.ToListAsync(HttpContext.RequestAborted);
			return Ok(new { success = true, data = rows });
		}

		// GET /api/leave/preview?typeId=&start=&end= — what the request will be, before it is sent: the working days the
		// server counts (rest days and public holidays out), the balance after it, and who approves it — the manager chain
		// shaped by the company's approval path, the same two steps CreateAsync takes. Nothing is written.
		[HttpGet("preview")]
		public async Task<IActionResult> Preview(int typeId, DateTime start, DateTime end)
		{
			var ctx = await _businessContexts.TryGetCurrentAsync(HttpContext.RequestAborted);
			if (ctx is not { CompanyId: > 0 } || ctx.EmployeeId is not > 0) return NotFound(new { success = false, message = "Not authorised" });
			if (!await _hrAccess.CanAsync(ctx, CrossBuy.BL.HrActions.EmployeeRequest,
					CrossBuy.Models.Platform.PermissionTarget.ForSubjectEmployee(ctx.EmployeeId.Value, ctx.CompanyId), HttpContext.RequestAborted))
				return NotFound(new { success = false, message = "Not authorised" });
			if (end < start) return BadRequest(new { success = false, message = "The end date is before the start date." });
			var me = ctx.EmployeeId.Value;
			var days = await _dashboard.WorkingDaysAsync(me, start.Date, end.Date);
			var balance = (await _dashboard.BuildAsync(me)).Balances.FirstOrDefault(b => b.LeaveTypeId == typeId);

			var chain = await _workflow.ApproverChainAsync(me);
			bool broken = chain.Approvers.Count == 0 && (chain.HierarchyDefect || !chain.RequesterIsVerifiedRoot);
			var ids = broken ? new List<int>() : await new CrossBuy.BL.Hr.HrApprovalPathService(_context)
				.ApplyAsync(CrossBuy.BL.Hr.HrApprovalKinds.Leave, typeId, days, me, chain.Approvers, HttpContext.RequestAborted);
			var people = await _context.Employee.AsNoTracking().Where(e => ids.Contains(e.ID))
				.Select(e => new { e.ID, e.FullName, e.FullNameEn }).ToListAsync(HttpContext.RequestAborted);
			var approvers = ids.Select(id => people.FirstOrDefault(p => p.ID == id)).Where(p => p != null)
				.Select(p => new { nameAr = p!.FullName, nameEn = p.FullNameEn }).ToList();
			return Ok(new
			{
				success = true,
				data = new
				{
					days,
					remaining = balance?.Remaining,
					after = balance == null ? (int?)null : balance.Remaining - days,
					approvers,
					autoApproved = !broken && ids.Count == 0,   // nobody above the requester: the request approves itself
					chainBroken = broken,
				}
			});
		}

		public class DecisionDto
		{
			public bool? Approve { get; set; }
			public string? Note { get; set; }
		}
	}
}
