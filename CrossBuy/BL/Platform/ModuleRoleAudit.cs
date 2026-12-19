using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Context.Platform;

namespace CrossBuy.BL.Platform
{
    // GAPS §21 0.7 — the three module role screens (Accounting, Inventory, CRM) wrote their role tables directly: no
    // reason, no record, a removal was a row deleted, and a manager could hand himself any role. Until those tables move
    // into platform grants (PHASE 1), every assignment and removal on them passes this rule and leaves one
    // SecurityAuditLog row in the same save:
    //   · the actor is known; nobody assigns a role to himself (another manager does);
    //   · a reason of 5..400 characters is given;
    //   · the entry names the company, the actor, the employee, the role (and branch) and the caller's address.
    public static class ModuleRoleAudit
    {
        public const string FieldEmployee = "Employee", FieldReason = "Reason";

        /// <summary>(null, null) when the change may go ahead; otherwise the field the refusal belongs under.</summary>
        public static (string? Field, AskText? Error) Refusal(int? actorEmployeeId, int targetEmployeeId, string? reason, bool granting)
        {
            if (actorEmployeeId is not > 0)
                return (FieldEmployee, AskText.Of("تعذّر تحديد من يجري التغيير؛ سجّل الدخول من جديد.", "Who is making the change could not be resolved; sign in again.", "Impossible d'identifier l'auteur du changement ; reconnectez-vous."));
            if (granting && actorEmployeeId == targetEmployeeId)
                return (FieldEmployee, AskText.Of("لا يُسند الموظف دورًا لنفسه؛ يُسنده مدير آخر.", "Nobody assigns a role to himself; another manager assigns it.", "Personne ne s'attribue un rôle ; un autre responsable l'attribue."));
            var r = (reason ?? "").Trim();
            if (r.Length < 5)
                return (FieldReason, AskText.Of("اكتب سبب التغيير (خمسة أحرف على الأقل)؛ يُحفظ في سجل الأمان.", "Write the reason for the change (at least five characters); it is kept in the security log.", "Indiquez le motif du changement (cinq caractères au moins) ; il est conservé dans le journal de sécurité."));
            if (r.Length > 400)
                return (FieldReason, AskText.Of("السبب أطول من 400 حرف.", "The reason is longer than 400 characters.", "Le motif dépasse 400 caractères."));
            return (null, null);
        }

        public static SecurityAuditEntry Entry(int companyId, bool granted, string scope, int? actorEmployeeId,
            int subjectEmployeeId, string role, int? branchId, string? reason, string? ip) => new()
        {
            CompanyID = companyId,
            OccurredAt = DateTime.UtcNow,
            Category = granted ? SecurityAuditEntry.RoleGranted : SecurityAuditEntry.RoleRemoved,
            Scope = scope,
            ActorEmployeeId = actorEmployeeId,
            SubjectEmployeeId = subjectEmployeeId,
            Detail = branchId is int b ? $"role={role} branch={b}" : $"role={role}",
            Reason = (reason ?? "").Trim(),
            IpAddress = ip is { Length: > 64 } ? ip[..64] : ip,
        };
    }
}
