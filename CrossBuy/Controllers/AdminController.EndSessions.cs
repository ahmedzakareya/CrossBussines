using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Platform;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
    // GAPS §21 — "sign out everywhere" for an employee whose device was lost or whose access must stop now. An HR
    // manager or officer (employee-manage on THAT employee) moves the employee's security stamp, with a reason:
    // every web session ends at its next minute recheck (0.6) and every mobile token is refused at once (0.5).
    // The password is untouched. Nobody uses it on himself (signing out is the menu's job). The stamp and the
    // SecurityAuditLog row stand or fall together.
    public partial class AdminController
    {
        public const string SessionsEndedCategory = "SessionsEnded";

        public static (string? Field, AskText? Error) EndSessionsRefusal(int? actorEmployeeId, int targetEmployeeId, string? reason)
        {
            if (actorEmployeeId is > 0 && actorEmployeeId == targetEmployeeId)
                return (ResetFieldEmployee, AskText.Of("لإنهاء جلستك استخدم تسجيل الخروج؛ هذا الإجراء لموظف آخر.", "To end your own session, sign out; this action is for another employee.", "Pour terminer votre propre session, déconnectez-vous ; cette action vise un autre employé."));
            return PasswordResetRefusal(actorEmployeeId, targetEmployeeId, reason);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EndEmployeeSessions(int employeeId, string? reason)
        {
            var gate = await HrGateAsync(CrossBuy.BL.HrActions.EmployeeManage, subjectEmployeeId: employeeId);
            if (!gate.Ok) return Json(new { ok = false, field = ResetFieldEmployee, message = HrDeniedMessage });

            var culture = System.Globalization.CultureInfo.CurrentUICulture;
            var (field, error) = EndSessionsRefusal(gate.EmployeeId, employeeId, reason);
            if (error != null) return Json(new { ok = false, field, message = error.ForCulture(culture) });

            var noLogin = AskText.Of("لا يملك هذا الموظف حساب دخول.", "This employee has no sign-in account.", "Cet employé n'a pas de compte de connexion.").ForCulture(culture);
            var emp = await Db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.ID == employeeId && e.EmpCompanyID == gate.CompanyId);
            if (emp == null || string.IsNullOrEmpty(emp.UserId)) return Json(new { ok = false, field = ResetFieldEmployee, message = noLogin });
            var users = (HttpContext.RequestServices.GetService(typeof(UserManager<Users>)) as UserManager<Users>)!;
            var user = await users.FindByIdAsync(emp.UserId);
            if (user == null) return Json(new { ok = false, field = ResetFieldEmployee, message = noLogin });

            await using var tx = await Db.Database.BeginTransactionAsync();
            var moved = await users.UpdateSecurityStampAsync(user);
            if (!moved.Succeeded)
                return Json(new { ok = false, field = ResetFieldEmployee, message = string.Join(" · ", moved.Errors.Select(e => e.Description)) });
            var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
            Db.SecurityAuditLog.Add(new SecurityAuditEntry
            {
                CompanyID = gate.CompanyId,
                OccurredAt = DateTime.UtcNow,
                Category = SessionsEndedCategory,
                Scope = "Hr",
                ActorEmployeeId = gate.EmployeeId,
                SubjectEmployeeId = employeeId,
                Detail = "security stamp moved: web sessions end within a minute, mobile tokens are refused",
                Reason = (reason ?? "").Trim(),
                IpAddress = ip is { Length: > 64 } ? ip[..64] : ip,
            });
            await Db.SaveChangesAsync();
            await tx.CommitAsync();
            return Json(new { ok = true });
        }
    }
}
