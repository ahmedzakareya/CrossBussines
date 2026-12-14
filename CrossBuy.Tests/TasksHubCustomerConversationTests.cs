using CrossBuy.BL.Communication;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Portal;
using CrossBuy.BL.TasksHub;
using CrossBuy.Models.Communication;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Context.Portal;
using CrossBuy.Tests.Communication;
using CrossBuy.BL;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Platform;
using CrossBuy.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
	// Tasks hub §10.20 (owner 2026-12-14 «موافق عليهم كلهم»): sharing a task with the customer who asked for it.
	// The staff side runs the REAL CommThreadService / CommCommentService / CommParticipationService; the customer side
	// runs the REAL CommPortalService over the REAL CommExternalAccessPolicy, on the same database. Nothing about who
	// may read what is stubbed. The control (the customer CAN read and reply) comes first, so the refusals below it
	// cannot pass by a service that answers nothing to everyone.
	public class TasksHubCustomerConversationTests
	{
		private const int Co = CommunicationTestHost.CompanyId, Acme = 100, Beta = 200, PortalAcme = 10, PortalBeta = 20;

		private static CommunicationTestHost Host()
		{
			var o = CommunicationTestHost.DefaultOptions();
			o.EntityPrivacyPolicies[EntityRegistry.TaskRequest] = new CommEntityPrivacyPolicy
			{ MaximumVisibility = CommVisibility.Public, ExternalPolicyReference = "CommExternalAccessPolicy.TaskRequest" };
			return new CommunicationTestHost(o);
		}

		private static TaskCustomerConversationService Staff(CommunicationTestHost h)
			=> new(h.Db, h.Threads(), h.Comments(), h.Participation());

		private static CommPortalService Portal(CommunicationTestHost h)
			=> new(h.Db, new CommExternalAccessPolicy(h.Db), new CommBodyPolicy(h.Opt), h.Opt);

		private static PortalContext Customer(int portalUser = PortalAcme, int customer = Acme, int company = Co)
			=> new(company, customer, portalUser, PortalCapabilities.Default);

		/// A task raised by a request. Channel Portal with a customer, or Internal with none.
		private static (int TaskId, int RequestId) Seed(CommunicationTestHost h, bool portal = true, int customer = Acme, int portalUser = PortalAcme)
		{
			var t = new TaskItem { CompanyId = Co, Title = "صيانة المكيّف", Status = "New", Priority = "Normal", CreatedAt = DateTime.UtcNow };
			h.Db.TaskItems.Add(t); h.Db.SaveChanges();
			var r = new TaskRequest
			{
				CompanyId = Co, TaskTypeCode = "Svc", Channel = portal ? TaskRequestChannels.Portal : TaskRequestChannels.Internal,
				Subject = "صيانة المكيّف", CustomerId = portal ? customer : null, PortalUserId = portal ? portalUser : null,
				RequesterEmployeeId = portal ? null : CommunicationTestHost.Author, TaskId = t.ID, CreatedAt = DateTime.UtcNow,
			};
			h.Db.TaskRequests.Add(r); h.Db.SaveChanges();
			return (t.ID, r.ID);
		}

		[Fact]
		public async Task Control_the_team_writes_the_customer_reads_and_replies_and_the_team_sees_the_reply()
		{
			using var h = Host();
			var (taskId, requestId) = Seed(h);
			var ctx = CommunicationTestHost.Context();

			var before = await Staff(h).ForTaskAsync(ctx, taskId);
			Assert.NotNull(before);
			Assert.Null(before!.ThreadId);                                    // reading never opens a thread
			Assert.Equal(0, await new CommDb(h.NewContext()).Threads.CountAsync());

			var sent = await Staff(h).PostAsync(ctx, taskId, "سنزوركم غدًا الساعة العاشرة.");
			Assert.True(sent.Ok, sent.ErrorEn);

			// The customer: the conversation is listed under their request, and the message is readable.
			var list = await Portal(h).ListConversationsAsync(Customer());
			var conv = Assert.Single(list);
			Assert.Equal((EntityRegistry.TaskRequest, requestId), (conv.EntityType, conv.EntityId));
			Assert.True(conv.CanComment);
			var read = await Portal(h).ListCommentsAsync(Customer(), conv.ThreadId);
			Assert.Equal("سنزوركم غدًا الساعة العاشرة.", Assert.Single(read).Body);

			// The reply comes back to the task screen, marked as the customer's.
			Assert.NotNull(await Portal(h).PostCommentAsync(Customer(), conv.ThreadId, "مناسب، شكرًا."));
			var after = await Staff(h).ForTaskAsync(ctx, taskId);
			Assert.Equal(new[] { false, true }, after!.Messages.Select(m => m.FromCustomer).ToArray());
			Assert.Equal("مناسب، شكرًا.", after.Messages[1].Body);

			// The thread is the REQUEST's, at the Public ceiling — never the task's own discussion.
			var thread = await new CommDb(h.NewContext()).Threads.AsNoTracking().SingleAsync();
			Assert.Equal((EntityRegistry.TaskRequest, requestId, CommVisibility.Public), (thread.EntityType, thread.EntityId, thread.Visibility));
		}

		[Fact]
		public async Task Another_customer_of_the_same_company_and_another_company_see_nothing()
		{
			using var h = Host();
			var (taskId, _) = Seed(h);
			Assert.True((await Staff(h).PostAsync(CommunicationTestHost.Context(), taskId, "رسالة لعميل واحد")).Ok);
			var threadId = (await new CommDb(h.NewContext()).Threads.AsNoTracking().SingleAsync()).Id;

			Assert.Empty(await Portal(h).ListConversationsAsync(Customer(PortalBeta, Beta)));
			Assert.Null(await Portal(h).GetConversationAsync(Customer(PortalBeta, Beta), threadId));
			Assert.Null(await Portal(h).PostCommentAsync(Customer(PortalBeta, Beta), threadId, "تسلّل"));
			Assert.Empty(await Portal(h).ListConversationsAsync(Customer(PortalAcme, Acme, CommunicationTestHost.OtherCompanyId)));
			// The requester's colleague at the same customer was never added: being the customer is not membership.
			Assert.Empty(await Portal(h).ListConversationsAsync(Customer(PortalAcme + 1, Acme)));
		}

		[Fact]
		public async Task A_participant_row_alone_does_not_open_another_customers_request()
		{
			// Beta's request; somebody adds Acme's portal user to its thread by mistake. The anchor is not Acme's,
			// so the list (CommPortalService.OwnedAnchorsAsync) and the door (CommExternalAccessPolicy) both refuse.
			using var h = Host();
			var (taskId, _) = Seed(h, customer: Beta, portalUser: PortalBeta);
			var ctx = CommunicationTestHost.Context();
			Assert.True((await Staff(h).PostAsync(ctx, taskId, "لبيتا فقط")).Ok);
			var thread = await new CommDb(h.Db).Threads.SingleAsync();
			await using (var tx = await CommTransaction.BeginAsync(h.Db))
			{
				await h.Participation().EnsureActorAsync(ctx, thread, CommActor.PortalUser(PortalAcme), CommParticipantRole.Participant, CommParticipationSource.Explicit);
				await tx.CommitAsync();
			}
			Assert.Empty(await Portal(h).ListConversationsAsync(Customer()));
			Assert.Empty(await Portal(h).ListCommentsAsync(Customer(), thread.Id));
			Assert.Single(await Portal(h).ListConversationsAsync(Customer(PortalBeta, Beta)));   // control: Beta still sees it
		}

		[Fact]
		public async Task An_internal_request_has_no_customer_conversation_and_cannot_be_written_to()
		{
			using var h = Host();
			var (taskId, _) = Seed(h, portal: false);
			var ctx = CommunicationTestHost.Context();

			Assert.Null(await Staff(h).ForTaskAsync(ctx, taskId));
			var r = await Staff(h).PostAsync(ctx, taskId, "مرحبًا");
			Assert.False(r.Ok);
			Assert.Equal(0, await new CommDb(h.NewContext()).Threads.CountAsync());
		}

		[Fact]
		public async Task An_internal_note_on_the_request_thread_never_reaches_the_customer_or_the_shared_view()
		{
			using var h = Host();
			var (taskId, requestId) = Seed(h);
			var ctx = CommunicationTestHost.Context();
			Assert.True((await Staff(h).PostAsync(ctx, taskId, "للعميل")).Ok);
			var threadId = (await new CommDb(h.NewContext()).Threads.AsNoTracking().SingleAsync()).Id;

			// Somebody writes an INTERNAL note into the same thread through the generic comment API.
			await h.Comments().AddAsync(ctx, new CommCommentRequest
			{
				Entity = new CommEntityRef(EntityRegistry.TaskRequest, requestId), ThreadId = threadId,
				Body = "ملاحظة داخلية: العميل متأخر في السداد", Visibility = CommVisibility.Internal,
			});

			var customerReads = await Portal(h).ListCommentsAsync(Customer(), threadId);
			Assert.Equal(new[] { "للعميل" }, customerReads.Select(c => c.Body).ToArray());
			var shared = await Staff(h).ForTaskAsync(ctx, taskId);
			Assert.Equal(new[] { "للعميل" }, shared!.Messages.Select(m => m.Body).ToArray());   // the card shows what the customer reads
		}

		[Fact]
		public async Task Empty_and_overlong_messages_are_refused_before_anything_is_written()
		{
			using var h = Host();
			var (taskId, _) = Seed(h);
			var ctx = CommunicationTestHost.Context();
			Assert.False((await Staff(h).PostAsync(ctx, taskId, "   ")).Ok);
			Assert.False((await Staff(h).PostAsync(ctx, taskId, new string('ب', TaskCustomerConversationService.MaxBody + 1))).Ok);
			Assert.Equal(0, await new CommDb(h.NewContext()).Threads.CountAsync());
		}

		[Fact]
		public void The_production_defaults_allow_a_Public_conversation_on_a_request_and_only_through_the_registered_policy()
		{
			var o = new CommunicationPlatformOptions();
			Assert.True(o.MayAuthorVisibility(EntityRegistry.TaskRequest, CommVisibility.Public));
			Assert.Contains(EntityRegistry.TaskRequest, new CommExternalAccessPolicy(null!).ExternallyAnchorableEntityCodes);
			// A configured reference that does not match the backend registration cannot invent an external authority.
			o.EntityPrivacyPolicies[EntityRegistry.TaskRequest] = new CommEntityPrivacyPolicy { MaximumVisibility = CommVisibility.Public, ExternalPolicyReference = "forged" };
			Assert.False(o.MayAuthorVisibility(EntityRegistry.TaskRequest, CommVisibility.Public));
		}
	}

	// §10.20: the customer conversation lives on the REQUEST, so a permission question about a request must be the
	// question about its TASK. Before this, "may I read request #N" was answered at module level, and anyone holding
	// the module-level answer could open any request's conversation by id.
	public class TasksHubRequestAccessTests
	{
		private const int Co = 1, Holder = 10, Stranger = 12;

		private sealed class AllowAll : IPlatformPermissionProvider
		{
			public Task<PermissionDecision> CanAsync(BusinessContext c, string entityType, int entityId, string action, CancellationToken ct = default)
				=> Task.FromResult(PermissionDecision.Allow("test"));
		}

		private static Employee Emp(int id) => new()
		{
			ID = id, FirstName = "T", LastName = "T", FullName = "emp" + id, FullNameEn = "emp" + id,
			EmpCompanyID = Co, IsActive = true, Address = "-", PhoneNumber = "-",
			Email = $"e{id}@example.com", ProfileImage = "-", Gender = "M", MaritalStatus = "S", UserId = "user-" + id,
		};

		private static BusinessContext Ctx(int employeeId) => new()
		{
			CompanyId = Co, EmployeeId = employeeId, UserId = "user-" + employeeId, Roles = Array.Empty<string>(), CorrelationId = Guid.NewGuid(),
		};

		[Fact]
		public async Task A_request_is_answered_as_its_task()
		{
			using var host = new PlatformTestHost(companyId: Co);
			host.Seed.Employee.AddRange(Emp(Holder), Emp(Stranger));
			var task = new TaskItem { CompanyId = Co, Title = "t", AssigneeEmployeeId = Holder, CreatedByEmployeeId = Holder, Status = "New", CreatedAt = DateTime.UtcNow };
			host.Seed.TaskItems.Add(task);
			await host.Seed.SaveChangesAsync();
			var req = new TaskRequest { CompanyId = Co, TaskTypeCode = "Svc", Channel = TaskRequestChannels.Portal, Subject = "s", CustomerId = 1, PortalUserId = 1, TaskId = task.ID, CreatedAt = DateTime.UtcNow };
			host.Seed.TaskRequests.Add(req);
			await host.Seed.SaveChangesAsync();
			task.EntityType = EntityRegistry.TaskRequest; task.EntityId = req.ID;
			await host.Seed.SaveChangesAsync();

			var access = new TasksAccessService(host.Db,
				new PlatformRoleDirectory(host.Db, NullLogger<PlatformRoleDirectory>.Instance),
				new OrgHierarchy(host.Db, NullLogger<OrgHierarchy>.Instance, host.HostBypass()),
				() => new AllowAll(), NullLogger<TasksAccessService>.Instance);
			PermissionTarget OnRequest(int id) => new() { CompanyId = Co, EntityType = EntityRegistry.TaskRequest, EntityId = id };

			Assert.True(await access.CanAsync(Ctx(Holder), TasksActions.Read, OnRequest(req.ID)));      // control: the assignee
			Assert.False(await access.CanAsync(Ctx(Stranger), TasksActions.Read, OnRequest(req.ID)));   // the task's row rule decides
			Assert.False(await access.CanAsync(Ctx(Stranger), TasksActions.Edit, OnRequest(req.ID)));
		}
	}
}
