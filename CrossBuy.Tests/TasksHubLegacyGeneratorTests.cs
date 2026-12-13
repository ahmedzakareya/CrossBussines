using CrossBuy.BL;
using CrossBuy.BL.TasksHub;
using CrossBuy.Tests.TestSupport;
using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Context.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks Hub §9.25: the legacy auto-task generator (TM-7) types its tasks, stamps the ones it made
	// before, and closes a collection task once its invoice is reversed or paid.
	public class TasksHubLegacyGeneratorTests
	{
		private const int Co = 1;

		private static async Task<SalesInvoice> InvoiceAsync(PlatformTestHost host, string status, decimal total, decimal paid)
		{
			var inv = new SalesInvoice
			{
				CompanyID = Co, CustomerId = 1, InvoiceDate = DateTime.Today.AddDays(-60),
				InvoiceNo = "SI-" + Guid.NewGuid().ToString("N")[..8], Status = status, GrandTotal = total,
			};
			host.Seed.SalesInvoices.Add(inv);
			await host.Seed.SaveChangesAsync();
			if (paid > 0)
			{
				host.Seed.ReceiptAllocations.Add(new ReceiptAllocation { CompanyID = Co, ReceiptId = 1, SalesInvoiceId = inv.ID, ForeignAmount = paid, CreatedAt = DateTime.UtcNow });
				await host.Seed.SaveChangesAsync();
			}
			return inv;
		}

		// A task exactly as the generator made it before §9.25: untyped, nobody, no team, with its log key.
		private static async Task<TaskItem> LegacyTaskAsync(PlatformTestHost host, string prefix, string entity, int entityId)
		{
			var t = new TaskItem { CompanyId = Co, Title = "legacy", AssigneeEmployeeId = 0, CreatedByEmployeeId = 0, Status = "New", EntityType = entity, EntityId = entityId, CreatedAt = DateTime.UtcNow.AddDays(-40) };
			host.Seed.TaskItems.Add(t);
			await host.Seed.SaveChangesAsync();
			host.Seed.TaskAutoLogs.Add(new TaskAutoLog { CompanyId = Co, RuleKey = $"{prefix}:{entityId}", TaskId = t.ID, CreatedAt = DateTime.UtcNow });
			await host.Seed.SaveChangesAsync();
			return t;
		}

		private static Task<TaskItem> Row(PlatformTestHost host, int id) => host.Db.TaskItems.AsNoTracking().SingleAsync(t => t.ID == id);

		[Fact]
		public async Task Legacy_tasks_are_typed_from_their_own_log_key_and_only_once()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var unpaid = await InvoiceAsync(host, "Posted", 100m, 0m);
			var inv = await LegacyTaskAsync(host, "OverdueInv", "SalesInvoice", unpaid.ID);
			var qc = await LegacyTaskAsync(host, "WoQc", "ManufWorkOrder", 77);
			var manual = new TaskItem { CompanyId = Co, Title = "manual", AssigneeEmployeeId = 0, CreatedByEmployeeId = 5, Status = "New", EntityType = "SalesInvoice", EntityId = unpaid.ID, CreatedAt = DateTime.UtcNow };
			host.Seed.TaskItems.Add(manual);
			await host.Seed.SaveChangesAsync();
			var gen = new TaskGeneratorService(host.Db);

			int first = await gen.StampLegacyAsync(Co);
			int second = await gen.StampLegacyAsync(Co);

			Assert.Equal(2, first);
			Assert.Equal(0, second);
			Assert.Equal(TaskTypeCatalogue.OverdueCollection, (await Row(host, inv.ID)).TaskTypeCode);
			Assert.Equal(TaskOrigins.Rule, (await Row(host, inv.ID)).Origin);
			Assert.Equal(TaskTypeCatalogue.WorkOrderQc, (await Row(host, qc.ID)).TaskTypeCode);
			Assert.Null((await Row(host, manual.ID)).TaskTypeCode);   // a person's task is never retyped
		}

		[Fact]
		public async Task A_collection_task_closes_as_not_work_when_its_invoice_is_reversed_or_paid()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var paid = await InvoiceAsync(host, "Posted", 100m, 100m);
			var partial = await InvoiceAsync(host, "Posted", 100m, 40m);
			var reversed = await InvoiceAsync(host, "Reversed", 100m, 0m);
			var tPaid = await LegacyTaskAsync(host, "OverdueInv", "SalesInvoice", paid.ID);
			var tPartial = await LegacyTaskAsync(host, "OverdueInv", "SalesInvoice", partial.ID);
			var tReversed = await LegacyTaskAsync(host, "OverdueInv", "SalesInvoice", reversed.ID);
			var gen = new TaskGeneratorService(host.Db);
			await gen.StampLegacyAsync(Co);

			int closed = await gen.CloseSettledCollectionsAsync(Co);

			Assert.Equal(2, closed);
			foreach (var id in new[] { tPaid.ID, tReversed.ID })
			{
				var r = await Row(host, id);
				Assert.Equal(TaskStatuses.Done, r.Status);
				Assert.False(r.CountsForProductivity);
				Assert.NotNull(r.CompletedAt);
			}
			Assert.Equal("New", (await Row(host, tPartial.ID)).Status);   // 60 still owed: still to collect
		}

		[Fact]
		public async Task The_generator_types_new_tasks_and_skips_invoices_already_paid()
		{
			using var host = new PlatformTestHost(companyId: Co);
			var paid = await InvoiceAsync(host, "Posted", 100m, 100m);
			var owed = await InvoiceAsync(host, "Posted", 100m, 0m);
			var gen = new TaskGeneratorService(host.Db);
			await gen.EnsureRulesAsync(Co);

			var summary = await gen.RunAsync(Co);

			Assert.Equal(1, summary["OverdueInvoice"]);
			var log = await host.Db.TaskAutoLogs.AsNoTracking().SingleAsync(l => l.RuleKey == "OverdueInv:" + owed.ID);
			var task = await Row(host, log.TaskId);
			Assert.Equal(TaskTypeCatalogue.OverdueCollection, task.TaskTypeCode);
			Assert.Equal(TaskOrigins.Rule, task.Origin);
			Assert.False(await host.Db.TaskAutoLogs.AnyAsync(l => l.RuleKey == "OverdueInv:" + paid.ID));
		}
	}
}
