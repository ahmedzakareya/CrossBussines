using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hr
{
	// ==========================================================================================
	// "IT IS MY TURN" — the record-level fact beside leave-approve (2026-11-10).
	//
	// leave-approve (HrAccessService) is "the caller manages the SUBJECT through the company-intersected hierarchy".
	// Three things the HR programme added put a request's current step on someone OUTSIDE that hierarchy:
	//   * an approval path's HR final approver (HrApprovalPathService) — an HR officer manages nobody;
	//   * an approval delegate (ApplyDelegationsAsync) — often a peer of the absent manager;
	//   * a leaver's handover / an SLA escalation can land on such a person too.
	// The chain placed them there deliberately, and the workflow service only lets the current step's approver
	// decide, so a decision gate that refuses them strands the request. This is the second, record-level way in:
	// the request is PENDING, its current approver IS the caller, the caller is not the requester, and the
	// requester belongs to the caller's company. Nothing else is widened.
	// ==========================================================================================
	public static class HrApprovalTurn
	{
		public static async Task<bool> HoldsLeaveTurnAsync(CrossDbContext db, int requestId, int callerEmployeeId, int companyId, CancellationToken ct = default) =>
			callerEmployeeId > 0 && companyId > 0 && await db.LeaveRequests.AsNoTracking()
				.Where(r => r.ID == requestId && r.Status == 0 && r.CurrentApproverEmployeeID == callerEmployeeId && r.EmployeeID != callerEmployeeId)
				.Join(db.Employee.AsNoTracking(), r => r.EmployeeID, e => e.ID, (r, e) => e.EmpCompanyID)
				.AnyAsync(c => c == companyId, ct);

		/// The WHOLE leave-decision gate, composed once: leave-approve about the request's subject (the caller manages
		/// them), OR the caller holds its current turn. The subject is read from the ROW, never from a posted id.
		/// This is exactly what PeopleController.DecideLeave, LeaveApiController and EssApiController each spell out
		/// inline; the page assistant asks it through here rather than become a fourth spelling of it.
		public static async Task<bool> MayDecideLeaveAsync(CrossDbContext db, IHrAccessService hr,
			CrossBuy.Models.Platform.BusinessContext context, int requestId, CancellationToken ct = default)
		{
			if (context is not { CompanyId: > 0 }) return false;
			int? subject = await db.LeaveRequests.AsNoTracking().Where(r => r.ID == requestId)
				.Select(r => (int?)r.EmployeeID).FirstOrDefaultAsync(ct);
			if (subject == null) return false;
			return await hr.CanAsync(context, HrActions.LeaveApprove,
					CrossBuy.Models.Platform.PermissionTarget.ForSubjectEmployee(subject.Value, context.CompanyId), ct)
				|| (context.EmployeeId is int me && await HoldsLeaveTurnAsync(db, requestId, me, context.CompanyId, ct));
		}

		public static async Task<bool> HoldsRequestTurnAsync(CrossDbContext db, int requestId, int callerEmployeeId, int companyId, CancellationToken ct = default) =>
			callerEmployeeId > 0 && companyId > 0 && await db.EmployeeRequests.AsNoTracking()
				.AnyAsync(r => r.ID == requestId && r.Status == 0 && r.CurrentApproverEmployeeID == callerEmployeeId
					&& r.EmployeeID != callerEmployeeId && r.CompanyID == companyId, ct);
	}
}
