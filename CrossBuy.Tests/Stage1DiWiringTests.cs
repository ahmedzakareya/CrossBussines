using EmployeeDocumentOwnerResolver = CrossBuy.BL.EmployeeDocumentOwnerResolver;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.ModulePermissions;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
    // Stage 1 Batch B — the DI wiring itself.
    //
    // WHY THIS FILE EXISTS, AND WHY IT IS NOT COVERED BY THE OTHER TESTS
    //
    // Every other test constructs CrossDbContext explicitly, passing the holder. Production does not: it relies on
    // dependency injection choosing the right CONSTRUCTOR. CrossDbContext now has two public constructors:
    //
    //     CrossDbContext(DbContextOptions<CrossDbContext> options, ICompanyScopeHolder companyScope)   // intended
    //     CrossDbContext(DbContextOptions<CrossDbContext> options)                                    // fail-closed
    //
    // If DI ever selected the second — a different DI container, a package upgrade changing the activator's
    // preference, someone registering the context by hand — every request would silently read NOTHING from the
    // twelve pilot entities, and every write would be refused. The application would look broken rather than
    // insecure, but nothing in the suite would notice, because the suite never asks DI to build one.
    //
    // So this asks DI to build one, exactly as Program.cs does.
    public class Stage1DiWiringTests : IDisposable
    {
        private readonly SqliteConnection _connection;

        public Stage1DiWiringTests()
        {
            _connection = new SqliteConnection("DataSource=:memory:");
            _connection.Open();
        }

        public void Dispose() => _connection.Dispose();

        [Fact]
        public void Every_background_worker_constructs_as_a_valid_singleton_without_starting_work()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLocalization();
            services.AddOptions<BusinessEventDispatchOptions>();
            services.AddSingleton<IWorkerGate, DeniedWorkerGate>();
            services.AddSingleton(new CertificationRuntimeState(true));
            services.AddSingleton(new CrossBuy.BL.Reporting.ReportScheduleWorkerOptions());
            services.AddHostedService<BusinessEventDispatchWorker>();
            services.AddHostedService<CrmReminderHostedService>();
            services.AddHostedService<CrossBuy.BL.Communication.CommWorkerHostedService>();
            services.AddHostedService<CrossBuy.BL.Comm.CommInboundHostedService>();   // Email phase 2
            services.AddHostedService<IntegrityCheckHostedService>();
            services.AddHostedService<CrossBuy.BL.Reporting.ReportScheduleHostedService>();
            services.AddHostedService<CrossBuy.BL.Hospital.HospitalMllpListenerService>();   // H227
            // H228 — it was registered in BuildContainer instead, where none of a worker's dependencies
            // exist, so ValidateOnBuild failed four tests about the write guard and the company scope,
            // none of which has anything to do with a DICOM worklist. This is the builder whose comment
            // already claimed to cover it, and the only one that proves what the project rule asks:
            // every hosted service constructs in the real graph.
            services.AddHostedService<CrossBuy.BL.Hospital.HospitalDicomWorklistService>();
            services.AddHostedService<CrossBuy.BL.Hospital.HospitalDicomStoreService>();   // SQL-146
            services.AddHostedService<CrossBuy.BL.Hospital.HospitalDicomRetrieveService>();   // p103
            services.AddHostedService<CrossBuy.BL.Hospital.HospitalDicomCommitWorker>();   // p115 B2
            services.AddHostedService<CrossBuy.BL.Hospital.HospitalDeviceAlarmEscalatorService>();   // SQL-142
            services.AddHostedService<CrossBuy.BL.Hospital.HospitalOutboundSenderService>();   // H257
            services.AddHostedService<CrossBuy.BL.Hospital.HospitalMllpTestReceiverService>();   // H257
            services.AddOptions<CrossBuy.Models.Communication.CommunicationPlatformOptions>();
            services.AddHostedService<CrossBuy.BL.Communication.CommNotificationHostedService>();
            services.AddHostedService<TaskGeneratorHostedService>();
            services.AddHostedService<TaskScheduleMatchHostedService>();
            services.AddHostedService<CrossBuy.BL.TasksCalendar.TaskEscalationHostedService>();
            services.AddHostedService<CrossBuy.BL.AutoReplenishWorker>();   // scheduled suggested-purchasing drafting
            services.AddHostedService<CrossBuy.BL.Platform.Ai.AssistantAgentsHostedService>();   // background agents: suggestions, never acts
            services.AddHostedService<CrossBuy.BL.Hospital.HospitalConsultIdleSweep>();   // SQL-182 p129
            // SQL-186 p134: the presence heartbeat - the process's identity and the two hubs' contexts, as Program.cs has them
            services.AddOptions<RuntimeOptions>();
            services.AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = "Testing" });
            services.AddSingleton<IRuntimeInstanceInfo, RuntimeInstanceInfo>();
            services.AddSignalR();
            services.AddHostedService<CrossBuy.BL.Communication.CommPresenceHeartbeat>();
            using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true,
            });
            var first = provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>().ToArray();
            var second = provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>().ToArray();
            Assert.Equal(22, first.Length);   // p134: + HospitalConsultIdleSweep, + CommPresenceHeartbeat; p115 B2: + HospitalDicomCommitWorker; p103: + HospitalDicomRetrieveService; SQL-146: + HospitalDicomStoreService; SQL-142: + HospitalDeviceAlarmEscalatorService; H227: + HospitalMllpListenerService; H228: + HospitalDicomWorklistService; H257: + outbound sender, test receiver; email phase 2: + CommInboundHostedService; + AutoReplenishWorker; + AssistantAgentsHostedService
            for (var i = 0; i < first.Length; i++) Assert.Same(first[i], second[i]);
            // Constructing the production workers proves DI lifetime safety without
            // starting timers, sending messages or resolving a live database.
        }

        private sealed class DeniedWorkerGate : IWorkerGate
        {
            public Task<bool> WaitUntilAllowedAsync(string workerName, CancellationToken cancellationToken)
                => Task.FromResult(false);
        }

        // Mirrors the Program.cs registration: the scoped holder, the singleton write guard, and AddDbContext with
        // the (IServiceProvider, DbContextOptionsBuilder) overload that attaches the interceptor.
        private ServiceProvider BuildContainer()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLocalization();
            services.AddScoped<ICompanyScopeHolder, CompanyScopeHolder>();
            services.AddSingleton<CompanyWriteGuardInterceptor>();
            services.AddDbContext<CrossDbContext>((sp, options) =>
            {
                options.UseSqlite(_connection);
                options.AddInterceptors(sp.GetRequiredService<CompanyWriteGuardInterceptor>());
            }, ServiceLifetime.Scoped);

            // ValidateOnBuild surfaces a constructor DI cannot satisfy at build time rather than on first request.
            return services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true,
            });
        }

        // ============================================================================================
        // Stage 1 Batch C — the container must BUILD, which is a separate claim from any rule being right
        // ============================================================================================

        // THE bug this test exists for, found at runtime and not by any unit test:
        //
        //   AggregateException: Some services are not able to be constructed
        //   Error while validating the service descriptor 'ServiceType: IHostedService … ImplementationType:
        //   PermissionScopeStartupValidator': Cannot consume scoped service
        //   'IEnumerable<IModuleAccessService>' from singleton 'IHostedService'.
        //
        // `AddHostedService` registers a SINGLETON. The four module access services are SCOPED (they depend on
        // CrossDbContext). Injecting them into the validator made the whole application fail to start — the
        // exact rule this project already wrote down as a permanent engineering rule ("never capture a scoped
        // service instance in a singleton"), broken by the validator meant to enforce discipline.
        //
        // 111 access-service tests all passed while the app could not boot, because every one of them
        // constructs its service by hand. Only asking the CONTAINER to build catches it.
        [Fact]
        public void The_batch_c_container_builds_with_scope_validation()
        {
            using var provider = BuildBatchCContainer();

            // ...and the validator is genuinely resolvable as the singleton it is registered as.
            var hosted = provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>();
            Assert.Contains(hosted, h => h is PermissionScopeStartupValidator);
        }

        // The full Batch C graph, mirroring Program.cs.
        private ServiceProvider BuildBatchCContainer()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLocalization();
            services.AddScoped<ICompanyScopeHolder, CompanyScopeHolder>();
            services.AddSingleton<CompanyWriteGuardInterceptor>();
            services.AddDbContext<CrossDbContext>((sp, options) =>
            {
                options.UseSqlite(_connection);
                options.AddInterceptors(sp.GetRequiredService<CompanyWriteGuardInterceptor>());
            }, ServiceLifetime.Scoped);

            // The Batch C graph, mirroring Program.cs.
            services.AddScoped<IEntityRegistry, EntityRegistry>();
            services.AddScoped<IPlatformRoleDirectory, PlatformRoleDirectory>();

            // Stage 2A B6: the converted access services take the bootstrap policy reader. Registered with the
            // PRODUCTION implementation, not a permissive mock — the whole point of this suite is that the REAL
            // graph builds with ValidateOnBuild + ValidateScopes, and a mock that resolves anything would hide a
            // lifetime defect rather than catch one. Scoped, matching Program.cs.
            services.AddScoped<IBootstrapAccessPolicyReader, BootstrapAccessPolicyReader>();
            services.AddScoped<IOrgHierarchy, OrgHierarchy>();
            services.AddSingleton<Microsoft.AspNetCore.Http.IHttpContextAccessor, Microsoft.AspNetCore.Http.HttpContextAccessor>();
            services.AddScoped<IBusinessContextFactory, BusinessContextFactory>();
            services.AddScoped<IBusinessContextAccessor, BusinessContextAccessor>();

            // Accounting, because ProjectsAccessService takes the CONCRETE type — asking for
            // IEnumerable<IModuleAccessService> would be a circular dependency, which is what this test catches.
            services.AddScoped<CrossBuy.BL.AccountingAccessService>();
            services.AddScoped<CrossBuy.BL.IAccountingAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.AccountingAccessService>());
            services.AddScoped<IDocumentOwnerResolver, EmployeeDocumentOwnerResolver>();
            services.AddScoped<IDocumentOwnerResolver, CustomerDocumentOwnerResolver>();
            services.AddScoped<IDocumentAccessResolver, DocumentAccessResolver>();
            services.AddScoped<IBusinessEventService, BusinessEventService>();
            services.AddSingleton(TimeProvider.System);
            services.AddScoped<CrossBuy.BL.Documents.IClientDocumentPublicationService, CrossBuy.BL.Documents.ClientDocumentPublicationService>();
            services.AddScoped<IModuleAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.AccountingAccessService>());

            services.AddScoped<CrossBuy.BL.ProjectsAccessService>();
            services.AddScoped<CrossBuy.BL.IProjectsAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.ProjectsAccessService>());
            services.AddScoped<IModuleAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.ProjectsAccessService>());

            services.AddScoped<CrossBuy.BL.HrAccessService>();
            services.AddScoped<CrossBuy.BL.IHrAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.HrAccessService>());
            services.AddScoped<IModuleAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.HrAccessService>());

            services.AddScoped<CrossBuy.BL.InventoryAccessService>();
            services.AddScoped<CrossBuy.BL.IInventoryAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.InventoryAccessService>());
            services.AddScoped<IModuleAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.InventoryAccessService>());
            // Domain writers and notification delivery are boundaries for this container test;
            // calling one throws. The approval services, module authorities and recorder are real.
            services.AddScoped<CrossBuy.BL.IStockService>(_ => System.Reflection.DispatchProxy.Create<CrossBuy.BL.IStockService, UnusedApprovalBoundary>());
            services.AddScoped<CrossBuy.BL.IProcurementService>(_ => System.Reflection.DispatchProxy.Create<CrossBuy.BL.IProcurementService, UnusedApprovalBoundary>());
            services.AddScoped<CrossBuy.BL.INotificationService>(_ => System.Reflection.DispatchProxy.Create<CrossBuy.BL.INotificationService, UnusedApprovalBoundary>());
            services.AddScoped<CrossBuy.BL.ILeaveDashboardService>(_ => System.Reflection.DispatchProxy.Create<CrossBuy.BL.ILeaveDashboardService, UnusedApprovalBoundary>());
            services.AddScoped<CrossBuy.BL.ILeaveWorkflowService, CrossBuy.BL.LeaveWorkflowService>();
            services.AddScoped<CrossBuy.BL.IEmployeeRequestService, CrossBuy.BL.EmployeeRequestService>();
            services.AddScoped<CrossBuy.BL.IInventoryApprovalService, CrossBuy.BL.InventoryApprovalService>();
            services.AddScoped<ITaskSourceVisibilityProvider, InventoryApprovalTaskVisibilityProvider>();
            services.AddScoped<ITaskSourceReadEntranceProvider, InventoryApprovalTaskVisibilityProvider>();
            services.AddScoped<CrossBuy.BL.IReceivableService>(_ => System.Reflection.DispatchProxy.Create<CrossBuy.BL.IReceivableService, UnusedApprovalBoundary>());
            services.AddScoped<CrossBuy.BL.IJournalEntryService>(_ => System.Reflection.DispatchProxy.Create<CrossBuy.BL.IJournalEntryService, UnusedApprovalBoundary>());
            services.AddScoped<CrossBuy.BL.IProgressService, CrossBuy.BL.ProgressService>();
            services.AddScoped<CrossBuy.BL.IContractService, CrossBuy.BL.ContractService>();
            services.AddScoped<CrossBuy.BL.Construction.ISubcontractScopeService, CrossBuy.BL.Construction.SubcontractScopeService>();
            services.AddScoped<CrossBuy.BL.Construction.ICommercialRevisionService, CrossBuy.BL.Construction.CommercialRevisionService>();
            services.AddScoped<CrossBuy.BL.IProgressBillingService, CrossBuy.BL.ProgressBillingService>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionAuditService, CrossBuy.BL.Construction.ConstructionAuditService>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionRebasedReceiptService, CrossBuy.BL.Construction.ConstructionRebasedReceiptService>();
            services.AddScoped<CrossBuy.BL.IBoqService, CrossBuy.BL.BoqService>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionBudgetPolicyService, CrossBuy.BL.Construction.ConstructionBudgetPolicyService>();
            services.AddScoped<CrossBuy.BL.ICurrencyService, CrossBuy.BL.CurrencyService>();
            services.AddScoped<CrossBuy.BL.ICurrencyRounding, CrossBuy.BL.CurrencyRounding>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionBudgetVersionService, CrossBuy.BL.Construction.ConstructionBudgetVersionService>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionFinancialSourceService, CrossBuy.BL.Construction.ConstructionFinancialSourceService>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionOrderAllocationService, CrossBuy.BL.Construction.ConstructionOrderAllocationService>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionCommitmentReservationService, CrossBuy.BL.Construction.ConstructionCommitmentReservationService>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionBudgetExceptionService, CrossBuy.BL.Construction.ConstructionBudgetExceptionService>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionPurchaseDraftService, CrossBuy.BL.Construction.ConstructionPurchaseDraftService>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionPurchaseApprovalService, CrossBuy.BL.Construction.ConstructionPurchaseApprovalService>();
            services.AddScoped<CrossBuy.BL.Construction.ConstructionPurchaseApprovalService>(sp => (CrossBuy.BL.Construction.ConstructionPurchaseApprovalService)sp.GetRequiredService<CrossBuy.BL.Construction.IConstructionPurchaseApprovalService>());
services.AddScoped<CrossBuy.BL.Construction.ConstructionReservationRebaseRequestService>();
services.AddScoped<CrossBuy.BL.Construction.IConstructionRebaseWorkspaceService, CrossBuy.BL.Construction.ConstructionRebaseWorkspaceService>();
services.AddScoped<CrossBuy.BL.Construction.IConstructionPurchaseEditorService, CrossBuy.BL.Construction.ConstructionPurchaseEditorService>();
            services.AddScoped<CrossBuy.BL.IPayableService>(_ => System.Reflection.DispatchProxy.Create<CrossBuy.BL.IPayableService, UnusedApprovalBoundary>());
            services.AddScoped<CrossBuy.BL.Construction.IConstructionPartialInvoiceService>(sp => new CrossBuy.BL.Construction.ConstructionPartialInvoiceService(
                sp.GetRequiredService<CrossDbContext>(), sp.GetRequiredService<CrossBuy.BL.IProjectsAccessService>(),
                sp.GetRequiredService<CrossBuy.BL.InventoryAccessService>(), sp.GetRequiredService<CrossBuy.BL.Construction.IConstructionAuditService>(),
                sp.GetRequiredService<CrossBuy.BL.ICurrencyRounding>(), sp.GetRequiredService<CrossBuy.BL.IPayableService>()));
            services.AddScoped<CrossBuy.BL.Construction.IConstructionActualCostWorkspace, CrossBuy.BL.Construction.ConstructionActualCostWorkspace>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionConsumptionWorkspace, CrossBuy.BL.Construction.ConstructionConsumptionWorkspace>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionCompanyPolicyWorkspace, CrossBuy.BL.Construction.ConstructionCompanyPolicyWorkspace>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionBudgetTransferPreview, CrossBuy.BL.Construction.ConstructionBudgetTransferPreview>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionBudgetTransferRequests, CrossBuy.BL.Construction.ConstructionBudgetTransferRequestService>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionBudgetTransferDecisions, CrossBuy.BL.Construction.ConstructionBudgetTransferDecisionService>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionBudgetTransferApplications, CrossBuy.BL.Construction.ConstructionBudgetTransferApplicationService>();
services.AddScoped<CrossBuy.BL.Construction.IConstructionActualCostService, CrossBuy.BL.Construction.ConstructionActualCostService>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionMaterialConsumptionService, CrossBuy.BL.Construction.ConstructionMaterialConsumptionService>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionBudgetExposureService, CrossBuy.BL.Construction.ConstructionBudgetExposureService>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionWarehouseAccess, CrossBuy.BL.Construction.ConstructionWarehouseAccess>();
services.AddScoped<CrossBuy.BL.Construction.IConstructionWarehouseExceptionRequests, CrossBuy.BL.Construction.ConstructionWarehouseExceptionRequests>();
services.AddScoped<CrossBuy.BL.Construction.IConstructionWarehouseExceptionDecisions, CrossBuy.BL.Construction.ConstructionWarehouseExceptionDecisions>();
services.AddScoped<CrossBuy.BL.Construction.IConstructionWarehouseExceptionWorkspace, CrossBuy.BL.Construction.ConstructionWarehouseExceptionWorkspace>();
services.AddScoped<CrossBuy.BL.Construction.IConstructionRebasedWarehouseConsentService, CrossBuy.BL.Construction.ConstructionRebasedWarehouseConsentService>();
services.AddScoped<CrossBuy.BL.Construction.IConstructionRebasedWarehouseConsentWorkspace, CrossBuy.BL.Construction.ConstructionRebasedWarehouseConsentWorkspace>();
            services.AddScoped<CrossBuy.BL.Construction.IConstructionStructureService, CrossBuy.BL.Construction.ConstructionStructureService>();
            CrossBuy.BL.ProjectBillingApprovalWorkRegistration.AddProjectBillingApprovalWork(services);
            services.AddScoped<ITaskSourceVisibility, TaskSourceVisibility>();
            services.AddScoped<ITaskSourceReadEntrance, TaskSourceReadEntrance>();
            services.AddScoped<Func<ITaskSourceVisibility>>(sp => () => sp.GetRequiredService<ITaskSourceVisibility>());
            services.AddScoped<Func<ITaskSourceReadEntrance>>(sp => () => sp.GetRequiredService<ITaskSourceReadEntrance>());
            services.AddScoped<CrossBuy.BL.ITaskReadAuthorizer, CrossBuy.BL.TaskReadAuthorizer>();

            // The Func<> that breaks the provider↔module cycle. Without it, RESOLVING the module collection
            // recurses forever and the application hangs before Kestrel starts.
            services.AddScoped<Func<IPlatformPermissionProvider>>(sp => () => sp.GetRequiredService<IPlatformPermissionProvider>());
            services.AddScoped<CrossBuy.BL.TasksAccessService>();
            services.AddScoped<CrossBuy.BL.ITasksAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.TasksAccessService>());
            services.AddScoped<IModuleAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.TasksAccessService>());

            services.AddScoped<CrossBuy.BL.CommunicationAccessService>();
            services.AddScoped<CrossBuy.BL.ICommunicationAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.CommunicationAccessService>());
            services.AddScoped<IModuleAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.CommunicationAccessService>());

            // Calendar. Added the moment CalendarAccessService existed: a new IModuleAccessService that
            // is not in this graph is a service nobody has proved can be constructed.
            services.AddScoped<CrossBuy.BL.CalendarAccessService>();
            services.AddScoped<CrossBuy.BL.ICalendarAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.CalendarAccessService>());
            services.AddScoped<IModuleAccessService>(sp => sp.GetRequiredService<CrossBuy.BL.CalendarAccessService>());

            services.AddScoped<IPlatformPermissionProvider, PlatformPermissionProvider>();
            services.AddScoped<IModulePermissionAdapter, HrPermissionAdapter>();
            services.AddScoped<IModulePermissionAdapter, ProjectsPermissionAdapter>();
            services.AddScoped<IModulePermissionAdapter, TasksPermissionAdapter>();
            services.AddScoped<IModulePermissionAdapter, CommunicationPermissionAdapter>();
            services.AddScoped<IModulePermissionAdapter, CalendarPermissionAdapter>();
            services.AddScoped<IModulePermissionAdapter, DefaultPermissionAdapter>();

            // Takes IEnumerable<IModuleAccessService> and is NOT one itself, so it cannot close the cycle
            // that broke this container once. Registered here because the project rule is that any service
            // injecting that enumeration is proved in the real graph, not by hand-construction.
            services.AddScoped<ISystemVisibility, SystemVisibility>();

            // The page assistant takes the same enumeration and is NOT a module access service either,
            // so it cannot close the cycle. Registered here for the same project rule: anything
            // injecting IEnumerable<IModuleAccessService> is proved in the REAL graph, because a cycle
            // through that enumeration hangs rather than failing ValidateOnBuild.
            services.AddMemoryCache();
            // The assistant resolves the company through the SAME validated source the screens use,
            // so the real graph needs it here. Leaving it out made ValidateOnBuild throw and took
            // every test that builds this container down with it — which is the mechanism working.
            services.AddScoped<IRequestCompanyResolver, RequestCompanyResolver>();
            services.AddSingleton<CrossBuy.BL.Platform.Ai.IPagePlanStore, CrossBuy.BL.Platform.Ai.PagePlanStore>();
            services.AddScoped<CrossBuy.BL.Platform.Ai.IPageAssistant, CrossBuy.BL.Platform.Ai.PageAssistant>();

            // The singleton hosted service that broke the container. It must take IServiceScopeFactory.
            services.AddHostedService<PermissionScopeStartupValidator>();

            // ValidateOnBuild + ValidateScopes catches a singleton consuming a scoped service. It does NOT catch
            // a cycle through IEnumerable<T> — see Resolving_every_module_access_service_terminates.
            return services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true,
            });
        }

        // ValidateOnBuild is NOT enough, and this test is why.
        [Fact]
        public void Customer_document_publication_and_owner_resolve_in_the_real_scoped_graph()
        {
            using var provider = BuildBatchCContainer();
            using var scope = provider.CreateScope();
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Documents.IClientDocumentPublicationService>());
            Assert.Contains(scope.ServiceProvider.GetServices<IDocumentOwnerResolver>(), r => r.EntityType == EntityRegistry.Customer);
        }

        public class UnusedApprovalBoundary : System.Reflection.DispatchProxy
        {
            protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
                => throw new InvalidOperationException("The DI test must not execute a domain writer or delivery boundary.");
        }

        [Fact]
        public void Converged_approval_services_resolve_with_real_module_authorities_and_recorder()
        {
            using var provider = BuildBatchCContainer();
            using var scope = provider.CreateScope();
            var services = scope.ServiceProvider;
            Assert.IsType<CrossBuy.BL.LeaveWorkflowService>(services.GetRequiredService<CrossBuy.BL.ILeaveWorkflowService>());
            Assert.IsType<CrossBuy.BL.EmployeeRequestService>(services.GetRequiredService<CrossBuy.BL.IEmployeeRequestService>());
            var inventory = services.GetRequiredService<CrossBuy.BL.IInventoryApprovalService>();
            var recorder = typeof(CrossBuy.BL.InventoryApprovalService).GetField("_events",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            Assert.Same(services.GetRequiredService<IBusinessEventService>(), recorder.GetValue(inventory));
            Assert.Contains(services.GetServices<IModuleAccessService>(), m => m.Scope == EntityRegistry.ScopeInventory);
            Assert.IsType<CrossBuy.BL.TaskReadAuthorizer>(services.GetRequiredService<CrossBuy.BL.ITaskReadAuthorizer>());
            Assert.IsType<TaskSourceVisibility>(services.GetRequiredService<ITaskSourceVisibility>());
            Assert.IsType<CrossBuy.BL.ProgressBillingService>(services.GetRequiredService<CrossBuy.BL.IProgressBillingService>());
            Assert.Contains(services.GetServices<ITaskSourceVisibilityProvider>(), p => p is CrossBuy.BL.ProjectBillingTaskVisibilityProvider);
            Assert.Contains(services.GetServices<ITaskSourceReadEntranceProvider>(), p => p is CrossBuy.BL.ProjectBillingTaskVisibilityProvider);
            Assert.Contains(services.GetServices<CrossBuy.BL.Platform.Orchestration.ITaskOrchestrationRule>(), p => p is CrossBuy.BL.Platform.Orchestration.ProjectBillingApprovalRule);
        }

        [Fact]
        public void R7_structural_services_resolve_with_real_project_and_inventory_authorities()
        {
            using var provider = BuildBatchCContainer();
            using var scope = provider.CreateScope();
            Assert.IsType<CrossBuy.BL.Construction.ConstructionStructureService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionStructureService>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionWarehouseAccess>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionWarehouseAccess>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionWarehouseExceptionWorkspace>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionWarehouseExceptionWorkspace>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionRebasedWarehouseConsentService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionRebasedWarehouseConsentService>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionRebasedWarehouseConsentWorkspace>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionRebasedWarehouseConsentWorkspace>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionBudgetPolicyService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionBudgetPolicyService>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionBudgetVersionService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionBudgetVersionService>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionFinancialSourceService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionFinancialSourceService>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionOrderAllocationService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionOrderAllocationService>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionCommitmentReservationService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionCommitmentReservationService>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionBudgetExceptionService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionBudgetExceptionService>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionPurchaseDraftService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionPurchaseDraftService>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionPurchaseApprovalService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionPurchaseApprovalService>());
            Assert.Same(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionPurchaseApprovalService>(), scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.ConstructionPurchaseApprovalService>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionRebaseWorkspaceService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionRebaseWorkspaceService>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionActualCostWorkspace>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionActualCostWorkspace>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionConsumptionWorkspace>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionConsumptionWorkspace>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionCompanyPolicyWorkspace>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionCompanyPolicyWorkspace>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionBudgetTransferPreview>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionBudgetTransferPreview>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionBudgetTransferRequestService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionBudgetTransferRequests>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionBudgetTransferDecisionService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionBudgetTransferDecisions>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionBudgetTransferApplicationService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionBudgetTransferApplications>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionRebasedReceiptService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionRebasedReceiptService>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionPurchaseEditorService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionPurchaseEditorService>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionPartialInvoiceService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionPartialInvoiceService>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionActualCostService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionActualCostService>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionMaterialConsumptionService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionMaterialConsumptionService>());
            Assert.IsType<CrossBuy.BL.Construction.ConstructionBudgetExposureService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Construction.IConstructionBudgetExposureService>());
            Assert.IsType<CrossBuy.BL.BoqService>(scope.ServiceProvider.GetRequiredService<CrossBuy.BL.IBoqService>());
        }

        //
        // A second defect survived it: TasksAccessService took IPlatformPermissionProvider, whose adapters take
        // IEnumerable<IModuleAccessService> — which contains TasksAccessService. ValidateOnBuild validates call
        // sites without recursing through IEnumerable<T>, so it passed while the real graph recursed forever.
        // The application then hung BEFORE Kestrel started: no exception, no crash, an endless page load and a
        // blank screen.
        //
        // So this test RESOLVES the collection and RUNS the validator, which is what boot actually does.
        [Fact]
        public async Task Resolving_every_module_access_service_terminates_and_the_validator_runs()
        {
            using var provider = BuildBatchCContainer();
            using var scope = provider.CreateScope();

            // If the provider↔module cycle came back, this line never returns.
            var modules = scope.ServiceProvider.GetServices<IModuleAccessService>().ToList();

            // Seven authorities: the six prior modules plus Inventory, now required by its approval service.
            // CRM and POS remain outside this graph.
            //
            // The count is still EXACT, and is still followed by a Contains per module: a new access service
            // that is silently dropped from the container fails here, which is the property this line exists
            // for. Calendar was added when CalendarAccessService was written, not afterwards.
            Assert.Equal(7, modules.Count);
            Assert.Contains(modules, m => m.Scope == EntityRegistry.ScopeAccounting);
            Assert.Contains(modules, m => m.Scope == EntityRegistry.ScopeHr);
            Assert.Contains(modules, m => m.Scope == EntityRegistry.ScopeProjects);
            Assert.Contains(modules, m => m.Scope == EntityRegistry.ScopeTasks);
            Assert.Contains(modules, m => m.Scope == EntityRegistry.ScopeCommunication);
            Assert.Contains(modules, m => m.Scope == EntityRegistry.ScopeCalendar);
            Assert.Contains(modules, m => m.Scope == EntityRegistry.ScopeInventory);

            // …and the lazily-resolved provider still works once construction is done.
            var tasks = scope.ServiceProvider.GetRequiredService<CrossBuy.BL.TasksAccessService>();
            Assert.NotNull(tasks);

            // The screen/system visibility rule takes the same enumeration. Resolving it here is the
            // whole point: a cycle through IEnumerable<T> does not fail ValidateOnBuild, it hangs.
            var visibility = scope.ServiceProvider.GetRequiredService<ISystemVisibility>();
            Assert.NotNull(visibility);
            // With no context nothing scoped is readable, so it must return the UNGATED systems only —
            // never everything. Failing open here would hand an unauthenticated caller the whole menu.
            var open = await visibility.VisibleAsync(null, default);
            Assert.NotEmpty(open);
            Assert.All(open, s => Assert.Null(s.Scope));

            // The page assistant takes that enumeration too — resolving it is what proves the graph,
            // and asking it something proves the gate FAILS CLOSED. With no company and no context it
            // must offer no act and plan nothing: an assistant that acts is the last place where
            // "no check was possible, so allow" may be allowed to happen.
            var pageAi = scope.ServiceProvider.GetRequiredService<CrossBuy.BL.Platform.Ai.IPageAssistant>();
            Assert.NotNull(pageAi);
            Assert.Empty(await pageAi.ActionsAsync("hospital.frontdesk", default));
            var refused = await pageAi.PlanAsync("hospital.frontdesk", "سجّل وصول أحمد", default);
            Assert.False(refused.Ready);
            // And a plan id that was never issued runs nothing, whatever it claims to be.
            Assert.False((await pageAi.RunAsync("deadbeef", default)).Ok);

            // The startup gate itself — exactly what the host awaits before Kestrel binds.
            var validator = provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>()
                .OfType<PermissionScopeStartupValidator>().Single();
            await validator.StartAsync(default);   // must complete, not hang or throw
        }

        // The validator must create its own scope to read the scoped module services — asserted directly, so a
        // future change back to constructor injection fails here rather than at startup.
        [Fact]
        public void The_scope_validator_takes_a_scope_factory_not_the_scoped_services()
        {
            var parameters = typeof(PermissionScopeStartupValidator)
                .GetConstructors().Single().GetParameters().Select(p => p.ParameterType).ToList();

            Assert.Contains(typeof(IServiceScopeFactory), parameters);
            Assert.DoesNotContain(typeof(IEnumerable<IModuleAccessService>), parameters);
        }

        // THE test in this file: the context DI builds must share the scope's holder instance. If it used the
        // fail-closed constructor it would hold a private, permanently unresolved holder and this fails.
        [Fact]
        public void The_injected_context_shares_the_scopes_company_holder()
        {
            using var provider = BuildContainer();
            using var scope = provider.CreateScope();

            var holder = scope.ServiceProvider.GetRequiredService<ICompanyScopeHolder>();
            var db = scope.ServiceProvider.GetRequiredService<CrossDbContext>();

            Assert.Same(holder, db.CompanyScope);
        }

        // ...and the filters therefore see a company resolved AFTER the context was created, which is the real
        // request sequence: the DbContext is built when first injected, the middleware resolves the company next.
        [Fact]
        public async Task A_company_resolved_after_injection_filters_the_injected_context()
        {
            using var provider = BuildContainer();

            // Arrange two companies' rows through a context that may see both.
            using (var setup = provider.CreateScope())
            {
                var holder = setup.ServiceProvider.GetRequiredService<ICompanyScopeHolder>();
                var db = setup.ServiceProvider.GetRequiredService<CrossDbContext>();
                await db.Database.EnsureCreatedAsync();

                var bypass = new CompanyIsolationBypass(
                    holder, new CompanyBypassPolicy(),
                    new LoggingCompanyBypassAudit(NullLogger<LoggingCompanyBypassAudit>.Instance),
                    Microsoft.Extensions.Options.Options.Create(new PublicCatalogOptions()));

                using var _ = bypass.Begin(CompanyBypassKind.CrossCompanyAdministration, new BusinessContext
                {
                    CompanyId = 1, EmployeeId = 7, UserId = "user-7", Roles = new[] { "PlatformOps" },
                }, "test arrangement");

                db.Customers.AddRange(
                    new CrossBuy.Models.Context.Accounting.Customer { CompanyID = 1, Name = "mine" },
                    new CrossBuy.Models.Context.Accounting.Customer { CompanyID = 2, Name = "theirs" });
                await db.SaveChangesAsync();
            }

            // A fresh "request": resolve the context FIRST, then the company — the production order.
            using var request = provider.CreateScope();
            var requestDb = request.ServiceProvider.GetRequiredService<CrossDbContext>();
            Assert.Empty(await requestDb.Customers.AsNoTracking().ToListAsync());   // nothing resolved yet

            request.ServiceProvider.GetRequiredService<ICompanyScopeHolder>().Set(2, null);

            var visible = await requestDb.Customers.AsNoTracking().Select(c => c.Name).ToListAsync();
            Assert.Equal(new[] { "theirs" }, visible);
        }

        // The write guard must be attached by the registration, not only by the tests that construct it by hand.
        [Fact]
        public async Task The_write_guard_is_attached_by_the_registration()
        {
            using var provider = BuildContainer();
            using var scope = provider.CreateScope();

            var db = scope.ServiceProvider.GetRequiredService<CrossDbContext>();
            await db.Database.EnsureCreatedAsync();
            scope.ServiceProvider.GetRequiredService<ICompanyScopeHolder>().Set(1, null);

            db.Customers.Add(new CrossBuy.Models.Context.Accounting.Customer { CompanyID = 2, Name = "elsewhere" });

            await Assert.ThrowsAsync<CompanyWriteDeniedException>(() => db.SaveChangesAsync());
        }

        // Two concurrent "requests" get two holders and two contexts. Asserted through DI rather than by hand,
        // because the Scoped lifetimes are what make the bypass state safe (ADR-023 §2.3) — a mistaken Singleton
        // registration would share one company across every request in the process.
        [Fact]
        public void Two_scopes_get_their_own_holder_and_their_own_context()
        {
            using var provider = BuildContainer();
            using var a = provider.CreateScope();
            using var b = provider.CreateScope();

            var holderA = a.ServiceProvider.GetRequiredService<ICompanyScopeHolder>();
            var holderB = b.ServiceProvider.GetRequiredService<ICompanyScopeHolder>();
            Assert.NotSame(holderA, holderB);

            var dbA = a.ServiceProvider.GetRequiredService<CrossDbContext>();
            var dbB = b.ServiceProvider.GetRequiredService<CrossDbContext>();
            Assert.NotSame(dbA, dbB);
            Assert.Same(holderA, dbA.CompanyScope);
            Assert.Same(holderB, dbB.CompanyScope);

            holderA.Set(1, null);
            Assert.False(holderB.IsResolved);      // no leak between requests
        }
    }
}
