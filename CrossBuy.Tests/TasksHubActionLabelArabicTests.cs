using CrossBuy.BL.TasksHub;
using Xunit;

namespace CrossBuy.Tests
{
	// The «من فعل ماذا» card showed "Responded" and "Rescheduled" in English on an Arabic screen (2026-12-11): those actions
	// had no Arabic label and fell back to the code word. Every event type the product had recorded by that day is listed
	// here; a new action must get its Arabic label before it reaches the card.
	public class TasksHubActionLabelArabicTests
	{
		[Theory]
		[InlineData("BankReconciliation.Completed")] [InlineData("CrmAccount.Created")] [InlineData("CrmTicket.Assigned")]
		[InlineData("CrmTicket.Created")] [InlineData("CrmTicket.Reopened")] [InlineData("CrmTicket.Rescheduled")]
		[InlineData("CrmTicket.Resolved")] [InlineData("CrmTicket.Responded")] [InlineData("Customer.Created")]
		[InlineData("Employee.DocumentExpiryChanged")] [InlineData("EmployeeRequest.Approved")] [InlineData("EmployeeRequest.Submitted")]
		[InlineData("FixedAsset.Maintained")] [InlineData("FixedAsset.MaintenanceScheduled")] [InlineData("GoodsReceipt.Posted")]
		[InlineData("HospitalConsultRequest.Accepted")] [InlineData("HospitalConsultRequest.Answered")] [InlineData("HospitalRadOrder.Scanned")]
		[InlineData("HospitalReferral.Sent")] [InlineData("InventoryApproval.Requested")] [InlineData("JournalEntry.CashTransferred")]
		[InlineData("JournalEntry.Reversed")] [InlineData("Lead.FollowUpScheduled")] [InlineData("LeaveRequest.Rejected")]
		[InlineData("ManufWorkOrder.Produced")] [InlineData("Opportunity.StageChanged")] [InlineData("PosShift.Closed")]
		[InlineData("Receipt.Allocated")] [InlineData("SalesReturn.Updated")] [InlineData("Task.AssignedToTeam")]
		[InlineData("Task.BecameOverdue")] [InlineData("Task.Claimed")] [InlineData("Task.Escalated")] [InlineData("Task.HandoverWithdrawn")]
		[InlineData("HospitalDispense.Returned")] [InlineData("HospitalLabOrder.Verified")] [InlineData("HospitalPreauth.Decided")]
		[InlineData("Task.Updated")] [InlineData("Task.PriorityChanged")] [InlineData("Task.Deleted")]
		public void Every_recorded_action_reads_in_Arabic(string eventType)
		{
			var (ar, en) = TaskHubReadService.EventLabel(eventType);
			Assert.Contains(ar, c => c >= '؀' && c <= 'ۿ');
			Assert.False(string.IsNullOrWhiteSpace(en));
		}
	}
}
