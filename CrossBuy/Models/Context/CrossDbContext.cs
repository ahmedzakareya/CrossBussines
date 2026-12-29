using CrossBuy.Models.Context.Admin;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using System.Reflection.Emit;
using static Microsoft.EntityFrameworkCore.DbLoggerCategory.Database;

namespace CrossBuy.Models.Context
{
    public class CrossDbContext:IdentityDbContext<Users>
    {
        // Stage 1 Batch B / B2 — the holder the pilot global query filters read. See CompanyQueryFilters.
        //
        // It is a PUBLIC PROPERTY, not just a field, and the filters read it THROUGH this context instance
        // (`CompanyQueryFilters.Apply(builder, this)`). That is not a style choice — it is the difference between
        // a working filter and a cross-tenant leak:
        //
        // EF Core caches the model per context type, so OnModelCreating runs ONCE per process. A filter that
        // closed over a holder object passed in as a plain argument would capture the FIRST context's holder and
        // keep using it for every later request — every request in the process would then be filtered to the
        // first request's company. EF re-evaluates filter expressions rooted at the executing DbContext instance,
        // so routing them through this property is what makes the value per-request.
        //
        // Proven by Stage1QueryFilterTests.Two_contexts_sharing_the_cached_model_are_filtered_by_their_own_scope,
        // which FAILED against the captured-argument version.
        public CrossBuy.BL.Platform.ICompanyScopeHolder CompanyScope { get; }

        // The constructor DI uses. AddDbContext resolves the constructor with the most resolvable parameters, and
        // ICompanyScopeHolder is registered Scoped alongside this context, so every production instance gets one.
        public CrossDbContext(
            DbContextOptions<CrossDbContext> options,
            CrossBuy.BL.Platform.ICompanyScopeHolder companyScope) : base(options)
        {
            CompanyScope = companyScope ?? throw new ArgumentNullException(nameof(companyScope));
        }

        // The pre-B2 constructor, kept so no caller breaks — and it FAILS CLOSED rather than unfiltered.
        //
        // It supplies a fresh, permanently UNRESOLVED holder, so the twelve pilot entities read NOTHING through a
        // context built this way. The alternative (install no filters) would make `new CrossDbContext(options)` a
        // quiet way to read every company's data, which is exactly the hole B2 exists to close. Production has no
        // such call site today — verified — so this path costs nothing and guards the next one.
        public CrossDbContext(DbContextOptions<CrossDbContext> options) : base (options)
        {
            CompanyScope = new CrossBuy.BL.Platform.CompanyScopeHolder();
        }

		// HM-2 (Batch 4.5 / HM-D27): EF Core's DEFAULT decimal mapping is (18,2). With no precision declared on the
		// money properties, EF sent Scale=2 parameters and SILENTLY ROUNDED every money value to 2dp ON SAVE — dropping
		// KWD fils (3rd decimal) even though the DB columns are decimal(19,4). Default all decimals to (19,4) to match
		// the money/cost columns; the finer-scale rate/factor columns are raised in OnModelCreating below.
		// Widening scale 2→4 never changes an EGP (2dp) value, so EGP behavior is unaffected.
		protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
		{
			base.ConfigureConventions(configurationBuilder);
			configurationBuilder.Properties<decimal>().HavePrecision(19, 4);
		}

		protected override void OnModelCreating(ModelBuilder builder)
		{
			base.OnModelCreating(builder);

			builder.Entity<Employee>()
				.HasOne(e => e.User)
				.WithOne()
				.HasForeignKey<Employee>(e => e.UserId)
				.OnDelete(DeleteBehavior.Cascade);

			builder.Entity<Employee>()
				.HasOne(e => e.Country)
				.WithMany(c => c.Employees)
				.HasForeignKey(e => e.CountryID)
				.OnDelete(DeleteBehavior.Restrict); 

			builder.Entity<Employee>()
				.HasOne(e => e.Company)
				.WithMany(c => c.Employees)
				.HasForeignKey(e => e.EmpCompanyID)
				.OnDelete(DeleteBehavior.Restrict); 

			builder.Entity<Employee>()
				.HasOne(e => e.Branch)
				.WithMany()
				.HasForeignKey(e => e.BranchID)
				.OnDelete(DeleteBehavior.Restrict);


			builder.Entity<Companies>()
			.HasOne(c => c.CompanyType)
			.WithMany(ct => ct.Companies)
			.HasForeignKey(c => c.CompanyTypeId)
			.OnDelete(DeleteBehavior.Restrict);


			builder.Entity<Companies>()
		.HasOne(c => c.Parent)
		.WithMany(c => c.ChildCompanies)
		.HasForeignKey(c => c.ParentCompany)
		.OnDelete(DeleteBehavior.Restrict);

			// Configure Hierarchical
			builder.Entity<Hierarchical>(entity =>
			{
				entity.HasKey(h => h.H_ID);

				// Self-referencing relationship for parent/child hierarchy
				entity.HasOne(h => h.Parent)
					  .WithMany(p => p.Children)
					  .HasForeignKey(h => h.H_Parent)
					  .OnDelete(DeleteBehavior.Restrict); // Avoid circular delete issues

				// Relationship with HierarchicalType
				entity.HasOne(h => h.Type)
					  .WithMany(t => t.Hierarchicals)
					  .HasForeignKey(h => h.H_Type)
					  .OnDelete(DeleteBehavior.Cascade);
			});

			// Configure HierarchicalType
			builder.Entity<HierarchicalType>(entity =>
			{
				entity.HasKey(ht => ht.ID);
			});

			builder.Entity<CompanyType>().HasData(
		new CompanyType { Id = 1, NameAr = "شركة مساهمة", NameEn = "Public Company" },
		new CompanyType { Id = 2, NameAr = "شركة ذات مسؤولية محدودة", NameEn = "Limited Liability Company" },
		new CompanyType { Id = 3, NameAr = "مؤسسة فردية", NameEn = "Sole Proprietorship" });

			// LeaveRequest — Restrict to avoid multiple cascade paths
			builder.Entity<LeaveRequest>(entity =>
			{
				entity.HasKey(r => r.ID);

				entity.HasOne(r => r.Employee)
					  .WithMany()
					  .HasForeignKey(r => r.EmployeeID)
					  .OnDelete(DeleteBehavior.Restrict);

				entity.HasOne(r => r.LeaveType)
					  .WithMany()
					  .HasForeignKey(r => r.LeaveTypeID)
					  .OnDelete(DeleteBehavior.Restrict);
			});

			// GAPS §22 PHASE 1: one store-settings row per company, keyed by the company itself
			builder.Entity<Inventory.StoreSetting>(e => e.HasKey(x => x.CompanyID));

			// Notification — Restrict on recipient
			builder.Entity<Notification>(entity =>
			{
				entity.HasKey(n => n.ID);
				entity.HasOne(n => n.Recipient)
					  .WithMany()
					  .HasForeignKey(n => n.RecipientEmployeeID)
					  .OnDelete(DeleteBehavior.Restrict);
			});

			// HM-2 (Batch 5 item 1 / HM-D27): the (19,4) default above matches the 305 money/cost columns. EVERY decimal column
			// whose real DB type differs from (19,4) is pinned HERE to its EXACT (precision,scale) — so the EF model equals the DB
			// on all 352 decimal properties (ZERO divergence), which the permanent precision check in inv-test-integrity asserts.
			// Keyed by table.column (authoritative), sourced from sys.columns. No name heuristics (a bare "Rate" is FX vs tax-% by table).
			// NOTE: this is model-only — the DB is already these types (manual SQL); no migration exists or should be generated.
			var pin = new Dictionary<string, (int p, int s)>(StringComparer.OrdinalIgnoreCase)
			{
				// FX / settlement rates — decimal(19,8)
				["DeliveryNotes.ExchangeRate"] = (19, 8), ["ExchangeRates.Rate"] = (19, 8), ["GoodsReceipts.ExchangeRate"] = (19, 8),
				["JournalEntryLines.ExchangeRate"] = (19, 8), ["ManufWorkOrderLabor.ExchangeRate"] = (19, 8),
				["PaymentAllocations.InvoiceRate"] = (19, 8), ["PaymentAllocations.PaymentRate"] = (19, 8), ["Payments.ExchangeRate"] = (19, 8),
				["PurchaseInvoices.ExchangeRate"] = (19, 8), ["PurchaseOrders.ExchangeRate"] = (19, 8), ["PurchaseReturns.ExchangeRate"] = (19, 8),
				["Quotations.ExchangeRate"] = (19, 8), ["ReceiptAllocations.InvoiceRate"] = (19, 8), ["ReceiptAllocations.ReceiptRate"] = (19, 8),
				["Receipts.ExchangeRate"] = (19, 8), ["SalesInvoices.ExchangeRate"] = (19, 8), ["SalesOrders.ExchangeRate"] = (19, 8),
				["SalesReturns.ExchangeRate"] = (19, 8),
				// UoM conversion factor — decimal(19,6)
				["UoMConversions.Factor"] = (19, 6),
				// percentages / tax rates / confidence — scale 4, narrower precision than money
				["AiInteractions.Confidence"] = (5, 4),
				["PurchaseInvoiceLines.TaxRate"] = (7, 4), ["SalesInvoiceLines.TaxRate"] = (7, 4), ["TaxCodes.Rate"] = (7, 4),
				["BranchPosSettings.ServiceChargePct"] = (9, 4), ["PosOrderLines.TaxRate"] = (9, 4),
				["ProgressBillings.RetentionPercent"] = (9, 4), ["ProgressBillings.TaxRate"] = (9, 4),
				["ProjectProgresses.OverallPercent"] = (9, 4), ["ProjectProgressLines.ManualPercent"] = (9, 4),
				["Projects.AdvancePercent"] = (9, 4), ["Projects.RetentionPercent"] = (9, 4),
				["PurchaseOrderLines.TaxRate"] = (9, 4), ["SalesOrderLines.TaxRate"] = (9, 4), ["StoreOrderLines.TaxRate"] = (9, 4),
				["SubcontractBillings.RetentionPercent"] = (9, 4), ["SubcontractBillings.TaxRate"] = (9, 4),
				["Subcontracts.RetentionPercent"] = (9, 4),
				// kitchen-dispatched quantity — decimal(18,3)
				["PosOrderLines.SentQty"] = (18, 3),
				// gift-card money columns — decimal(18,3), the product money convention
				["GiftCards.InitialAmount"] = (18, 3), ["GiftCardMovements.Amount"] = (18, 3),
				// hours / layout coordinates / rating / legacy 2dp price — scale 2 (their columns are 2dp by design)
				["Items.StoreRating"] = (3, 2), ["AttendancePolicies.WorkHoursPerDay"] = (4, 2), ["AttendanceRecords.WorkedHours"] = (9, 2),
				["RestaurantTables.H"] = (9, 2), ["RestaurantTables.W"] = (9, 2), ["RestaurantTables.X"] = (9, 2), ["RestaurantTables.Y"] = (9, 2),
				["TaskItems.ActualHours"] = (9, 2), ["TaskItems.EstimatedHours"] = (9, 2), ["TimesheetEntries.Hours"] = (9, 2),
				// HM-D28 (deferred): StoreOldPrice is a MONEY column at 2dp — in a 3-decimal currency it would lose the fil.
				// Pinned to its real 2dp here so model==DB; widening it needs a manual idempotent SQL script (deploy/sql) IF the storefront ever prices in KWD.
				["Items.StoreOldPrice"] = (10, 2),
				// ---- HM-D27 sweep, 2026-11-25: forty-one properties whose declared precision did not match
				// their column. Where the SCALE differed the stored value was silently rounded on the way in,
				// so what was read back was not what was written - twenty-five payroll/promotion money columns
				// among them. Each pair below was READ from the database, never assumed.
				// money and quantities stored at 3 decimals - payroll, loans, desk cash, coverage shares, promotions and rep targets
				["EmployeeLoanDeductions.Amount"] = (18, 3), ["EmployeeLoans.Installment"] = (18, 3),
				["EmployeeLoans.Principal"] = (18, 3), ["EmployeeRequests.AdvanceAmount"] = (18, 3),
				["EmployeeRequests.AdvanceInstallment"] = (18, 3), ["EmployeeSalaries.BasicSalary"] = (18, 3),
				["EmployeeSalaries.HousingAllowance"] = (18, 3), ["EmployeeSalaries.OtherAllowances"] = (18, 3),
				["EmployeeSalaries.TransportAllowance"] = (18, 3), ["HospitalDeskCheckouts.OwedAtClose"] = (18, 3),
				["HospitalDeskHandovers.CashCounted"] = (18, 3), ["HospitalDeskHandovers.CashExpected"] = (18, 3),
				["HospitalDeskHandovers.CashVariance"] = (18, 3), ["HospitalVisitCoverages.EstimatedShare"] = (18, 3),
				["HospitalVisitCoverages.EstimatedTotal"] = (18, 3), ["Payslips.LoanDeduction"] = (18, 3),
				["Payslips.SickLeaveDeduction"] = (18, 3), ["PosOrderLinePromotions.Amount"] = (18, 3),
				["PosPromotions.DiscountAmount"] = (18, 3), ["PosPromotions.MinBasket"] = (18, 3),
				["PosPromotions.RewardQty"] = (18, 3), ["PosPromotions.TriggerQty"] = (18, 3),
				["SalesRepRoutes.DailyTarget"] = (18, 3), ["SalesRepVisits.Collected"] = (18, 3),
				["SalesRepVisits.OrderTotal"] = (18, 3), ["SalesRepTargets.SalesTarget"] = (18, 3), ["SalesRepTargets.CollectionTarget"] = (18, 3),
				// hospital amounts at 4 decimals but precision 18, not the 19 default
				["HospitalCharityGrants.Amount"] = (18, 4), ["HospitalDentalCorrections.Fee"] = (18, 4),
				["HospitalDentalCorrections.Reversed"] = (18, 4), ["HospitalWorkOrders.Cost"] = (18, 4),
				// percentages - narrower precision than money, same scale
				["HospitalPayers.DiscountPct"] = (9, 4), ["PosPromotions.DiscountPct"] = (9, 4),
				["PosPromotions.MaxDiscountPct"] = (9, 4),
				// loyalty points per currency unit - a RATE, so six decimals
				["BranchPosSettings.LoyaltyPointsPerCurrencyUnit"] = (18, 6),
				["Companies.LoyaltyPointsPerCurrencyUnit"] = (18, 6),
				// sterilisation pressure in kPa - one decimal, as the instrument reads
				["HospitalSterilCycles.PressureKpa"] = (6, 1), ["HospitalSterilisationCycles.PressureKpa"] = (6, 1),
				// sterilisation temperature - one decimal
				["HospitalSterilCycles.TemperatureC"] = (5, 1), ["HospitalSterilisationCycles.TemperatureC"] = (5, 1),
				// a quality target
				["HospitalQualityTargets.Target"] = (10, 2),
				// a survey average, 0.00-5.00
				["HospitalSurveyResponses.Average"] = (4, 2),
				// estimated hours on a task template - hours are 2dp here like every other hours column
				["TaskTemplateItems.EstimatedHours"] = (9, 2),
			};
			// THIS SWEEP MUST RUN LAST, and it used to run here - in the middle of OnModelCreating.
			// Everything configured BELOW this point (the hospital, CRM and construction modules, which is
			// most of the model) was not in builder.Model yet, so its decimal properties were never pinned
			// and kept the (19,4) default whatever their column said. That is why seventeen hospital money
			// columns still diverged after their pins were added: the pins were correct, the timing was not.
			void ApplyDecimalPins()
			{
				foreach (var et in builder.Model.GetEntityTypes())
				{
					var table = et.GetTableName();
					if (table == null) continue;
					var soi = Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table(table, et.GetSchema());
					foreach (var p in et.GetProperties())
					{
						if (p.ClrType != typeof(decimal) && p.ClrType != typeof(decimal?)) continue;
						var col = p.GetColumnName(soi) ?? p.Name;
						if (pin.TryGetValue(table + "." + col, out var pr)) { p.SetPrecision(pr.p); p.SetScale(pr.s); }
					}
				}
			}

			// ---- Accounting period control: close/reopen evidence and its history ----
			// Migrations are disabled here, so deploy/sql/accounting_period_control.sql is what actually
			// creates these. This mapping exists so the MODEL states the same widths the script declares -
			// without it the strings are unbounded on SQLite, where the tests run, and a close that produced
			// an over-long reason would pass every test and fail on SQL Server at month end.
			builder.Entity<Accounting.AccountingPeriodAudit>(e =>
			{
				e.ToTable("AccountingPeriodAudits");
				e.Property(x => x.FromStatus).HasMaxLength(20).IsRequired();
				e.Property(x => x.ToStatus).HasMaxLength(20).IsRequired();
				e.Property(x => x.Reason).HasMaxLength(500);
				e.HasIndex(x => new { x.CompanyID, x.FiscalPeriodId, x.OccurredAt })
					.HasDatabaseName("IX_AccountingPeriodAudits_ByPeriod");
			});

			builder.Entity<Accounting.FiscalPeriod>(e =>
				e.Property(x => x.ReopenReason).HasMaxLength(500));
			builder.Entity<Accounting.YearEndClosing>(e =>
				e.Property(x => x.ReopenReason).HasMaxLength(500));   // accounting_phase0_controls.sql

			// ---- Platform Kernel slice 1: BusinessEvents + BusinessEventDispatch ----
			// The real structure ships as an idempotent script (deploy/sql/platform_business_events.sql)
			// because migrations are disabled in this project. This mapping exists so EF generates the same
			// column names, keys and indexes the script creates — and so a test host can materialise the
			// two tables from the model alone.
			builder.Entity<Platform.BusinessEvent>(e =>
			{
				e.ToTable("BusinessEvents");
				e.HasKey(x => x.EventId);
				e.Property(x => x.EventId).ValueGeneratedOnAdd();
				e.Property(x => x.EntityType).HasMaxLength(60).IsRequired();
				e.Property(x => x.EventType).HasMaxLength(80).IsRequired();
				e.Property(x => x.Visibility).HasMaxLength(40).IsRequired();
				e.Property(x => x.DedupKey).HasMaxLength(120);
				e.HasIndex(x => new { x.CompanyID, x.EntityType, x.EntityId, x.CreatedAt }).HasDatabaseName("IX_BusinessEvents_Entity");
				e.HasIndex(x => x.EventUid).IsUnique().HasDatabaseName("UX_BusinessEvents_EventUid");
				// Filtered unique index — idempotent recording per company (DedupKey).
				e.HasIndex(x => new { x.CompanyID, x.DedupKey }).IsUnique()
					.HasFilter("[DedupKey] IS NOT NULL").HasDatabaseName("UX_BusinessEvents_DedupKey");
				e.HasIndex(x => x.CreatedAt).HasDatabaseName("IX_BusinessEvents_CreatedAt");
			});

			// ---- AI Foundation Increment 1: AiProjections ----
			// The ONLY table the future AI/RAG layer reads. Structure ships in
			// deploy/sql/platform_ai_projections.sql; this mapping exists so EF generates the same names and
			// so a test host can materialise it from the model alone (the pattern used by Communication above).
			// ---- Task Wave 2: platform tags ----------------------------------------------------------
			// Structure ships in CrossBuy/deploy/sql/platform_tags.sql; this mapping exists so EF generates
			// the same names and so a test host can materialise the tables from the model alone - the
			// pattern AiProjections and the Communication tables already use.
			builder.Entity<Platform.Tag>(e =>
			{
				e.ToTable("Tags");
				e.HasKey(x => x.ID);
				e.Property(x => x.ID).ValueGeneratedOnAdd();
				e.Property(x => x.Name).HasMaxLength(60).IsRequired();
				e.Property(x => x.NormalizedName).HasMaxLength(60).IsRequired();
				// UNIQUENESS IS PER COMPANY AND ON THE NORMALIZED NAME, which is the whole point: "Urgent"
				// and " urgent " collide inside one company, while company 41 and company 77 may each have
				// their own. Enforced by the DATABASE and not only by the service, because two concurrent
				// creates would both pass an application-only check.
				e.HasIndex(x => new { x.CompanyID, x.NormalizedName })
					.IsUnique().HasDatabaseName("UX_Tags_Company_NormalizedName");
				// The picker's read path: one company's live tags.
				e.HasIndex(x => new { x.CompanyID, x.IsActive })
					.HasDatabaseName("IX_Tags_Company_Active");
			});

			builder.Entity<Platform.TagAssignment>(e =>
			{
				e.ToTable("TagAssignments");
				e.HasKey(x => x.ID);
				e.Property(x => x.ID).ValueGeneratedOnAdd();
				e.Property(x => x.EntityType).HasMaxLength(60).IsRequired();
				// ONE tag per entity, enforced by the DATABASE. The service checks first so the caller gets a
				// clean answer, but a double-submit races that check and this is what makes the second row
				// impossible rather than merely unlikely.
				e.HasIndex(x => new { x.CompanyID, x.TagId, x.EntityType, x.EntityId })
					.IsUnique().HasDatabaseName("UX_TagAssignments_Unique");
				// "which tags does this task have?" - the per-entity read, once per screen.
				e.HasIndex(x => new { x.CompanyID, x.EntityType, x.EntityId })
					.HasDatabaseName("IX_TagAssignments_Entity");
				// "which tasks carry this tag?" - the FILTER read. Without it a tag filter over a large task
				// list is a scan, which is the performance debt this wave was told not to add.
				e.HasIndex(x => new { x.CompanyID, x.TagId, x.EntityType })
					.HasDatabaseName("IX_TagAssignments_Tag_Entity");
				// RESTRICT, not cascade: a used tag is archived rather than deleted, so a delete that would
				// orphan assignments must fail loudly instead of quietly erasing history.
				e.HasOne<Platform.Tag>().WithMany().HasForeignKey(x => x.TagId).OnDelete(DeleteBehavior.Restrict);
			});

			builder.Entity<Platform.AiProjection>(e =>
			{
				e.ToTable("AiProjections");
				e.HasKey(x => x.Id);
				e.Property(x => x.Id).ValueGeneratedOnAdd();
				e.Property(x => x.Consumer).HasMaxLength(60).IsRequired();
				e.Property(x => x.EntityType).HasMaxLength(60).IsRequired();
				e.Property(x => x.EventType).HasMaxLength(80).IsRequired();
				e.Property(x => x.ProjectionType).HasMaxLength(60).IsRequired();
				e.Property(x => x.PayloadJson).IsRequired();
				// Increment 2 — read-side classification + revocation tombstone.
				// Structure ships in deploy/sql/platform_ai_projections_slice_002.sql.
				e.Property(x => x.Visibility).HasMaxLength(40).IsRequired().HasDefaultValue("Internal");
				e.Property(x => x.RevokedBy).HasMaxLength(100);
				e.Property(x => x.RevocationReason).HasMaxLength(200);
				e.Ignore(x => x.IsRevoked);
				// Increment 3 — retention. Nullable on purpose: NULL = unknown = not eligible, never
				// "keeps forever". Structure ships in deploy/sql/platform_ai_projections_slice_003.sql.
				e.Property(x => x.RetentionClass).HasMaxLength(40);
				// The retrieval read path: live rows for one company and shape, newest first.
				e.HasIndex(x => new { x.CompanyID, x.ProjectionType, x.OccurredAt })
					.HasFilter("[RevokedAt] IS NULL").HasDatabaseName("IX_AiProjections_Retrieval");
				// IDEMPOTENCY, enforced by the database and not by the application: a retried or
				// concurrently-delivered dispatch must not produce a second row of the same shape.
				e.HasIndex(x => new { x.BusinessEventId, x.ProjectionType }).IsUnique()
					.HasDatabaseName("UX_AiProjections_Event_Shape");
				// The read path the AI layer will use, and the one a revocation sweep needs.
				e.HasIndex(x => new { x.CompanyID, x.EntityType, x.EntityId, x.OccurredAt })
					.HasDatabaseName("IX_AiProjections_Company_Entity");
			});

			// ---- AI Foundation Increment 4.6: AiEgressAudits ----
			// The DURABLE record of every external AI egress attempt, allowed or refused. Structure ships in
			// deploy/sql/platform_ai_egress_audit.sql; this mapping exists so EF generates the same names and
			// so a test host can materialise it from the model alone — the same pattern as AiProjections above.
			//
			// NO PAYLOAD COLUMN EXISTS, here or in the table. The classification matrix controls what leaves
			// the estate; storing the prompt would recreate that retention inside CrossBuy.
			builder.Entity<Platform.AiEgressAudit>(e =>
			{
				e.ToTable("AiEgressAudits");
				e.HasKey(x => x.Id);
				e.Property(x => x.Id).ValueGeneratedOnAdd();
				e.Property(x => x.ProviderId).HasMaxLength(64).IsRequired();
				e.Property(x => x.Feature).HasMaxLength(64).IsRequired();
				e.Property(x => x.Model).HasMaxLength(128);
				e.Property(x => x.Classification).HasMaxLength(64).IsRequired();
				e.Property(x => x.DestinationClass).HasMaxLength(64).IsRequired();
				e.Property(x => x.GovernanceDecision).HasMaxLength(256).IsRequired();
				e.Property(x => x.ApprovalReference).HasMaxLength(256);
				e.Property(x => x.CorrelationId).HasMaxLength(128).IsRequired();
				e.Property(x => x.Outcome).HasMaxLength(32).IsRequired();
				e.Property(x => x.FailureCategory).HasMaxLength(128);
				e.Property(x => x.CostCurrency).HasMaxLength(8);
				e.Property(x => x.EstimatedCost).HasPrecision(18, 6);
				// Computed in the database and never written from code — a total that can disagree with its
				// own parts is a reporting bug waiting to happen.
				e.Property(x => x.TotalTokens)
					.HasComputedColumnSql("[InputTokens] + [OutputTokens]", stored: true)
					.ValueGeneratedOnAddOrUpdate();
				// "What did this tenant send, and when" — every operator screen.
				e.HasIndex(x => new { x.CompanyID, x.OccurredAtUtc }).HasDatabaseName("IX_AiEgressAudits_Company_Time");
				// "What has this provider cost this period" — billing reconciliation.
				e.HasIndex(x => new { x.ProviderId, x.OccurredAtUtc }).HasDatabaseName("IX_AiEgressAudits_Provider_Time");
				// "Show me every refusal." Filtered, so a healthy database keeps the security question cheap.
				e.HasIndex(x => x.OccurredAtUtc).HasFilter("[Success] = 0").HasDatabaseName("IX_AiEgressAudits_Failed");
			});
			// AI-2: AiActRuns, the durable record of every assistant act (deploy/sql/platform_ai_act_runs.sql), with its company filter.
			Platform.AiActRunModel.Configure(builder, this);
			// AI-3 + AI-4: AiActPolicies and their change record (deploy/sql/platform_ai_act_policies.sql), with company filters.
			Platform.AiActPolicyModel.Configure(builder, this);

			// ---- Communication Platform (ADR-030 §5) — the platform's ENTIRE EF mapping, in ONE line ----
			// Fourteen tables, their keys, lengths and indexes all live in
			// Models/Context/Communication/CommunicationModel.cs, which that work stream owns outright. This file
			// is shared with two other active work streams, so the footprint here is deliberately one call and no
			// DbSet properties — services reach the entities through db.Set<T>() (see BL/Communication/CommDb).
			// Structure ships in deploy/sql/communication_platform_slice_001.sql; this mapping exists so EF
			// generates the same names and so a test host can materialise the platform from the model alone.
			Communication.CommunicationModel.Configure(builder);

			// Central Document Platform (TAB-3). Same one-line footprint as the platform above and for the
			// same reason: every table name, key, length and index lives in a file that work stream owns
			// outright, so a merge here is a one-line conflict rather than a nine-property one. Kept SEPARATE
			// from the Communication call because these are not Communication tables - CommunicationSchemaParity
			// asserts that model maps exactly its own slice, and it was right to fail when they were merged.
			Documents.PlatformDocumentModel.Configure(builder);

			// SQL-186 (p134): who is connected, per process lease (Models/Context/Chat/ChatPresence.cs) - presence lives in SQL.
			Chat.ChatPresenceModel.Configure(builder);
			// HR punch locations (2026-11-19): the pre-convention 19,4 outranks a [Precision] attribute, so the office's
			// coordinates keep their 6 decimals (about 11 cm) only through the Fluent API.
			builder.Entity<Admin.Branch>(e => { e.Property(x => x.Latitude).HasPrecision(9, 6); e.Property(x => x.Longitude).HasPrecision(9, 6); });
			// ---- Stage 0 (Slice-003): CommMessage outbox dispatch index ----
			// Structure ships in deploy/sql/comm_outbox_slice_003.sql; this mapping exists so EF generates the
			// same index (and so a test host can materialise it from the model alone).
			builder.Entity<Comm.CommMessage>(e =>
			{
				e.HasIndex(x => new { x.Status, x.Attempts, x.ClaimedAt, x.UpdatedAt })
					.HasDatabaseName("IX_CommMessages_Dispatch")
					.HasFilter("[Status] <> 'Sent'");
			});

			builder.Entity<Platform.BusinessEventDispatch>(e =>
			{
				e.ToTable("BusinessEventDispatch");
				e.HasKey(x => x.ID);
				e.Property(x => x.ID).ValueGeneratedOnAdd();
				e.Property(x => x.Consumer).HasMaxLength(40).IsRequired();
				e.Property(x => x.Status).HasMaxLength(20).IsRequired();
				e.Property(x => x.Error).HasMaxLength(400);
				e.HasIndex(x => new { x.EventId, x.Consumer }).IsUnique().HasDatabaseName("UX_BusinessEventDispatch_Event_Consumer");
				e.HasIndex(x => new { x.Consumer, x.Status, x.UpdatedAt }).HasDatabaseName("IX_BusinessEventDispatch_Pending");
				// No navigation property: the dispatch row is queue state, not part of the event aggregate.
				e.HasOne<Platform.BusinessEvent>().WithMany()
					.HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Restrict)
					.HasConstraintName("FK_BusinessEventDispatch_Event");
			});

			// ---- Stage 1 Batch C: shared role assignments + project membership ----
			// The real structure ships as idempotent SQL; this mapping exists so EF generates the same
			// columns, keys and indexes the scripts create, and so a test host can materialise both tables
			// from the model alone.
			builder.Entity<Platform.PlatformRoleAssignment>(e =>
			{
				e.ToTable("PlatformRoleAssignments");
				e.HasKey(x => x.ID);
				e.Property(x => x.ID).ValueGeneratedOnAdd();
				e.Property(x => x.Scope).HasMaxLength(40).IsRequired();
				e.Property(x => x.PrincipalType).HasMaxLength(20).IsRequired();
				e.Property(x => x.Role).HasMaxLength(60).IsRequired();
				// The duplicate guard is FILTERED on IsActive so a revoked grant may be re-granted without
				// deleting the audit row — see the script for why that matters.
				e.HasIndex(x => new { x.CompanyID, x.Scope, x.PrincipalType, x.PrincipalId, x.Role, x.ScopeBranchId })
					.IsUnique().HasFilter("[IsActive] = 1").HasDatabaseName("UX_PlatformRoleAssignments_ActiveGrant");
				e.HasIndex(x => new { x.CompanyID, x.Scope, x.PrincipalType, x.PrincipalId })
					.HasDatabaseName("IX_PlatformRoleAssignments_Principal");
				e.HasIndex(x => new { x.CompanyID, x.Scope }).HasDatabaseName("IX_PlatformRoleAssignments_ScopeConfigured");

				// Stage 2A Batch A — slice 2 columns. Lengths mirror the script exactly; a model that disagreed
				// with the DDL would truncate silently on one path and not the other.
				e.Property(x => x.Reason).HasMaxLength(400);
				e.Property(x => x.SourceSystem).HasMaxLength(40);
				e.Property(x => x.IdempotencyKey).HasMaxLength(120);

				// Idempotency is a DATABASE guarantee, per company. Filtered to non-null keys because the key is
				// optional and SQL Server treats NULLs as equal in a unique index — unfiltered, exactly one
				// keyless grant per company would be permitted in total.
				e.HasIndex(x => new { x.CompanyID, x.IdempotencyKey })
					.IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL")
					.HasDatabaseName("UX_PlatformRoleAssignments_Idempotency");
			});

			// Stage 2A Batch B — B2: the explicit bootstrap policy store. A SEPARATE table from the grant store,
			// because a policy is not a grant and the coexistence rule is that sources are never unioned.
			builder.Entity<Platform.BootstrapAccessPolicy>(e =>
			{
				e.ToTable("BootstrapAccessPolicies");
				e.HasKey(x => x.ID);
				e.Property(x => x.ID).ValueGeneratedOnAdd();
				e.Property(x => x.Scope).HasMaxLength(40).IsRequired();
				e.Property(x => x.ActionCode).HasMaxLength(60).IsRequired();
				e.Property(x => x.State).HasMaxLength(30).IsRequired();
				e.Property(x => x.Reason).HasMaxLength(400);
				e.Property(x => x.SourceSystem).HasMaxLength(40);

				// ONE active policy per (company, scope, action). FILTERED on IsActive so superseded history
				// survives — a company's record of what it used to permit is the audit trail, and a full unique
				// key would force deleting it to change a policy.
				e.HasIndex(x => new { x.CompanyID, x.Scope, x.ActionCode })
					.IsUnique().HasFilter("[IsActive] = 1")
					.HasDatabaseName("UX_BootstrapAccessPolicies_ActivePolicy");

				// The reader's hot path: one company, one scope, active rows only.
				e.HasIndex(x => new { x.CompanyID, x.Scope })
					.HasDatabaseName("IX_BootstrapAccessPolicies_CompanyScope");

				// Review and expiry sweeps (B12 warnings) scan by expiry across companies.
				e.HasIndex(x => x.ExpiresAt).HasDatabaseName("IX_BootstrapAccessPolicies_Expiry");
			});

			builder.Entity<Accounting.ProjectMember>(e =>
			{
				e.ToTable("ProjectMembers");
				e.HasKey(x => x.ID);
				e.Property(x => x.ID).ValueGeneratedOnAdd();
				e.Property(x => x.RoleOnProject).HasMaxLength(20).IsRequired();
				e.Property(x => x.AllocationPct).HasPrecision(5, 2);
				e.HasIndex(x => new { x.ProjectId, x.EmployeeId })
					.IsUnique().HasFilter("[IsActive] = 1").HasDatabaseName("UX_ProjectMembers_ActiveMembership");
				e.HasIndex(x => new { x.CompanyID, x.EmployeeId, x.ProjectId }).HasDatabaseName("IX_ProjectMembers_Access");
				// No navigation properties: membership is read by id through the access service, and a
				// navigation would invite an Include() that loads a project the caller may not access.
			});

			// ---- Stage 1 Batch B / B2: the pilot company query filters ----
			// LAST in OnModelCreating, deliberately: a HasQueryFilter call replaces any previous filter for that
			// entity, so applying these after every other mapping means nothing above can silently drop one.
			// The twelve entities, the ten deliberately-unfiltered ones, and the reasoning are in
			// CompanyQueryFilters. BusinessEventDispatch — configured immediately above — is NOT filtered.
			//
			// `this` is passed, not the holder: see the CompanyScope property's comment. The model is cached, so a
			// filter must read the scope through the EXECUTING context or it would serve every request from the
			// first request's company.
			// ---- Construction & Contracting C1 — commercial foundation mapping ----
			// Indexes, concurrency tokens and the one-primary-contract-per-project rule. Placed BEFORE the
			// query-filter call above so it cannot displace a filter, and kept in its own class so this tab's
			// footprint in this shared file stays at one line plus its DbSet declarations.
			CrossBuy.Models.Context.Construction.ConstructionCommercialModel.Configure(builder);
			CrossBuy.Models.Context.Construction.ConstructionLegacyConcurrencyModel.Configure(builder, Database.IsSqlServer());
			CrossBuy.Models.Context.Construction.ConstructionBudgetPolicyModel.Configure(builder, this);
			CrossBuy.Models.Context.Construction.ConstructionStructureModel.Configure(builder, this, Database.IsSqlServer());
			CrossBuy.Models.Context.Construction.ConstructionDailySiteReportModel.Configure(builder, this, Database.IsSqlServer());
			CrossBuy.Models.Context.Construction.ConstructionBudgetVersionModel.Configure(builder, this, Database.IsSqlServer());
			CrossBuy.Models.Context.Inventory.PurchaseOrderInvoiceLinkModel.Configure(builder, this, Database.IsSqlServer());
			CrossBuy.Models.Context.Inventory.PurchaseOrderInvoiceLineLinkModel.Configure(builder, this, Database.IsSqlServer());
			CrossBuy.Models.Context.Construction.ConstructionOrderAllocationModel.Configure(builder, this, Database.IsSqlServer());
			CrossBuy.Models.Context.Construction.ConstructionCommitmentReservationModel.Configure(builder, this, Database.IsSqlServer());
            CrossBuy.Models.Context.Construction.ConstructionBudgetExceptionModel.Configure(builder, this, Database.IsSqlServer());
            CrossBuy.Models.Context.Construction.ConstructionPurchaseDraftModel.Configure(builder, this, Database.IsSqlServer());
            CrossBuy.Models.Context.Construction.ConstructionPurchaseApprovalModel.Configure(builder, this, Database.IsSqlServer());
			CrossBuy.Models.Context.Construction.ConstructionActualCostAllocationModel.Configure(builder, this, Database.IsSqlServer());
			// The ledger's database triggers (deploy/sql/accounting_phase0_controls.sql and the functional-evidence
			// guard). EF must know them: a table with a trigger refuses INSERT/UPDATE/DELETE ... OUTPUT, so without
			// these every journal line insert fails ("target table has database triggers").
			builder.Entity<CrossBuy.Models.Context.Accounting.JournalEntry>().ToTable("JournalEntries", t => { t.HasTrigger("TR_JournalEntries_FunctionalEvidenceImmutable"); t.HasTrigger("TR_JournalEntries_PostedNoDelete"); });
			builder.Entity<CrossBuy.Models.Context.Accounting.JournalEntryLine>().ToTable("JournalEntryLines", t => { t.HasTrigger("TR_JournalEntryLines_PostedImmutable"); t.HasTrigger("TR_JournalEntryLines_BranchCompany"); });
			// Item 21 (deploy/sql/accounting_phase1_field_audit.sql, SQL-93): the accounting change log. Append-only in the
			// database; IDs from a sequence in blocks of 50 (HiLo), so an insert reads nothing back. The increment here and
			// in the slice must stay equal: a smaller one in the database would give two rows the same ID. RecordedAt is a
			// database-only column and deliberately not mapped.
			// SQL Server only: SQLite has no sequences (the test hosts build their schema from this model)
			if (Database.IsSqlServer()) builder.HasSequence<long>("AccountingFieldAuditIds").StartsAt(1).IncrementsBy(50);
			// GAPS §21 0.7/0.11: dbo.SecurityAuditLog (slice security_audit_log.sql). Its trigger refuses UPDATE and DELETE;
			// HasTrigger keeps EF from an OUTPUT clause the trigger would reject on insert.
			builder.Entity<CrossBuy.Models.Context.Platform.SecurityAuditEntry>(e =>
			{
				e.ToTable("SecurityAuditLog", t => t.HasTrigger("TR_SecurityAuditLog_AppendOnly"));
				e.HasKey(x => x.ID);
				e.Property(x => x.ID).ValueGeneratedOnAdd();
				e.Property(x => x.OccurredAt).HasColumnType("datetime2(3)");
				e.Property(x => x.Category).HasMaxLength(40).IsRequired();
				e.Property(x => x.Scope).HasMaxLength(40);
				e.Property(x => x.Detail).HasMaxLength(1000);
				e.Property(x => x.Reason).HasMaxLength(400);
				e.Property(x => x.IpAddress).HasMaxLength(64);
				e.HasIndex(x => new { x.CompanyID, x.OccurredAt }).HasDatabaseName("IX_SecurityAuditLog_Company_Time").IsDescending(false, true);
			});
			builder.Entity<CrossBuy.Models.Context.Accounting.AccountingFieldAudit>(e =>
			{
				e.ToTable("AccountingFieldAudits", t => { t.HasTrigger("TR_AccountingFieldAudits_AppendOnly"); t.HasTrigger("TR_AccountingFieldAudits_RecordedByServer"); });
				e.HasKey(x => x.ID);
				if (Database.IsSqlServer()) e.Property(x => x.ID).ValueGeneratedOnAdd().UseHiLo("AccountingFieldAuditIds");
				else e.Property(x => x.ID).ValueGeneratedOnAdd();
				e.Property(x => x.EntityType).HasMaxLength(80).IsRequired();
				e.Property(x => x.EntityId).HasMaxLength(40).IsRequired();
				e.Property(x => x.Property).HasMaxLength(80).IsRequired();
				e.Property(x => x.OldValue).HasMaxLength(CrossBuy.Models.Context.Accounting.AccountingFieldAudit.MaxValueLength);
				e.Property(x => x.NewValue).HasMaxLength(CrossBuy.Models.Context.Accounting.AccountingFieldAudit.MaxValueLength);
				e.Property(x => x.Operation).HasColumnType("char(1)").HasMaxLength(1).IsFixedLength().IsUnicode(false).IsRequired();
				e.Property(x => x.Source).HasMaxLength(40).IsRequired();
			});
            CrossBuy.Models.Context.Construction.ConstructionPartialInvoiceModel.Configure(builder, this, Database.IsSqlServer());
            CrossBuy.Models.Context.Construction.ConstructionReservationRebaseRequestModel.Configure(builder, this, Database.IsSqlServer());
            CrossBuy.Models.Context.Construction.ConstructionReservationExposureRebaseModel.Configure(builder, this, Database.IsSqlServer());
            CrossBuy.Models.Context.Construction.ConstructionPurchaseRebaseRequestModel.Configure(builder, this, Database.IsSqlServer());
            CrossBuy.Models.Context.Construction.ConstructionPurchaseRebaseDecisionModel.Configure(builder, this, Database.IsSqlServer());
            CrossBuy.Models.Context.Construction.ConstructionMaterialConsumptionModel.Configure(builder, this, Database.IsSqlServer());
            CrossBuy.Models.Context.Construction.ConstructionCompanyPolicyModel.Configure(builder, this);
            CrossBuy.Models.Context.Construction.ConstructionBudgetTransferRequestModel.Configure(builder, this, Database.IsSqlServer());
            CrossBuy.Models.Context.Construction.ConstructionBudgetTransferDecisionModel.Configure(builder, this, Database.IsSqlServer());
            CrossBuy.Models.Context.Construction.ConstructionBudgetTransferApplicationModel.Configure(builder, this, Database.IsSqlServer());
            CrossBuy.Models.Context.Construction.ConstructionCostForecastSnapshotModel.Configure(builder, this, Database.IsSqlServer());
            CrossBuy.Models.Context.Construction.ConstructionWarehouseExceptionRequestModel.Configure(builder, this, Database.IsSqlServer());
            CrossBuy.Models.Context.Construction.ConstructionWarehouseExceptionDecisionModel.Configure(builder, this, Database.IsSqlServer());
            CrossBuy.Models.Context.Construction.ConstructionWarehouseExceptionApplicationModel.Configure(builder, this, Database.IsSqlServer());
            CrossBuy.Models.Context.Construction.ConstructionRebasedWarehouseConsentModel.Configure(builder, this, Database.IsSqlServer());

			// Task ecosystem: checklist, dependency edges (unique per pair), templates.
			CrossBuy.Models.Context.Tasks.TaskEcosystemModel.Configure(builder);
			CrossBuy.Models.Context.Calendar.CalendarSchedulingModel.Configure(builder);

			// Client Portal (TAB-3). One line, same as the platforms above: the external identity table
			// is mapped in a file that work stream owns, so this shared file stays a list of calls.
			Portal.PortalModel.Configure(builder);

			builder.Entity<Accounting.ProjectMilestone>(e =>
			{
				e.ToTable("ProjectMilestones");
				e.HasKey(x => x.ID);
				e.Property(x => x.ID).ValueGeneratedOnAdd();
				e.Property(x => x.Name).HasMaxLength(200).IsRequired();
				e.Property(x => x.NameEn).HasMaxLength(200);
				e.Property(x => x.Status).HasMaxLength(20).IsRequired();

				// THE ONE QUERY THIS TABLE SERVES: the milestones of one project, in author order. Every
				// read is company-scoped first, so CompanyID leads and a status filter rides the small
				// remainder - a separate (ProjectId, Status) index would duplicate this one's prefix for a
				// set already narrowed to a single project.
				e.HasIndex(x => new { x.CompanyID, x.ProjectId, x.SortOrder })
					.HasDatabaseName("IX_ProjectMilestones_ProjectOrder");

				// DELETE BEHAVIOUR IS STATED, NOT INHERITED. Declared WITHOUT a navigation property on
				// either side - ProjectMember's reason still holds, that a navigation invites an Include()
				// which loads a project the caller may not access - so this says what happens to a milestone
				// when its project is deleted and nothing more. Restrict mirrors the script's
				// ON DELETE NO ACTION: deleting a project must not silently erase what it promised.
				e.HasOne<Accounting.Project>().WithMany().HasForeignKey(x => x.ProjectId)
					.OnDelete(DeleteBehavior.Restrict);
			});

			builder.Entity<Accounting.ProjectDeliverable>(e =>
			{
				e.ToTable("ProjectDeliverables");
				e.HasKey(x => x.ID);
				e.Property(x => x.ID).ValueGeneratedOnAdd();
				e.Property(x => x.Name).HasMaxLength(200).IsRequired();
				e.Property(x => x.NameEn).HasMaxLength(200);
				e.Property(x => x.Status).HasMaxLength(20).IsRequired();

				e.HasIndex(x => new { x.CompanyID, x.ProjectId, x.SortOrder })
					.HasDatabaseName("IX_ProjectDeliverables_ProjectOrder");

				// Grouping deliverables under their milestone, and answering whether a milestone still
				// has open ones. Status is in the key because that second question is the one asked on
				// every completion attempt.
				e.HasIndex(x => new { x.MilestoneId, x.Status })
					.HasDatabaseName("IX_ProjectDeliverables_Milestone");

				// Both parents, both Restrict, both without navigations - same reasoning as above. The
				// milestone relationship is OPTIONAL because MilestoneId is nullable: a project-level
				// deliverable has no parent milestone and that is a supported shape, not a broken link.
				e.HasOne<Accounting.Project>().WithMany().HasForeignKey(x => x.ProjectId)
					.OnDelete(DeleteBehavior.Restrict);
				e.HasOne<Accounting.ProjectMilestone>().WithMany().HasForeignKey(x => x.MilestoneId)
					.OnDelete(DeleteBehavior.Restrict);
			});

			// Hospital facility (floors, wards, rooms, beds, room types). Mapped in the module's own file.
			Hospital.HospitalFacilityModel.Configure(builder);
			// Hospital patients (H2): the patient index and the record-access log.
			Hospital.HospitalPatientsModel.Configure(builder);
			// Hospital accommodation (H3): admissions and bed stays.
			Hospital.HospitalAdmissionsModel.Configure(builder);
			// Hospital outpatient (H4): departments, practitioners, appointments.
			Hospital.HospitalOutpatientModel.Configure(builder);
			// Hospital consultation (H5): encounters, diagnoses, prescriptions, the code catalogue.
			Hospital.HospitalConsultationModel.Configure(builder);
			// Hospital billing (H6): catalogue, settings, bills, orders, payments, cashier shifts.
			Hospital.HospitalBillingModel.Configure(builder);
			// Hospital price lists (H7): lists, their lines, mapped inventory categories, public prices.
			Hospital.HospitalPricingModel.Configure(builder);
			// Hospital laboratory (H8): test setup, analytes, lab orders and results.
			Hospital.HospitalLabModel.Configure(builder);
			Hospital.HospitalRadiologyModel.Configure(builder);
			Hospital.HospitalPharmacyModel.Configure(builder);
			Hospital.HospitalInsuranceModel.Configure(builder);
			Hospital.HospitalEstimatesModel.Configure(builder);
			Hospital.HospitalEmergencyModel.Configure(builder);
			Hospital.HospitalNursingModel.Configure(builder);
			Hospital.HospitalDentalModel.Configure(builder);
			Hospital.HospitalDentalOpsModel.Configure(builder);
			Hospital.HospitalDentalCasesModel.Configure(builder);
			Hospital.HospitalBillCoverageModel.Configure(builder);
			Hospital.HospitalFeesModel.Configure(builder);
			Hospital.HospitalClaimAccountingModel.Configure(builder);
			Hospital.HospitalMedRoutingModel.Configure(builder);
			Hospital.HospitalCatalogItemsModel.Configure(builder);
			Hospital.HospitalPortalRulesModel.Configure(builder);
			Hospital.HospitalPortalAccountsModel.Configure(builder);
			Hospital.HospitalPractitionerScheduleModel.Configure(builder);
			Hospital.HospitalPortalRecordsModel.Configure(builder);
			Hospital.HospitalTheatreModel.Configure(builder);
			Hospital.HospitalRadImagesModel.Configure(builder);
			Hospital.HospitalSupplyModel.Configure(builder);
			Hospital.HospitalConsignmentModel.Configure(builder);   // H38
			Hospital.HospitalControlledModel.Configure(builder);    // H39
			Hospital.HospitalIcuModel.Configure(builder);           // H40
			Hospital.HospitalBloodBankModel.Configure(builder);     // H41
			Hospital.HospitalCssdModel.Configure(builder);          // H42
			Hospital.HospitalDietaryModel.Configure(builder);       // H43
			Hospital.HospitalKitchenModel.Configure(builder);       // H44
			Hospital.HospitalIncidentsModel.Configure(builder);     // H45
			Hospital.HospitalDischargeSummaryModel.Configure(builder);   // H55
			Hospital.HospitalSickLeaveModel.Configure(builder);          // H56
			Hospital.HospitalBirthModel.Configure(builder);              // H58
			Hospital.HospitalDeathModel.Configure(builder);              // H59
			Hospital.HospitalConsentModel.Configure(builder);            // H60
			Hospital.HospitalCharityModel.Configure(builder);            // H63
			Hospital.HospitalRestrictedAccessModel.Configure(builder);   // H64
			Hospital.HospitalSurveyModel.Configure(builder);             // H65
			Hospital.HospitalWorkOrderModel.Configure(builder);          // H66
			Hospital.HospitalSupportJobModel.Configure(builder);         // H67
			Hospital.HospitalOnCallModel.Configure(builder);             // H68
			Hospital.HospitalSmsModel.Configure(builder);                // H70
			Hospital.HospitalObservationModel.Configure(builder);        // H71
			Hospital.HospitalMedReconModel.Configure(builder);           // H72
			Hospital.HospitalDrugSafetyModel.Configure(builder);         // H73
			Hospital.HospitalOrderSetModel.Configure(builder);           // H74
			Hospital.HospitalInpatientOrderModel.Configure(builder);     // H75
			Hospital.HospitalInfectionModel.Configure(builder);         // H76
			Hospital.HospitalConsultRequestModel.Configure(builder);     // H77
			Hospital.HospitalFluidModel.Configure(builder);             // H78
			Hospital.HospitalCarePlanModel.Configure(builder);          // H79
			Hospital.HospitalChartReviewModel.Configure(builder);        // H80
			Hospital.HospitalQualityModel.Configure(builder);           // H81
			Hospital.HospitalImmunizationModel.Configure(builder);      // H84
			Hospital.HospitalAntenatalModel.Configure(builder);         // H85
			Hospital.HospitalLabourModel.Configure(builder);            // H86
			Hospital.HospitalDialysisModel.Configure(builder);          // H87
			Hospital.HospitalOncologyModel.Configure(builder);          // H88
			Hospital.HospitalRehabModel.Configure(builder);             // H89
			Hospital.HospitalMorgueModel.Configure(builder);            // H90
			Hospital.HospitalSelfIntakeModel.Configure(builder);        // H91
			Hospital.HospitalUnidentifiedModel.Configure(builder);      // H92
			Hospital.HospitalClinicalContentModel.Configure(builder);   // H93
			Hospital.HospitalImmunotherapyModel.Configure(builder);     // H97
			Hospital.HospitalCanvasModel.Configure(builder);            // H99
			Hospital.HospitalHomeReadingModel.Configure(builder);       // p136 (its company filter: CompanyQueryFilters.Apply)
			Hospital.HospitalCodeStatusModel.Configure(builder);        // D1 (its company filter: CompanyQueryFilters.Apply)
			Hospital.HospitalDowntimeEpisodeModel.Configure(builder);   // D2: the outages (SQL-200)
			Hospital.HospitalSuggestionModel.Configure(builder);        // AI plan phase 1: suggestions in the visit (SQL-201)
			// H57 (HospitalPatientMerge) is configured inside HospitalPatientsModel
			Crm.CrmIdentityModel.Configure(builder);                     // CRM C1: consent, merges, dismissals
			Crm.CrmCaptureModel.Configure(builder);                      // CRM C2: web forms, submissions, territories
			Crm.CrmDealModel.Configure(builder);                         // CRM C3: stage requirements, committee, discount approval
			Crm.CrmInboxModel.Configure(builder);                        // CRM C4: channels, conversations, messages
			Crm.CrmForecastModel.Configure(builder);                     // CRM C5: quotas, deal categories, forecast submissions
			Crm.CrmSequenceModel.Configure(builder);                     // CRM C6: sequences, enrolments, booking links
			Crm.CrmJourneyModel.Configure(builder);                      // CRM C7: segments, journeys, members, events
			Crm.CrmServiceModel.Configure(builder);                      // CRM C8: knowledge base, ticket thread, surveys
			Crm.CrmAssistModel.Configure(builder);                       // CRM C9: behavioural lead scores
			Crm.CrmAutomationModel.Configure(builder);                   // CRM C10: automation run log

			// Every entity is configured by now, so the decimal pins can finally see all of them.
			ApplyDecimalPins();

			CrossBuy.BL.Platform.CompanyQueryFilters.Apply(builder, this);

			// A deleted task is kept and hidden from every read (SYSTEM-GAPS-MASTER §15 0.1; see TaskDeletion).
			CrossBuy.BL.TasksHub.TaskDeletion.ApplyQueryFilter(builder);
		}

        // (legacy empty/unused ItemCategory + ItemCategoryGroup scaffold removed — superseded by Inventory module)
        public DbSet<CountriesLookup> CountriesLookup { get; set; }
		public DbSet<Employee> Employee { get; set; }
		public DbSet<Companies> Companies { get; set; }
		public DbSet<CompanyType> CompanyTypes { get; set; }

		public DbSet<Branch> Branches { get; set; }
		public DbSet<JobTitle  > JobTitles { get; set; }

		public DbSet<SystemForms> SystemForms { get; set; }
		public DbSet<Attachment> Attachments { get; set; }

		public DbSet<Hierarchical> Hierarchicals { get; set; }
		public DbSet<HierarchicalType> HierarchicalTypes { get; set; }
        public DbSet<AdministrativeBodiesCompany>  AdministrativeBodiesCompanies { get; set; }
        public DbSet<LeaveTypes> LeaveTypes { get; set; }
        public DbSet<LeavePolicies> LeavePolicies { get; set; }
        public DbSet<SalaryPolicies> SalaryPolicies { get; set; }

        public DbSet<PolicyAssignments> PolicyAssignments { get; set; }
        public DbSet<Policies> Policies { get; set; }
        public DbSet<AttendancePolicies> AttendancePolicies { get; set; }
        public DbSet<LeaveRequest> LeaveRequests { get; set; }
        public DbSet<OfficialHoliday> OfficialHolidays { get; set; }
        public DbSet<AttendanceRecord> AttendanceRecords { get; set; }
        public DbSet<Payslip> Payslips { get; set; }
        public DbSet<Admin.EmployeeRequest> EmployeeRequests { get; set; }
        public DbSet<Admin.EmployeeRequestStep> EmployeeRequestSteps { get; set; }
        public DbSet<Admin.RequiredDocumentType> RequiredDocumentTypes { get; set; }   // Recruitment R0 — required-document catalog
        public DbSet<Admin.JobApplication> JobApplications { get; set; }                // Recruitment R0 — hiring request / applicant
        public DbSet<Admin.ApplicationDocument> ApplicationDocuments { get; set; }      // Recruitment R0 — application document (→ checklist)
        public DbSet<Admin.AppraisalCycle> AppraisalCycles { get; set; }
        public DbSet<Admin.AppraisalTemplate> AppraisalTemplates { get; set; }
        public DbSet<Admin.AppraisalCriterion> AppraisalCriteria { get; set; }
        public DbSet<Admin.Appraisal> Appraisals { get; set; }
        public DbSet<Admin.AppraisalLine> AppraisalLines { get; set; }
        public DbSet<Admin.TrainingCourse> TrainingCourses { get; set; }
        public DbSet<Admin.TrainingEnrollment> TrainingEnrollments { get; set; }
        public DbSet<Admin.Brand> Brands { get; set; }
        public DbSet<LeaveEncashment> LeaveEncashments { get; set; }
        public DbSet<LeaveProvisionRun> LeaveProvisionRuns { get; set; }
        public DbSet<EmploymentContract> EmploymentContracts { get; set; }
        public DbSet<EmployeeDocument> EmployeeDocuments { get; set; }
        public DbSet<Admin.HrDocumentAttachment> HrDocumentAttachments { get; set; }
        public DbSet<Chat.Conversation> Conversations { get; set; }
        public DbSet<Chat.ConversationMember> ConversationMembers { get; set; }
        public DbSet<Chat.ChatMessage> ChatMessages { get; set; }
        public DbSet<Chat.ChatReaction> ChatReactions { get; set; }
        public DbSet<Comm.CommMessage> CommMessages { get; set; }
        public DbSet<Comm.CommAttachment> CommAttachments { get; set; }
        public DbSet<Calendar.CalendarEvent> CalendarEvents { get; set; }
        public DbSet<Calendar.CalendarEventAttendee> CalendarEventAttendees { get; set; }
        // Calendar scheduling satellites (recurrence / time zone / resources) — new tables, never
        // columns on CalendarEvents, so an unapplied script cannot break the existing calendar.
        public DbSet<Calendar.CalendarEventSchedule> CalendarEventSchedules { get; set; }
        public DbSet<Calendar.CalendarResource> CalendarResources { get; set; }
        public DbSet<Calendar.CalendarEventResource> CalendarEventResources { get; set; }
        // Hospital facility — the building as the admin draws it (deploy/sql/hospital_h1_facility.sql).
        public DbSet<Hospital.HospitalRoomType> HospitalRoomTypes { get; set; }
        public DbSet<Hospital.HospitalFloor> HospitalFloors { get; set; }
        public DbSet<Hospital.HospitalWard> HospitalWards { get; set; }
        public DbSet<Hospital.HospitalRoom> HospitalRooms { get; set; }
        public DbSet<Hospital.HospitalBed> HospitalBeds { get; set; }
        // Hospital patients (deploy/sql/hospital_h2_patients.sql).
        public DbSet<Hospital.HospitalPatient> HospitalPatients { get; set; }
        public DbSet<Hospital.HospitalPatientAccessLog> HospitalPatientAccessLogs { get; set; }
        // Hospital accommodation (deploy/sql/hospital_h3_admissions.sql).
        public DbSet<Hospital.HospitalAdmission> HospitalAdmissions { get; set; }
        public DbSet<Hospital.HospitalBedStay> HospitalBedStays { get; set; }
        // Hospital outpatient (deploy/sql/hospital_h4_outpatient.sql).
        public DbSet<Hospital.HospitalDepartment> HospitalDepartments { get; set; }
        public DbSet<Hospital.HospitalPractitioner> HospitalPractitioners { get; set; }
        public DbSet<Hospital.HospitalAppointment> HospitalAppointments { get; set; }
        // Hospital consultation (deploy/sql/hospital_h5_consultation.sql).
        public DbSet<Hospital.HospitalDiagnosisCode> HospitalDiagnosisCodes { get; set; }
        public DbSet<Hospital.HospitalEncounter> HospitalEncounters { get; set; }
        public DbSet<Hospital.HospitalEncounterDiagnosis> HospitalEncounterDiagnoses { get; set; }
        public DbSet<Hospital.HospitalPrescriptionLine> HospitalPrescriptionLines { get; set; }
        // Hospital billing (deploy/sql/hospital_h6_billing.sql).
        public DbSet<Hospital.HospitalBillingSettings> HospitalBillingSettings { get; set; }
        public DbSet<Hospital.HospitalService> HospitalServices { get; set; }
        public DbSet<Hospital.HospitalEncounterOrder> HospitalEncounterOrders { get; set; }
        public DbSet<Hospital.HospitalBill> HospitalBills { get; set; }
        public DbSet<Hospital.HospitalBillLine> HospitalBillLines { get; set; }
        public DbSet<Hospital.HospitalCashierShift> HospitalCashierShifts { get; set; }
        // Hospital price lists (deploy/sql/hospital_h7_pricelists.sql).
        public DbSet<Hospital.HospitalPriceList> HospitalPriceLists { get; set; }
        public DbSet<Hospital.HospitalPriceListLine> HospitalPriceListLines { get; set; }
        public DbSet<Hospital.HospitalItemCategory> HospitalItemCategories { get; set; }
        public DbSet<Hospital.HospitalItemPublicPrice> HospitalItemPublicPrices { get; set; }
        // Hospital laboratory (deploy/sql/hospital_h8_lab.sql).
        public DbSet<Hospital.HospitalLabTest> HospitalLabTests { get; set; }
        public DbSet<Hospital.HospitalLabAnalyte> HospitalLabAnalytes { get; set; }
        public DbSet<Hospital.HospitalLabOrder> HospitalLabOrders { get; set; }
        public DbSet<Hospital.HospitalLabCriticalAlert> HospitalLabCriticalAlerts { get; set; }
        public DbSet<Hospital.HospitalRadExam> HospitalRadExams { get; set; }
        public DbSet<Hospital.HospitalRadRoom> HospitalRadRooms { get; set; }
        public DbSet<Hospital.HospitalRadOrder> HospitalRadOrders { get; set; }
        public DbSet<Hospital.HospitalPharmacySettings> HospitalPharmacySettings { get; set; }
        public DbSet<Hospital.HospitalDispense> HospitalDispenses { get; set; }
        public DbSet<Hospital.HospitalDispenseLine> HospitalDispenseLines { get; set; }
        public DbSet<Hospital.HospitalLabResult> HospitalLabResults { get; set; }
        public DbSet<Hospital.HospitalLabCorrection> HospitalLabCorrections { get; set; }   // sg111: a verified value corrected
        public DbSet<Hospital.HospitalPayment> HospitalPayments { get; set; }
        public DbSet<Library.LibraryItem> LibraryItems { get; set; }
        public DbSet<Comm.Announcement> Announcements { get; set; }
        public DbSet<Comm.AnnouncementRead> AnnouncementReads { get; set; }
        public DbSet<Comm.DocComment> DocComments { get; set; }
        public DbSet<Admin.NotificationMute> NotificationMutes { get; set; }
        // Platform Kernel slice 1 — the business event log + its per-consumer outbox state.
        // Structure is deployed by deploy/sql/platform_business_events.sql (migrations are disabled).
        public DbSet<Platform.BusinessEvent> BusinessEvents { get; set; }
        public DbSet<Platform.BusinessEventDispatch> BusinessEventDispatches { get; set; }
        public DbSet<Platform.AiProjection> AiProjections { get; set; }

        // Increment 4.6 — the durable external-AI egress audit. Append-only; nothing updates a row.
        // Structure is deployed by deploy/sql/platform_ai_egress_audit.sql (migrations are disabled).
        public DbSet<Platform.AiEgressAudit> AiEgressAudits { get; set; }
        public DbSet<Platform.Tag> Tags { get; set; }
        public DbSet<Platform.TagAssignment> TagAssignments { get; set; }

        // Stage 1 Batch C — the ONE shared module role-assignment table, and project membership.
        // Structure ships in deploy/sql/platform_role_assignments.sql and deploy/sql/project_members.sql
        // (migrations are disabled). Nothing but IPlatformRoleDirectory may query PlatformRoleAssignments.
        public DbSet<Platform.PlatformRoleAssignment> PlatformRoleAssignments { get; set; }

        // Stage 2A Batch B — B2. Only IBootstrapAccessPolicyReader may query this for a DECISION; the seed writes
        // it. The same discipline as PlatformRoleAssignments: one reader, so the active/expiry/Never policy is
        // written once and cannot drift between call sites.
        public DbSet<Platform.BootstrapAccessPolicy> BootstrapAccessPolicies { get; set; }
        public DbSet<Accounting.ProjectMember> ProjectMembers { get; set; }

        // PROJECTS-2 milestones and deliverables. A milestone is a COMMITMENT the project made
        // and a task is WORK somebody does; they are different tables on purpose, and nothing
        // here creates a task - see ProjectMilestone.cs for the boundary.
        public DbSet<Accounting.ProjectMilestone> ProjectMilestones { get; set; }
        public DbSet<Accounting.ProjectDeliverable> ProjectDeliverables { get; set; }

        // ---- Reporting Platform (ADR-037) ----
        // Structure ships in deploy/sql/reporting_platform.sql (migrations are disabled). Every table is
        // company-scoped and additive: the reporting platform writes NONE of these from a financial path, and it
        // writes no GL or stock at all — JournalEntryService and StockService remain the only writers of those.
        // CompanyID = 0 on ReportTemplates / ReportCategories means a PLATFORM row that belongs to no tenant.
        public DbSet<Reporting.ReportTemplate> ReportTemplates { get; set; }
        public DbSet<Reporting.ReportTemplateVersion> ReportTemplateVersions { get; set; }
        public DbSet<Reporting.ReportCategory> ReportCategories { get; set; }
        public DbSet<Reporting.ReportTag> ReportTags { get; set; }
        public DbSet<Reporting.ReportTagLink> ReportTagLinks { get; set; }
        public DbSet<Reporting.ReportFavorite> ReportFavorites { get; set; }
        public DbSet<Reporting.ReportShare> ReportShares { get; set; }
        public DbSet<Reporting.ReportRun> ReportRuns { get; set; }
        public DbSet<Reporting.ReportArchiveEntry> ReportArchiveEntries { get; set; }
        public DbSet<Reporting.ReportSchedule> ReportSchedules { get; set; }
        public DbSet<Reporting.ReportScheduleRecipient> ReportScheduleRecipients { get; set; }
        public DbSet<Reporting.ReportDeliveryAttempt> ReportDeliveryAttempts { get; set; }
        // Report Studio V2: stored logos, signatures and stamps. One line, approved as a shared-file edit;
        // the entity and its DDL live in the Reporting tree the slice owns.
        public DbSet<Reporting.ReportAsset> ReportAssets { get; set; }

        // Derived datasets: a company's own narrowings of the code-authored datasets. One line, appended
        // in the Reporting region this slice already owns; the entity and its DDL live in the Reporting
        // tree. The row stores a projection, never a query — see ReportDatasetSpec for why that matters.
        public DbSet<Reporting.ReportDatasetSpec> ReportDatasetSpecs { get; set; }

        // HR Product Batches 1 and 2 - employee onboarding and roster/shift management.
        //
        // Re-inserted here rather than where they were first written: that region was relocated by
        // another work stream in the same file, and the move carried these lines with it.
        public DbSet<Hr.WorkShift> WorkShifts { get; set; }
        public DbSet<Hr.RosterPeriod> RosterPeriods { get; set; }
        public DbSet<Hr.RosterAssignment> RosterAssignments { get; set; }
        public DbSet<Hr.RosterAssignmentRevision> RosterAssignmentRevisions { get; set; }

        // HR Product Batch 1 - employee onboarding. Four tables, one block.
        //
        // Re-inserted here rather than where they were first written: that region was relocated by
        // another work stream in the same file, and the move carried these four lines with it.
        public DbSet<Hr.EmployeeOnboarding> EmployeeOnboardings { get; set; }
        public DbSet<Hr.EmployeeOnboardingItem> EmployeeOnboardingItems { get; set; }
        public DbSet<Hr.OnboardingTemplate> OnboardingTemplates { get; set; }
        public DbSet<Hr.OnboardingTemplateItem> OnboardingTemplateItems { get; set; }

        public DbSet<FinalSettlement> FinalSettlements { get; set; }
        public DbSet<LeaveCarryOver> LeaveCarryOvers { get; set; }
        public DbSet<LeaveApprovalStep> LeaveApprovalSteps { get; set; }
        public DbSet<Notification> Notifications { get; set; }

        // ---- Accounting module (Phase 0 foundation) ----
        public DbSet<Accounting.AccountType> AccountTypes { get; set; }
        public DbSet<Accounting.Account> Accounts { get; set; }
        public DbSet<Accounting.Currency> Currencies { get; set; }
        public DbSet<Accounting.ExchangeRate> ExchangeRates { get; set; }
        public DbSet<Accounting.ReceiptAllocation> ReceiptAllocations { get; set; }
        public DbSet<Accounting.PaymentAllocation> PaymentAllocations { get; set; }
        public DbSet<Accounting.FxRevaluationRun> FxRevaluationRuns { get; set; }
        public DbSet<Accounting.FiscalYear> FiscalYears { get; set; }
        public DbSet<Accounting.FiscalPeriod> FiscalPeriods { get; set; }
        public DbSet<Accounting.AccountingPeriodAudit> AccountingPeriodAudits { get; set; }   // period close/reopen history
        public DbSet<Accounting.JournalEntry> JournalEntries { get; set; }
        public DbSet<Accounting.JournalEntryLine> JournalEntryLines { get; set; }
        public DbSet<Accounting.RecurringJournal> RecurringJournals { get; set; }           // accounting_phase1_recurring_journals.sql
        public DbSet<Accounting.RecurringJournalLine> RecurringJournalLines { get; set; }
        public DbSet<Accounting.RecurringJournalRun> RecurringJournalRuns { get; set; }
        public DbSet<Accounting.JournalAutoReversal> JournalAutoReversals { get; set; }
        public DbSet<Accounting.GlBudget> GlBudgets { get; set; }                         // accounting_phase1_gl_budgets.sql
        public DbSet<Accounting.GlBudgetLine> GlBudgetLines { get; set; }
        public DbSet<Accounting.AmortizationSchedule> AmortizationSchedules { get; set; }   // accounting_phase1_amortization.sql
        public DbSet<Accounting.AmortizationLine> AmortizationLines { get; set; }
        public DbSet<Accounting.Lease> Leases { get; set; }   // accounting_item22_leases.sql (IFRS 16)
        public DbSet<Accounting.LeaseScheduleLine> LeaseScheduleLines { get; set; }
        public DbSet<Accounting.PettyCashFund> PettyCashFunds { get; set; }               // accounting_phase1_petty_cash.sql
        public DbSet<Accounting.PettyCashMovement> PettyCashMovements { get; set; }
        public DbSet<Accounting.PettyCashClaimLine> PettyCashClaimLines { get; set; }
        public DbSet<Accounting.BankInstrument> BankInstruments { get; set; }              // accounting_phase1_bank_instruments.sql
        public DbSet<Accounting.BankInstrumentEvent> BankInstrumentEvents { get; set; }
        public DbSet<Accounting.BankStatement> BankStatements { get; set; }                // accounting_phase1_bank_statements.sql
        public DbSet<Accounting.BankStatementLine> BankStatementLines { get; set; }
        public DbSet<Accounting.KwLevySetting> KwLevySettings { get; set; }                // accounting_phase1_kw_levies.sql
        public DbSet<Accounting.KwLevyRule> KwLevyRules { get; set; }
        public DbSet<Accounting.KwLevyComputation> KwLevyComputations { get; set; }
        public DbSet<Accounting.IssuedCheque> IssuedCheques { get; set; }                  // accounting_phase1_issued_cheques.sql
        public DbSet<Accounting.ChequeSetting> ChequeSettings { get; set; }
        public DbSet<Accounting.PaymentRun> PaymentRuns { get; set; }                      // accounting_phase1_payment_runs.sql
        public DbSet<Accounting.PaymentRunLine> PaymentRunLines { get; set; }
        public DbSet<Accounting.VendorBankAccount> VendorBankAccounts { get; set; }
        public DbSet<Accounting.DunningLevel> DunningLevels { get; set; }                  // accounting_phase1_dunning.sql
        public DbSet<Accounting.DunningLetter> DunningLetters { get; set; }
        public DbSet<Accounting.DunningSetting> DunningSettings { get; set; }
        public DbSet<Accounting.DunningHold> DunningHolds { get; set; }
        public DbSet<Accounting.NumberSequence> NumberSequences { get; set; }
        public DbSet<Accounting.CostCenter> CostCenters { get; set; }
        public DbSet<Accounting.Project> Projects { get; set; }
        public DbSet<Accounting.ProjectActivityType> ProjectActivityTypes { get; set; }   // Projects & Contracting P0 lookup
        public DbSet<Accounting.BoqItem> BoqItems { get; set; }                           // Projects & Contracting P1 BOQ
        public DbSet<Accounting.ProjectProgress> ProjectProgresses { get; set; }           // Projects & Contracting P3 progress (header)
        public DbSet<Accounting.ProjectProgressLine> ProjectProgressLines { get; set; }    // Projects & Contracting P3 progress (lines)
        public DbSet<Accounting.ProgressBilling> ProgressBillings { get; set; }             // Projects & Contracting P4 progress billing (المستخلص) header
        public DbSet<Accounting.ProgressBillingLine> ProgressBillingLines { get; set; }     // Projects & Contracting P4 progress billing (lines)

        // Project Billing Batch 3 - closeout evidence. Its own table rather than columns on Project:
        // a project can be closed, reopened and closed again, and columns record only the last of those.
        public DbSet<Accounting.ProjectCloseout> ProjectCloseouts { get; set; }
        public DbSet<Accounting.ProjectMaterialIssue> ProjectMaterialIssues { get; set; }           // Projects & Contracting P5-أ material issue (header)
        public DbSet<Accounting.ProjectMaterialIssueLine> ProjectMaterialIssueLines { get; set; }   // Projects & Contracting P5-أ material issue (lines)
        public DbSet<Accounting.Subcontract> Subcontracts { get; set; }                             // Projects & Contracting P6-ج subcontract (عقد باطن)
        public DbSet<Accounting.SubcontractBilling> SubcontractBillings { get; set; }               // Projects & Contracting P6-ج subcontract billing (مستخلص باطن)
        public DbSet<Accounting.VariationOrder> VariationOrders { get; set; }                        // Projects & Contracting P6-د variation order (أمر تغيير)
        public DbSet<Accounting.VariationOrderLine> VariationOrderLines { get; set; }                // Projects & Contracting P6-د variation order lines
        public DbSet<Accounting.EquipmentDepreciationAllocation> EquipmentDepreciationAllocations { get; set; }  // Projects & Contracting P6-هـ owned-equipment depreciation allocation to project

        // ---- Construction & Contracting C1 — commercial foundation (CR-01/CR-02/CR-03) ----
        // All NEW tables; no existing table is altered. Mapping lives in ConstructionCommercialModel.
        public DbSet<Construction.ClientContract> ClientContracts { get; set; }                              // C1 D-01 contract ownership
        public DbSet<Construction.BoqLineState> BoqLineStates { get; set; }                                  // C1 CR-01 BOQ line stable identity + retirement
        public DbSet<Construction.CommercialRevision> CommercialRevisions { get; set; }                      // C1 CR-03 immutable commercial revision
        public DbSet<Construction.CommercialRevisionLine> CommercialRevisionLines { get; set; }              // C1 CR-03 previous/new per line
        public DbSet<Construction.SubcontractScope> SubcontractScopes { get; set; }                          // C1 CR-02 the certification cap
        public DbSet<Construction.SubcontractCertificateLine> SubcontractCertificateLines { get; set; }      // C1 CR-02 line-level certification
        public DbSet<Construction.CertificateLineSnapshot> CertificateLineSnapshots { get; set; }            // C1 CR-03 client certificate line snapshot
        public DbSet<Construction.ConstructionAuditEntry> ConstructionAuditEntries { get; set; }

        // ---- Task ecosystem (TAB 4) — all NEW tables; no existing Tasks table is altered ----
        public DbSet<Tasks.TaskChecklistItem> TaskChecklistItems { get; set; }
        public DbSet<Tasks.TaskDependency> TaskDependencies { get; set; }
        public DbSet<Tasks.TaskTemplate> TaskTemplates { get; set; }
        public DbSet<Tasks.TaskTemplateItem> TaskTemplateItems { get; set; }             // C1 append-only field-level audit
        public DbSet<Tasks.TaskType> TaskTypes { get; set; }                       // Tasks Hub: per-company task-type catalogue
        public DbSet<Tasks.TaskTeam> TaskTeams { get; set; }                       // Tasks Hub: assign to a team
        public DbSet<Tasks.TaskTeamMember> TaskTeamMembers { get; set; }
        public DbSet<Tasks.TaskHandover> TaskHandovers { get; set; }
        public DbSet<Tasks.TaskRecurrence> TaskRecurrences { get; set; }          // Tasks Hub §10 (slice 003): recurring-task definitions
        public DbSet<Platform.EntityFollower> EntityFollowers { get; set; }       // Tasks Hub §10 (slice 003): platform followers of any record
        public DbSet<Tasks.TaskSkill> TaskSkills { get; set; }                    // Tasks Hub §10.10 (slice 004): a manager's qualified/excluded word per person and type
        public DbSet<Tasks.TaskTypeCourse> TaskTypeCourses { get; set; }          // Tasks Hub §10.10 (slice 004): a course that qualifies for a task type
        public DbSet<Tasks.TaskTypeStage> TaskTypeStages { get; set; }            // Tasks Hub §10.12 (slice 006): a task type's own stages
        public DbSet<Tasks.TaskSavedView> TaskSavedViews { get; set; }            // Tasks Hub §10.13 (slice 007): an employee's saved task-list filters
        public DbSet<Tasks.TaskWorkCalendarSetting> TaskWorkCalendarSettings { get; set; }   // Tasks Hub §10.14 (slice 008): working hours for deadlines and escalation
        public DbSet<Tasks.TaskRequest> TaskRequests { get; set; }                // Tasks Hub §10.15 (slice 009): requests made through the request form
        public DbSet<Tasks.TaskAutomationRule> TaskAutomationRules { get; set; }  // Tasks Hub §10.17 (slice 011): no-code «when → if → then» rules
        public DbSet<Tasks.TaskAutomationRun> TaskAutomationRuns { get; set; }    // Tasks Hub §10.17 (slice 011): one row per rule meeting an event
        public DbSet<Tasks.TaskSyncReceipt> TaskSyncReceipts { get; set; }      // Tasks Hub §10.21 (slice 012): the phone's offline actions, each done once
        public DbSet<Accounting.PostingRule> PostingRules { get; set; }
        public DbSet<Accounting.AccountingUserRole> AccountingUserRoles { get; set; }
        public DbSet<Accounting.AccountingSettings> AccountingSettings { get; set; }
        public DbSet<Accounting.PayrollSettings> PayrollSettings { get; set; }
        public DbSet<Admin.HrRulePack> HrRulePacks { get; set; }   // HR country rule packs (hr_rule_packs.sql)
        public DbSet<Admin.EmployeeDependant> EmployeeDependants { get; set; }   // HR1 (hr1_employee_record.sql)
        public DbSet<Admin.EmployeeSalary> EmployeeSalaries { get; set; }   // HR4 (hr4_employee_salary.sql): pay per employee, effective-dated
        public DbSet<Admin.EmployeeLoan> EmployeeLoans { get; set; }                   // HR4 (hr4_employee_loans.sql)
        public DbSet<Admin.EmployeeLoanDeduction> EmployeeLoanDeductions { get; set; } // HR4: one row per loan per posted payroll month
        public DbSet<Admin.OvertimeApproval> OvertimeApprovals { get; set; }
        public DbSet<Admin.HrBankFileFormat> HrBankFileFormats { get; set; }   // HR8 bank salary file (hr8_bank_file_formats.sql)
        public DbSet<Admin.HrApprovalPath> HrApprovalPaths { get; set; }   // HR approval paths (hr10_approval_paths.sql)
        public DbSet<Admin.ApprovalDelegation> ApprovalDelegations { get; set; }   // HR9 (hr9_approval_delegations.sql)           // HR5 (hr5_overtime_approvals.sql)
        public DbSet<Admin.EmployeeHistory> EmployeeHistory { get; set; }         // HR1 effective-dated history
        public DbSet<Accounting.PayrollTaxBracket> PayrollTaxBrackets { get; set; }
        public DbSet<Accounting.Customer> Customers { get; set; }
        public DbSet<Accounting.Vendor> Vendors { get; set; }
        public DbSet<Accounting.SalesInvoice> SalesInvoices { get; set; }
        public DbSet<Accounting.SalesInvoiceLine> SalesInvoiceLines { get; set; }
        public DbSet<Accounting.SalesReturn> SalesReturns { get; set; }
        public DbSet<Accounting.SalesReturnLine> SalesReturnLines { get; set; }
        public DbSet<Accounting.PurchaseInvoice> PurchaseInvoices { get; set; }
        public DbSet<Accounting.PurchaseInvoiceLine> PurchaseInvoiceLines { get; set; }
        public DbSet<Accounting.AiVendorItemAlias> AiVendorItemAliases { get; set; }   // what the invoice reader learned (ai_invoice_reading_001.sql)
        public DbSet<Accounting.PurchaseReturn> PurchaseReturns { get; set; }
        public DbSet<Accounting.PurchaseReturnLine> PurchaseReturnLines { get; set; }
        public DbSet<Accounting.Receipt> Receipts { get; set; }
        public DbSet<Accounting.Payment> Payments { get; set; }
        public DbSet<Accounting.BankAccount> BankAccounts { get; set; }
        public DbSet<Accounting.MaintenanceSchedule> MaintenanceSchedules { get; set; }
        public DbSet<Accounting.MaintenanceRecord> MaintenanceRecords { get; set; }
        public DbSet<Accounting.CashBox> CashBoxes { get; set; }
        public DbSet<Accounting.BankReconciliation> BankReconciliations { get; set; }
        public DbSet<Accounting.BankReconciliationLine> BankReconciliationLines { get; set; }
        public DbSet<Accounting.AssetCategory> AssetCategories { get; set; }
        public DbSet<Accounting.FixedAsset> FixedAssets { get; set; }
        public DbSet<Accounting.AccountingFieldAudit> AccountingFieldAudits { get; set; }   // item 21: append-only
        public DbSet<Platform.SecurityAuditEntry> SecurityAuditLog { get; set; }   // GAPS §21 0.7/0.11: append-only
        public DbSet<Accounting.DepreciationRun> DepreciationRuns { get; set; }
        public DbSet<Accounting.DepreciationLine> DepreciationLines { get; set; }
        public DbSet<Accounting.FixedAssetAdjustment> FixedAssetAdjustments { get; set; }   // item 16 (SQL-92)
        public DbSet<Accounting.FixedAssetUsage> FixedAssetUsages { get; set; }
        public DbSet<Accounting.TaxCode> TaxCodes { get; set; }
        public DbSet<Accounting.VatReturn> VatReturns { get; set; }
        public DbSet<Accounting.EtaSettings> EtaSettings { get; set; }
        public DbSet<Accounting.YearEndClosing> YearEndClosings { get; set; }
        // ===== Inventory (Phase I0) =====
        public DbSet<Inventory.ItemCategory> ItemCategories { get; set; }
        public DbSet<Inventory.UnitOfMeasure> UnitsOfMeasure { get; set; }
        public DbSet<Inventory.Item> Items { get; set; }
        public DbSet<Inventory.UoMConversion> UoMConversions { get; set; }
        public DbSet<Inventory.ItemComponent> ItemComponents { get; set; }
        public DbSet<Inventory.ItemBarcode> ItemBarcodes { get; set; }
        public DbSet<Inventory.ItemImage> ItemImages { get; set; }   // storefront gallery (display only)
        public DbSet<Inventory.Warehouse> Warehouses { get; set; }
        public DbSet<Inventory.BinLocation> BinLocations { get; set; }
        public DbSet<Inventory.BinStock> BinStocks { get; set; }
        // Operations platform (POS) setup
        public DbSet<Pos.ActivityPreset> ActivityPresets { get; set; }
        public DbSet<Pos.ActivityPresetCapability> ActivityPresetCapabilities { get; set; }
        public DbSet<Pos.BranchCapability> BranchCapabilities { get; set; }
        public DbSet<Pos.BranchPosSetting> BranchPosSettings { get; set; }
        public DbSet<Loyalty.PointsMovement> PointsMovements { get; set; }   // HM-9 slice 2: loyalty points ledger (derived balance)
        public DbSet<Loyalty.GiftCard> GiftCards { get; set; }               // stored value — the card header (balance is derived)
        public DbSet<Loyalty.GiftCardMovement> GiftCardMovements { get; set; }   // the signed money ledger per card
        public DbSet<Pos.HyperPayToken> HyperPayTokens { get; set; }         // HM-10 slice A: hyper pay-idempotency keys (INSERT-keyed)
        public DbSet<Pos.DiningArea> DiningAreas { get; set; }
        public DbSet<Pos.KitchenStation> KitchenStations { get; set; }
        public DbSet<Pos.RestaurantTable> RestaurantTables { get; set; }
        public DbSet<Pos.PosMenuGroup> PosMenuGroups { get; set; }
        public DbSet<Pos.PosQuickItem> PosQuickItems { get; set; }
        public DbSet<Pos.PosOrder> PosOrders { get; set; }
        public DbSet<Pos.PosOrderLine> PosOrderLines { get; set; }
        public DbSet<Pos.PosPayment> PosPayments { get; set; }
        public DbSet<Pos.PosCoupon> PosCoupons { get; set; }                               // HM-26
        public DbSet<Pos.PosCouponRedemption> PosCouponRedemptions { get; set; }           // HM-26
        public DbSet<Pos.PosPromotion> PosPromotions { get; set; }                       // HM-12: retail promotion rules
        public DbSet<Pos.PosPromotionItem> PosPromotionItems { get; set; }               // HM-12: trigger/reward membership
        public DbSet<Pos.PosOrderLinePromotion> PosOrderLinePromotions { get; set; }     // HM-12: what fired, per sold line
        public DbSet<Pos.CustomerAddress> CustomerAddresses { get; set; }
        public DbSet<Pos.DeliveryZone> DeliveryZones { get; set; }
        public DbSet<Pos.Driver> Drivers { get; set; }
        public DbSet<Pos.Reservation> Reservations { get; set; }
        public DbSet<Pos.ModifierGroup> ModifierGroups { get; set; }
        public DbSet<Pos.ModifierOption> ModifierOptions { get; set; }
        public DbSet<Pos.ItemModifierGroup> ItemModifierGroups { get; set; }
        public DbSet<Pos.PosOrderLineModifier> PosOrderLineModifiers { get; set; }
        public DbSet<Pos.BranchItemSourcing> BranchItemSourcings { get; set; }
        public DbSet<Pos.PosSyncLog> PosSyncLogs { get; set; }
        public DbSet<Pos.PosSyncConflict> PosSyncConflicts { get; set; }
        public DbSet<Tasks.TaskItem> TaskItems { get; set; }   // TM-1: task management
        public DbSet<Tasks.TimesheetEntry> TimesheetEntries { get; set; }   // TM-3: timesheet
        public DbSet<Tasks.TaskLaborPost> TaskLaborPosts { get; set; }   // TM-4 / gap 14 0.6: what a task posted to its work order (tasks_tm4_labor_posts.sql)
        public DbSet<Tasks.TaskAutoRule> TaskAutoRules { get; set; }        // TM-7: auto-task rules
        public DbSet<Tasks.TaskAutoLog> TaskAutoLogs { get; set; }          // TM-7: dedupe log
        public DbSet<Tasks.TaskMatchSuggestion> TaskMatchSuggestions { get; set; }   // TM-9-ب: scheduled-task match candidates
        public DbSet<Pos.BranchPaymentMethod> BranchPaymentMethods { get; set; }
        public DbSet<Pos.BranchUserRole> BranchUserRoles { get; set; }
        public DbSet<Pos.PosTerminal> PosTerminals { get; set; }
        public DbSet<Pos.PosShift> PosShifts { get; set; }
        public DbSet<Inventory.ItemWarehouseSetting> ItemWarehouseSettings { get; set; }
        public DbSet<Inventory.PriceList> PriceLists { get; set; }
        public DbSet<Inventory.PriceListLine> PriceListLines { get; set; }
        public DbSet<Inventory.Promotion> Promotions { get; set; }
        public DbSet<Inventory.PriceChangeLog> PriceChangeLogs { get; set; }   // HM-4: bulk price-change audit
        public DbSet<Crm.Campaign> Campaigns { get; set; }
        public DbSet<Crm.Lead> Leads { get; set; }
        public DbSet<Crm.Opportunity> Opportunities { get; set; }
        public DbSet<Crm.CrmCustomField> CrmCustomFields { get; set; }
        public DbSet<Crm.CrmCustomFieldValue> CrmCustomFieldValues { get; set; }
        public DbSet<Crm.CrmAutomationRule> CrmAutomationRules { get; set; }
        public DbSet<Crm.Activity> Activities { get; set; }
        public DbSet<Crm.CrmUserRole> CrmUserRoles { get; set; }
        public DbSet<Crm.CrmAccount> CrmAccounts { get; set; }
        public DbSet<Crm.CrmContact> CrmContacts { get; set; }
        public DbSet<Crm.CrmPipeline> CrmPipelines { get; set; }
        public DbSet<Crm.CrmPipelineStage> CrmPipelineStages { get; set; }
        public DbSet<Crm.OpportunityProduct> OpportunityProducts { get; set; }
        public DbSet<Crm.CampaignMember> CampaignMembers { get; set; }
        public DbSet<Crm.CrmMarketingList> CrmMarketingLists { get; set; }
        public DbSet<Crm.CrmListMember> CrmListMembers { get; set; }
        public DbSet<Crm.CrmSlaPolicy> CrmSlaPolicies { get; set; }
        public DbSet<Crm.CrmTicket> CrmTickets { get; set; }
        public DbSet<Crm.CrmCall> CrmCalls { get; set; }
        public DbSet<Crm.CrmScoringRule> CrmScoringRules { get; set; }
        public DbSet<Crm.CrmSettings> CrmSettings { get; set; }
        // ---- Inventory Phase I1: stock ledger, costing & GL ----
        public DbSet<Inventory.StockMovement> StockMovements { get; set; }
        public DbSet<Inventory.StockBalance> StockBalances { get; set; }
        public DbSet<Inventory.StockCostLayer> StockCostLayers { get; set; }
        public DbSet<Inventory.InventoryReconcileLog> InventoryReconcileLogs { get; set; }
        public DbSet<Inventory.StockBatch> StockBatches { get; set; }
        public DbSet<Pos.FoodSafetyLog> FoodSafetyLogs { get; set; }
        public DbSet<Inventory.AutoReplenishConfig> AutoReplenishConfigs { get; set; }
        public DbSet<Inventory.StockSerial> StockSerials { get; set; }
        // ---- Inventory Phase I3: procurement ----
        public DbSet<Inventory.PurchaseOrder> PurchaseOrders { get; set; }
        public DbSet<Inventory.PurchaseOrderLine> PurchaseOrderLines { get; set; }
        public DbSet<Inventory.GoodsReceipt> GoodsReceipts { get; set; }
        public DbSet<Inventory.GoodsReceiptLine> GoodsReceiptLines { get; set; }
        // ---- Inventory Phase I4: sales ----
        public DbSet<Inventory.SalesOrder> SalesOrders { get; set; }
        // sales-rep routes and visits (deploy/sql/sales_rep_routes.sql) — the mobile "today's visits"
        public DbSet<Inventory.SalesRepRoute> SalesRepRoutes { get; set; }
        public DbSet<Inventory.SalesRepRouteStop> SalesRepRouteStops { get; set; }
        public DbSet<Inventory.SalesRepVisit> SalesRepVisits { get; set; }
        public DbSet<Inventory.SalesRepTarget> SalesRepTargets { get; set; }   // GAPS §19 phase 1: monthly targets
        // cheques under collection (deploy/sql/cheques_under_collection.sql)
        public DbSet<Accounting.ReceiptCheque> ReceiptCheques { get; set; }
        public DbSet<Inventory.SalesOrderLine> SalesOrderLines { get; set; }
        // GAPS §22 PHASE 1 (deploy/sql/store_web_orders.sql, SQL-119): the online store's orders, before staff accept them
        public DbSet<Inventory.StoreSetting> StoreSettings { get; set; }
        public DbSet<Inventory.StoreOrder> StoreOrders { get; set; }
        public DbSet<Inventory.StoreOrderLine> StoreOrderLines { get; set; }
        public DbSet<Inventory.Quotation> Quotations { get; set; }
        public DbSet<Inventory.QuotationLine> QuotationLines { get; set; }
        public DbSet<Inventory.DeliveryNote> DeliveryNotes { get; set; }
        public DbSet<Inventory.DeliveryNoteLine> DeliveryNoteLines { get; set; }
        // ---- Inventory Phase I6: transfers ----
        public DbSet<Inventory.StockTransfer> StockTransfers { get; set; }
        public DbSet<Inventory.StockTransferLine> StockTransferLines { get; set; }
        // ---- Inventory Phase I7: stock count ----
        public DbSet<Inventory.StockCount> StockCounts { get; set; }
        public DbSet<Inventory.StockCountLine> StockCountLines { get; set; }
        public DbSet<Inventory.StockWriteOff> StockWriteOffs { get; set; }
        public DbSet<Inventory.StockWriteOffLine> StockWriteOffLines { get; set; }
        // ---- Inventory Phase I9: landed cost ----
        public DbSet<Inventory.LandedCost> LandedCosts { get; set; }
        public DbSet<Inventory.LandedCostCharge> LandedCostCharges { get; set; }
        public DbSet<Inventory.ManufWorkOrder> ManufWorkOrders { get; set; }
        public DbSet<Inventory.ManufWorkOrderComponent> ManufWorkOrderComponents { get; set; }
        public DbSet<Inventory.ManufWorkCenter> ManufWorkCenters { get; set; }
        public DbSet<Inventory.ManufRoutingOp> ManufRoutingOps { get; set; }
        public DbSet<Inventory.ManufPlan> ManufPlans { get; set; }
        public DbSet<Inventory.ManufPlanDemand> ManufPlanDemands { get; set; }
        public DbSet<Inventory.ManufWorkOrderLabor> ManufWorkOrderLabor { get; set; }
        public DbSet<Inventory.InventorySettings> InventorySettings { get; set; }
        public DbSet<Inventory.InventoryUserRole> InventoryUserRoles { get; set; }
        public DbSet<Inventory.InventoryApproval> InventoryApprovals { get; set; }
        public DbSet<Inventory.OpeningBalance> OpeningBalances { get; set; }
        public DbSet<Inventory.OpeningBalanceControl> OpeningBalanceControls { get; set; }
        public DbSet<Inventory.IntegrityCheckRun> IntegrityCheckRuns { get; set; }

    }
}
