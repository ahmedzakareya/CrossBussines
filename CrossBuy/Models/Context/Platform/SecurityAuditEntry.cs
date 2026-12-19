namespace CrossBuy.Models.Context.Platform
{
    // GAPS §21 0.7 / 0.11 — one row of dbo.SecurityAuditLog: a durable, append-only security record. The table's trigger
    // refuses any UPDATE or DELETE, so an entry once written is the evidence, not a draft of it.
    public class SecurityAuditEntry
    {
        public const string RoleGranted = "RoleGranted", RoleRemoved = "RoleRemoved";

        public long ID { get; set; }
        public int CompanyID { get; set; }
        public DateTime OccurredAt { get; set; }            // UTC
        public string Category { get; set; } = "";
        public string? Scope { get; set; }
        public int? ActorEmployeeId { get; set; }
        public int? SubjectEmployeeId { get; set; }
        public string? Detail { get; set; }
        public string? Reason { get; set; }
        public string? IpAddress { get; set; }
    }
}
