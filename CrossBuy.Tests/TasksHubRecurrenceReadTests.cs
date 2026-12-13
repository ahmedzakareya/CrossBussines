using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using CrossBuy.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §10.11 fix: an occurrence of a recurring task links to its definition (EntityType TaskRecurrence). The
	// linked-record gate used to ask "may I view recurrence #N" — which the Tasks adapter read as "may I read TASK #N", an
	// unrelated task — so every occurrence was refused to its own assignee (found live: task 29146, Admin, 403). The
	// definition adds no confidentiality: the occurrence follows its own row rule. Any OTHER linked record still gates.
	public class TasksHubRecurrenceReadTests
	{
		private const int Co = 1;
		private const int Holder = 10, Stranger = 12;

		private sealed class DenyAllProvider : IPlatformPermissionProvider
		{
			public int Asked;
			public Task<PermissionDecision> CanAsync(BusinessContext c, string entityType, int entityId, string action,
				CancellationToken ct = default) { Asked++; return Task.FromResult(PermissionDecision.Deny("test: nobody may see the linked record")); }
		}

		private static Employee Emp(int id) => new()
		{
			ID = id, FirstName = "T", LastName = "T", FullName = "emp" + id, FullNameEn = "emp" + id,
			EmpCompanyID = Co, IsActive = true, Address = "-", PhoneNumber = "-",
			Email = $"e{id}@example.com", ProfileImage = "-", Gender = "M", MaritalStatus = "S", UserId = "user-" + id,
		};

		private static BusinessContext Ctx(int employeeId) => new()
		{
			CompanyId = Co, EmployeeId = employeeId, UserId = "user-" + employeeId,
			Roles = Array.Empty<string>(), CorrelationId = Guid.NewGuid(),
		};

		[Fact]
		public async Task A_recurring_occurrence_follows_its_own_row_rule_while_other_links_still_gate()
		{
			using var host = new PlatformTestHost(companyId: Co);
			host.Seed.Employee.AddRange(Emp(Holder), Emp(Stranger));
			TaskItem T(string? type, int? id) => new() { CompanyId = Co, Title = "t", AssigneeEmployeeId = Holder, CreatedByEmployeeId = Holder, Status = "New", CreatedAt = DateTime.UtcNow, EntityType = type, EntityId = id };
			var occurrence = T(EntityRegistry.TaskRecurrence, 2);
			var invoiceTask = T("SalesInvoice", 5);
			host.Seed.TaskItems.AddRange(occurrence, invoiceTask);
			await host.Seed.SaveChangesAsync();

			var provider = new DenyAllProvider();
			var access = new TasksAccessService(host.Db,
				new PlatformRoleDirectory(host.Db, NullLogger<PlatformRoleDirectory>.Instance),
				new OrgHierarchy(host.Db, NullLogger<OrgHierarchy>.Instance, host.HostBypass()),
				() => provider, NullLogger<TasksAccessService>.Instance);

			Assert.True(await access.CanAsync(Ctx(Holder), TasksActions.Read, new PermissionTarget { CompanyId = Co, TaskId = occurrence.ID }));
			Assert.Equal(0, provider.Asked);   // the definition is never asked about
			Assert.False(await access.CanAsync(Ctx(Stranger), TasksActions.Read, new PermissionTarget { CompanyId = Co, TaskId = occurrence.ID }));   // the row rule still holds
			Assert.False(await access.CanAsync(Ctx(Holder), TasksActions.Read, new PermissionTarget { CompanyId = Co, TaskId = invoiceTask.ID }));    // any other link still gates
			Assert.Equal(1, provider.Asked);
		}
	}
}
