namespace CrossBuy.Models.Context.Tasks
{
	// TM-4 / manufacturing gap 14 0.6 (deploy/sql/tasks_tm4_labor_posts.sql): one labour line a task posted to its work order
	// through the existing writer (ManufService.AddLaborAsync). Posted hours = Σ Hours of the rows with RemovedAt null, so
	// hours logged after a post can be posted as the remainder. A line taken back (hours went down) goes through the existing
	// RemoveWorkOrderLaborAsync - a counter-entry - and its row here is marked RemovedAt, never deleted. LaborId has no
	// foreign key: the labour row itself is deleted after its counter-entry, and this row stays as the record.
	public class TaskLaborPost
	{
		public int ID { get; set; }
		public int CompanyId { get; set; }
		public int TaskId { get; set; }
		public int WorkOrderId { get; set; }
		public int LaborId { get; set; }
		public int EmployeeId { get; set; }
		public decimal Hours { get; set; }
		public decimal Amount { get; set; }
		public string? CreatedBy { get; set; }
		public DateTime CreatedAt { get; set; }
		public string? RemovedBy { get; set; }
		public DateTime? RemovedAt { get; set; }
	}
}
