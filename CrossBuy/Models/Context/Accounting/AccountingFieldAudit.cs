namespace CrossBuy.Models.Context.Accounting
{
	// ACCOUNTING-GAPS-BRIEF item 21 (SQL-93): one changed field of a watched accounting record, or one value of a deleted
	// record. Written only by AccountingAuditInterceptor, inside the same SaveChanges as the change itself. The table is
	// append-only in the database (TR_AccountingFieldAudits_AppendOnly): nothing in the code updates or deletes a row.
	public class AccountingFieldAudit
	{
		public const int MaxValueLength = 4000;      // nvarchar(4000): the largest value kept in-row
		public const string Updated = "U", Deleted = "D";

		public long ID { get; set; }                 // from the sequence AccountingFieldAuditIds (HiLo, blocks of 50)
		public int CompanyID { get; set; }           // the audited record's own company; never 0
		public string EntityType { get; set; } = ""; // the CLR name: Account, JournalEntry...
		public string EntityId { get; set; } = "";   // the primary key, invariant text
		public string Property { get; set; } = "";
		public string? OldValue { get; set; }
		public string? NewValue { get; set; }
		public bool ValueTruncated { get; set; }     // OldValue or NewValue was cut at MaxValueLength
		public string Operation { get; set; } = Updated;
		public int? ActorEmployeeId { get; set; }
		public string Source { get; set; } = "";
		public DateTime OccurredAt { get; set; }     // UTC
		public Guid CorrelationId { get; set; }      // one per SaveChanges
	}
}
