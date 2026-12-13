using System.Text.Json.Nodes;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Orchestration;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Context.Crm;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §9.40: a lead still "New" with no open follow-up is its owner's «first contact» task (the queue's when it has
	// no owner). Due the day after it arrived, or two days from now when it was already late. Leaving "New" completes it
	// credited to the owner; a lead that already has an open follow-up task gets no second task.
	public class TasksHubCrmLeadFirstContactTests
	{
		private const int Co = OrchestrationFixture.CompanyA;
		private static readonly DateTime Now = new(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc);

		[Fact]
		public async Task An_untouched_lead_is_its_owners_first_contact_until_it_leaves_new()
		{
			using var f = new OrchestrationFixture(rules: new ITaskOrchestrationRule[] { new CrmLeadFirstContactRule(), new CrmFollowUpRule() });
			var owner = f.AddEmployee(Co, "rep");
			Lead L(string name, string status, int? ownerId, DateTime created, string? en = null)
			{
				var l = new Lead { CompanyID = Co, Name = name, NameEn = en, Status = status, OwnerEmployeeId = ownerId, CreatedAt = created };
				f.Db.Leads.Add(l); f.Db.SaveChanges(); return l;
			}
			var old = L("ريم الشمري", "New", owner.ID, new DateTime(2026, 6, 30), "Reem Al-Shammari");
			var fresh = L("مؤسسة النور", "New", null, new DateTime(2026, 12, 12, 7, 0, 0));
			var followed = L("شركة الأفق", "New", owner.ID, new DateTime(2026, 11, 10));
			L("عميل تم التواصل معه", "Contacted", owner.ID, new DateTime(2026, 11, 10));
			await f.Orchestration.ProjectAsync(new BusinessEventEnvelope
			{
				EventUid = Guid.NewGuid(), EventType = $"{EntityRegistry.Lead}.{CrmFollowUpRule.ScheduledAction}",
				Entity = new BusinessEventEntity { Code = EntityRegistry.Lead, Id = followed.ID },
				Actor = new BusinessEventActor { EmployeeId = owner.ID }, Context = new BusinessEventContext { CompanyId = Co },
				PayloadVersion = 1, Visibility = BusinessEventVisibility.Internal, OccurredAt = Now,
				Payload = JsonNode.Parse($$"""{"activityId":77,"dueDate":"2026-12-14T00:00:00","subject":"call","ownerEmployeeId":{{owner.ID}}}"""),
			});
			Task<CrmLeadFirstContactResult> Pass() => CrmLeadFirstContactReconcile.RunAsync(f.Db, f.Orchestration, Co, () => Now);

			Assert.Equal(new CrmLeadFirstContactResult(2, 0), await Pass());   // not the followed lead, not the contacted one
			Assert.Equal(new CrmLeadFirstContactResult(0, 0), await Pass());
			var mine = f.TasksFor(Co).Where(t => t.TaskTypeCode == TaskTypeCatalogue.CrmLeadFirstContact).OrderBy(t => t.ID).ToList();
			Assert.Equal(("أول تواصل مع عميل محتمل: ريم الشمري", "First contact with a lead: Reem Al-Shammari", owner.ID, new DateTime(2026, 12, 14), (int?)old.ID),
				(mine[0].Title, mine[0].TitleEn!, mine[0].AssigneeEmployeeId, mine[0].DueDate!.Value.Date, mine[0].EntityId));
			Assert.Equal((0, new DateTime(2026, 12, 13)), (mine[1].AssigneeEmployeeId, mine[1].DueDate!.Value.Date));   // no owner: the queue; arrived today

			f.Db.Leads.Single(x => x.ID == old.ID).Status = "Contacted";
			await f.Db.SaveChangesAsync();
			Assert.Equal(new CrmLeadFirstContactResult(0, 1), await Pass());
			var done = f.TasksFor(Co).Single(t => t.ID == mine[0].ID);
			Assert.Equal((TaskStatuses.Done, owner.ID, (bool?)true), (done.Status, done.AssigneeEmployeeId, done.CountsForProductivity));
		}
	}
}
