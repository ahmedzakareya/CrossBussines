using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hr
{
	// ==========================================================================================
	// GAPS §20 0.1 — A DELEGATION MOVES THE WORK THAT IS ALREADY WAITING, AND SAYS ON WHOSE BEHALF.
	//
	// Until now a delegation only replaced an approver while a NEW chain was built: requests already waiting stayed with
	// the absent approver (unless an SLA happened to climb them), and a step the delegate decided looked as if it had
	// always been theirs. Now, whenever a delegation is in force today:
	//   * every PENDING step of the delegator (leave and employee requests) moves to the delegate, and the step keeps
	//     OnBehalfOfEmployeeID = the delegator (SQL-115) - the decision is recorded "on behalf of";
	//   * when the delegation ends (ended by hand, or its period is over) a step still pending goes back to its owner.
	// The same guards as the chain (LeaveWorkflowService.ApplyDelegationsAsync): the delegate is an active employee of the
	// same company, is not the requester (no one approves their own request) and holds no other step of the request (no one
	// approves twice). A step the delegate may not take stays where it is. Runs on a delegation's save and every hour.
	// ==========================================================================================
	public sealed record DelegationRouteResult(int Moved, int Returned);

	public static class HrDelegationRouting
	{
		/// The pure guard: may `delegateId` hold a step of a request raised by `requesterId` whose other steps name `others`?
		public static bool MayTake(int delegateId, int requesterId, IEnumerable<int> others) =>
			delegateId > 0 && delegateId != requesterId && !others.Contains(delegateId);

		/// Should a step held on behalf of `owner` by `holder` go back? Yes when no delegation in force hands owner -> holder.
		public static bool ShouldReturn(int owner, int holder, IReadOnlyDictionary<int, int> inForce) =>
			!(inForce.TryGetValue(owner, out var to) && to == holder);

		public static async Task<DelegationRouteResult> SyncAsync(CrossDbContext db, int companyId, DateTime today, INotificationService? notify = null,
			CancellationToken ct = default)
		{
			if (companyId <= 0) return new(0, 0);
			today = today.Date;
			var dels = await db.ApprovalDelegations.AsNoTracking()
				.Where(d => d.CompanyID == companyId && d.IsActive && d.StartDate <= today && d.EndDate >= today)
				.OrderByDescending(d => d.ID).Select(d => new { d.FromEmployeeID, d.ToEmployeeID }).ToListAsync(ct);
			var active = (await db.Employee.AsNoTracking().Where(e => e.EmpCompanyID == companyId && e.IsActive).Select(e => e.ID).ToListAsync(ct)).ToHashSet();
			// the newest delegation of each person wins, and only to an active colleague
			var inForce = new Dictionary<int, int>();
			foreach (var d in dels)
				if (!inForce.ContainsKey(d.FromEmployeeID) && active.Contains(d.ToEmployeeID)) inForce[d.FromEmployeeID] = d.ToEmployeeID;
			var from = inForce.Keys.ToList();
			var companyEmployees = db.Employee.Where(e => e.EmpCompanyID == companyId).Select(e => e.ID);
			int moved = 0, returned = 0;
			var movedTo = new Dictionary<(int To, int From), int>();

			// ---- leave ----
			var leaves = await db.LeaveRequests.Include(r => r.ApprovalSteps)
				.Where(r => r.Status == 0 && companyEmployees.Contains(r.EmployeeID)
					&& r.ApprovalSteps.Any(s => s.Status == 0 && (from.Contains(s.ApproverEmployeeID) || s.OnBehalfOfEmployeeID != null)))
				.ToListAsync(ct);
			foreach (var req in leaves)
				foreach (var step in req.ApprovalSteps.Where(s => s.Status == 0).ToList())
				{
					int? newApprover = null, newOnBehalf = null; bool give = false;
					if (step.OnBehalfOfEmployeeID is int owner)
					{
						if (ShouldReturn(owner, step.ApproverEmployeeID, inForce) && active.Contains(owner)
							&& !req.ApprovalSteps.Any(s => s != step && s.ApproverEmployeeID == owner)) { newApprover = owner; give = true; }
					}
					else if (inForce.TryGetValue(step.ApproverEmployeeID, out var to)
						&& MayTake(to, req.EmployeeID, req.ApprovalSteps.Where(s => s != step).Select(s => s.ApproverEmployeeID)))
					{ newApprover = to; newOnBehalf = step.ApproverEmployeeID; }
					if (newApprover is not int na) continue;
					var was = step.ApproverEmployeeID;
					step.ApproverEmployeeID = na; step.OnBehalfOfEmployeeID = newOnBehalf; step.UpdatedAt = DateTime.UtcNow;
					if (req.CurrentLevel == step.Level && req.CurrentApproverEmployeeID == was) req.CurrentApproverEmployeeID = na;
					if (give) returned++; else { moved++; Count(movedTo, na, was); }
				}

			// ---- employee requests ----
			var reqs = await db.EmployeeRequests.Include(r => r.ApprovalSteps)
				.Where(r => r.Status == 0 && r.CompanyID == companyId
					&& r.ApprovalSteps.Any(s => s.Status == 0 && (from.Contains(s.ApproverEmployeeID) || s.OnBehalfOfEmployeeID != null)))
				.ToListAsync(ct);
			foreach (var req in reqs)
				foreach (var step in req.ApprovalSteps.Where(s => s.Status == 0).ToList())
				{
					int? newApprover = null, newOnBehalf = null; bool give = false;
					if (step.OnBehalfOfEmployeeID is int owner)
					{
						if (ShouldReturn(owner, step.ApproverEmployeeID, inForce) && active.Contains(owner)
							&& !req.ApprovalSteps.Any(s => s != step && s.ApproverEmployeeID == owner)) { newApprover = owner; give = true; }
					}
					else if (inForce.TryGetValue(step.ApproverEmployeeID, out var to)
						&& MayTake(to, req.EmployeeID, req.ApprovalSteps.Where(s => s != step).Select(s => s.ApproverEmployeeID)))
					{ newApprover = to; newOnBehalf = step.ApproverEmployeeID; }
					if (newApprover is not int na) continue;
					var was = step.ApproverEmployeeID;
					step.ApproverEmployeeID = na; step.OnBehalfOfEmployeeID = newOnBehalf; step.UpdatedAt = DateTime.UtcNow;
					if (req.CurrentLevel == step.Level && req.CurrentApproverEmployeeID == was) req.CurrentApproverEmployeeID = na;
					if (give) returned++; else { moved++; Count(movedTo, na, was); }
				}

			if (moved + returned > 0) await db.SaveChangesAsync(ct);

			// one notice per delegate: how many waiting requests they now hold, and for whom
			if (notify != null)
				foreach (var ((to, owner), n) in movedTo)
				{
					var o = await db.Employee.AsNoTracking().Where(e => e.ID == owner).Select(e => new { e.FullName, e.FullNameEn }).FirstOrDefaultAsync(ct);
					string ar = o?.FullName ?? "زميل", en = o?.FullNameEn ?? o?.FullName ?? "a colleague";
					await notify.NotifyAsync(to, "طلبات اعتماد انتقلت إليك بالتفويض", "Approvals moved to you by delegation",
						$"{n} طلب بانتظار الاعتماد انتقل إليك نيابةً عن {ar} خلال فترة التفويض.",
						$"{n} waiting request(s) moved to you on behalf of {en} for the delegation period.", "leave_submitted", null, "/Approvals");
				}
			return new(moved, returned);
		}

		private static void Count(Dictionary<(int, int), int> m, int to, int owner) =>
			m[(to, owner)] = m.TryGetValue((to, owner), out var n) ? n + 1 : 1;
	}
}
