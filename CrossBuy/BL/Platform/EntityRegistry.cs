using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Platform
{
    // Platform Kernel (ADR-002) — the concrete registry. The definition table is static and frozen; the
    // per-type search / resolve queries are lifted verbatim from TM-2 TaskLinkResolver so the record
    // picker behaves exactly as before promotion.
    //
    // Capability flags describe what is WIRED today, not what is theoretically possible: they flip on
    // per entity as each one is onboarded, which keeps the registry from over-promising to callers that
    // gate on them (ITimelineProjectionService rejects an entity whose SupportsTimeline is false).
    public class EntityRegistry : IEntityRegistry
    {
        public const int SearchTake = 20;

        private readonly CrossDbContext _db;
        /// Step 4 (restricted files): the hospital's access service, so a patient the caller may not open is picked and
        /// labelled by its MRN only. Optional so the registry still builds where no hospital is wired; then every hospital
        /// patient is treated as hidden (fails closed). Only the HospitalPatient and HospitalOrthoCase branches read it.
        private readonly CrossBuy.BL.IHospitalAccessService? _hospitalAccess;
        public EntityRegistry(CrossDbContext db, CrossBuy.BL.IHospitalAccessService? hospitalAccess = null) { _db = db; _hospitalAccess = hospitalAccess; }

        /// The files hidden from this caller; null when they cannot be told apart (no access service): treat all as hidden.
        private async Task<int[]?> HiddenPatientsAsync(BusinessContext context, CancellationToken ct)
            => _hospitalAccess == null ? null : (await CrossBuy.BL.Hospital.HospitalNameMask.ForAsync(_db, _hospitalAccess, context, ct)).Hidden;

        /// The record picker over hospital patients: a hidden file is found by its exact MRN only and shown by the mask's words.
        private async Task<List<(int Id, string Label)>> HospitalPatientRowsAsync(BusinessContext context, string term, bool any, CancellationToken ct)
        {
            var hidden = await HiddenPatientsAsync(context, ct);
            bool all = hidden == null;
            var h = hidden ?? Array.Empty<int>();
            int companyId = context.CompanyId;
            var rows = await _db.HospitalPatients.AsNoTracking()
                .Where(p => p.CompanyId == companyId && p.IsActive && (any || ((all || h.Contains(p.ID)) ? p.Mrn == term : (p.Mrn.Contains(term) || p.Name.Contains(term) || p.NameEn.Contains(term)))))
                .OrderByDescending(p => p.ID).Take(SearchTake)
                .Select(p => new { p.ID, p.Mrn, p.Name }).ToListAsync(ct);
            return rows.Select(p => (p.ID, p.Mrn + " — " + (all || h.Contains(p.ID) ? CrossBuy.BL.Hospital.HospitalNameMask.Ar : p.Name))).ToList();
        }

        // ---- canonical entity codes (frozen vocabulary) ----
        public const string SalesInvoice = "SalesInvoice";
        public const string PurchaseInvoice = "PurchaseInvoice";   // slice 2
        public const string Quotation = "Quotation";               // slice 3 (Stage 0)
        public const string SalesReturn = "SalesReturn";           // the credit note
        public const string PurchaseOrder = "PurchaseOrder";    // inventory document
        public const string GoodsReceipt = "GoodsReceipt";     // inventory document
        public const string SalesOrder = "SalesOrder";       // inventory document
        public const string DeliveryNote = "DeliveryNote";     // inventory document
        public const string StockTransfer = "StockTransfer";    // inventory document
        public const string StockCount = "StockCount";       // inventory document
        public const string StockWriteOff = "StockWriteOff";    // inventory document
        public const string LandedCost = "LandedCost";       // inventory document
        public const string PurchaseReturn = "PurchaseReturn";     // the debit note
        public const string Receipt = "Receipt";                   // سند قبض من عميل
        public const string Payment = "Payment";                   // سند دفع لمورد
        public const string JournalEntry = "JournalEntry";         // slice 3 (Stage 0)
        public const string CrmTicket = "CrmTicket";               // call centre / support desk
        public const string Customer = "Customer";
        public const string Supplier = "Supplier";
        public const string ManufWorkOrder = "ManufWorkOrder";
        public const string PosOrder = "PosOrder";
        public const string Employee = "Employee";
        public const string Project = "Project";
        public const string ProjectBilling = "ProjectBilling";   // المستخلص - the ProgressBilling document
        public const string Item = "Item";

        // Tasks & Calendar integration (TAB 4). Onboarded so a task and a calendar event can carry a
        // timeline, comments, mentions and files, and so their business events can be validated against
        // this registry — RecordAsync throws on an unknown code, so registration is what makes the
        // already-defined Task.* / CalendarEvent.* contracts publishable at all.
        public const string Task = "Task";
        public const string CalendarEvent = "CalendarEvent";
        // Hospital: a room is a collaboration subject from day one: the ward talks about it, mentions
        // people on it and gets notified through the Communication Platform like any other record.
        public const string HospitalRoom = "HospitalRoom";
        // Hospital H2: the care team discusses a patient on the patient's file.
        public const string HospitalPatient = "HospitalPatient";
        public const string HospitalRadOrder = "HospitalRadOrder";
        public const string HospitalOrthoCase = "HospitalOrthoCase";   // dental p1: ortho progress photos, files only
        public const string HospitalConsent = "HospitalConsent";   // H60: a signed consent, files only (its signature)
        public const string HospitalCall = "HospitalCall";         // H176: an internal call, files only (its recordings)
        public const string HospitalSnomedImport = "HospitalSnomedImport";   // SQL-162: a SNOMED CT map import, files only (its CSV)
        public const string HospitalSnomedDxImport = "HospitalSnomedDxImport";   // SQL-164: a diagnosis catalogue SNOMED CT import, files only (its CSV)
        public const string HospitalRestoreDrill = "HospitalRestoreDrill";   // sg108 (SQL-190): a backup restore drill, files only (its evidence)
        // Hospital record conversations (owner 2026-11-24): every record the care team works on carries one
        public const string HospitalEncounter = "HospitalEncounter";
        public const string HospitalLabOrder = "HospitalLabOrder";
        public const string HospitalBill = "HospitalBill";
        public const string HospitalEstimate = "HospitalEstimate";
        public const string HospitalLabour = "HospitalLabour";
        public const string HospitalPregnancy = "HospitalPregnancy";
        public const string HospitalRehabEpisode = "HospitalRehabEpisode";
        public const string HospitalMorgueCase = "HospitalMorgueCase";
        // Tasks Hub step 4: work the hospital does becomes tasks; a task points back at these records.
        public const string HospitalConsultRequest = "HospitalConsultRequest";
        public const string HospitalDispense = "HospitalDispense";
        public const string PosShift = "PosShift";
        public const string DailySiteReport = "DailySiteReport";
        // §28/§28b: chat files on the document platform, owned by their conversation (ChatDocumentOwnerResolvers)
        public const string ChatMessageFile = "ChatMessageFile";
        public const string ChatGroupPicture = "ChatGroupPicture";
        public const string BankReconciliation = "BankReconciliation";   // a bank statement reconciliation (Accounting)
        public const string FixedAsset = "FixedAsset";               // a fixed asset (Accounting)   // construction: the site engineer's daily report
        public const string HospitalReferral = "HospitalReferral";
        public const string HospitalAdmission = "HospitalAdmission";   // Tasks hub §9.31: an inpatient stay, event source and task link only
        public const string HospitalPreauth = "HospitalPreauth";       // Tasks hub §9.31: an insurance pre-authorization request
        public const string HospitalClaimBatch = "HospitalClaimBatch"; // Tasks hub §9.34: a payer's monthly claim batch
        public const string VatReturn = "VatReturn";   // Tasks hub §9.37: a filed VAT return awaiting settlement
        public const string VatPeriod = "VatPeriod";   // Tasks hub §9.37: a tax period with no return yet; id = its first day as yyyyMMdd
        public const string PosSyncConflict = "PosSyncConflict";   // Tasks hub §9.38: an offline order that replayed with a conflict
        public const string FiscalPeriod = "FiscalPeriod";         // Tasks hub §9.39: an accounting period to close
        public const string CrmConversation = "CrmConversation";   // Tasks hub §9.41: an inbox conversation awaiting our reply
        public const string TaskRecurrence = "TaskRecurrence";     // Tasks hub §10.2: a recurring-task definition (its occurrences link to it)
        public const string TaskRequest = "TaskRequest";           // Tasks hub §10.15: a request made through the request form (its task links to it)

        /// The Tasks module's OWN source entities: a task linked to one of them is governed by the task's own row rule
        /// alone. The link names a setting or a request of the Tasks module itself, which hides nothing the task does not
        /// already show; its id is never a task id. One list, read by TasksAccessService and the Tasks permission adapter.
        public static bool IsTasksOwnEntity(string? code)
            => string.Equals(code, TaskRecurrence, StringComparison.Ordinal) || string.Equals(code, TaskRequest, StringComparison.Ordinal);
        public const string StockBatch = "StockBatch";             // Tasks hub §9.44: a dated batch with stock left, close to its expiry
        public const string JobApplication = "JobApplication";   // HR recruitment: an applicant, files only (2026-11-08)

        // Stage 2A Batch A. The grant store becomes an event PRODUCER: IPlatformGrantWriter records
        // Created / Revoked / ValidityChanged. RecordAsync validates EntityCode against this registry and
        // throws on an unknown code, so onboarding the code is what makes the events possible at all.
        public const string PlatformRoleAssignment = "PlatformRoleAssignment";

        // The failed-dispatch incident. Registered so the event monitor can carry a RESOLUTION RECORD:
        // what was wrong, what was done, by whom, with the screenshots that prove it.
        public const string PlatformEvent = "PlatformEvent";

        // ---- STAGE 2 CONVERGENCE: identity imported from the programme line -------------------
        //
        // SEVEN CODES, AND NOTHING ELSE OF THEM. These are the entity codes the programme history
        // already persisted, brought over as IDENTITY ONLY so that both lines mean the same thing by
        // the same string. RecordAsync validates an event prefix against this registry and throws on an
        // unknown code, so the code has to exist before any later stage can emit its events - and it
        // must exist with the SAME spelling the programme line already wrote into its BusinessEvents.
        //
        // THE EntityDefinition OBJECTS ARE DELIBERATELY NOT IMPORTED. A const is inert; a definition
        // carries capability flags that are not. Three of the programme definitions - CrmAccount, Lead
        // and Opportunity - set SupportsTimeline true, and TimelineEventPresenter here has no arm for
        // any of them, so registering them now would strand TimelineProjection dispatch rows on every
        // emission. The other four are inert today but belong with the stage that can exercise them.
        // Each definition arrives with its own stage, against a presenter that can render it.
        public const string CrmAccount = "CrmAccount";
        public const string Lead = "Lead";
        public const string Opportunity = "Opportunity";
        public const string EmployeeRequest = "EmployeeRequest";
        public const string LeaveRequest = "LeaveRequest";
        public const string InventoryApproval = "InventoryApproval";
        public const string ProjectMilestone = "ProjectMilestone";

        // ---- permission scope keys — routed by IPlatformPermissionProvider ----
        public const string ScopeAccounting = "Accounting";
        public const string ScopeInventory = "Inventory";
        public const string ScopePos = "Pos";

        public const string ScopeCrm = "Crm";
        // Slice 2: manufacturing has no RBAC service of its own — its screens live in InventoryController and
        // are governed by inventory roles. The scope is separate anyway so manufacturing policy can diverge
        // later without touching the inventory entities; today the adapter delegates to inventory.
        public const string ScopeManufacturing = "Manufacturing";

        // ---- Stage 1 Batch C: the four scopes that had no access service ----
        //
        // The comment that used to sit here said HR and Projects "authorize on authenticated + same company
        // only", and that tightening them "needs its own slice with a real access service". This is that
        // slice. Each of these four now has a session-free, context-aware IModuleAccessService and a
        // PlatformPermissionProvider adapter.
        //
        // These strings are also the `Scope` column of PlatformRoleAssignments — one authoritative registry
        // for both, so a role row and an access service cannot disagree about what a module is called. An
        // industry pack (Hospital, Hotel) adds a constant here plus ROWS; it never adds a role table.
        public const string ScopeHr = "Hr";
        public const string ScopeProjects = "Projects";
        public const string ScopeTasks = "Tasks";
        public const string ScopeCommunication = "Communication";
        // Calendar gets its own scope so CalendarAccessService can own the policy. It was ScopeNone,
        // which DefaultPermissionAdapter denies for every action except View — correct while no policy
        // existed, and the reason a calendar write could not be authorized at all.
        public const string ScopeCalendar = "Calendar";
        // The first industry pack, exactly as the note above foresaw: one constant, roles as rows.
        public const string ScopeHospital = "Hospital";

        public const string ScopeNone = "None";

        // Every scope that may legitimately appear in PlatformRoleAssignments.Scope. IPlatformRoleDirectory
        // validates against this at STARTUP, so an unknown or misspelled scope fails loudly instead of
        // quietly matching no rows and granting nothing (a typo must not read as "no roles configured").
        //
        // ScopeNone is absent deliberately: it means "no module owns this", so a role assignment against it
        // would be a grant nobody evaluates.
        public static readonly IReadOnlyList<string> PermissionScopes = new[]
        {
            ScopeAccounting, ScopeInventory, ScopePos, ScopeCrm, ScopeManufacturing,
            ScopeHr, ScopeProjects, ScopeTasks, ScopeCommunication, ScopeCalendar,
            ScopeHospital,
        };

        public static bool IsKnownScope(string? scope)
            => scope != null && PermissionScopes.Contains(scope, StringComparer.Ordinal);

        private static readonly List<EntityDefinition> Definitions = new()
        {
            new EntityDefinition
            {
                Code = SalesInvoice,
                EligibleForTaskLink = true,   // Task link: opted in by its owner.
                DisplayNameAr = "فاتورة مبيعات", DisplayNameEn = "Sales invoice",
                Module = "Accounting", Icon = "ki-outline ki-bill", Color = "primary",
                RouteTemplate = "/Accounting/SalesInvoiceDetail?id={id}",
                SupportsSearch = true,
                // Pilot entity for the kernel: the only type that produces events and renders a timeline.
                SupportsTimeline = true,
                SupportsComments = true,
                // FILES: the conversation panel on this document accepts attachments (owner requirement,
                // 2026-09-10). CommAttachmentService asks the surface for Attachments before it
                // stores anything, and the surface reads this flag.
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeAccounting,
                ListedInRecordPicker = true,
            },
            // THE INVENTORY DOCUMENTS. All eight already share one detail view, so registering them
            // is what lets that one view carry the conversation and the activity panel for every one
            // of them — a receipt that cannot be discussed while the order it answers can is the gap
            // people work around by emailing each other.
            //
            // SupportsTimeline is true and only some of them have event PRODUCERS today, which is the
            // honest state: the panel says "no activity yet" until the module publishes for that type.
            new EntityDefinition
            {
                Code = PurchaseOrder,
                DisplayNameAr = "أمر شراء", DisplayNameEn = "Purchase order",
                Module = "Inventory", Icon = "ki-outline ki-purchase", Color = "primary",
                RouteTemplate = "/Inventory/PurchaseOrderDetails?id={id}",
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeInventory,
                ListedInRecordPicker = true,
            },
            new EntityDefinition
            {
                Code = GoodsReceipt,
                DisplayNameAr = "إذن استلام", DisplayNameEn = "Goods receipt",
                Module = "Inventory", Icon = "ki-outline ki-parcel", Color = "primary",
                RouteTemplate = "/Inventory/ReceiptDetails?id={id}",
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeInventory,
                ListedInRecordPicker = true,
            },
            new EntityDefinition
            {
                Code = SalesOrder,
                DisplayNameAr = "أمر بيع", DisplayNameEn = "Sales order",
                Module = "Inventory", Icon = "ki-outline ki-basket", Color = "primary",
                RouteTemplate = "/Inventory/SalesOrderDetails?id={id}",
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeInventory,
                ListedInRecordPicker = true,
            },
            new EntityDefinition
            {
                Code = DeliveryNote,
                DisplayNameAr = "إذن صرف", DisplayNameEn = "Delivery note",
                Module = "Inventory", Icon = "ki-outline ki-delivery", Color = "primary",
                RouteTemplate = "/Inventory/DeliveryDetails?id={id}",
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeInventory,
                ListedInRecordPicker = true,
            },
            new EntityDefinition
            {
                Code = StockTransfer,
                DisplayNameAr = "تحويل مخزني", DisplayNameEn = "Stock transfer",
                Module = "Inventory", Icon = "ki-outline ki-arrow-right-left", Color = "primary",
                RouteTemplate = "/Inventory/TransferDetails?id={id}",
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeInventory,
                ListedInRecordPicker = true,
            },
            new EntityDefinition
            {
                Code = StockCount,
                DisplayNameAr = "جرد", DisplayNameEn = "Stock count",
                Module = "Inventory", Icon = "ki-outline ki-abstract-26", Color = "primary",
                RouteTemplate = "/Inventory/CountDetails?id={id}",
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeInventory,
                ListedInRecordPicker = true,
            },
            new EntityDefinition
            {
                Code = StockWriteOff,
                DisplayNameAr = "إهلاك مخزون", DisplayNameEn = "Stock write-off",
                Module = "Inventory", Icon = "ki-outline ki-trash", Color = "primary",
                RouteTemplate = "/Inventory/WriteOffDetails?id={id}",
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeInventory,
                ListedInRecordPicker = true,
            },
            new EntityDefinition
            {
                Code = LandedCost,
                DisplayNameAr = "تكلفة واردة", DisplayNameEn = "Landed cost",
                Module = "Inventory", Icon = "ki-outline ki-dollar", Color = "primary",
                RouteTemplate = "/Inventory/LandedCostDetails?id={id}",
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeInventory,
                ListedInRecordPicker = true,
            },

            // THE CREDIT AND DEBIT NOTES. Registered so the three document panels — print, conversation
            // and activity — work on them exactly as they do on the invoices they reverse. A return is
            // the document a customer argues about; leaving it without a discussion thread while its
            // invoice has one is the gap people work around by emailing each other.
            //
            // SupportsTimeline is true and there are no PRODUCERS for these types yet, which is the
            // honest state: the panel renders "no activity yet" until ReceivableService/PayableService
            // publish return events. It is not wired to something that lies.
            new EntityDefinition
            {
                Code = SalesReturn,
                DisplayNameAr = "مرتجع مبيعات", DisplayNameEn = "Sales return",
                Module = "Accounting", Icon = "ki-outline ki-arrow-circle-left", Color = "warning",
                RouteTemplate = "/Accounting/SalesReturnDetail?id={id}",
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeAccounting,
                ListedInRecordPicker = true,
            },
            new EntityDefinition
            {
                Code = PurchaseReturn,
                DisplayNameAr = "مرتجع مشتريات", DisplayNameEn = "Purchase return",
                Module = "Accounting", Icon = "ki-outline ki-arrow-circle-right", Color = "warning",
                RouteTemplate = "/Accounting/PurchaseReturnDetail?id={id}",
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeAccounting,
                ListedInRecordPicker = true,
            },
            // ---- the money documents. Registered late and deliberately: a receipt and a payment had no
            // family at all, so every screen showing one could offer neither a history nor a discussion —
            // not because they have none, but because nothing could address them. They route to the
            // movement summary because that IS their detail screen; there is no Receipt/Payment detail
            // view to point at, and a route template naming one that does not exist would be a dead link.
            new EntityDefinition
            {
                Code = Receipt,
                DisplayNameAr = "سند قبض", DisplayNameEn = "Receipt",
                Module = "Accounting", Icon = "ki-outline ki-wallet", Color = "success",
                RouteTemplate = "/Accounting/MovementSummary/{id}?kind=Receipt",
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeAccounting,
                ListedInRecordPicker = true,
            },
            new EntityDefinition
            {
                Code = Payment,
                DisplayNameAr = "سند دفع", DisplayNameEn = "Payment",
                Module = "Accounting", Icon = "ki-outline ki-dollar", Color = "danger",
                RouteTemplate = "/Accounting/MovementSummary/{id}?kind=Payment",
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeAccounting,
                ListedInRecordPicker = true,
            },
            new EntityDefinition
            {
                // Slice 2 pilot. PermissionScope stays Accounting, NOT Crm: this Customer is the ACCOUNTING
                // customer master (Models/Context/Accounting), its screens are /Accounting/Customers and
                // /Accounting/CustomerStatement, and SaveCustomer is gated by [AccPerm("post")].
                // CrmAccessService governs a different set of tables (CrmAccounts/CrmContacts/leads, linked
                // through CrmCustomerLink), so authorizing this entity by CRM roles would block accounting
                // users from a page they can already open. See Slice-002 doc.
                Code = Customer,
                EligibleForTaskLink = true,   // Task link: opted in by its owner.
                DisplayNameAr = "عميل", DisplayNameEn = "Customer",
                Module = "Accounting", Icon = "ki-outline ki-profile-circle", Color = "success",
                RouteTemplate = "/Accounting/CustomerStatement?id={id}",
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = false,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeAccounting,
                ListedInRecordPicker = true,
            },
            new EntityDefinition
            {
                // Slice 2 pilot. Detail page is /Accounting/PurchaseInvoiceDetail, so the scope is Accounting
                // even though posting also writes a stock receipt.
                Code = PurchaseInvoice,
                EligibleForTaskLink = true,   // Task link: opted in by its owner.
                DisplayNameAr = "فاتورة مشتريات", DisplayNameEn = "Purchase invoice",
                Module = "Accounting", Icon = "ki-outline ki-bill", Color = "warning",
                RouteTemplate = "/Accounting/PurchaseInvoiceDetail?id={id}",
                SupportsSearch = true, SupportsTimeline = true,
                // The comments widget (_DocTimeline) is already wired into PurchaseInvoiceDetail.
                SupportsComments = true,
                // FILES: the conversation panel on this document accepts attachments (owner requirement,
                // 2026-09-10). CommAttachmentService asks the surface for Attachments before it
                // stores anything, and the surface reads this flag.
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeAccounting,
                // Not offered by the TM-2 record picker before the kernel; keeping it out preserves that.
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Slice 3 (Stage 0). Registered because QuotationDetails.cshtml ALREADY stores document comments
                // under the literal EntityType "Quotation" — which happens to equal this canonical code exactly,
                // so registration needs no alias mapping and existing rows keep resolving.
                // Timeline is NOT enabled: no producer emits quotation events yet and no screen renders one.
                Code = Quotation,
                EligibleForTaskLink = true,   // Task link: opted in by its owner.
                DisplayNameAr = "عرض سعر", DisplayNameEn = "Quotation",
                Module = "Inventory", Icon = "ki-outline ki-document", Color = "info",
                RouteTemplate = "/Inventory/QuotationDetails?id={id}",
                SupportsSearch = true, SupportsTimeline = false,
                SupportsComments = true,     // _DocTimeline is wired on QuotationDetails.cshtml
                // FILES: the conversation panel on this document accepts attachments (owner requirement,
                // 2026-09-10). CommAttachmentService asks the surface for Attachments before it
                // stores anything, and the surface reads this flag.
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeInventory,
                // Never a TM-2 picker type; keeping it out preserves the picker's seven types.
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // THE SUPPORT TICKET, registered so it can hold a conversation.
                //
                // A ticket is the one record in this product whose VALUE is the conversation: what the
                // customer said, what was promised, what was tried. TicketEditor was 116 lines of form
                // with no notes, no history and no attachments, so none of that was written down
                // anywhere - while a complete comment platform (threads, mentions, attachments) sat
                // beside it, unusable here for one missing registration.
                //
                // COMMENTS AND FILES: ON. A support reply routinely carries a screenshot or an invoice
                // copy, and the panel always draws its paperclip - leaving files off would put one dead
                // control on this screen alone.
                //
                // TIMELINE: OFF, deliberately, and this is the rule the registry already learned the
                // hard way - declaring a timeline for an entity that produces no business events strands
                // the panel with nothing to render, and declaring an event type without a presenter arm
                // strands the rows. Tickets produce no events yet. When they do, this flips and the
                // presenter gains its arm in the same change.
                Code = CrmTicket,
                DisplayNameAr = "تذكرة دعم", DisplayNameEn = "Support ticket",
                Module = "Crm", Icon = "ki-outline ki-message-question", Color = "primary",
                RouteTemplate = "/Crm/TicketEditor?id={id}",
                SupportsSearch = true, SupportsTimeline = false, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeCrm,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Slice 3 (Stage 0). Registered so JournalEntry.Reversed can be recorded — reversal is the most
                // audit-relevant operation in the system and previously left no durable trace.
                //
                // TIMELINE AND COMMENTS ARE NOW ON, and the reason the flags were off is the reason they
                // flip: this entry used to say "there is no journal-entry timeline screen, and enabling the
                // flag without one would make ITimelineProjectionService answer for a screen that does not
                // exist." The screen exists now — Accounting/JournalEntry mounts both panels — so the
                // condition the flags were waiting on is met rather than overridden.
                //
                // NOTHING ELSE HAD TO BE BUILT FOR THE TIMELINE: TimelineEventPresenter already carries the
                // JournalEntry.Reversed arm, so the 87 reversals already recorded render as themselves
                // instead of as an unlabelled row — which is the failure a new event type without a
                // presenter arm produces.
                //
                // FILES FOLLOW COMMENTS, not a separate judgement about journals. The conversation panel
                // always draws its paperclip; the surface, not the view, decides whether an attachment is
                // accepted. Leaving this false would put one dead control on this screen alone.
                Code = JournalEntry,
                EligibleForTaskLink = true,   // Task link: opted in by its owner.
                DisplayNameAr = "قيد يومية", DisplayNameEn = "Journal entry",
                Module = "Accounting", Icon = "ki-outline ki-notepad-edit", Color = "dark",
                RouteTemplate = "/Accounting/JournalEntry?id={id}",
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeAccounting,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Searchable but NOT offered by the record picker — see ListedInRecordPicker. TM-9 scheduled
                // tasks search suppliers directly; the picker never listed the type, so ResolveAsync must
                // keep returning "not a picker type" for it (preserved by the compatibility wrapper).
                Code = Supplier,
                DisplayNameAr = "مورّد", DisplayNameEn = "Supplier",
                Module = "Accounting", Icon = "ki-outline ki-truck", Color = "warning",
                RouteTemplate = null,
                SupportsSearch = true, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeAccounting,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Slice 2 pilot — the only entity in the kernel so far with a genuine multi-state lifecycle
                // (Draft → Released → Completed, or → Cancelled).
                Code = ManufWorkOrder,
                EligibleForTaskLink = true,   // Task link: opted in by its owner.
                DisplayNameAr = "أمر تشغيل", DisplayNameEn = "Work order",
                Module = "Manufacturing", Icon = "ki-outline ki-gear", Color = "info",
                RouteTemplate = "/Inventory/WorkOrderDetails?id={id}",
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeManufacturing,
                ListedInRecordPicker = true,
            },
            new EntityDefinition
            {
                Code = PosOrder,
                EligibleForTaskLink = true,   // Task link: opted in by its owner.
                DisplayNameAr = "طلب مطعم", DisplayNameEn = "Restaurant order",
                Module = "Pos", Icon = "ki-outline ki-handcart", Color = "dark",
                // No admin detail screen for a POS order yet → reference-only (label shown, no "open").
                RouteTemplate = null,
                SupportsSearch = true, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopePos,
                ListedInRecordPicker = true,
            },
            new EntityDefinition
            {
                Code = Employee,
                EligibleForTaskLink = true,   // Task link: opted in by its owner.
                DisplayNameAr = "موظف", DisplayNameEn = "Employee",
                Module = "Hr", Icon = "ki-outline ki-user", Color = "primary",
                // List-only screen (no per-id detail view) — BuildUrl returns it unchanged.
                RouteTemplate = "/Admin/EmployeesList",
                SupportsSearch = true, SupportsTimeline = false, SupportsComments = false,
                // SupportsFiles turns on for Employee, and for Employee only in this increment: a family
                // is onboarded onto the document platform deliberately, one at a time, once something can
                // actually authorize its documents. For Employee that is now true end to end -
                // EmployeeDocumentOwnerResolver is registered, this entry is ScopeHr so the resolver reaches
                // HrAccessService, read maps to employee-view, write to employee-manage, and anything above
                // Internal additionally demands confidential-view.
                //
                // The flag does not grant anything. It declares that the family HAS documents; every
                // request still goes through IDocumentAccessResolver, where a company mismatch, a relation
                // whose owner lives in another tenant, and an unresolved BusinessContext each fail closed.
                SupportsFiles = true, SupportsFollowers = false,
                // ScopeHr, not ScopeNone. ScopeNone routes to DefaultPermissionAdapter, which grants View
                // to ANY authenticated caller whose company matched and refuses everything else - the
                // weakest possible answer, and correct while it was true that "HR has no access service".
                // That stopped being true: HrAccessService exists, is registered as the Hr
                // IModuleAccessService, and its authorization foundation closed 42 endpoints. Leaving the
                // registry on the fallback meant every platform-level permission question about an
                // Employee was still answered by authentication plus company rather than by HR - the same
                // correction CalendarEvent received when CalendarAccessService landed.
                //
                // This TIGHTENS: View now needs HR authority over the subject instead of a signed-in
                // session, and it is what lets the document spine reach an owning module at all.
                PermissionScope = ScopeHr,
                ListedInRecordPicker = true,
            },
            new EntityDefinition
            {
                Code = Project,
                EligibleForTaskLink = true,   // Task link: opted in by its owner.
                DisplayNameAr = "مشروع", DisplayNameEn = "Project",
                Module = "Projects", Icon = "ki-outline ki-abstract-26", Color = "info",
                RouteTemplate = "/Project/Projects",
                SupportsSearch = true, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeProjects,
                ListedInRecordPicker = true,
            },
            //
            // EVERY CAPABILITY IS FALSE, INCLUDING ListedInRecordPicker, which is a SEPARATE field
            // from SupportsSearch and would otherwise surface milestones in the picker by default.
            // A capability describes what is WIRED and none of these are: registration makes a
            // milestone RESOLVABLE, it does not put it into global search, a comment thread, an
            // attachment surface, a follower list or a timeline. InventoryApproval below says the
            // same thing for the same reason.
            //
            // ProjectController.Milestones(int id) interprets id as the PROJECT id and renders that
            // project's milestone board. This registry's id is a MILESTONE id, and there is no
            // milestone-detail destination. Returning that value as a project id can open a different
            // project's board, so this entity deliberately has no record URL.
            new EntityDefinition
            {
                Code = ProjectMilestone,
                // The Arabic term the Milestones resources already use, written as the indefinite
                // noun exactly as Project writes its own. Not a new coinage.
                DisplayNameAr = "Ù…Ø¹Ù„Ù…", DisplayNameEn = "Milestone",
                // ki-flag is the token the Milestones screen and its navigation link already use.
                // Colour is info, a contextual colour the Projects module already carries; warning
                // and amber are refused platform wide.
                Module = "Projects", Icon = "ki-outline ki-flag", Color = "info",
                RouteTemplate = null,
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeProjects,
                ListedInRecordPicker = false,
            },
            // The progress billing document (المستخلص). CLR type ProgressBilling; the registry CODE is
            // ProjectBilling because that is the business name, and the event prefix must equal the code.
            //
            // SupportsTimeline is the point of this entry: the billing lifecycle - submitted, returned,
            // approved, posted - is exactly the kind of fact the event backbone exists to carry, and without
            // a registered code BusinessEventService.RecordAsync refuses the event outright.
            //
            // Comments/files/followers stay FALSE: a billing is a financial document, and this batch adds no
            // conversation or attachment surface for it. Central Documents is a later, separate decision.
            // Its current screen also requires BOTH project id and billing id, but this resolver only has
            // the billing id; do not emit a URL that omits the project context.
            new EntityDefinition
            {
                Code = ProjectBilling,
                DisplayNameAr = "مستخلص", DisplayNameEn = "Progress billing",
                Module = "Projects", Icon = "ki-outline ki-bill", Color = "primary",
                RouteTemplate = null,
                SupportsSearch = false, SupportsTimeline = true, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeProjects,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                Code = Item,
                EligibleForTaskLink = true,   // Task link: opted in by its owner.
                DisplayNameAr = "صنف", DisplayNameEn = "Item",
                Module = "Inventory", Icon = "ki-outline ki-basket", Color = "success",
                RouteTemplate = "/Inventory/EditItem?id={id}",
                SupportsSearch = true, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeInventory,
                ListedInRecordPicker = true,
            },
            new EntityDefinition
            {
                // ---- Tasks & Calendar integration (TAB 4) — TCI-D-01 ----
                //
                // PermissionScope is ScopeTasks, NOT ScopeNone. TasksAccessService already exists with eight
                // actions and three roles; registering with no scope would make this registry the loosest
                // door into a module that already has a lock.
                //
                // Task details are served by TasksController.Detail. Keep this deep link aligned with
                // CommTaskRef.Route so registry-generated links open the same task record.
                //
                // ListedInRecordPicker is FALSE, and that is a deliberate deviation from this tab's own
                // earlier proposal: EntityRegistryTests pins the picker to exactly seven types in order
                // ("TaskLinkResolver_preserves_its_pre_kernel_behaviour"). Adding Task there changes a
                // behaviour another tab's test guards, so it needs that owner's agreement — everything
                // else about this registration works without it.
                Code = Task,
                EligibleForTaskLink = true,   // Task link: opted in by its owner.
                DisplayNameAr = "مهمة", DisplayNameEn = "Task",
                Module = "Tasks", Icon = "ki-outline ki-check-square", Color = "primary",
                RouteTemplate = "/Tasks/Detail/{id}",
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = true,
                PermissionScope = ScopeTasks,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // ---- Calendar event (TAB 4) ----
                //
                // PermissionScope is ScopeNone deliberately, and it is not an oversight: Calendar has NO
                // access service. Its real rule is record-level — organiser OR company-scope OR attendee —
                // and it already lives in CalendarService.Visible(). Inventing a module scope here would
                // create an authorization surface nobody owns and no role fills.
                //
                // SupportsFollowers is FALSE because attendees ARE the follower set; a second concept would
                // diverge from the attendee list the moment either changed.
                //
                // An attendee email is not an authenticated principal, so external attendees stay out of
                // this registration entirely pending an ExternalPrincipalContext.
                // Calendar has no event-detail route yet. A generic calendar list URL is not a deep link
                // to this event, so leave the destination absent until the owning module supplies one.
                Code = CalendarEvent,
                DisplayNameAr = "حدث", DisplayNameEn = "Calendar event",
                Module = "Calendar", Icon = "ki-outline ki-calendar", Color = "info",
                RouteTemplate = null,
                SupportsSearch = true, SupportsTimeline = true, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeCalendar,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Hospital H1. Comments only, deliberately: there is no HospitalRoom event producer yet, so
                // SupportsTimeline would strand dispatch rows with no presenter arm, and Files needs a
                // document owner resolver this unit does not add. Both switch on when they exist.
                Code = HospitalRoom,
                DisplayNameAr = "غرفة", DisplayNameEn = "Hospital room",
                Module = "Hospital", Icon = "ki-outline ki-home-3", Color = "primary",
                RouteTemplate = "/Hospital/Room/{id}",
                SupportsSearch = true, SupportsTimeline = false, SupportsComments = true,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = true,
            },
            new EntityDefinition
            {
                // Hospital H2. Comments only, like the room. NOT in the record picker: a picker anywhere in
                // the system would let anyone who can comment search patient names, and a patient's
                // identity is clinical data. The file is reached from the hospital's own registry.
                // FILES since 2026-11-05: the patient's photo lives on the document platform, owned through
                // HospitalPatientDocumentOwnerResolver (read to view, register to upload).
                Code = HospitalPatient,
                DisplayNameAr = "مريض", DisplayNameEn = "Patient",
                Module = "Hospital", Icon = "ki-outline ki-profile-user", Color = "primary",
                RouteTemplate = "/Hospital/Patient/{id}",
                SupportsSearch = true, SupportsTimeline = false, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Hospital H35. An imaging order, FILES ONLY: its pictures live on the document platform, owned through
                // HospitalRadOrderDocumentOwnerResolver (read to view, rad to attach). No search or picker: an order is
                // reached from the patient's file and the radiology worklist. COMMENTS since 2026-11-24 (owner: a
                // conversation on every hospital record), gated like its page: clinical-read (HospitalActions.ClinicalRecords).
                Code = HospitalRadOrder,
                DisplayNameAr = "طلب أشعة", DisplayNameEn = "Imaging order",
                Module = "Hospital", Icon = "ki-outline ki-scan-barcode", Color = "primary",
                RouteTemplate = "/Hospital/Radiology/{id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Dental phase 1 (ortho progress photos). An orthodontic case, FILES ONLY: its clinical photos live on the
                // document platform, owned through HospitalOrthoCaseDocumentOwnerResolver (read to view, consult to attach).
                // No search, picker, comments or timeline: a case is reached from Dentistry > Orthodontics.
                Code = HospitalOrthoCase,
                DisplayNameAr = "حالة تقويم", DisplayNameEn = "Orthodontic case",
                Module = "Hospital", Icon = "ki-outline ki-picture", Color = "primary",
                RouteTemplate = "/Hospital/Dental/Ortho/{id}/Photos",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Hospital record conversations (owner 2026-11-24). COMMENTS ONLY: the care team talks about the record
                // on its own page. No search or picker (the record names a patient), no timeline (no producer yet).
                Code = HospitalEncounter,
                DisplayNameAr = "زيارة", DisplayNameEn = "Visit",
                Module = "Hospital", Icon = "ki-outline ki-stethoscope", Color = "primary",
                RouteTemplate = "/Hospital/Consult/{id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = true,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Hospital record conversations (owner 2026-11-24). COMMENTS ONLY: the care team talks about the record
                // on its own page. No search or picker (the record names a patient), no timeline (no producer yet).
                Code = HospitalLabOrder,
                DisplayNameAr = "طلب تحليل", DisplayNameEn = "Lab order",
                Module = "Hospital", Icon = "ki-outline ki-flask", Color = "primary",
                RouteTemplate = "/Hospital/Lab/{id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = true,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Hospital record conversations (owner 2026-11-24). COMMENTS ONLY: the care team talks about the record
                // on its own page. No search or picker (the record names a patient), no timeline (no producer yet).
                Code = HospitalBill,
                DisplayNameAr = "فاتورة مريض", DisplayNameEn = "Patient bill",
                Module = "Hospital", Icon = "ki-outline ki-bill", Color = "primary",
                RouteTemplate = "/Hospital/Bill/{id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = true,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Hospital record conversations (owner 2026-11-24). COMMENTS ONLY: the care team talks about the record
                // on its own page. No search or picker (the record names a patient), no timeline (no producer yet).
                Code = HospitalEstimate,
                DisplayNameAr = "تقدير تكلفة", DisplayNameEn = "Cost estimate",
                Module = "Hospital", Icon = "ki-outline ki-calculator", Color = "primary",
                RouteTemplate = "/Hospital/Estimates/{id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = true,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Hospital record conversations (owner 2026-11-24). COMMENTS ONLY: the care team talks about the record
                // on its own page. No search or picker (the record names a patient), no timeline (no producer yet).
                Code = HospitalLabour,
                DisplayNameAr = "ولادة", DisplayNameEn = "Labour",
                Module = "Hospital", Icon = "ki-outline ki-heart", Color = "primary",
                RouteTemplate = "/Hospital/Labour/{id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = true,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Hospital record conversations (owner 2026-11-24). COMMENTS ONLY: the care team talks about the record
                // on its own page. No search or picker (the record names a patient), no timeline (no producer yet).
                Code = HospitalPregnancy,
                DisplayNameAr = "متابعة حمل", DisplayNameEn = "Pregnancy",
                Module = "Hospital", Icon = "ki-outline ki-heart-circle", Color = "primary",
                RouteTemplate = "/Hospital/Pregnancies/{id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = true,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Hospital record conversations (owner 2026-11-24). COMMENTS ONLY: the care team talks about the record
                // on its own page. No search or picker (the record names a patient), no timeline (no producer yet).
                Code = HospitalRehabEpisode,
                DisplayNameAr = "علاج طبيعي", DisplayNameEn = "Physiotherapy episode",
                Module = "Hospital", Icon = "ki-outline ki-medal-star", Color = "primary",
                RouteTemplate = "/Hospital/Rehab/{id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = true,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Hospital record conversations (owner 2026-11-24). COMMENTS ONLY: the care team talks about the record
                // on its own page. No search or picker (the record names a patient), no timeline (no producer yet).
                Code = HospitalMorgueCase,
                DisplayNameAr = "حالة مشرحة", DisplayNameEn = "Mortuary case",
                Module = "Hospital", Icon = "ki-outline ki-archive", Color = "primary",
                RouteTemplate = "/Hospital/Morgue/{id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = true,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks Hub step 4. An EVENT SOURCE and a task link, nothing more: no search or picker (the
                // record names a patient), no timeline (TimelineProjection is not fanned out), no comments.
                Code = HospitalConsultRequest,
                DisplayNameAr = "طلب استشارة", DisplayNameEn = "Consult request",
                Module = "Hospital", Icon = "ki-outline ki-questionnaire-tablet", Color = "primary",
                RouteTemplate = "/Hospital/Consults?id={id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks hub: a fixed asset. Event source and task link only (acquired, disposed, maintained,
                // maintenance due); its own screen is the asset card.
                Code = FixedAsset,
                DisplayNameAr = "أصل ثابت", DisplayNameEn = "Fixed asset",
                Module = "Accounting", Icon = "ki-outline ki-wrench", Color = "primary",
                RouteTemplate = "/Accounting/FixedAssetDetail/{id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeAccounting,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks hub: a bank statement reconciliation. Event source and task link only; it opens the
                // reconciliations list, which is where a saved reconciliation is read.
                Code = BankReconciliation,
                DisplayNameAr = "مطابقة بنكية", DisplayNameEn = "Bank reconciliation",
                Module = "Accounting", Icon = "ki-outline ki-bank", Color = "primary",
                RouteTemplate = "/Accounting/Reconciliations?id={id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeAccounting,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks hub §9.37. A filed VAT return: task link only (its settlement).
                Code = VatReturn,
                DisplayNameAr = "إقرار ضريبة القيمة المضافة", DisplayNameEn = "VAT return",
                Module = "Accounting", Icon = "ki-outline ki-percentage", Color = "primary",
                RouteTemplate = "/Accounting/VatReturnDetail/{id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeAccounting,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks hub §9.37. A tax period that ended with no return. It has no row until it is filed, so the
                // link opens the returns list, where the return is filed.
                Code = VatPeriod,
                DisplayNameAr = "فترة ضريبية", DisplayNameEn = "Tax period",
                Module = "Accounting", Icon = "ki-outline ki-calendar", Color = "primary",
                RouteTemplate = "/Accounting/VatReturns",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeAccounting,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks hub §10.2. A recurring-task definition: task link only. It opens the recurring-tasks screen on itself.
                Code = TaskRecurrence,
                DisplayNameAr = "مهمة متكررة", DisplayNameEn = "Recurring task",
                Module = "Tasks", Icon = "ki-outline ki-arrows-loop", Color = "primary",
                RouteTemplate = "/Tasks/Recurring?id={id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeTasks,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks hub §10.15. A request made through the request form: task link only. It opens the requests screen.
                // §10.20: SupportsComments — a portal request carries ONE Public conversation with its customer
                // (TaskCustomerConversationService). Access is the request's TASK (TasksAccessService), and the
                // customer side is CommExternalAccessPolicy's TaskRequest arm.
                Code = TaskRequest,
                DisplayNameAr = "طلب", DisplayNameEn = "Request",
                Module = "Tasks", Icon = "ki-outline ki-message-add", Color = "primary",
                RouteTemplate = "/Tasks/RequestService?id={id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = true,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeTasks,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks hub §9.44. A dated stock batch: task link only. A batch has no screen of its own, so the link
                // opens the expiry alerts list, where its quantity per warehouse is shown.
                Code = StockBatch,
                DisplayNameAr = "دفعة مخزون", DisplayNameEn = "Stock batch",
                Module = "Inventory", Icon = "ki-outline ki-time", Color = "primary",
                RouteTemplate = "/Inventory/ExpiryAlerts?days=60",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeInventory,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks hub §9.38. A POS sync conflict: task link only; it opens the review list, where it is acknowledged.
                Code = PosSyncConflict,
                DisplayNameAr = "تعارض مزامنة نقطة البيع", DisplayNameEn = "POS sync conflict",
                Module = "Pos", Icon = "ki-outline ki-arrows-circle", Color = "primary",
                RouteTemplate = "/Pos/SyncConflicts",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopePos,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks hub §9.39. An accounting period: task link only; it opens the periods list, where it is closed.
                Code = FiscalPeriod,
                DisplayNameAr = "فترة محاسبية", DisplayNameEn = "Accounting period",
                Module = "Accounting", Icon = "ki-outline ki-lock-2", Color = "primary",
                RouteTemplate = "/Accounting/Periods",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeAccounting,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks hub §9.41. A unified-inbox conversation: task link only; it opens the thread in the inbox.
                Code = CrmConversation,
                DisplayNameAr = "محادثة عميل", DisplayNameEn = "Customer conversation",
                Module = "Crm", Icon = "ki-outline ki-messages", Color = "primary",
                RouteTemplate = "/Crm/Inbox?id={id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeCrm,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks hub: a construction daily site report. Event source and task link; the route
                // goes through /Tasks/SiteReport, which finds the report's project and opens its page.
                // Files (D2, SQL-180): its photos and documents are platform documents owned by the report
                // (DailySiteReportDocumentOwnerResolver: sitereport-read / sitereport-create on its project).
                Code = DailySiteReport,
                DisplayNameAr = "تقرير موقع يومي", DisplayNameEn = "Daily site report",
                Module = "Projects", Icon = "ki-outline ki-notepad", Color = "primary",
                RouteTemplate = "/Tasks/SiteReport/{id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeProjects,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // §28b (2026-12-26): a file sent in a conversation (attachment, video and its poster, voice note, a shared
                // document's copy). Entity id = the conversation. Members only (ChatMessageFileOwnerResolver: read / send).
                Code = ChatMessageFile,
                DisplayNameAr = "ملف محادثة", DisplayNameEn = "Conversation file",
                Module = "Communication", Icon = "ki-outline ki-message-text-2", Color = "primary",
                RouteTemplate = "/Chat?c={id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeCommunication,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // §28 (2026-12-26): a group's picture. Entity id = the conversation. Seen by members, and by the company
                // when the group is public (ChatGroupPictureOwnerResolver: group-picture-view / manage-group).
                Code = ChatGroupPicture,
                DisplayNameAr = "صورة مجموعة", DisplayNameEn = "Group picture",
                Module = "Communication", Icon = "ki-outline ki-people", Color = "primary",
                RouteTemplate = "/Chat?c={id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeCommunication,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks hub: a cashier shift. Event source (PosShift.Closed) and task link only; the shift's
                // own screen is the Z report.
                Code = PosShift,
                DisplayNameAr = "وردية كاشير", DisplayNameEn = "Cashier shift",
                Module = "Pos", Icon = "ki-outline ki-time", Color = "primary",
                RouteTemplate = "/PosApp/ShiftZ?shiftId={id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopePos,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks Hub step 4. Same shape as the consult request: event source and task link only.
                Code = HospitalDispense,
                DisplayNameAr = "وصفة صيدلية", DisplayNameEn = "Pharmacy prescription",
                Module = "Hospital", Icon = "ki-outline ki-capsule", Color = "primary",
                RouteTemplate = "/Hospital/Pharmacy?rx={id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks Hub step 4. A referral between doctors: event source and task link only.
                Code = HospitalReferral,
                DisplayNameAr = "إحالة", DisplayNameEn = "Referral",
                Module = "Hospital", Icon = "ki-outline ki-arrow-right-left", Color = "primary",
                RouteTemplate = "/Hospital/Referrals?id={id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks hub §9.31. An inpatient stay: event source and task link only (the record names a patient).
                Code = HospitalAdmission,
                DisplayNameAr = "تنويم", DisplayNameEn = "Admission",
                Module = "Hospital", Icon = "ki-outline ki-home-2", Color = "primary",
                RouteTemplate = "/Hospital/Admissions/{id}/Summary",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks hub §9.34. A payer's claim batch: task link only (submission and the payer's answer).
                Code = HospitalClaimBatch,
                DisplayNameAr = "دفعة مطالبات تأمين", DisplayNameEn = "Insurance claim batch",
                Module = "Hospital", Icon = "ki-outline ki-files", Color = "primary",
                RouteTemplate = "/Hospital/Insurance/Batch/{id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Tasks hub §9.31. An insurance pre-authorization request: event source and task link only.
                Code = HospitalPreauth,
                DisplayNameAr = "موافقة تأمين مسبقة", DisplayNameEn = "Insurance pre-authorization",
                Module = "Hospital", Icon = "ki-outline ki-shield-tick", Color = "primary",
                RouteTemplate = "/Hospital/Insurance",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Hospital H60. A signed consent, FILES ONLY: its signature picture lives on the document platform, owned
                // through HospitalConsentDocumentOwnerResolver (read to view, consult to sign; never replaced or deleted).
                // No search, comments or picker: a consent is reached from the patient's file.
                Code = HospitalConsent,
                DisplayNameAr = "موافقة مريض", DisplayNameEn = "Patient consent",
                Module = "Hospital", Icon = "ki-outline ki-pencil", Color = "primary",
                RouteTemplate = "/Hospital/Consents/{id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Hospital H176. An internal call, FILES ONLY: its recordings (made with both sides' consent) live on the
                // document platform, owned through HospitalCallDocumentOwnerResolver (only an administrator reads them
                // through the platform; the two participants read them through the calls screen, which checks them).
                Code = HospitalCall,
                DisplayNameAr = "مكالمة داخلية", DisplayNameEn = "Internal call",
                Module = "Hospital", Icon = "ki-outline ki-call", Color = "primary",
                RouteTemplate = "/Hospital/Calls",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Hospital SQL-162 (sg50a). A SNOMED CT map import, FILES ONLY: the CSV a pharmacist uploaded lives on the
                // document platform, owned through HospitalSnomedImportDocumentOwnerResolver under the pharmacy's own
                // permission; the row is the evidence of who imported what. Reached from the SNOMED CT allergy codes screen.
                Code = HospitalSnomedImport,
                DisplayNameAr = "استيراد رموز SNOMED CT", DisplayNameEn = "SNOMED CT codes import",
                Module = "Hospital", Icon = "ki-outline ki-file-up", Color = "primary",
                RouteTemplate = "/Hospital/Pharmacy/Snomed",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Hospital SQL-164 (sg53). A diagnosis catalogue SNOMED CT import, FILES ONLY: the CSV (ICD-10 code, concept id)
                // uploaded on the ICD-10 diagnosis codes screen, owned through HospitalSnomedDxImportDocumentOwnerResolver under
                // the hospital management's permission. Same table as the pairs' imports (Kind = 'dx'), its own owner.
                Code = HospitalSnomedDxImport,
                DisplayNameAr = "استيراد مفاهيم SNOMED CT لرموز التشخيص", DisplayNameEn = "SNOMED CT diagnosis codes import",
                Module = "Hospital", Icon = "ki-outline ki-file-up", Color = "primary",
                RouteTemplate = "/Hospital/Settings/DiagnosisCodes",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // sg108 (SQL-190): a restore drill, FILES ONLY - its evidence (a screenshot or the restore log), filed on the
                // downtime screen and owned through HospitalRestoreDrillDocumentOwnerResolver under the hospital's manage
                // permission. Never replaced or deleted: the file is the proof that a backup was restored.
                Code = HospitalRestoreDrill,
                DisplayNameAr = "تجربة استعادة النسخة الاحتياطية", DisplayNameEn = "Backup restore drill",
                Module = "Hospital", Icon = "ki-outline ki-arrows-circle", Color = "primary",
                RouteTemplate = "/Hospital/Wards/Downtime",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeHospital,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // HR recruitment (2026-11-08). A job application, FILES ONLY: the applicant's photo and documents live on
                // the document platform (owner rule — every file in the File Manager), owned through
                // JobApplicationDocumentOwnerResolver. No search, comments or picker: an application is reached from the
                // recruitment screens. On hire its files are COPIED onto the new Employee record; the application keeps its own.
                Code = JobApplication,
                DisplayNameAr = "طلب توظيف", DisplayNameEn = "Job application",
                Module = "Hr", Icon = "ki-outline ki-user-tick", Color = "primary",
                RouteTemplate = "/Admin/ApplicationDetail/{id}",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeHr,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // Stage 2A Batch A — the platform grant store, onboarded so the Grant Writer can record events.
                //
                // SupportsTimeline / Comments / Files / Followers are all FALSE, and it is NOT listed in the
                // record picker. A role grant is a security artefact, not a collaboration subject: a timeline
                // would render who-granted-what to anyone who can open a record, and a comment thread on a
                // privilege escalation is not a feature. The events exist for AUDIT, read through the platform
                // event monitor, which already applies its own authorization.
                //
                // PermissionScope is ScopeNone deliberately: no single module owns grant administration, and
                // attributing it to one would let that module's roles decide who may read security events.
                Code = PlatformRoleAssignment,
                DisplayNameAr = "تعيين دور", DisplayNameEn = "Role grant",
                Module = "Platform", Icon = "ki-outline ki-shield-tick", Color = "warning",
                RouteTemplate = null,
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeNone,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                // THE INCIDENT RECORD behind the Business Event Monitor. A dispatch that failed is
                // diagnosed and fixed by a person, and what they did is the single most valuable thing to
                // keep — it is what the next person reads when the same consumer fails again.
                //
                // SupportsTimeline is FALSE: the timeline is an end-user document widget and this is an
                // operator's log. SupportsComments and SupportsFiles are TRUE, which is what gives the
                // panel its notes, its authorship, its timestamps and its pasted screenshots.
                //
                // PermissionScope is ScopeNone for the same reason PlatformRoleAssignment uses it: no
                // module owns platform operations, and naming one would let that module's roles decide
                // who may read an incident. The monitor's [PlatformOps] gate is the only authority here,
                // and the endpoints re-ask it.
                //
                // Not ListedInRecordPicker, and no RouteTemplate: an event is not a record a user links
                // to from a document — it is reached from the monitor and nowhere else.
                Code = PlatformEvent,
                DisplayNameAr = "حدث المنصة", DisplayNameEn = "Platform event",
                Module = "Platform", Icon = "ki-outline ki-abstract-26", Color = "danger",
                RouteTemplate = null,
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = true,
                SupportsFiles = true, SupportsFollowers = false,
                PermissionScope = ScopeNone,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                Code = InventoryApproval,
                DisplayNameAr = "طلب اعتماد مخزني", DisplayNameEn = "Inventory approval",
                Module = "Inventory", Icon = "ki-outline ki-check-square", Color = "warning",
                RouteTemplate = "/Inventory/Approvals",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeInventory,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                Code = LeaveRequest,
                DisplayNameAr = "طلب إجازة", DisplayNameEn = "Leave request",
                Module = "Hr", Icon = "ki-outline ki-calendar-tick", Color = "info",
                RouteTemplate = "/People/Leaves",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = true, SupportsFollowers = false,   // HR3: files = the medical certificate (LeaveRequestDocumentOwnerResolver)
                PermissionScope = ScopeHr,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                Code = EmployeeRequest,
                DisplayNameAr = "طلب موظف", DisplayNameEn = "Employee request",
                Module = "Hr", Icon = "ki-outline ki-document", Color = "info",
                RouteTemplate = "/People/Requests",
                SupportsSearch = false, SupportsTimeline = false, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeHr,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                Code = Lead,
                DisplayNameAr = "عميل محتمل", DisplayNameEn = "Lead",
                Module = "Crm", Icon = "ki-outline ki-user", Color = "info",
                // A list screen, no per-lead page: the grid edits in place. A template without "{id}" is
                // the documented list-only form, as /Tasks/Index and /Project/Projects already are.
                RouteTemplate = "/Crm/Leads",
                SupportsSearch = false, SupportsTimeline = true, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeCrm,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                Code = Opportunity,
                DisplayNameAr = "فرصة بيعية", DisplayNameEn = "Opportunity",
                Module = "Crm", Icon = "ki-outline ki-basket", Color = "primary",
                RouteTemplate = "/Crm/Opportunities",
                SupportsSearch = false, SupportsTimeline = true, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeCrm,
                ListedInRecordPicker = false,
            },
            new EntityDefinition
            {
                Code = CrmAccount,
                DisplayNameAr = "حساب عميل", DisplayNameEn = "CRM account",
                Module = "Crm", Icon = "ki-outline ki-profile-circle", Color = "success",
                // The one CRM entity with a genuine per-id page: CrmController.AccountEditor(int? id)
                // returns a full view under _LayoutAccounting, and SaveAccount already redirects to it.
                RouteTemplate = "/Crm/AccountEditor?id={id}",
                SupportsSearch = false, SupportsTimeline = true, SupportsComments = false,
                SupportsFiles = false, SupportsFollowers = false,
                PermissionScope = ScopeCrm,
                ListedInRecordPicker = false,
            },
        };

        private static readonly Dictionary<string, EntityDefinition> ByCode =
            Definitions.ToDictionary(d => d.Code, StringComparer.Ordinal);

        public IReadOnlyList<EntityDefinition> GetDefinitions() => Definitions;

        public EntityDefinition GetDefinition(string entityCode)
            => TryGetDefinition(entityCode, out var d) ? d! : throw new EntityCodeNotRegisteredException(entityCode);

        public bool TryGetDefinition(string? entityCode, out EntityDefinition? definition)
        {
            definition = null;
            if (string.IsNullOrWhiteSpace(entityCode)) return false;
            if (!ByCode.TryGetValue(entityCode, out var d)) return false;
            definition = d;
            return true;
        }

        public bool IsValid(string? entityCode) => TryGetDefinition(entityCode, out _);

        public string? BuildUrl(string entityCode, int entityId)
        {
            // NULL, NOT A THROW, for a code this registry does not know. The declared contract is
            // "null when the type has no screen", and an unregistered type has no screen; every
            // caller already treats null as "no link". This used to call GetDefinition, which raises
            // EntityCodeNotRegisteredException, so one retired code could take down any caller that
            // had not guarded separately - and five of the eight had not. It is reached by ordinary
            // ageing rather than by a bug: a mention, a notification and a timeline row are HISTORY
            // and outlive the vocabulary they were written against.
            if (!TryGetDefinition(entityCode, out var def) || def == null) return null;
            if (string.IsNullOrEmpty(def.RouteTemplate)) return null;
            // A template without "{id}" is a list-only screen — return it as-is.
            return def.RouteTemplate.Contains("{id}", StringComparison.Ordinal)
                ? def.RouteTemplate.Replace("{id}", entityId.ToString(), StringComparison.Ordinal)
                : def.RouteTemplate;
        }

        // Search queries lifted from TM-2 TaskLinkResolver.SearchAsync unchanged (same filters, ordering
        // and take) so the promoted registry returns identical rows to the pre-kernel picker.
        public async Task<List<EntitySearchResult>> SearchAsync(string entityCode, string? query, BusinessContext context, CancellationToken cancellationToken = default)
        {
            var def = GetDefinition(entityCode);
            if (!def.SupportsSearch) return new List<EntitySearchResult>();

            int companyId = context.CompanyId;
            var term = (query ?? "").Trim();
            bool any = term.Length == 0;

            List<(int Id, string Label)> rows = entityCode switch
            {
                SalesInvoice => await _db.SalesInvoices.AsNoTracking()
                    .Where(i => i.CompanyID == companyId && (any || (i.InvoiceNo != null && i.InvoiceNo.Contains(term))))
                    .OrderByDescending(i => i.ID).Take(SearchTake)
                    .Select(i => new ValueTuple<int, string>(i.ID, i.InvoiceNo ?? ("#" + i.ID))).ToListAsync(cancellationToken),

                // Slice 2: mirrors the SalesInvoice search (number contains, newest first, same take) and the
                // PurchaseInvoicesData list screen, which also filters on InvoiceNo.
                PurchaseInvoice => await _db.PurchaseInvoices.AsNoTracking()
                    .Where(i => i.CompanyID == companyId && (any || (i.InvoiceNo != null && i.InvoiceNo.Contains(term))))
                    .OrderByDescending(i => i.ID).Take(SearchTake)
                    .Select(i => new ValueTuple<int, string>(i.ID, i.InvoiceNo ?? ("#" + i.ID))).ToListAsync(cancellationToken),

                // Slice 3: quotations search by document number, same shape as the invoice searches.
                Quotation => await _db.Quotations.AsNoTracking()
                    .Where(q => q.CompanyID == companyId && (any || (q.QuoteNo != null && q.QuoteNo.Contains(term))))
                    .OrderByDescending(q => q.ID).Take(SearchTake)
                    .Select(q => new ValueTuple<int, string>(q.ID, q.QuoteNo ?? ("#" + q.ID))).ToListAsync(cancellationToken),

                JournalEntry => await _db.JournalEntries.AsNoTracking()
                    .Where(j => j.CompanyID == companyId && (any || j.EntryNo.Contains(term)))
                    .OrderByDescending(j => j.ID).Take(SearchTake)
                    .Select(j => new ValueTuple<int, string>(j.ID, j.EntryNo)).ToListAsync(cancellationToken),

                Customer => await _db.Customers.AsNoTracking()
                    .Where(c => c.CompanyID == companyId && (any || c.Name.Contains(term)))
                    .OrderBy(c => c.Name).Take(SearchTake)
                    .Select(c => new ValueTuple<int, string>(c.ID, c.Name)).ToListAsync(cancellationToken),

                Supplier => await _db.Vendors.AsNoTracking()
                    .Where(v => v.CompanyID == companyId && (any || v.Name.Contains(term)))
                    .OrderBy(v => v.Name).Take(SearchTake)
                    .Select(v => new ValueTuple<int, string>(v.ID, v.Name)).ToListAsync(cancellationToken),

                ManufWorkOrder => await _db.ManufWorkOrders.AsNoTracking()
                    .Where(w => w.CompanyID == companyId && (any || (w.WoNo != null && w.WoNo.Contains(term))))
                    .OrderByDescending(w => w.ID).Take(SearchTake)
                    .Select(w => new ValueTuple<int, string>(w.ID, w.WoNo ?? ("#" + w.ID))).ToListAsync(cancellationToken),

                PosOrder => await _db.PosOrders.AsNoTracking()
                    .Where(o => o.CompanyId == companyId && (any || (o.ReceiptNo != null && o.ReceiptNo.Contains(term))))
                    .OrderByDescending(o => o.ID).Take(SearchTake)
                    .Select(o => new ValueTuple<int, string>(o.ID, o.ReceiptNo ?? ("#" + o.ID))).ToListAsync(cancellationToken),

                // THE COMPANY PREDICATE IS FIRST, AND IT IS EXPLICIT.
                //
                // WHAT USED TO BE HERE, and why the note that defended it was wrong. This case carried a
                // "KNOWN DEVIATION ... preserved deliberately" comment: the TM-2 picker never filtered by
                // company, and adding the filter was said to risk hiding employees from an existing
                // multi-company picker. That reasoning protects a convenience and pays for it with a
                // tenant boundary. Typing one letter into the record picker returned every company's
                // staff, by name - and TaskLinkResolver passes straight through to this method, so the
                // leak was reachable from /Tasks/LinkSearch, not merely present in a library.
                //
                // EMPLOYEE IS NOT GLOBALLY FILTERED AND CANNOT BE. CompanyQueryFilters lists it among the
                // deliberately-unfiltered entities with the reason: "the company is resolved FROM it -
                // filtering is circular". So a global filter will never arrive to cover this, and an
                // explicit predicate is the only thing between two tenants. It is applied BEFORE the name
                // match, the ordering and the projection, so no foreign row is ever ranked or taken: Take
                // runs after it, and a cap applied to a cross-tenant set is a cap on the wrong set.
                //
                // SEARCHES BOTH NAMES. It matched FullName only, so typing an English name returned
                // nothing - and the label it returned was Arabic even on an English screen.
                Employee => (await _db.Employee.AsNoTracking()
                    .Where(e => e.EmpCompanyID == companyId)
                    .Where(e => e.FullName != null && e.FullName != "")
                    .Where(e => any
                        || (e.FullName != null && e.FullName.Contains(term))
                        || (e.FullNameEn != null && e.FullNameEn.Contains(term)))
                    .OrderByDisplayName().Take(SearchTake)
                    .Select(e => new { e.ID, e.FullName, e.FullNameEn })
                    .ToListAsync(cancellationToken))
                    .Select(e => new ValueTuple<int, string>(e.ID, EmployeeNames.Of(e.FullName, e.FullNameEn)))
                    .ToList(),

                Project => await _db.Projects.AsNoTracking()
                    .Where(p => p.CompanyID == companyId && (any || p.Name.Contains(term) || p.Code.Contains(term)))
                    .OrderBy(p => p.Name).Take(SearchTake)
                    .Select(p => new ValueTuple<int, string>(p.ID, p.Code + " — " + p.Name)).ToListAsync(cancellationToken),

                Item => await _db.Items.AsNoTracking()
                    .Where(i => i.CompanyID == companyId && (any || i.Name.Contains(term) || (i.ItemCode != null && i.ItemCode.Contains(term))))
                    .OrderBy(i => i.Name).Take(SearchTake)
                    .Select(i => new ValueTuple<int, string>(i.ID, (i.ItemCode ?? "") + " — " + i.Name)).ToListAsync(cancellationToken),

                // Tasks & Calendar integration (TAB 4). Both filter by company, so a search can never
                // surface another tenant's row. Calendar deliberately does NOT apply the per-employee
                // visibility rule here: this is the link picker, and CalendarService.Visible() remains the
                // only place that decides who may READ an event — see the note on ResolveAsync below.
                Task => await _db.TaskItems.AsNoTracking()
                    .Where(t => t.CompanyId == companyId && (any || t.Title.Contains(term)))
                    .OrderByDescending(t => t.ID).Take(SearchTake)
                    .Select(t => new ValueTuple<int, string>(t.ID, t.Title)).ToListAsync(cancellationToken),

                HospitalRoom => await _db.HospitalRooms.AsNoTracking()
                    .Where(r => r.CompanyId == companyId && r.IsActive && (any || r.Number.Contains(term) || (r.Name != null && r.Name.Contains(term))))
                    .OrderBy(r => r.Number).Take(SearchTake)
                    .Select(r => new ValueTuple<int, string>(r.ID, r.Name == null ? r.Number : r.Number + " — " + r.Name)).ToListAsync(cancellationToken),

                HospitalPatient => await HospitalPatientRowsAsync(context, term, any, cancellationToken),

                CalendarEvent => await _db.CalendarEvents.AsNoTracking()
                    .Where(e => e.CompanyID == companyId && e.DeletedAt == null && (any || e.Title.Contains(term)))
                    .OrderByDescending(e => e.StartAt).Take(SearchTake)
                    .Select(e => new ValueTuple<int, string>(e.Id, e.Title)).ToListAsync(cancellationToken),

                // THE PICKER PROMISED THESE AND THE SWITCH NEVER ANSWERED.
                //
                // All twelve are ListedInRecordPicker AND SupportsSearch, and every one of them fell
                // through to the empty default - so choosing "أمر بيع" in any picker in the product
                // returned "No results found" with the rows sitting in the table. SupportsSearch is a
                // promise the registry makes to every caller; an unimplemented arm breaks it silently,
                // which is the worst way for a list to be empty.
                //
                // Each mirrors the SalesInvoice arm exactly - company scope, number contains, newest
                // first, same take - because a picker that sorts or filters differently per document
                // type is a picker nobody can predict. The number fields are the ones ResolveAsync
                // already uses to label the same rows.
                PurchaseOrder => await _db.PurchaseOrders.AsNoTracking()
                    .Where(d => d.CompanyID == companyId && (any || (d.OrderNo != null && d.OrderNo.Contains(term))))
                    .OrderByDescending(d => d.ID).Take(SearchTake)
                    .Select(d => new ValueTuple<int, string>(d.ID, d.OrderNo ?? ("#" + d.ID))).ToListAsync(cancellationToken),

                GoodsReceipt => await _db.GoodsReceipts.AsNoTracking()
                    .Where(d => d.CompanyID == companyId && (any || (d.ReceiptNo != null && d.ReceiptNo.Contains(term))))
                    .OrderByDescending(d => d.ID).Take(SearchTake)
                    .Select(d => new ValueTuple<int, string>(d.ID, d.ReceiptNo ?? ("#" + d.ID))).ToListAsync(cancellationToken),

                SalesOrder => await _db.SalesOrders.AsNoTracking()
                    .Where(d => d.CompanyID == companyId && (any || (d.OrderNo != null && d.OrderNo.Contains(term))))
                    .OrderByDescending(d => d.ID).Take(SearchTake)
                    .Select(d => new ValueTuple<int, string>(d.ID, d.OrderNo ?? ("#" + d.ID))).ToListAsync(cancellationToken),

                DeliveryNote => await _db.DeliveryNotes.AsNoTracking()
                    .Where(d => d.CompanyID == companyId && (any || (d.DeliveryNo != null && d.DeliveryNo.Contains(term))))
                    .OrderByDescending(d => d.ID).Take(SearchTake)
                    .Select(d => new ValueTuple<int, string>(d.ID, d.DeliveryNo ?? ("#" + d.ID))).ToListAsync(cancellationToken),

                StockTransfer => await _db.StockTransfers.AsNoTracking()
                    .Where(d => d.CompanyID == companyId && (any || (d.TransferNo != null && d.TransferNo.Contains(term))))
                    .OrderByDescending(d => d.ID).Take(SearchTake)
                    .Select(d => new ValueTuple<int, string>(d.ID, d.TransferNo ?? ("#" + d.ID))).ToListAsync(cancellationToken),

                StockCount => await _db.StockCounts.AsNoTracking()
                    .Where(d => d.CompanyID == companyId && (any || (d.CountNo != null && d.CountNo.Contains(term))))
                    .OrderByDescending(d => d.ID).Take(SearchTake)
                    .Select(d => new ValueTuple<int, string>(d.ID, d.CountNo ?? ("#" + d.ID))).ToListAsync(cancellationToken),

                StockWriteOff => await _db.StockWriteOffs.AsNoTracking()
                    .Where(d => d.CompanyID == companyId && (any || (d.WriteOffNo != null && d.WriteOffNo.Contains(term))))
                    .OrderByDescending(d => d.ID).Take(SearchTake)
                    .Select(d => new ValueTuple<int, string>(d.ID, d.WriteOffNo ?? ("#" + d.ID))).ToListAsync(cancellationToken),

                LandedCost => await _db.LandedCosts.AsNoTracking()
                    .Where(d => d.CompanyID == companyId && (any || (d.LandedNo != null && d.LandedNo.Contains(term))))
                    .OrderByDescending(d => d.ID).Take(SearchTake)
                    .Select(d => new ValueTuple<int, string>(d.ID, d.LandedNo ?? ("#" + d.ID))).ToListAsync(cancellationToken),

                SalesReturn => await _db.SalesReturns.AsNoTracking()
                    .Where(r => r.CompanyID == companyId && (any || (r.ReturnNo != null && r.ReturnNo.Contains(term))))
                    .OrderByDescending(r => r.ID).Take(SearchTake)
                    .Select(r => new ValueTuple<int, string>(r.ID, r.ReturnNo ?? ("#" + r.ID))).ToListAsync(cancellationToken),

                PurchaseReturn => await _db.PurchaseReturns.AsNoTracking()
                    .Where(r => r.CompanyID == companyId && (any || (r.ReturnNo != null && r.ReturnNo.Contains(term))))
                    .OrderByDescending(r => r.ID).Take(SearchTake)
                    .Select(r => new ValueTuple<int, string>(r.ID, r.ReturnNo ?? ("#" + r.ID))).ToListAsync(cancellationToken),

                Receipt => await _db.Receipts.AsNoTracking()
                    .Where(r => r.CompanyID == companyId && (any || (r.ReceiptNo != null && r.ReceiptNo.Contains(term))))
                    .OrderByDescending(r => r.ID).Take(SearchTake)
                    .Select(r => new ValueTuple<int, string>(r.ID, r.ReceiptNo ?? ("#" + r.ID))).ToListAsync(cancellationToken),

                Payment => await _db.Payments.AsNoTracking()
                    .Where(p => p.CompanyID == companyId && (any || (p.PaymentNo != null && p.PaymentNo.Contains(term))))
                    .OrderByDescending(p => p.ID).Take(SearchTake)
                    .Select(p => new ValueTuple<int, string>(p.ID, p.PaymentNo ?? ("#" + p.ID))).ToListAsync(cancellationToken),

                // THE SEARCHABLE ENTITY THAT COULD NOT BE FOUND.
                //
                // CrmTicket declares SupportsSearch = true and had no arm here, so it fell to the
                // default below and every search for a ticket returned an empty list. Not an error, not
                // a refusal - just nothing, which reads as "no tickets match" however many there are.
                //
                // BILINGUAL ON BOTH HALVES, because the ticket carries a twin: Subject is what the
                // author typed and SubjectEn is its English twin, and matching only the first means an
                // English subject is unreachable by its own words - the same defect the Employee search
                // above was fixed for. The LABEL is resolved after materialisation, because
                // DisplayName.Of reads the UI culture and has no SQL translation.
                CrmTicket => (await _db.CrmTickets.AsNoTracking()
                    .Where(t => t.CompanyID == companyId)
                    .Where(t => any
                        || t.Subject.Contains(term)
                        || (t.SubjectEn != null && t.SubjectEn.Contains(term)))
                    .OrderByDescending(t => t.ID).Take(SearchTake)
                    .Select(t => new { t.ID, t.Subject, t.SubjectEn })
                    .ToListAsync(cancellationToken))
                    .Select(t => new ValueTuple<int, string>(
                        t.ID, CrossBuy.BL.DisplayName.Of(t.Subject, t.SubjectEn) is { Length: > 0 } s
                            ? s : ("#" + t.ID)))
                    .ToList(),

                _ => new List<(int, string)>(),
            };

            // A type with no detail screen has no {id} in its template, so BuildUrl can only return
            // the list. Handing that back unchanged is what made every employee hit open the whole
            // roster. The term goes on the address instead, which the list screens seed their search
            // box from, and the row says plainly that a list is what opens.
            bool opensList = !string.IsNullOrEmpty(def.RouteTemplate)
                             && !def.RouteTemplate.Contains("{id}", StringComparison.Ordinal);

            return rows.Select(r =>
            {
                var url = BuildUrl(def.Code, r.Id);
                if (opensList && !string.IsNullOrEmpty(url) && !string.IsNullOrWhiteSpace(r.Label))
                {
                    // The label is the thing the search matched on, so it is the term most likely to
                    // find the row again. '|' separates terms in the tag box, so a label carrying one
                    // would arrive as two filters and match nothing.
                    url += (url.Contains('?', StringComparison.Ordinal) ? "&" : "?")
                         + "q=" + Uri.EscapeDataString(r.Label.Replace("|", " ", StringComparison.Ordinal));
                }
                return new EntitySearchResult
                {
                    EntityCode = def.Code,
                    EntityId = r.Id,
                    Label = r.Label,
                    Url = url,
                    OpensList = opensList,
                };
            }).ToList();
        }

        // Resolve queries lifted from TM-2 TaskLinkResolver.ResolveAsync unchanged.
        public async Task<EntityResolveResult> ResolveAsync(string entityCode, int entityId, BusinessContext context, CancellationToken cancellationToken = default)
        {
            var def = GetDefinition(entityCode);
            int companyId = context.CompanyId;
            string? label = null;

            switch (entityCode)
            {
                // The platform event, so its resolution record can be company-checked like any other
                // record. The predicate carries CompanyID, so an event belonging to another company is
                // NOT FOUND rather than found-and-refused — the same shape every case above uses.
                case PlatformEvent:
                    label = await _db.BusinessEvents.AsNoTracking()
                        .Where(e => e.EventId == entityId && e.CompanyID == companyId)
                        .Select(e => e.EventType + " #" + e.EventId).FirstOrDefaultAsync(cancellationToken);
                    break;
                // THE SUPPORT TICKET. Registering an entity is only half of it: without a case HERE the
                // platform cannot resolve the record, BelongsToCompanyAsync answers "not in this company",
                // and every capability built on the registration is denied for a reason that names the
                // company rather than the gap. That is how the conversation panel failed its first run.
                //
                // CompanyID is in the WHERE clause, like every case around it, so a ticket in another
                // company is NOT FOUND rather than found and then refused.
                case CrmTicket:
                    label = await _db.CrmTickets.AsNoTracking()
                        .Where(t => t.ID == entityId && t.CompanyID == companyId)
                        .Select(t => t.Subject ?? ("#" + t.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case SalesInvoice:
                    label = await _db.SalesInvoices.AsNoTracking()
                        .Where(i => i.ID == entityId && i.CompanyID == companyId)
                        .Select(i => i.InvoiceNo ?? ("#" + i.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case PurchaseInvoice:
                    label = await _db.PurchaseInvoices.AsNoTracking()
                        .Where(i => i.ID == entityId && i.CompanyID == companyId)
                        .Select(i => i.InvoiceNo ?? ("#" + i.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case PurchaseOrder:
                    label = await _db.PurchaseOrders.AsNoTracking()
                        .Where(d => d.ID == entityId && d.CompanyID == companyId)
                        .Select(d => d.OrderNo ?? ("#" + d.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case GoodsReceipt:
                    label = await _db.GoodsReceipts.AsNoTracking()
                        .Where(d => d.ID == entityId && d.CompanyID == companyId)
                        .Select(d => d.ReceiptNo ?? ("#" + d.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case SalesOrder:
                    label = await _db.SalesOrders.AsNoTracking()
                        .Where(d => d.ID == entityId && d.CompanyID == companyId)
                        .Select(d => d.OrderNo ?? ("#" + d.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case DeliveryNote:
                    label = await _db.DeliveryNotes.AsNoTracking()
                        .Where(d => d.ID == entityId && d.CompanyID == companyId)
                        .Select(d => d.DeliveryNo ?? ("#" + d.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case StockTransfer:
                    label = await _db.StockTransfers.AsNoTracking()
                        .Where(d => d.ID == entityId && d.CompanyID == companyId)
                        .Select(d => d.TransferNo ?? ("#" + d.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case StockCount:
                    label = await _db.StockCounts.AsNoTracking()
                        .Where(d => d.ID == entityId && d.CompanyID == companyId)
                        .Select(d => d.CountNo ?? ("#" + d.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case StockWriteOff:
                    label = await _db.StockWriteOffs.AsNoTracking()
                        .Where(d => d.ID == entityId && d.CompanyID == companyId)
                        .Select(d => d.WriteOffNo ?? ("#" + d.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case LandedCost:
                    label = await _db.LandedCosts.AsNoTracking()
                        .Where(d => d.ID == entityId && d.CompanyID == companyId)
                        .Select(d => d.LandedNo ?? ("#" + d.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;

                // THE RESOLVER IS THE TENANCY CHECK, not a label lookup — PlatformPermissionProvider
                // asks it "does this row exist in the caller's company" before any module role is
                // consulted, so a registered code with no case here is denied for every action. That
                // is why the returns' conversation and timeline answered 403 the moment they were
                // registered and before this was added.
                case SalesReturn:
                    label = await _db.SalesReturns.AsNoTracking()
                        .Where(r => r.ID == entityId && r.CompanyID == companyId)
                        .Select(r => r.ReturnNo ?? ("#" + r.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case PurchaseReturn:
                    label = await _db.PurchaseReturns.AsNoTracking()
                        .Where(r => r.ID == entityId && r.CompanyID == companyId)
                        .Select(r => r.ReturnNo ?? ("#" + r.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case Receipt:
                    label = await _db.Receipts.AsNoTracking()
                        .Where(r => r.ID == entityId && r.CompanyID == companyId)
                        .Select(r => r.ReceiptNo ?? ("#" + r.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case Payment:
                    label = await _db.Payments.AsNoTracking()
                        .Where(p => p.ID == entityId && p.CompanyID == companyId)
                        .Select(p => p.PaymentNo ?? ("#" + p.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case Quotation:
                    label = await _db.Quotations.AsNoTracking()
                        .Where(q => q.ID == entityId && q.CompanyID == companyId)
                        .Select(q => q.QuoteNo ?? ("#" + q.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case JournalEntry:
                    label = await _db.JournalEntries.AsNoTracking()
                        .Where(j => j.ID == entityId && j.CompanyID == companyId)
                        .Select(j => j.EntryNo).FirstOrDefaultAsync(cancellationToken);
                    break;
                case Customer:
                    label = await _db.Customers.AsNoTracking()
                        .Where(c => c.ID == entityId && c.CompanyID == companyId)
                        .Select(c => c.Name).FirstOrDefaultAsync(cancellationToken);
                    break;
                case Supplier:
                    label = await _db.Vendors.AsNoTracking()
                        .Where(v => v.ID == entityId && v.CompanyID == companyId)
                        .Select(v => v.Name).FirstOrDefaultAsync(cancellationToken);
                    break;
                case ManufWorkOrder:
                    label = await _db.ManufWorkOrders.AsNoTracking()
                        .Where(w => w.ID == entityId && w.CompanyID == companyId)
                        .Select(w => w.WoNo ?? ("#" + w.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case Item:
                    label = await _db.Items.AsNoTracking()
                        .Where(i => i.ID == entityId && i.CompanyID == companyId)
                        .Select(i => (i.ItemCode ?? "") + " — " + i.Name).FirstOrDefaultAsync(cancellationToken);
                    break;
                case Employee:
                    // AN ID IS NOT AN IDENTITY. Resolving on e.ID alone turned any integer into another
                    // company's employee NAME, and Found = true made it a working deep link. Every
                    // neighbouring case here pairs the id with the company for exactly that reason; this
                    // one was the exception, defended by the same stale TM-2 note as the search above.
                    //
                    // Absent and other-company now answer IDENTICALLY - the label degrades to "#id" and
                    // Url is null - so an id cannot be used as an oracle for which employees exist.
                    label = await _db.Employee.AsNoTracking()
                        .Where(e => e.ID == entityId && e.EmpCompanyID == companyId)
                        .Select(EmployeeNames.Display()).FirstOrDefaultAsync(cancellationToken);
                    break;
                case ProjectBilling:
                    label = await _db.ProgressBillings.AsNoTracking()
                        .Where(b => b.ID == entityId && b.CompanyID == companyId)
                        .Select(b => "#" + b.BillingNo).FirstOrDefaultAsync(cancellationToken);
                    break;
                case Project:
                    label = await _db.Projects.AsNoTracking()
                        .Where(p => p.ID == entityId && p.CompanyID == companyId)
                        .Select(p => p.Code + " — " + p.Name).FirstOrDefaultAsync(cancellationToken);
                    break;
                // through Project here would undo it. No request-supplied company, no CompanyId = 1
                // fallback, and the company comes from BusinessContext alone.
                //
                // ONE QUERY, ONE COLUMN. The label is the milestone's own Name, exactly as Customer,
                // Lead and CrmAccount resolve theirs - no join to the project, no status text, no
                // date. A resolved label is rendered wherever a link to this record appears, so it
                // carries the record's name and nothing about its state.
                //
                // NO STATUS FILTER: resolution answers whether the record exists in this company,
                // never whether it is still actionable. A completed or cancelled milestone resolves.
                case ProjectMilestone:
                    label = await _db.ProjectMilestones.AsNoTracking()
                        .Where(m => m.ID == entityId && m.CompanyID == companyId)
                        .Select(m => m.Name).FirstOrDefaultAsync(cancellationToken);
                    break;
                case PosOrder:
                    label = await _db.PosOrders.AsNoTracking()
                        .Where(o => o.ID == entityId && o.CompanyId == companyId)
                        .Select(o => o.ReceiptNo ?? ("#" + o.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;

                // ---- Tasks & Calendar integration (TAB 4) ----
                case Task:
                    label = await _db.TaskItems.AsNoTracking()
                        .Where(t => t.ID == entityId && t.CompanyId == companyId)
                        .Select(t => t.Title).FirstOrDefaultAsync(cancellationToken);
                    break;

                // A LABEL only, and company-filtered. Resolving a title is not the same as being allowed to
                // OPEN the event: CalendarService.Visible() (organiser / company-scope / attendee) remains the
                // read decision, and nothing here bypasses it. A Personal event the caller may not see still
                // resolves to its title here — which is why this code is not in the record picker, and why the
                // agenda redacts rather than relying on this path.
                case HospitalRoom:
                    label = await _db.HospitalRooms.AsNoTracking()
                        .Where(r => r.ID == entityId && r.CompanyId == companyId)
                        .Select(r => r.Name == null ? r.Number : r.Number + " — " + r.Name).FirstOrDefaultAsync(cancellationToken);
                    break;

                case HospitalPatient:
                    {
                        var pt = await _db.HospitalPatients.AsNoTracking()
                            .Where(p => p.ID == entityId && p.CompanyId == companyId)
                            .Select(p => new { p.Mrn, p.Name }).FirstOrDefaultAsync(cancellationToken);
                        var hidden = pt == null ? null : await HiddenPatientsAsync(context, cancellationToken);
                        label = pt == null ? null : pt.Mrn + " — " + (hidden == null || hidden.Contains(entityId) ? CrossBuy.BL.Hospital.HospitalNameMask.Ar : pt.Name);
                    }
                    break;

                case HospitalRadOrder:
                    label = await _db.HospitalRadOrders.AsNoTracking()
                        .Where(o => o.ID == entityId && o.CompanyId == companyId)
                        .Select(o => o.AccessionNo + " — " + o.Name).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalOrthoCase:
                    label = await (from c in _db.Set<CrossBuy.Models.Context.Hospital.HospitalOrthoCase>().AsNoTracking()
                                   join p in _db.HospitalPatients.AsNoTracking() on c.PatientId equals p.ID
                                   where c.ID == entityId && c.CompanyId == companyId && p.CompanyId == companyId
                                   select new { c.CaseNo, PatientId = p.ID, p.Name }).FirstOrDefaultAsync(cancellationToken) is { } oc
                        ? oc.CaseNo + " — " + ((await HiddenPatientsAsync(context, cancellationToken)) is int[] hid && !hid.Contains(oc.PatientId) ? oc.Name : CrossBuy.BL.Hospital.HospitalNameMask.Ar)
                        : null;
                    break;
                // Hospital record conversations (owner 2026-11-24): the record's own number with the patient's file number
                case HospitalEncounter:
                    label = await (from e in _db.Set<CrossBuy.Models.Context.Hospital.HospitalEncounter>().AsNoTracking()
                                   join p in _db.HospitalPatients.AsNoTracking() on e.PatientId equals p.ID
                                   where e.ID == entityId && e.CompanyId == companyId
                                   select "#" + e.ID.ToString() + " — " + p.Mrn).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalLabOrder:
                    label = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalLabOrder>().AsNoTracking()
                        .Where(o => o.ID == entityId && o.CompanyId == companyId)
                        .Select(o => o.AccessionNo).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalBill:
                    label = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalBill>().AsNoTracking()
                        .Where(b => b.ID == entityId && b.CompanyId == companyId)
                        .Select(b => b.BillNo).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalEstimate:
                    label = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalEstimate>().AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId)
                        .Select(x => x.EstimateNo).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalLabour:
                    label = await (from l in _db.Set<CrossBuy.Models.Context.Hospital.HospitalLabour>().AsNoTracking()
                                   join p in _db.HospitalPatients.AsNoTracking() on l.PatientId equals p.ID
                                   where l.ID == entityId && l.CompanyId == companyId
                                   select "#" + l.ID.ToString() + " — " + p.Mrn).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalPregnancy:
                    label = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalPregnancy>().AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId)
                        .Select(x => x.PregnancyNo).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalRehabEpisode:
                    label = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalRehabEpisode>().AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId)
                        .Select(x => x.EpisodeNo).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalMorgueCase:
                    label = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalMorgueCase>().AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId)
                        .Select(x => x.CaseNo).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalConsultRequest:
                    label = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalConsultRequest>().AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId)
                        .Select(x => x.RequestNo).FirstOrDefaultAsync(cancellationToken);
                    break;
                case FixedAsset:
                    label = await _db.FixedAssets.AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyID == companyId)
                        .Select(x => x.AssetNo ?? x.Name).FirstOrDefaultAsync(cancellationToken);
                    break;
                case BankReconciliation:
                    label = await (from r in _db.BankReconciliations.AsNoTracking()
                                   join b in _db.BankAccounts.AsNoTracking() on r.BankAccountId equals b.ID
                                   where r.ID == entityId && r.CompanyID == companyId
                                   select b.BankName + " " + r.StatementDate.Year + "-" + r.StatementDate.Month + "-" + r.StatementDate.Day).FirstOrDefaultAsync(cancellationToken);
                    break;
                case VatReturn:
                    label = (await _db.VatReturns.AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyID == companyId)
                        .Select(x => new { x.PeriodStart, x.PeriodEnd }).FirstOrDefaultAsync(cancellationToken)) is { } vr
                        ? vr.PeriodStart.ToString("yyyy-MM-dd") + " – " + vr.PeriodEnd.ToString("yyyy-MM-dd") : null;
                    break;
                case VatPeriod:
                    label = CrossBuy.BL.Platform.Orchestration.VatReturnKeys.PeriodStartOf(entityId)?.ToString("yyyy-MM-dd");
                    break;
                case PosSyncConflict:
                    label = await _db.PosSyncConflicts.AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId)
                        .Select(x => x.ConflictType + " #" + x.ID).FirstOrDefaultAsync(cancellationToken);
                    break;
                case TaskRecurrence:
                    label = await _db.TaskRecurrences.AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId)
                        .Select(x => x.Title).FirstOrDefaultAsync(cancellationToken);
                    break;
                case TaskRequest:
                    label = await _db.TaskRequests.AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId)
                        .Select(x => x.Subject).FirstOrDefaultAsync(cancellationToken);
                    break;
                case StockBatch:
                    label = await _db.StockBatches.AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyID == companyId)
                        .Select(x => x.BatchNo).FirstOrDefaultAsync(cancellationToken);
                    break;
                case CrmConversation:
                    label = await _db.Set<CrossBuy.Models.Context.Crm.CrmConversation>().AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId)
                        .Select(x => x.DisplayName ?? x.Phone ?? x.Email).FirstOrDefaultAsync(cancellationToken);
                    break;
                case FiscalPeriod:
                    label = (await (from p in _db.FiscalPeriods.AsNoTracking()
                                    join y in _db.FiscalYears.AsNoTracking() on p.FiscalYearId equals y.ID
                                    where p.ID == entityId && y.CompanyID == companyId
                                    select new { p.StartDate, p.EndDate }).FirstOrDefaultAsync(cancellationToken)) is { } fp
                        ? fp.StartDate.ToString("yyyy-MM-dd") + " – " + fp.EndDate.ToString("yyyy-MM-dd") : null;
                    break;
                case ChatMessageFile:
                case ChatGroupPicture:
                    // the conversation, in this company; a direct conversation has no title, so its number names it
                    label = await _db.Conversations.AsNoTracking()
                        .Where(c => c.ID == entityId && c.CompanyID == companyId)
                        .Select(c => c.Title ?? ("#" + c.ID)).FirstOrDefaultAsync(cancellationToken);
                    break;
                case DailySiteReport:
                    label = await _db.Set<CrossBuy.Models.Context.Construction.ConstructionDailySiteReport>().AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyID == companyId)
                        .Select(x => x.ReportDate.ToString("yyyy-MM-dd")).FirstOrDefaultAsync(cancellationToken);
                    break;
                case PosShift:
                    // A shift carries no company of its own: it belongs to its terminal's branch.
                    label = await (from s in _db.PosShifts.AsNoTracking()
                                   join t in _db.PosTerminals.AsNoTracking() on s.TerminalId equals t.ID
                                   join b in _db.Branches.AsNoTracking() on t.BranchId equals b.ID
                                   where s.ID == entityId && b.CompanyID == companyId
                                   select t.Name + " · " + s.ShiftType).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalDispense:
                    label = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalDispense>().AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId)
                        .Select(x => x.RxNo).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalReferral:
                    label = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalReferral>().AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId)
                        .Select(x => x.ReferralNo).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalAdmission:
                    label = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalAdmission>().AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId)
                        .Select(x => "#" + x.ID).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalClaimBatch:
                    label = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalClaimBatch>().AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId)
                        .Select(x => x.BatchNo).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalPreauth:
                    label = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalPreauth>().AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId)
                        .Select(x => x.RequestNo).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalConsent:
                    label = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalConsent>().AsNoTracking()
                        .Where(c => c.ID == entityId && c.CompanyId == companyId)
                        .Select(c => c.ConsentNo + " — " + c.Title).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalCall:
                    label = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalCall>().AsNoTracking()
                        .Where(c => c.ID == entityId && c.CompanyId == companyId)
                        .Select(c => "CALL-" + c.ID.ToString()).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalSnomedImport:   // SQL-162: resolved with its company, or it is "not in company" to the platform
                    label = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalSnomedImport>().AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId && x.Kind == CrossBuy.Models.Context.Hospital.HospitalSnomedImportKind.Pairs)
                        .Select(x => x.FileName).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalSnomedDxImport:   // SQL-164: with its company AND its kind, or the platform denies every capability
                    label = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalSnomedImport>().AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId && x.Kind == CrossBuy.Models.Context.Hospital.HospitalSnomedImportKind.Dx)
                        .Select(x => x.FileName).FirstOrDefaultAsync(cancellationToken);
                    break;
                case HospitalRestoreDrill:   // sg108: with its company, or the platform denies every capability
                {
                    var drill = await _db.Set<CrossBuy.Models.Context.Hospital.HospitalRestoreDrill>().AsNoTracking()
                        .Where(x => x.ID == entityId && x.CompanyId == companyId).Select(x => (int?)x.ID).FirstOrDefaultAsync(cancellationToken);
                    label = drill is int d ? "DRILL-" + d : null;
                    break;
                }

                case JobApplication:
                    label = await _db.JobApplications.AsNoTracking()
                        .Where(a => a.ID == entityId && a.CompanyID == companyId)
                        .Select(a => "#" + a.ApplicationNo + " — " + (a.FullName ?? (a.FirstName + " " + a.LastName))).FirstOrDefaultAsync(cancellationToken);
                    break;

                case CalendarEvent:
                    label = await _db.CalendarEvents.AsNoTracking()
                        .Where(e => e.Id == entityId && e.CompanyID == companyId && e.DeletedAt == null)
                        .Select(e => e.Title).FirstOrDefaultAsync(cancellationToken);
                    break;
                case Lead:
                    label = await _db.Leads.AsNoTracking()
                        .Where(l => l.ID == entityId && l.CompanyID == companyId)
                        .Select(l => l.Name).FirstOrDefaultAsync(cancellationToken);
                    break;
                case Opportunity:
                    label = await _db.Opportunities.AsNoTracking()
                        .Where(o => o.ID == entityId && o.CompanyID == companyId)
                        .Select(o => o.Title).FirstOrDefaultAsync(cancellationToken);
                    break;
                case CrmAccount:
                    label = await _db.CrmAccounts.AsNoTracking()
                        .Where(a => a.ID == entityId && a.CompanyID == companyId)
                        .Select(a => a.Name).FirstOrDefaultAsync(cancellationToken);
                    break;
                case InventoryApproval:
                    label = await _db.InventoryApprovals.AsNoTracking()
                        .Where(a => a.ID == entityId && a.CompanyID == companyId)
                        .Select(a => a.DocType + " #" + a.ID).FirstOrDefaultAsync(cancellationToken);
                    break;
                case LeaveRequest:
                    label = await _db.LeaveRequests.AsNoTracking()
                        .Where(r => r.ID == entityId
                            && _db.Employee.Any(e => e.ID == r.EmployeeID && e.EmpCompanyID == companyId))
                        .Select(r => "#" + r.ID).FirstOrDefaultAsync(cancellationToken);
                    break;
                case EmployeeRequest:
                    label = await _db.EmployeeRequests.AsNoTracking()
                        .Where(r => r.ID == entityId && r.CompanyID == companyId)
                        .Select(r => "#" + r.ID).FirstOrDefaultAsync(cancellationToken);
                    break;
            }

            bool found = label != null;
            return new EntityResolveResult
            {
                EntityCode = def.Code,
                EntityId = entityId,
                Label = label ?? ("#" + entityId),
                // A missing row gets no deep link — never navigate to a record that is gone.
                Url = found ? BuildUrl(def.Code, entityId) : null,
                Found = found,
                Definition = def,
            };
        }
    }
}
