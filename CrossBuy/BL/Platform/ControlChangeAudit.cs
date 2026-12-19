using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Context.Platform;

namespace CrossBuy.BL.Platform
{
    // GAPS §20 0.2 — a control setting changed is a security fact.
    //
    // An approval threshold, an approval path or a delegation decides who must sign what. Until now the inventory
    // threshold, the HR approval paths and the delegations changed with no trail: someone could lower the threshold,
    // approve a document and restore it, and nothing anywhere said so. Each such change now asks for a reason and
    // writes one dbo.SecurityAuditLog row (append-only, SQL-112) in the same save: what changed from what to what,
    // who did it, the reason and the caller's address. A save that changes nothing asks for nothing.
    public static class ControlChangeAudit
    {
        public const string Category = "ControlChanged";
        public const string FieldReason = "Reason";

        public sealed record Change(string Field, string? Old, string? New);

        /// The fields whose value actually differs, in the order given.
        public static IReadOnlyList<Change> Diff(params Change[] candidates) =>
            candidates.Where(c => !string.Equals(c.Old ?? "", c.New ?? "", StringComparison.Ordinal)).ToList();

        /// "field: old -> new; ..." clipped to the column (1000).
        public static string Detail(IEnumerable<Change> changes) =>
            SecurityAuditCategories.Clip(string.Join("; ", changes.Select(c => $"{c.Field}: {Show(c.Old)} -> {Show(c.New)}")), 1000)!;

        private static string Show(string? v) => string.IsNullOrEmpty(v) ? "(none)" : v;

        /// Null when the reason will do; otherwise what to say under the reason field.
        public static AskText? ReasonRefusal(string? reason)
        {
            var r = (reason ?? "").Trim();
            if (r.Length < 5)
                return AskText.Of("اكتب سبب التغيير (خمسة أحرف على الأقل)؛ يُحفظ في سجل الأمان.", "Write the reason for the change (at least five characters); it is kept in the security log.", "Indiquez le motif du changement (cinq caractères au moins) ; il est conservé dans le journal de sécurité.");
            if (r.Length > 400)
                return AskText.Of("السبب أطول من 400 حرف.", "The reason is longer than 400 characters.", "Le motif dépasse 400 caractères.");
            return null;
        }

        public static SecurityAuditEntry Entry(int companyId, string scope, int? actorEmployeeId, int? subjectEmployeeId,
            IEnumerable<Change> changes, string? reason, string? ip) => new()
        {
            CompanyID = companyId,
            OccurredAt = DateTime.UtcNow,
            Category = Category,
            Scope = SecurityAuditCategories.Clip(scope, 40),
            ActorEmployeeId = actorEmployeeId,
            SubjectEmployeeId = subjectEmployeeId,
            Detail = Detail(changes),
            Reason = SecurityAuditCategories.Clip(reason?.Trim(), 400),
            IpAddress = SecurityAuditCategories.Clip(ip, 64),
        };
    }
}
