using System.Text.Json;
using System.Text.Json.Nodes;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub: every saved bank reconciliation is work done; a difference keeps one open follow-up per bank
	// account until a later reconciliation of that account balances.
	public class TasksHubBankReconciliationTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
		private static readonly DateTime At = new(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);

		// same order as Program.cs: work, close, open
		private static OrchestrationFixture Fixture() => new(rules: new ITaskOrchestrationRule[]
			{ new BankReconciliationWorkRule(), new BankReconDifferenceCloseRule(), new BankReconDifferenceOpenRule() });

		private static BusinessEventEnvelope Event(int reconId, int bank, decimal diff, int? actor) => new()
		{
			EventUid = Guid.NewGuid(), EventType = BankReconciliationEvents.Completed,
			Entity = new BusinessEventEntity { Code = EntityRegistry.BankReconciliation, Id = reconId },
			Actor = new BusinessEventActor { EmployeeId = actor },
			Context = new BusinessEventContext { CompanyId = Co },
			PayloadVersion = 1, Visibility = BusinessEventVisibility.Confidential, OccurredAt = At,
			Payload = JsonNode.Parse(JsonSerializer.Serialize(new BankReconciliationPayload
			{
				BankAccountId = bank, BankName = "بنك الكويت الوطني", BankNameEn = "NBK", StatementDate = new DateTime(2026, 11, 30),
				StatementBalance = 1000m, Difference = diff, Status = diff == 0 ? "Reconciled" : "Pending",
			}, Web)),
		};

		[Fact]
		public async Task A_difference_stays_one_open_task_per_bank_until_a_balanced_reconciliation_settles_it()
		{
			using var f = Fixture();
			var acc = f.AddEmployee(Co, "accountant");

			await f.Orchestration.ProjectAsync(Event(1, 3, 12.5m, acc.ID));
			var first = f.TasksFor(Co).OrderBy(t => t.ID).ToList();
			Assert.Equal(2, first.Count);
			Assert.Equal(("مطابقة حساب بنكي: بنك الكويت الوطني — 2026/11/30", TaskStatuses.Done, acc.ID), (first[0].Title, first[0].Status, first[0].AssigneeEmployeeId));
			Assert.Equal("Bank reconciliation difference: NBK — 2026/11/30 — difference 12.5", first[1].TitleEn);
			Assert.Equal(0, first[1].AssigneeEmployeeId);
			Assert.Equal(At.Date.AddDays(3), first[1].DueDate?.Date);

			await f.Orchestration.ProjectAsync(Event(2, 3, 4m, acc.ID));        // still off: the old one is superseded
			var second = f.TasksFor(Co).Where(t => t.TaskTypeCode == TaskTypeCatalogue.BankReconDifference).OrderBy(t => t.ID).ToList();
			Assert.Equal(2, second.Count);
			Assert.Equal((TaskStatuses.Done, (bool?)false), (second[0].Status, second[0].CountsForProductivity));
			Assert.NotEqual(TaskStatuses.Done, second[1].Status);

			await f.Orchestration.ProjectAsync(Event(3, 30, 7m, acc.ID));       // another account: its own task, "3" must not match "30"
			await f.Orchestration.ProjectAsync(Event(4, 3, 0m, acc.ID));        // balanced: settled and credited
			var diffs = f.TasksFor(Co).Where(t => t.TaskTypeCode == TaskTypeCatalogue.BankReconDifference).OrderBy(t => t.ID).ToList();
			Assert.Equal(3, diffs.Count);
			Assert.Equal(TaskStatuses.Done, diffs[1].Status);
			Assert.Equal(acc.ID, diffs[1].AssigneeEmployeeId);
			Assert.NotEqual(false, diffs[1].CountsForProductivity);
			Assert.NotEqual(TaskStatuses.Done, diffs[2].Status);                // bank 30 untouched
			Assert.Equal(4, f.TasksFor(Co).Count(t => t.TaskTypeCode == TaskTypeCatalogue.BankReconciliation));
			Assert.All(f.Ledger(Co), l => Assert.True(l.RuleKey.Length <= 80));
		}
	}
}
