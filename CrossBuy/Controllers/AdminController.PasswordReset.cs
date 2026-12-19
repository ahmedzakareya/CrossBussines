using System.Security.Claims;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Platform;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers
{
    // GAPS §21 0.10 — the reset the employee screen promised ("shown once ... only reset") and nobody had built.
    // An HR manager or officer (employee-manage on THAT employee) issues a random temporary password with a reason;
    // the employee must change it at the next sign-in. The new password moves the security stamp, so every open
    // session of that employee ends within a minute (0.6). Nobody resets his own password here: that is the
    // account settings screen, which asks for the current one. One transaction: the password, the must-change mark
    // and the SecurityAuditLog row stand or fall together.
    public partial class AdminController
    {
        public const string ResetFieldReason = "Reason", ResetFieldEmployee = "Employee";

        public static (string? Field, AskText? Error) PasswordResetRefusal(int? actorEmployeeId, int targetEmployeeId, string? reason)
        {
            if (actorEmployeeId is not > 0)
                return (ResetFieldEmployee, AskText.Of("تعذّر تحديد من يجري التغيير؛ سجّل الدخول من جديد.", "Who is making the change could not be resolved; sign in again.", "Impossible d'identifier l'auteur du changement ; reconnectez-vous."));
            if (actorEmployeeId == targetEmployeeId)
                return (ResetFieldEmployee, AskText.Of("لا تُعاد تعيين كلمة مرورك من هنا؛ غيّرها من إعدادات الحساب.", "Your own password is not reset here; change it in account settings.", "Votre propre mot de passe ne se réinitialise pas ici ; changez-le dans les paramètres du compte."));
            var r = (reason ?? "").Trim();
            if (r.Length < 5)
                return (ResetFieldReason, AskText.Of("اكتب سبب إعادة التعيين (خمسة أحرف على الأقل)؛ يُحفظ في سجل الأمان.", "Write the reason for the reset (at least five characters); it is kept in the security log.", "Indiquez le motif de la réinitialisation (cinq caractères au moins) ; il est conservé dans le journal de sécurité."));
            if (r.Length > 400)
                return (ResetFieldReason, AskText.Of("السبب أطول من 400 حرف.", "The reason is longer than 400 characters.", "Le motif dépasse 400 caractères."));
            return (null, null);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResetEmployeePassword(int employeeId, string? reason)
        {
            var gate = await HrGateAsync(CrossBuy.BL.HrActions.EmployeeManage, subjectEmployeeId: employeeId);
            if (!gate.Ok) return Json(new { ok = false, field = ResetFieldEmployee, message = HrDeniedMessage });

            var culture = System.Globalization.CultureInfo.CurrentUICulture;
            var (field, error) = PasswordResetRefusal(gate.EmployeeId, employeeId, reason);
            if (error != null) return Json(new { ok = false, field, message = error.ForCulture(culture) });

            var noLogin = AskText.Of("لا يملك هذا الموظف حساب دخول.", "This employee has no sign-in account.", "Cet employé n'a pas de compte de connexion.").ForCulture(culture);
            var emp = await Db.Employee.AsNoTracking().FirstOrDefaultAsync(e => e.ID == employeeId && e.EmpCompanyID == gate.CompanyId);
            if (emp == null || string.IsNullOrEmpty(emp.UserId)) return Json(new { ok = false, field = ResetFieldEmployee, message = noLogin });

            var users = (HttpContext.RequestServices.GetService(typeof(UserManager<Users>)) as UserManager<Users>)!;
            var user = await users.FindByIdAsync(emp.UserId);
            if (user == null) return Json(new { ok = false, field = ResetFieldEmployee, message = noLogin });

            var temporary = PasswordPolicy.Temporary();
            await using var tx = await Db.Database.BeginTransactionAsync();
            var token = await users.GeneratePasswordResetTokenAsync(user);
            var reset = await users.ResetPasswordAsync(user, token, temporary);
            if (!reset.Succeeded)
                return Json(new { ok = false, field = ResetFieldEmployee, message = string.Join(" · ", reset.Errors.Select(e => e.Description)) });
            if (!(await users.GetClaimsAsync(user)).Any(c => c.Type == PasswordPolicy.MustChangeClaim))
                await users.AddClaimAsync(user, new Claim(PasswordPolicy.MustChangeClaim, "1"));
            var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
            Db.SecurityAuditLog.Add(new SecurityAuditEntry
            {
                CompanyID = gate.CompanyId,
                OccurredAt = DateTime.UtcNow,
                Category = PasswordPolicy.AuditCategory,
                Scope = "Hr",
                ActorEmployeeId = gate.EmployeeId,
                SubjectEmployeeId = employeeId,
                Detail = "temporary password issued; must change at the next sign-in",
                Reason = (reason ?? "").Trim(),
                IpAddress = ip is { Length: > 64 } ? ip[..64] : ip,
            });
            await Db.SaveChangesAsync();
            await tx.CommitAsync();
            return Json(new { ok = true, userName = user.UserName, tempPassword = temporary });
        }
    }
}
