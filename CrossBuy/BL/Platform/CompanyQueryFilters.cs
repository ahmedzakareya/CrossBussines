using CrossBuy.Models.Context.Accounting;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Crm;
using CrossBuy.Models.Context.Inventory;
using CrossBuy.Models.Context.Platform;
using CrossBuy.Models.Context.Construction;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform
{
    // Stage 1 Batch B / B2 — the pilot EF global query filters.
    //
    // Twelve entities, named one at a time. Deliberately NOT a loop over "every entity with a CompanyID
    // property": the instruction is not to apply filters blindly, and B1 established that 128 further entities
    // carry a direct CompanyID while being unsafe or unclassified. A reflection sweep would silently enrol every
    // one of them the moment someone adds a property — including the ones B1 excluded for cause.
    //
    // WHAT A FILTER HERE DOES AND DOES NOT DO
    //
    //   * It rewrites every LINQ read of that entity, including reads inside Include() and inside code that has
    //     never heard of BusinessContext. That is the point: the ~1,100 hand-written `.Where(x => x.CompanyID ==
    //     companyId)` predicates become a floor rather than the only defence.
    //   * It does NOT filter writes. An Update/Delete of a tracked entity is a write-side concern — B4.
    //   * It does NOT apply to raw SQL. `SqlQueryRaw<T>` scalars are never filtered, and a `FromSql` composes the
    //     filter as an OUTER predicate. B1 verified that ZERO raw SQL touches any of these twelve; B5 re-verifies.
    //   * It reads ICompanyScopeHolder ONLY — never IBusinessContextAccessor, because that accessor queries
    //     Employee to resolve the company, so reading it from a filter would be circular. The holder is reached
    //     THROUGH the executing CrossDbContext (`db.CompanyScope`), which is what makes the value per-request:
    //     see the CompanyScope property comment, and the model-cache test that proves it.
    //
    // THE THREE OUTCOMES, in the order the predicate reads them:
    //
    //   1. a cross-company bypass is in force  -> unfiltered. The four flows B1 found (dispatch worker,
    //      notification dedup, monitor elevated view, and — pinned, not unrestricted — the storefront) hold an
    //      authorized, audited grant. See ADR-023.
    //   2. the scope has a company             -> that company's rows only.
    //   3. the scope has NO company            -> NOTHING. FilterCompanyId is 0, which is not a company id any
    //      row can hold, so `WHERE CompanyID = 0` matches nothing. An unresolved scope reads nothing rather than
    //      everything. Fail closed — see ICompanyScopeHolder.FilterCompanyId for why it is a 0 and not a null
    //      check (EF evaluated `.Value` eagerly and threw).
    //
    // WHY OUTCOME 3 IS `false` AND NOT "unfiltered"
    //
    // An unresolved scope means the request could not establish who it is. The two available answers are "show
    // nothing" and "show everything"; only one of them is a security control. It is the same decision as Batch A's
    // removal of the company-1 fallback: absence must not resolve to a convenient value.
    //
    // The cost is real and is stated rather than hidden: a request that fails to resolve a company now shows an
    // EMPTY grid where it used to show company 1's data. CompanyScopeMiddleware exists to make that case rare
    // (it resolves the scope for every authenticated request before any controller runs), and it logs a Warning
    // naming the request when an authenticated request cannot resolve one — so an empty grid has a log line
    // beside it rather than being a silent mystery.
    public static class CompanyQueryFilters
    {
        // The twelve, as the report must list them. Referenced by the B2 verification test so the code and the
        // report cannot drift.
        public static readonly string[] PilotEntities =
        {
            nameof(JournalEntry), nameof(SalesInvoice), nameof(PurchaseInvoice), nameof(Customer),
            nameof(Item), nameof(Warehouse), nameof(Quotation), nameof(Lead), nameof(Opportunity),
            nameof(CrmAccount), nameof(BusinessEvent), nameof(Notification),
            nameof(Tag), nameof(TagAssignment),
            // HR0 (2026-11-11): the HR set-up tables, shared by every company until now.
            nameof(Hierarchical), nameof(JobTitle), nameof(LeaveTypes), nameof(Policies),
            nameof(LeavePolicies), nameof(AttendancePolicies), nameof(SalaryPolicies),
            // sales-rep routes and visits (2026-11-18): a rep's plan and day are their company's alone
            nameof(SalesRepRoute), nameof(SalesRepRouteStop), nameof(SalesRepVisit),
            // cheques under collection (2026-11-19)
            nameof(CrossBuy.Models.Context.Accounting.ReceiptCheque),
            // item 21: the accounting change log (2026-12-15) — each company sees only its own history
            nameof(CrossBuy.Models.Context.Accounting.AccountingFieldAudit),
            // R7: company financial policy is protected on both read and write paths.
            nameof(ConstructionBudgetPolicy),
            nameof(ConstructionBudgetVersion), nameof(ConstructionBudgetLine),
            nameof(PurchaseOrderInvoiceLink),
            nameof(PurchaseOrderInvoiceLineLink),
            nameof(ConstructionOrderAllocation), nameof(ConstructionOrderAllocationLine),
            nameof(ConstructionCommitmentReservation), nameof(ConstructionCommitmentRelease),
            nameof(ConstructionBudgetExceptionRequest), nameof(ConstructionBudgetExceptionDecision), nameof(ConstructionBudgetExceptionConsumption),
            nameof(ConstructionPurchaseDraft),
            nameof(ConstructionPurchaseApprovalRequest),
            nameof(ConstructionPurchaseAdmission),
            nameof(ConstructionActualCostAllocation), nameof(ConstructionActualCostAllocationLine),
            nameof(ConstructionStructureSettings), nameof(WbsNode),
            nameof(ConstructionCostCode), nameof(ConstructionSite),
            // §7 item 3: the rest of CRM
            nameof(Campaign),
            nameof(Activity),
            nameof(CrmPipeline),
            nameof(CrmPipelineStage),
            nameof(OpportunityProduct),
            nameof(CrmContact),
            nameof(CampaignMember),
            nameof(CrmMarketingList),
            nameof(CrmListMember),
            nameof(CrmSlaPolicy),
            nameof(CrmTicket),
            nameof(CrmCall),
            nameof(CrmScoringRule),
            nameof(CrmSettings),
            nameof(CrmLeadInsight),
            nameof(CrmAutomationRun),
            nameof(CrmAutomationRule),
            nameof(CrmTerritory),
            nameof(CrmTerritoryMember),
            nameof(CrmWebSubmission),
            nameof(CrmCustomField),
            nameof(CrmCustomFieldValue),
            nameof(CrmStageRequirement),
            nameof(CrmOpportunityContact),
            nameof(CrmDiscountLimit),
            nameof(CrmDiscountApproval),
            nameof(CrmQuota),
            nameof(CrmDealForecast),
            nameof(CrmForecastSubmission),
            nameof(CrmConsent),
            nameof(CrmMerge),
            nameof(CrmDuplicateDismissal),
            nameof(CrmConversation),
            nameof(CrmConversationMessage),
            nameof(CrmSegment),
            nameof(CrmSegmentMember),
            nameof(CrmJourney),
            nameof(CrmJourneyMember),
            nameof(CrmJourneyEvent),
            nameof(CrmSequence),
            nameof(CrmSequenceStep),
            nameof(CrmSequenceEnrollment),
            nameof(CrmSequenceEvent),
            nameof(CrmBooking),
            nameof(CrmKbArticle),
            nameof(CrmTicketMessage),
            // p136 (2026-12-26): a patient's home readings, entered on the patient portal
            nameof(CrossBuy.Models.Context.Hospital.HospitalHomeReading),
            // p137 (2026-12-27): one patient's home-reading alert limits, set by a doctor
            nameof(CrossBuy.Models.Context.Hospital.HospitalHomeReadingLimit),
            // sg108 (2026-12-27): the backup restore drills and the company's drill interval (one row per company)
            nameof(CrossBuy.Models.Context.Hospital.HospitalRestoreDrill),
            nameof(CrossBuy.Models.Context.Hospital.HospitalRestoreDrillSettings),
            // sg111 (2026-12-27): the corrections of a verified lab result
            nameof(CrossBuy.Models.Context.Hospital.HospitalLabCorrection),
            // D1 (2026-12-28): a patient's code-status decisions and the company's code-status settings (one row per company)
            nameof(CrossBuy.Models.Context.Hospital.HospitalCodeStatus),
            nameof(CrossBuy.Models.Context.Hospital.HospitalCodeStatusSettings),
            // sg115 (2026-12-28): bags of a mother's expressed milk for her baby, and the company's milk storage hours
            nameof(CrossBuy.Models.Context.Hospital.HospitalMilkBag),
            nameof(CrossBuy.Models.Context.Hospital.HospitalMilkSettings),
            // D2 (2026-12-28): the company's outages (the downtime re-entry)
            nameof(CrossBuy.Models.Context.Hospital.HospitalDowntimeEpisode),
            // AI plan phase 1 (2026-12-29): the visit's suggestion decisions and the company's suggestion settings
            nameof(CrossBuy.Models.Context.Hospital.HospitalSuggestionDecision),
            nameof(CrossBuy.Models.Context.Hospital.HospitalSuggestionSettings),
            nameof(CrossBuy.Models.Context.Hospital.HospitalSuggestionEvaluation),   // AI plan phase 2: the model's measuring runs
            nameof(CrossBuy.Models.Context.Hospital.HospitalSuggestionClinicOff),   // AI plan phase 3: the clinics with no suggestions, and what was offered
            nameof(CrossBuy.Models.Context.Hospital.HospitalSuggestionShown),
            nameof(CrossBuy.Models.Context.Hospital.HospitalShiftCount),   // SQL-205: the counts of the cashiers' drawers
            nameof(CrossBuy.Models.Context.Hospital.HospitalDrugPairReference),   // SQL-207: the outside interaction list a hospital loaded
        };

        // The pilot membership test, used by B4's write guard so the read filter and the write guard cover exactly
        // the same twelve entities. Two lists would drift, and a write guard on an entity with no read filter (or
        // the reverse) would be a half-isolated entity — the most confusing possible state.
        public static bool IsPilotEntity(string clrTypeName)
            => Array.IndexOf(PilotEntities, clrTypeName) >= 0;

        // WRITE-GUARD MEMBERSHIP, DERIVED FROM THE MODEL RATHER THAN RESTATED (2026-11-10, TAB-0 ruling).
        //
        // The guard used to ask IsPilotEntity(name) over the hand-written array above, and the two halves of
        // isolation drifted apart exactly as that array's own comment feared. By today the MODEL carried a
        // query filter on 65 entity types while the array listed 35: the whole Construction pack and the two
        // purchase-order invoice links declare HasQueryFilter beside their own entity, so they were READ
        // filtered and SILENTLY SKIPPED by the write guard. An entity nobody can read across companies but
        // anybody can write across companies is the half-isolated state the comment above calls the most
        // confusing possible state - and it had been true for 30 entities.
        //
        // Deriving membership from the model makes that drift impossible: whatever the model filters is
        // guarded, by construction. GetQueryFilter() reads metadata on a model EF builds once and caches,
        // so the write guard's per-entry hot path stays a field read.
        // The company column of a filtered entity. Most spell it CompanyID; 32 filtered ones spell it CompanyId (census in
        // CrmCompanyFilterTests). The
        // write guard used to look for "CompanyID" only and, finding nothing, SKIPPED the entity: read-filtered and
        // write-unguarded, the half-isolated state IsGuarded exists to prevent. Both spellings, exactly.
        public static Microsoft.EntityFrameworkCore.Metadata.IReadOnlyProperty? CompanyProperty(
            Microsoft.EntityFrameworkCore.Metadata.IReadOnlyEntityType entityType)
            => entityType.FindProperty("CompanyID") ?? entityType.FindProperty("CompanyId");

        public static bool IsGuarded(Microsoft.EntityFrameworkCore.Metadata.IEntityType entityType)
        {
            ArgumentNullException.ThrowIfNull(entityType);
            if (entityType.GetQueryFilter() == null) return false;
            foreach (var (entity, _) in GuardExclusions)
                if (string.Equals(entity, entityType.ClrType.Name, StringComparison.Ordinal)) return false;
            return true;
        }

        // Filtered on READ but deliberately NOT guarded on WRITE. (It was empty until §7 item 3.) The point of
        // having it: an entry here is a recorded decision carrying its reason, which is what the previous
        // arrangement could not distinguish from someone forgetting. Anything added here has to say why the
        // write path is safe without the guard.
        public static readonly (string Entity, string Reason)[] GuardExclusions =
        {
            // §7 item 3 (2026-12-17). TaskItem's filter hides soft-deleted tasks (TaskDeletion); it is NOT a company
            // filter. The guard used to skip it only by accident (it looked for "CompanyID"; TaskItem has CompanyId).
            // Once the guard reads either spelling, that accident must become this stated decision, or every task
            // write would start being company-checked as a side effect. Company-guarding tasks is a separate change.
            ("TaskItem", "its query filter hides soft-deleted rows; it is not a company filter"),
        };

        // Entities that carry a CompanyID but are deliberately NOT filtered, with the reason in one word. The
        // full reasoning is in Stage-001-B1-Entity-Isolation-Classification.md; this list exists so a B2 test can
        // assert that none of them acquired a filter by accident.
        public static readonly (string Entity, string Reason)[] DeliberatelyUnfiltered =
        {
            ("StockBalance",           "FromSqlInterpolated UPDLOCK/HOLDLOCK — the sole-writer overselling guard"),
            ("Employee",               "the company is resolved FROM it — filtering is circular"),
            ("AccountingUserRole",     "read to decide permission, and for another company's audience"),
            ("InventoryUserRole",      "read to decide permission, and for another company's audience"),
            ("CrmUserRole",            "read to decide permission"),
            ("BranchUserRole",         "no CompanyID at all; read before any context exists"),
            ("Companies",              "cross-company administration and the worker company scope"),
            ("Branch",                 "validated before a context exists"),
            ("BusinessEventDispatch",  "a QUEUE claimed across every company in one atomic statement"),
            ("FiscalPeriod",           "no CompanyID column — periods may be global (risk R12)"),
            ("CrmWebForm", "an anonymous web-form request names only its PublicKey; the company is resolved FROM this row"),
            ("CrmChannel", "web chat and the WhatsApp webhook name only the PublicKey; the company is resolved FROM this row"),
            ("CrmBookingLink", "the booking page and calendar feed name only a key or token; the company is resolved FROM this row"),
            ("CrmTicketSurvey", "the CSAT link names only its token; the company is resolved FROM this row"),
            // GAPS §22 PHASE 1. The anonymous checkout writes the order under the read-only PublicCompanyRead scope, which
            // may write no guarded entity; the row is the intake, like CrmWebForm's. Its company is the pinned store
            // company, set by StoreOrderService and never by the request, and every read names CompanyID explicitly.
            ("StoreOrder", "the anonymous checkout writes it under the read-only public scope; the company is the pinned store company"),
            ("StoreSetting", "read by the anonymous checkout under the public scope; keyed by the pinned store company"),
        };

        // Applies the pilot filters.
        //
        // `db` is the context whose OnModelCreating is running, and every predicate below reads
        // `db.CompanyScope` rather than a holder passed in as a value. EF Core builds the model ONCE per context
        // type and caches it, but it re-evaluates filter subexpressions rooted at the executing DbContext, so
        // this indirection is what makes each request see its own company. Passing the holder directly compiled
        // the FIRST request's holder into the cached model and filtered the whole process to that one company —
        // a silent cross-tenant leak, caught by
        // Stage1QueryFilterTests.Two_contexts_sharing_the_cached_model_are_filtered_by_their_own_scope.
        public static void Apply(ModelBuilder builder, CrossBuy.Models.Context.CrossDbContext db)
        {
            ArgumentNullException.ThrowIfNull(db);

            // ---- Accounting (4) -------------------------------------------------------------------------
            // JournalEntry is the GL header written by JournalEntryService, our sole GL writer. The filter is a
            // READ control; it does not touch posting. AccountingApiController's `int companyId = 1` tampering
            // vector (Hotfix A.1) reads Journals/TrialBalance/Ledger through these entities, so the filter
            // incidentally narrows those reads to the caller's own company — reported in B2, NOT claimed as the
            // hotfix, which is about authorization.
            builder.Entity<JournalEntry>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);

            builder.Entity<SalesInvoice>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);

            builder.Entity<PurchaseInvoice>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);

            builder.Entity<Customer>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);

            // ---- Inventory (3) --------------------------------------------------------------------------
            // Item is read by the ANONYMOUS storefront, which has no BusinessContext. It is filtered anyway:
            // the storefront takes PublicCompanyRead, which PINS the scope to Store:StoreCompanyId and leaves
            // the filter fully in force (AllowsCrossCompany is false for that kind). So the catalogue reads
            // exactly one configured company through the same predicate as everyone else — it is not an
            // exception to the filter, it is a caller of it.
            builder.Entity<Item>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);

            builder.Entity<Warehouse>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);

            // HR0 (2026-11-11): the organisation tree, job titles, leave types and the policy groups with their
            // leave / attendance / salary policies. Until now every company read and edited the same rows. A row
            // with no company (CompanyID null — orphans of deleted or test companies) is seen by no company.
            builder.Entity<Hierarchical>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<JobTitle>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<LeaveTypes>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<Policies>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<LeavePolicies>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<AttendancePolicies>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<SalaryPolicies>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);

            // Sales-rep routes, their stops and the visits (2026-11-18).
            builder.Entity<SalesRepRoute>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<SalesRepRouteStop>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<SalesRepVisit>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            // A customer's cheque under collection (2026-11-19).
            builder.Entity<CrossBuy.Models.Context.Accounting.ReceiptCheque>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            // The accounting change log (item 21): a company's history is its own.
            builder.Entity<CrossBuy.Models.Context.Accounting.AccountingFieldAudit>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);

            // Quotation holds ZERO rows live, so it is the one pilot entity where the filter cannot change any
            // existing read. It is also already onboarded to the event registry by the parallel team.
            builder.Entity<Quotation>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);

            // ---- CRM (3) --------------------------------------------------------------------------------
            // CrmAccessService.TeamOwnerIdsAsync walks Hierarchical (NOT filtered — no CompanyID, and it is the
            // org-resolution substrate) and then reads these three. The team resolution is unaffected; the
            // records it resolves to are now company-scoped as well.
            builder.Entity<Lead>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);

            builder.Entity<Opportunity>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);

            builder.Entity<CrmAccount>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);

            // SYSTEM-GAPS §7 item 3 (2026-12-17): the rest of CRM. Until now ~50 CRM tables relied on a hand-written
            // CompanyID predicate in every query. Generated from Models/Context/Crm, one line each, never a loop. Four
            // key tables stay unfiltered (DeliberatelyUnfiltered): the anonymous doors resolve the company FROM them
            // and then pin the scope (CrmPublicScope). CrmUserRole stays unfiltered (permission). Each entity spells
            // its column as its model does; the write guard reads either spelling (CompanyProperty).
            builder.Entity<Campaign>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<Activity>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmPipeline>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmPipelineStage>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<OpportunityProduct>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmContact>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<CampaignMember>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmMarketingList>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmListMember>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmSlaPolicy>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmTicket>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmCall>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmScoringRule>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmSettings>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmLeadInsight>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmAutomationRun>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmAutomationRule>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmTerritory>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmTerritoryMember>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmWebSubmission>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmCustomField>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmCustomFieldValue>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmStageRequirement>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmOpportunityContact>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmDiscountLimit>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmDiscountApproval>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmQuota>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmDealForecast>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmForecastSubmission>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmConsent>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmMerge>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmDuplicateDismissal>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmConversation>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmConversationMessage>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmSegment>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmSegmentMember>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmJourney>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmJourneyMember>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmJourneyEvent>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmSequence>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmSequenceStep>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmSequenceEnrollment>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmSequenceEvent>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmBooking>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmKbArticle>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrmTicketMessage>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);

            // ---- Platform (2) ---------------------------------------------------------------------------
            // BusinessEvent is read by the dispatch worker BY ID across every company. That flow holds
            // PlatformDispatch (ADR-023); without it this filter would make the worker mark healthy rows Failed.
            // BusinessEventDispatch — the queue itself — is NOT filtered, deliberately.
            builder.Entity<BusinessEvent>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyID == db.CompanyScope.FilterCompanyId);

            // Notification is the only pilot entity with a NULLABLE CompanyID, and the only one whose predicate
            // needed a documented decision first. NULL = owned by no company = invisible to a company-scoped
            // request; never inferred to belong to the reader. See NotificationCompanyPolicy and
            // docs/platform/Stage-001-B3-Notification-Company-Policy.md.
            builder.Entity<Notification>().HasQueryFilter(NotificationCompanyPolicy.QueryFilter(db));
            builder.Entity<Tag>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany || e.CompanyID == db.CompanyScope.FilterCompanyId);
            builder.Entity<TagAssignment>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany || e.CompanyID == db.CompanyScope.FilterCompanyId);

            // ---- Hospital (3) ---------------------------------------------------------------------------
            // p136: home readings. Both portals pin the company scope (ForExternalPortal) and the doctor's screens run
            // in the employee's scope, so every read here already names one company; the services ALSO compare
            // CompanyId explicitly (layered guard).
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalHomeReading>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            // p137: the alert limits, read with the readings (the same scopes) and set on the doctor's trend
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalHomeReadingLimit>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);

            // D1: the code status. Read on the staff screens (the employee's scope) and never on a portal; written by a doctor
            // on the patient's file and moved only by a patient merge. The service ALSO compares CompanyId (layered guard).
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalCodeStatus>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalCodeStatusSettings>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            // D2: the outages. Read on the downtime screen and its checklist (the employee's scope), recorded by a manager. The
            // service ALSO compares CompanyId (layered guard).
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalDowntimeEpisode>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            // AI plan phase 1: the visit's suggestion decisions and the suggestion settings. Read and written on the visit
            // screen and the order-sets screen (the employee's scope); the service ALSO compares CompanyId (layered guard).
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalSuggestionDecision>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalSuggestionSettings>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            // AI plan phase 2: the model's measuring runs, written and read on the order-sets screen by a manager
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalSuggestionEvaluation>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            // AI plan phase 3: written on the visit and the order-sets screens, read on the measuring screen
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalSuggestionClinicOff>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalSuggestionShown>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);

            // SQL-207: written and read by the drug safety and pharmacy services only, in the employee's scope
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalDrugPairReference>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);

            // SQL-205: written and read by the cashier shift service only, in the employee's scope
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalShiftCount>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);

            // sg108: restore drills and their interval. Read and written only on the downtime screen (the employee's
            // scope) and in the Hospital.RestoreDrills report; the service and the document owner ALSO compare CompanyId.
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalRestoreDrill>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalRestoreDrillSettings>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);

            // sg115: breast-milk bags and their storage hours. Read and written on the neonatal screen (the employee's
            // scope), in the HIMSS measure and on the bag's label; never on a portal. The service ALSO compares CompanyId.
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalMilkBag>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalMilkSettings>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);

            // sg111: the corrections of a verified lab result. Written on the lab order screen (the employee's scope), read
            // there, in the patient file and the consultation, and on the patient portal (which pins the company scope);
            // every read ALSO compares CompanyId.
            builder.Entity<CrossBuy.Models.Context.Hospital.HospitalLabCorrection>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany
                || e.CompanyId == db.CompanyScope.FilterCompanyId);
        }
    }
}
