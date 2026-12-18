namespace CrossBuy.Models.Context.Admin
{
	// قسيمة راتب موظف لشهر — لقطة من تشغيل الرواتب (تشمل تعديلات الحضور)
	public class Payslip
	{
		public int ID { get; set; }
		public int CompanyID { get; set; }
		public int Year { get; set; }
		public int Month { get; set; }
		public int EmployeeID { get; set; }
		public string EmployeeName { get; set; } = "";
		public int? CostCenterId { get; set; }
		public decimal BaseSalary { get; set; }
		public decimal Allowances { get; set; }
		public decimal OvertimePay { get; set; }
		public decimal GrossEarnings { get; set; }       // الأساسي + البدلات + الإضافي
		public int LateMinutes { get; set; }
		public decimal LatePenalty { get; set; }
		public int AbsentDays { get; set; }
		public decimal AbsencePenalty { get; set; }
		public decimal SiEmployee { get; set; }
		public decimal SiCompany { get; set; }
		public decimal Tax { get; set; }
		public decimal Net { get; set; }
		public decimal LoanDeduction { get; set; }
		public decimal SickLeaveDeduction { get; set; }   // the unpaid part of tiered leave days this month       // HR4: loan/advance instalments taken by this payslip
		public int? JournalEntryId { get; set; }
		// GAPS section 8 P0-3: a reversed run's payslips are kept and marked, never deleted (deploy/sql/hr_p0_payroll_reversal.sql).
		// Every reader takes ReversedAt == null; the live period key is filtered the same way.
		public DateTime? ReversedAt { get; set; }
		public int? ReversedByEmployeeId { get; set; }
		public int? ReversalEntryId { get; set; }
		public DateTime? CreatedAt { get; set; }
	}
}
