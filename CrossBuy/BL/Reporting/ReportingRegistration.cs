using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace CrossBuy.BL.Reporting
{
    // ============================================================================================
    // Reporting Platform (ADR-037) — DI REGISTRATION.
    //
    // ONE extension method, so Program.cs gains ONE line. That is not cosmetic: Program.cs is a file the parallel
    // team is also editing, and a thirty-line block there would collide on every merge. It also means the whole
    // platform's lifetime story is reviewable in one place.
    //
    // LIFETIME RULES, each one earned by a defect this codebase already recorded:
    //
    //   SINGLETON is used ONLY for objects that inject nothing scoped: the clock, the options, the pure catalog and
    //   its pure providers, the stateless renderers/exporters and their registries. CLAUDE.md's rule is that a
    //   process-lifetime object capturing a scoped service serves every later request from the FIRST request's
    //   state — so the test for singleton here is "does it hold any per-request state at all", and the answer must
    //   be no.
    //
    //   SCOPED is used for everything that touches CrossDbContext or the BusinessContext: the engine, the façade,
    //   authorization, templates, library, history, archive, schedules, delivery, and every data source.
    //
    //   NO HOSTED SERVICE is registered BY THIS METHOD, and that is still deliberate. The worker now exists
    //   — ReportScheduleHostedService — but a host adds it itself, next to its other workers, because a
    //   background loop is a decision about the PROCESS and this method describes a library. It is also
    //   disabled by default: see that class for the three recorded reasons and which of them each part of
    //   its design answers.
    // ============================================================================================
    public static class ReportingServiceCollectionExtensions
    {
        // configure: lets a host set the archive root, the row ceilings and the permission role map without this
        // method growing parameters.
        public static IServiceCollection AddCrossBusinessReporting(this IServiceCollection services,
            Action<ReportingPlatformOptions>? configure = null)
        {
            var options = new ReportingPlatformOptions();
            configure?.Invoke(options);

            // ---- options + clock (singletons: immutable, no scoped dependency) ---------------------------
            services.AddSingleton(options.Engine);
            services.AddSingleton(options.Archive);
            services.AddSingleton(options.Permissions);
            services.AddSingleton<IReportClock, SystemReportClock>();

            // ---- catalog (singleton: definitions are code-first and frozen) ------------------------------
            //
            // Registered as a singleton on purpose, and safe because ReportCatalog + its providers inject nothing.
            // Validation runs in the catalog's constructor, so a malformed definition fails at graph construction
            // rather than on a user's first click.
            services.AddSingleton<IReportDefinitionProvider, PlatformReportDefinitionProvider>();
            services.AddSingleton<IReportCatalog, ReportCatalog>();

            // ---- value/shaping layer (singletons: pure functions over their arguments) --------------------
            services.AddSingleton<IReportDataShaper, ReportDataShaper>();
            services.AddSingleton<IReportScheduleCalculator, ReportScheduleCalculator>();
            services.AddSingleton<IReportParameterBinder, ReportParameterBinder>();

            // ---- renderers + exporters -------------------------------------------------------------------
            //
            // THE SUBSTITUTION POINT. Registering another IReportRenderer for Pdf AFTER this call replaces PDF
            // generation product-wide with no caller change (the registry is last-wins by design). A future
            // StimulsoftRenderer is exactly this one line.
            // Stateless, so a singleton. Injected into HtmlReportRenderer, which is where the visual branch lives.
            services.AddSingleton<IReportVisualRenderer, ReportVisualRenderer>();

            services.AddSingleton<HtmlReportRenderer>();
            services.AddSingleton<IReportRenderer>(sp => sp.GetRequiredService<HtmlReportRenderer>());

            // The PDF renderer is registered even though its converter is unbound: the registry reports it
            // unavailable, so a Pdf request fails with a clear operator-facing reason instead of "no renderer".
            // V2: the browser seam is BOUND. PlaywrightPdfReportRenderer was always registered and always
            // answered "engine unavailable" because its converter was the unconfigured stub. A singleton
            // because it holds one Chromium instance for the process — see the converter's header.
            services.AddSingleton<IHtmlToPdfConverter, PlaywrightHtmlToPdfConverter>();
            services.AddSingleton<IReportRenderer, PlaywrightPdfReportRenderer>();

            services.AddSingleton<IReportExporter, CsvReportExporter>();
            services.AddSingleton<IReportExporter, ExcelReportExporter>();

            services.AddSingleton<IReportRendererRegistry, ReportRendererRegistry>();
            services.AddSingleton<IReportExportEngine, ReportExportEngine>();
            services.AddSingleton<IReportOutputPipeline, ReportOutputPipeline>();

            // ---- archive store (singleton: stateless over the filesystem) --------------------------------
            services.AddSingleton<IReportArchiveStore, FileSystemReportArchiveStore>();

            // ---- print transports ------------------------------------------------------------------------
            services.AddSingleton<IReportPrintTransport, BrowserPrintTransport>();

            // ---- delivery --------------------------------------------------------------------------------
            //
            // NullReportMailSender records deliveries as Skipped rather than Sent. Replace it with an SMTP or
            // outbox-backed sender to switch delivery on — one line, no other change.
            services.AddSingleton<IReportMailSender, NullReportMailSender>();
            services.AddScoped<IReportDeliveryChannel, EmailReportDeliveryChannel>();
            services.AddScoped<IReportDeliveryService, ReportDeliveryService>();

            // ---- scoped services (DbContext / BusinessContext) -------------------------------------------
            services.AddScoped<IReportPermissionEvaluator, RoleMapReportPermissionEvaluator>();
            services.AddScoped<IReportTeamResolver, EmployeeDepartmentTeamResolver>();
            services.AddScoped<IReportAuthorizationService, ReportAuthorizationService>();
            services.AddScoped<IReportBrandingProvider, CompanyReportBrandingProvider>();
            services.AddScoped<IReportTemplateService, ReportTemplateService>();
            services.AddScoped<IReportLibraryService, ReportLibraryService>();
            services.AddScoped<IReportHistoryService, ReportHistoryService>();
            services.AddScoped<IReportArchiveService, ReportArchiveService>();
            services.AddScoped<IReportScheduleService, ReportScheduleService>();
            services.AddScoped<IReportSchedulePrincipalFactory, IdentityReportSchedulePrincipalFactory>();
            services.AddScoped<IReportScheduleRunner, ReportScheduleRunner>();

            // The worker's own options. Registered as a singleton instance so a host can configure it
            // through ReportingPlatformOptions.ScheduleWorker before the graph is built - and so the
            // hosted service, which is itself a singleton, can take it without a scope.
            services.AddSingleton(options.ScheduleWorker);

            // ---- the pipeline + the one public door ------------------------------------------------------
            services.AddScoped<IReportEngine, ReportEngine>();
            services.AddScoped<IReportService, ReportService>();
            services.AddScoped<IReportPrintService, ReportPrintService>();

            // ---- platform data sources -------------------------------------------------------------------
            //
            // Module data sources are registered by their own modules, later. Nothing about the platform changes
            // when they are: one AddScoped<IReportDataSource, XDataSource>() line each.
            services.AddScoped<IReportDataSource, ReportCatalogInventoryDataSource>();
            services.AddScoped<IReportDataSource, ReportRunHistoryDataSource>();

            // R1 ACTIVATION — the Business Event log.
            //
            // The platform's first dataset-backed report. It reads BusinessEvents, the kernel's own append-only
            // fact log — NOT a module table, so activation still couples reporting to no module's schema.
            //
            // Its three permission keys are UNMAPPED by default, and the evaluator is fail-closed, so registering
            // it grants nobody anything until a host maps them deliberately. See BusinessEventsDataset for why the
            // per-entity View check the kernel applies is replaced by a single stricter report permission.
            services.AddScoped<IReportDataSource, BusinessEventsReportDataSource>();
            services.AddSingleton<IReportDefinitionProvider, BusinessEventsReportDefinitionProvider>();
            services.AddScoped<IReportDatasetDefinition>(_ => BusinessEventsDataset.Definition());

            // ---- R2 ACTIVATION — the MODULE datasets: Accounting · Inventory · CRM ------------------------
            //
            // R1's single platform dataset proved the layer; it could not make Report Studio useful, because a
            // builder over one dataset is a builder over nothing. These are that prerequisite.
            //
            // THE SHAPE IS IDENTICAL FOR ALL THREE, deliberately, and it is the shape R1 predicted: a definition
            // provider (singleton — pure, injects nothing), one data source per dataset (scoped — they touch
            // CrossDbContext or a module service), and the dataset definitions themselves. No platform type
            // changed to accommodate them, which is the property the seam existed to have.
            //
            // TWO OF THE ACCOUNTING SOURCES INJECT IReceivableService RATHER THAN CrossDbContext, and that is the
            // architecture visible in the DI list: receivables aging and customer profitability are Accounting's
            // calculations, so Reporting calls the owner instead of reproducing the arithmetic. A source that
            // needs a module service is a source that is reading a module's answer.
            //
            // EVERY key below is UNMAPPED until a host maps it, and the evaluator is fail-closed — so registering
            // these datasets grants nobody anything by itself. See Program.cs for the deliberate mapping.
            services.AddSingleton<IReportDefinitionProvider, AccountingReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, SalesRevenueDataSource>();
            services.AddScoped<IReportDataSource, PurchasesDataSource>();
            services.AddScoped<IReportDataSource, CustomerAgingDataSource>();
            services.AddScoped<IReportDataSource, CustomerProfitabilityDataSource>();
            services.AddScoped<IReportDataSource, JournalActivityDataSource>();

            // The voucher: one entry as a document, which is what the journal screen prints.
            services.AddScoped<IReportDataSource, JournalVoucherDataSource>();
            // Accounting Phase 1 item 2: the Kuwait levy computations (Zakat, NLST, KFAS).
            services.AddSingleton<IReportDefinitionProvider, KwLevyReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, KwLevyDataSource>();
            services.AddScoped<IReportDatasetDefinition>(_ => KwLevyDatasets.Computations());
            // Accounting Phase 1 item 10: the cheques we write (one cheque with ChequeId, or the register).
            services.AddSingleton<IReportDefinitionProvider, IssuedChequeReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, IssuedChequeDataSource>();
            services.AddScoped<IReportDatasetDefinition>(_ => IssuedChequeDatasets.Register());
            services.AddSingleton<IReportDefinitionProvider, PaymentRunReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, PaymentRunDataSource>();
            services.AddScoped<IReportDatasetDefinition>(_ => PaymentRunDatasets.Register());
            services.AddSingleton<IReportDefinitionProvider, DunningReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, DunningDataSource>();
            services.AddScoped<IReportDatasetDefinition>(_ => DunningDatasets.Register());
            // Accounting item 17: the income statement by branch.
            services.AddSingleton<IReportDefinitionProvider, BranchIncomeStatementReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, BranchIncomeStatementDataSource>();
            services.AddScoped<IReportDatasetDefinition>(_ => BranchIncomeStatementDatasets.Register());
            services.AddSingleton<IReportDefinitionProvider, LeaseScheduleReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, LeaseScheduleDataSource>();
            services.AddScoped<IReportDatasetDefinition>(_ => LeaseScheduleDatasets.Register());

            // The trade documents. One source per table, one shape out — the field keys are identical
            // across all three, which is what lets a single house layout print an invoice and a
            // quotation without being authored twice.
            services.AddScoped<IReportDataSource, SalesInvoiceDocumentSource>();
            services.AddScoped<IReportDataSource, PurchaseInvoiceDocumentSource>();
            services.AddScoped<IReportDataSource, SalesReturnDocumentSource>();
            services.AddScoped<IReportDataSource, SalesOrderDocumentSource>();
            services.AddScoped<IReportDataSource, GoodsReceiptDocumentSource>();
            services.AddScoped<IReportDataSource, DeliveryNoteDocumentSource>();
            services.AddScoped<IReportDataSource, StockTransferDocumentSource>();
            services.AddScoped<IReportDataSource, StockWriteOffDocumentSource>();
            services.AddScoped<IReportDataSource, StockCountDocumentSource>();
            services.AddScoped<IReportDataSource, PurchaseReturnDocumentSource>();
            services.AddScoped<IReportDataSource, QuotationDocumentSource>();
            services.AddScoped<IReportDataSource, PurchaseOrderDocumentSource>();
            services.AddScoped<IReportDataSource, PurchaseOrderRegisterSource>();
            services.AddScoped<IReportDataSource, SalesOrderRegisterSource>();
            services.AddScoped<IReportDataSource, GoodsReceiptRegisterSource>();
            services.AddScoped<IReportDataSource, PurchaseInvoiceRegisterSource>();
            services.AddScoped<IReportDataSource, SalesInvoiceRegisterSource>();

            foreach (var register in TradeRegisterDatasets.All())
            {
                var definition = register;
                services.AddScoped<IReportDatasetDefinition>(_ => definition);
            }

            foreach (var document in TradeDocumentDatasets.All())
            {
                var definition = document;
                services.AddScoped<IReportDatasetDefinition>(_ => definition);
            }

            foreach (var document in StockDocumentDatasets.All())
            {
                var definition = document;
                services.AddScoped<IReportDatasetDefinition>(_ => definition);
            }

            services.AddSingleton<IReportDefinitionProvider, InventoryReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, StockOnHandDataSource>();
            services.AddScoped<IReportDataSource, StockMovementsDataSource>();

            services.AddSingleton<IReportDefinitionProvider, CrmReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, CrmLeadsDataSource>();
            services.AddScoped<IReportDataSource, CrmOpportunitiesDataSource>();

            // Administrative structure — dbo.Hierarchicals, the organisation tree behind
            // /Admin/AdministrativeStructure. One dataset, one source, registered exactly like the modules
            // above so it reaches Studio, widgets, exports and scheduling with no new execution path.
            //
            // Its tenancy is DERIVED rather than stored: that table has no CompanyID, so the source enters
            // the tree only at the type-1 node carrying the caller's own company and walks down from there.
            // See the file header for what that means and where it differs from the screen.
            services.AddSingleton<IReportDefinitionProvider, OrgStructureReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, OrgStructureDataSource>();

            // The hospital's printed papers: the bill, the prescription and the dental claim. Their key
            // (hospital.reports.view) is answered by the hospital module, found by scope, never by the role map.
            services.AddSingleton<IReportDefinitionProvider, HospitalReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, HospitalBillDocumentSource>();
            services.AddScoped<IReportDataSource, HospitalPrescriptionDocumentSource>();
            services.AddScoped<IReportDataSource, HospitalPrescriptionFormSource>();
            services.AddScoped<IReportDataSource, HospitalDentalClaimDocumentSource>();
            services.AddScoped<IReportDataSource, HospitalDischargeSummarySource>();   // H55
            services.AddScoped<IReportDataSource, HospitalSickLeaveSource>();          // H56
            services.AddScoped<IReportDataSource, HospitalGlassesRxSource>();          // H109
            services.AddScoped<IReportDataSource, HospitalEyeLetterSource>();          // H109
            services.AddScoped<IReportDataSource, HospitalAllergyPlanSource>();        // H109
            services.AddScoped<IReportDataSource, HospitalCanvasDrawingSource>();      // H111
            services.AddScoped<IReportDataSource, HospitalBirthNoticeSource>();        // H58
            services.AddScoped<IReportDataSource, HospitalDeathCertificateSource>();   // H59
            services.AddScoped<IReportDataSource, HospitalConsentSource>();            // H60
            services.AddScoped<IReportDataSource, HospitalVisitSlipSource>();          // H144: the visit slip and the queue ticket
            services.AddScoped<IReportDataSource, HospitalWristbandSource>();          // H144
            services.AddScoped<IReportDataSource, HospitalDepositReceiptSource>();     // H144
            services.AddScoped<IReportDataSource, HospitalRxLabelSource>();            // H147
            services.AddScoped<IReportDataSource, HospitalCreditNoteDocumentSource>(); // H149
            services.AddScoped<IReportDataSource, HospitalReferralLetterSource>(); // H204
            services.AddScoped<IReportDataSource, HospitalChartSummarySource>();   // 10a
            services.AddScoped<IReportDataSource, HospitalSpecimenLabelSource>(); // H206
            services.AddScoped<IReportDataSource, HospitalDiseaseReportSource>(); // H209
            services.AddScoped<IReportDataSource, HospitalWardDowntimeSource>(); // H211
            services.AddScoped<IReportDataSource, HospitalPathReportSource>(); // H216
            services.AddScoped<IReportDataSource, HospitalEndoReportSource>(); // H219
            services.AddScoped<IReportDataSource, HospitalCardioReportSource>(); // H219
            services.AddScoped<IReportDataSource, HospitalNerveReportSource>(); // SQL-117
            services.AddScoped<IReportDataSource, HospitalPathLabelSource>(); // H222
            services.AddScoped<IReportDataSource, HospitalMilkLabelSource>(); // sg115
            services.AddScoped<IReportDataSource, HospitalCompoundLabelSource>();      // H153
            services.AddScoped<IReportDataSource, HospitalPatientStatementSource>();   // H63
            services.AddScoped<IReportModuleAuthority, HospitalReportModuleAuthority>();
            // H49: the hospital's fifteen management reports (the prototype's #/reports), on the same authority
            services.AddSingleton<IReportDefinitionProvider, HospitalManagementReportProvider>();
            services.AddScoped<IReportDataSource, HospitalTopDiagnosesSource>();
            services.AddScoped<IReportDataSource, HospitalReadmissionsSource>();
            services.AddScoped<IReportDataSource, HospitalLabTurnaroundSource>();
            services.AddScoped<IReportDataSource, HospitalAntibiogramSource>();   // H231
            services.AddScoped<IReportDataSource, HospitalDowntimeCensusSource>();   // H256
            services.AddScoped<IReportDataSource, HospitalCriticalValuesSource>();
            services.AddScoped<IReportDataSource, HospitalHimssEvidenceSource>();   // HIMSS EMRAM evidence
            services.AddScoped<IReportDataSource, HospitalRestoreDrillsSource>();   // sg108: backup restore drills
            services.AddScoped<IReportDataSource, HospitalFreeRevisitsSource>();   // sg113: the free revisits register
            services.AddScoped<IReportDataSource, HospitalQualityIndicatorsSource>();   // sg34: quality and accreditation indicators
            services.AddScoped<IReportDataSource, HospitalBedOccupancySource>();
            services.AddScoped<IReportDataSource, HospitalErWaitingSource>();
            services.AddScoped<IReportDataSource, HospitalTheatreSource>();
            services.AddScoped<IReportDataSource, HospitalDoctorProductivitySource>();
            services.AddScoped<IReportDataSource, HospitalRevenueSource>();
            services.AddScoped<IReportDataSource, HospitalInsuranceAgeingSource>();
            services.AddScoped<IReportDataSource, HospitalCashierCollectionSource>();
            services.AddScoped<IReportDataSource, HospitalServiceProfitabilitySource>();
            services.AddScoped<IReportDataSource, HospitalRejectionReasonsSource>();
            services.AddScoped<IReportDataSource, HospitalPendingApprovalsSource>();
            services.AddScoped<IReportDataSource, HospitalPayerPerformanceSource>();

            // HR Product Batch 2 — roster. Two data sources, no new engine and no second store.
            services.AddScoped<IReportDataSource, RosterScheduleDataSource>();
            services.AddScoped<IReportDataSource, RosterPlannedVsActualDataSource>();
            // HR (2026-11-09): the working-hours schedule recorded on Ashal and displayed at the workplace.
            services.AddSingleton<IReportDefinitionProvider, WorkingHoursReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, WorkingHoursScheduleDataSource>();
            // HR10 (2026-11-09): people analytics — headcount, leavers, gratuity liability.
            services.AddSingleton<IReportDefinitionProvider, HrAnalyticsReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, HrHeadcountDataSource>();
            services.AddScoped<IReportDataSource, HrLeaversDataSource>();
            services.AddScoped<IReportDataSource, HrGratuityLiabilityDataSource>();
            // The payslip as a Report Studio document (2026-11-10): the employee prints their own, HR anyone's.
            services.AddSingleton<IReportDefinitionProvider, HrPayslipReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, HrPayslipDataSource>();
            // The HR letter and the employee documents register as Report Studio documents (2026-11-10).
            services.AddSingleton<IReportDefinitionProvider, HrDocumentReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, HrLetterDataSource>();
            services.AddScoped<IReportDataSource, HrEmployeeDocumentsDataSource>();
            // The HR change log (2026-11-10): job, identity/bank and salary changes, who and when.
            services.AddSingleton<IReportDefinitionProvider, HrChangeLogReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, HrChangeLogDataSource>();
            services.AddScoped<IReportDataSource, HrLeaveLiabilityDataSource>();
            services.AddScoped<IReportDataSource, HrExpiriesDataSource>();

            // HYPER (2026-11-09): the first hypermarket dataset. Handed over by TAB-6 because every
            // module reports through the Studio and CrossBuy/BL/Reporting is this tab's tree. One
            // source, CrossDbContext only - no module service, so the pack still builds on its own.
            services.AddSingleton<IReportDefinitionProvider, HyperReportDefinitionProvider>();
            services.AddScoped<IReportDataSource, HyperTopSellersDataSource>();
            services.AddScoped<IReportDataSource, HyperBasketAnalysisDataSource>();

            // HR-B3: the planned-vs-actual data source asks the canonical attendance authority what
            // an employee was expected to work, rather than carrying a second copy of the formula.
            // That makes the resolver a dependency of REPORTING, so reporting must be able to supply
            // it — Program.cs also registers it, and a module whose graph only stands up because the
            // host happened to register something first is a graph that breaks the moment anyone
            // builds it in isolation. TryAdd so the host's registration still wins if present.
            //
            // The DI validation test caught exactly this, which is why it exists.
            services.TryAddScoped<CrossBuy.BL.Hr.IAttendanceBaselineResolver,
                                  CrossBuy.BL.Hr.AttendanceBaselineResolver>();


            services.AddScoped<IReportDataSourceRegistry, ReportDataSourceRegistry>();

            // ---- dataset layer (ADR-037 §Dataset) --------------------------------------------------------
            //
            // SCOPED, not singleton, and the reason is ListForStudioAsync: it calls IReportPermissionEvaluator,
            // which is scoped because it reads the caller's BusinessContext. A singleton registry holding a
            // scoped evaluator is the captive dependency CLAUDE.md records as having once stopped this
            // application from booting — ValidateScopes would (correctly) refuse to build the graph.
            //
            // TEN datasets are registered as of R2: the platform's Business Event log (above) plus five
            // Accounting, two Inventory and two CRM. Each is a separate AddScoped<IReportDatasetDefinition>
            // registration — the registry validates every one in its constructor and refuses duplicate codes, so
            // a malformed or colliding dataset fails at graph construction rather than on a user's first click.
            foreach (var accounting in AccountingDatasets.All())
            {
                var definition = accounting;   // captured per iteration, NOT the loop variable's final value
                services.AddScoped<IReportDatasetDefinition>(_ => definition);
            }
            foreach (var inventory in InventoryDatasets.All())
            {
                var definition = inventory;
                services.AddScoped<IReportDatasetDefinition>(_ => definition);
            }
            foreach (var crm in CrmDatasets.All())
            {
                var definition = crm;
                services.AddScoped<IReportDatasetDefinition>(_ => definition);
            }

            // HR Product Batch 2 — the two roster datasets, registered exactly like the modules above
            // so they reach Studio, widgets and scheduling with no new execution path.
            foreach (var roster in HrRosterDatasets.All())
            {
                var definition = roster;
                services.AddScoped<IReportDatasetDefinition>(_ => definition);
            }
            foreach (var hours in HrWorkingHoursDatasets.All())
            {
                var definition = hours;
                services.AddScoped<IReportDatasetDefinition>(_ => definition);
            }
            foreach (var people in HrAnalyticsDatasets.All())
            {
                var definition = people;
                services.AddScoped<IReportDatasetDefinition>(_ => definition);
            }
            foreach (var hyper in HyperDatasets.All())
            {
                var definition = hyper;
                services.AddScoped<IReportDatasetDefinition>(_ => definition);
            }

            // The administrative structure, registered the same way. Same per-iteration capture: the loop
            // variable's final value in a closure is the bug this pattern exists to avoid.
            foreach (var org in OrgStructureDatasets.All())
            {
                var definition = org;
                services.AddScoped<IReportDatasetDefinition>(_ => definition);
            }
            foreach (var hospital in HospitalDocumentDatasets.All())
            {
                var definition = hospital;
                services.AddScoped<IReportDatasetDefinition>(_ => definition);
            }
            foreach (var hospital in HospitalManagementDatasets.Datasets())
            {
                var definition = hospital;
                services.AddScoped<IReportDatasetDefinition>(_ => definition);
            }

            // THE REGISTRY IS NOW TWO LAYERS, and the order is the security-bearing part.
            //
            // ReportDatasetRegistry stays the authority on code-authored datasets: it validates them at
            // construction and refuses duplicates, exactly as before. DerivedAwareDatasetRegistry wraps
            // it and adds this company's own narrowings to ListForStudioAsync — and can only ever ADD,
            // because it builds each derivation from a parent the inner registry has already returned
            // as permitted.
            //
            // The concrete type is registered separately so the decorator can take it without a circular
            // resolve, and so the store below can ask the code-authored layer for RegisteredCodes — the
            // list a derived code may not collide with. Asking the DECORATOR for that would let one
            // derivation's code block another's, which is the store's job and not the registry's.
            services.AddScoped<ReportDatasetRegistry>();
            services.AddScoped<IReportDerivedDatasetStore>(sp => new ReportDerivedDatasetStore(
                sp.GetRequiredService<CrossBuy.Models.Context.CrossDbContext>(),
                sp.GetRequiredService<ReportDatasetRegistry>(),
                sp.GetRequiredService<IReportClock>()));
            services.AddScoped<IReportDatasetRegistry>(sp => new DerivedAwareDatasetRegistry(
                sp.GetRequiredService<ReportDatasetRegistry>(),
                sp.GetRequiredService<IReportDerivedDatasetStore>()));

            // ---- WAVE 1: Report Studio -------------------------------------------------------------------
            //
            // SCOPED, because it resolves the caller's BusinessContext and their permissions on every call —
            // which is the whole point: a Studio draft is untrusted input and is re-validated per request,
            // never cached across them.
            //
            // It adds no engine, no second saved-report store and no execution path: it composes the dataset
            // registry, the permission evaluator, the template service and IReportService, all of which were
            // already here. See the file header for the one thing it does add — the draft gate.
            services.AddScoped<IReportStudioService, ReportStudioService>();

            // V2 — the visual designer's two supporting services.
            //
            // The validator is a SINGLETON: it is a pure function of (layout, dataset, permitted sets) and
            // holds nothing per-request. The permitted sets are resolved per request and handed IN, which is
            // what keeps a stateless validator from becoming a stale-permission cache.
            services.AddSingleton<IReportVisualLayoutValidator, ReportVisualLayoutValidator>();

            // THE HOST ANCHORS THE ASSET ROOT. A relative default is resolved against the content root, which
            // is the only place that knows where the application actually lives; an absolute one set by the
            // host is honoured untouched.
            services.AddSingleton(sp =>
            {
                var assets = options.Assets;
                if (!Path.IsPathRooted(assets.RootPath))
                {
                    var root = sp.GetService<IHostEnvironment>()?.ContentRootPath ?? AppContext.BaseDirectory;
                    assets.RootPath = Path.Combine(root, assets.RootPath);
                }
                return assets;
            });
            services.AddScoped<IReportAssetService, ReportAssetService>();

            // The tenant's own marks for an Image element that carries a ROLE and no upload — the
            // "company logo" tool in the designer has always produced one of those.
            services.AddScoped<IReportOrgImageProvider, ReportOrgImageProvider>();

            // ---- R3: the user-facing surface --------------------------------------------------------------
            //
            // The presenter behind the Reports Center and the Report Viewer. SCOPED: it holds the report
            // services, which hold CrossDbContext.
            services.AddScoped<IReportsCenterPresenter, ReportsCenterPresenter>();

            // ---- R3 Phase 5: the Workspace extension point ------------------------------------------------
            //
            // Reporting CONTRIBUTES to the Workspace; the Workspace does not reach into Reporting. This is the
            // only place the two products meet, and it is one registration of one adapter against an interface
            // the Workspace publishes for exactly this purpose (IWorkspaceReportSource).
            //
            // Registered HERE rather than in the Workspace's own AddCrossBusinessWorkspace() so that a
            // deployment which has not activated Reporting simply has no contributor — the Workspace panel
            // reports "unavailable" honestly instead of failing to resolve a service.
            services.AddScoped<CrossBuy.BL.Workspace.IWorkspaceReportSource, ReportingWorkspaceSource>();

            // SCR-49's KPI contributor is NOT registered here, and the reason is a contract this file
            // keeps: AddCrossBusinessReporting must be SELF-SUFFICIENT — every service it registers
            // has to resolve from this graph alone, which ReportingDiWiringTests pins with
            // ValidateOnBuild. ReportingWorkspaceKpiSource needs IKpiRegistry and IKpiEvaluator, and
            // those belong to the optional AddKpiReporting() pack, so registering it here would make
            // a standalone reporting graph fail to build. It lives in KpiRegistration.cs instead,
            // beside the services it depends on. Same reason AddProjectsReporting is host-owned.

            return services;
        }

        // ==========================================================================================
        // THE PROJECTS SUBJECT PACK (RECONCILIATION-02) - DELIBERATELY NOT PART OF
        // AddCrossBusinessReporting().
        //
        // AddCrossBusinessReporting() IS SELF-SUFFICIENT, and ReportingDiWiringTests pins that: it
        // builds the whole reporting graph over logging, a DbContext, a scope holder, a context
        // accessor and a web host environment. These two sources need IProjectsAccessService, which
        // Reporting does not own and cannot supply - ProjectsAccessService needs the concrete
        // AccountingAccessService, an IHttpContextAccessor and the bootstrap policy reader, so
        // TryAdd-ing it here would pull a second business module into the reporting graph.
        //
        // Registering it from the HOST instead keeps that contract intact and puts the coupling where
        // it is true: Program.cs owns both Reporting and Projects. It is the same placement the
        // authority wave used for ProjectsReportModuleAuthority, for the same reason.
        //
        // THE SOURCES AND THE DEFINITIONS MOVE TOGETHER, on purpose. A definition registered without
        // its source publishes a Studio subject that cannot resolve - a broken entry, which is worse
        // than an absent one. A deployment without the Projects module simply has no Projects
        // subjects, and the catalogue is honest about it.
        //
        // THE KEY AUTHORIZES THE SUBJECT, NOT THE ROWS. Both sources resolve their breadth per run
        // from ProjectsAccessService.ResolveProjectScopeAsync, and milestones reach rows only through
        // the visible-project set - never by querying ProjectMilestones directly.
        //
        // NO PERMISSION ADAPTER IS REGISTERED, and that absence is the design: projects.reports.view is
        // answered by ProjectsReportModuleAuthority through IReportModuleAuthority +
        // ReportModulePermissionAdapter. The programme line's ProjectsReportPermissionAdapter extended
        // the obsolete ModuleActionReportPermissionAdapter and was NOT ported.
        //
        // WORK-REPORTING-FOUNDATION-01 converges work.tasks and work.approvals only.
        // Their registration lives with the host, behind Reporting:Work:Enabled, because
        // HoldApprovedAtUtc must exist in the deployed schema before runtime activation.
        // Calendar, hours and escalations remain outside this pack. No Work report-definition
        // provider is introduced, so these subjects are not yet offered in the Studio picker.
        // ==========================================================================================
        public static IServiceCollection AddProjectsReporting(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            services.AddScoped<IReportDataSource, ProjectsDataSource>();
            services.AddScoped<IReportDataSource, ProjectMilestonesDataSource>();

            foreach (var project in ProjectsDatasets.All())
            {
                var definition = project;   // captured per iteration, NOT the loop variable's final value
                services.AddScoped<IReportDatasetDefinition>(_ => definition);
            }

            return services;
        }

    }

    // Everything a host may configure, in one object so the extension method never grows parameters.
    public sealed class ReportingPlatformOptions
    {
        public ReportEngineOptions Engine { get; } = new();
        public ReportArchiveOptions Archive { get; } = new();
        public ReportPermissionOptions Permissions { get; } = new();
        public ReportAssetOptions Assets { get; } = new();

        // The schedule worker. Disabled by default - see ReportScheduleHostedService for the recorded
        // reason, which is that unattended generation and delivery waits on a review this slice cannot
        // perform for itself.
        public ReportScheduleWorkerOptions ScheduleWorker { get; } = new();

        // Convenience for the common case: point the archive at the web root's uploads folder, matching where the
        // product's other uploads live.
        public ReportingPlatformOptions UseArchiveRoot(string rootPath)
        {
            if (!string.IsNullOrWhiteSpace(rootPath)) Archive.RootPath = rootPath;
            return this;
        }

        // Where designer images live. Beside the archive by default; a host that separates uploads can point
        // it elsewhere without the platform learning about the path.
        public ReportingPlatformOptions UseAssetRoot(string rootPath)
        {
            if (!string.IsNullOrWhiteSpace(rootPath)) Assets.RootPath = rootPath;
            return this;
        }

        // Maps a report permission key to the roles that hold it. Until IReportPermissionEvaluator is bound to the
        // platform's real permission provider, this is how module reports become reachable — and an UNMAPPED key
        // stays denied, which is the intended fail-closed default.
        public ReportingPlatformOptions MapPermission(string permissionKey, params string[] roles)
        {
            Permissions.RoleMap[permissionKey] = roles;
            return this;
        }

        // Turns the schedule worker on, and is the ONLY thing that does. Named for what it enables
        // rather than for the object it sets, so a reader of Program.cs sees the decision.
        public ReportingPlatformOptions RunScheduledReports(TimeSpan? sweepInterval = null)
        {
            ScheduleWorker.Enabled = true;
            if (sweepInterval is { TotalSeconds: > 0 }) ScheduleWorker.SweepInterval = sweepInterval.Value;
            return this;
        }

        public ReportingPlatformOptions AdministratorRoles(params string[] roles)
        {
            Permissions.AdministratorRoles = roles;
            return this;
        }
    }
}