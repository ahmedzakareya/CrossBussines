using EmployeeDocumentOwnerResolver = CrossBuy.BL.EmployeeDocumentOwnerResolver;
using CrossBuy.BL;
using CrossBuy.BL.Hr;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Documents;
using CrossBuy.Models.Context.Hr;
using CrossBuy.Models.Context.Platform;
using CrossBuy.Models.Platform;
using CrossBuy.Tests.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests.Hr
{
    // ============================================================================================
    // EMPLOYEE ONBOARDING — behaviour, against a real database and the real document platform.
    //
    // THE DATABASE IS THE DEVELOPER'S OWN LOCAL CrossBuyDB2, never a new one. Each test opens one transaction and
    // ROLLS IT BACK, so nothing it writes survives it (gated by CROSSBUY_TEST_LOCAL_DB2; refuses any other machine
    // or database). Companies 67 and 68 stand in for A and B: they exist and hold no HR roles, templates, plans or
    // documents, and the fixture refuses to run if that stops being true. The four people are inserted inside the
    // transaction (identity ids, each with a bare sign-in row that Employee.UserId requires: no password, no role).
    // It used to run on an in-memory SQLite host; the bodies below are unchanged.
    //
    // Nothing here is stubbed except the clock, and that only so a document can be made to expire
    // without waiting for it. HrAccessService is the real one, PlatformDocument rows are real rows,
    // and every assertion is about what the service returns rather than about which method it called.
    //
    // THE FIXTURE HAS TWO COMPANIES AND THE NEIGHBOUR IS NOT EMPTY. A single-company fixture cannot
    // fail an isolation assertion: every row is in scope, so a missing predicate looks exactly like a
    // correct one. Company B therefore has its own employee, its own plan and its own documents, and
    // the isolation tests name them.
    //
    // A NOTE ON WHY THE DOCUMENT TESTS MATTER MOST. The easy version of this feature is a checklist
    // with tick boxes, and a tick box is an opinion. The tests below remove one condition at a time
    // from a satisfying document — wrong type, wrong employee, wrong company, expired, inactive — and
    // require the requirement to go unsatisfied each time. That is the difference between a checklist
    // and a control.
    // ============================================================================================
    [Collection(LocalDb2Collection.Name)]
    public class EmployeeOnboardingTests : IAsyncLifetime
    {
        private const string Variable = "CROSSBUY_TEST_LOCAL_DB2";
        private const int CompanyA = 67;
        private const int CompanyB = 68;

        // Inserted per test inside its transaction, so their ids are the database's, not fixed numbers.
        private int Alice;    // company A, the new hire
        private int Officer;  // company A, HrOfficer  — may manage, may not waive
        private int Manager;  // company A, HrManager  — may waive
        private int Mallory;  // company B

        private SqlConnection? _conn;
        private SqlTransaction? _tx;
        private CrossBuy.Models.Context.CrossDbContext? _db;
        private string? _skip;
        private CrossBuy.Models.Context.CrossDbContext Db => _db!;

        // ANCHORED TO THE REAL UTC DATE, and that is a consequence of convergence rather than a
        // preference. Onboarding no longer owns the expiry rule: the platform does, and its rule reads
        // DateTime.UtcNow.Date inline with no clock seam. A fixture pinned to a fixed date therefore
        // disagrees with the authority it is testing - a document expiring on that pinned date is, by
        // the platform's clock, months expired.
        //
        // Every date below is relative to this, so the boundary the tests care about - "expires TODAY
        // is still valid" - still means what it says. The platform having no injectable clock is a real
        // gap and is reported as such; it is not this batch's to close.
        private static readonly DateTime Today = DateTime.UtcNow.Date;

        private sealed class FixedClock : IReportClockShim
        {
            public DateTime Now { get; init; } = Today;
        }

        // ---- fixture ---------------------------------------------------------------------------
        public async Task InitializeAsync()
        {
            var cs = Environment.GetEnvironmentVariable(Variable);
            if (string.IsNullOrWhiteSpace(cs)) { _skip = Variable + " is not set"; return; }

            _conn = new SqlConnection(cs);
            await _conn.OpenAsync();
            var server = (string)(await LocalDb2.Scalar(_conn, null, "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(256))"))!;
            Assert.StartsWith(Environment.MachineName, server, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("CrossBuyDB2", (string)(await LocalDb2.Scalar(_conn, null, "SELECT DB_NAME()"))!);

            _tx = (SqlTransaction)await _conn.BeginTransactionAsync();
            await using (var cmd = new SqlCommand("SET LOCK_TIMEOUT 10000;", _conn, _tx)) await cmd.ExecuteNonQueryAsync();

            // The stand-in companies must be empty of everything these tests count, or an isolation assertion could pass
            // or fail on somebody else's row. Refuse loudly rather than reinterpret.
            var busy = (int)(await LocalDb2.Scalar(_conn, _tx, $@"SELECT
                  (SELECT COUNT(*) FROM dbo.Companies WHERE CompanyID IN ({CompanyA},{CompanyB}))
                - 2
                + (SELECT COUNT(*) FROM dbo.PlatformRoleAssignments WHERE CompanyID IN ({CompanyA},{CompanyB}))
                + (SELECT COUNT(*) FROM dbo.OnboardingTemplates WHERE CompanyID IN ({CompanyA},{CompanyB}))
                + (SELECT COUNT(*) FROM dbo.EmployeeOnboardings WHERE CompanyID IN ({CompanyA},{CompanyB}))
                + (SELECT COUNT(*) FROM dbo.PlatformDocumentTypes WHERE CompanyID IN ({CompanyA},{CompanyB}))
                + (SELECT COUNT(*) FROM dbo.PlatformDocuments WHERE CompanyID IN ({CompanyA},{CompanyB}))
                + (SELECT COUNT(*) FROM dbo.EmployeeDocuments WHERE CompanyID IN ({CompanyA},{CompanyB}))"))!;
            Assert.True(busy == 0, $"Companies {CompanyA}/{CompanyB} are missing or no longer empty ({busy}); these tests need two empty companies.");

            _db = LocalDb2.Ctx(_conn, _tx, CompanyA);
            var jobTitle = (int)(await LocalDb2.Scalar(_conn, _tx, "SELECT TOP 1 ID FROM dbo.JobTitles ORDER BY ID"))!;
            Alice = await PersonAsync(CompanyA, jobTitle);
            Officer = await PersonAsync(CompanyA, jobTitle);
            Manager = await PersonAsync(CompanyA, jobTitle);
            Mallory = await PersonAsync(CompanyB, jobTitle);
        }

        public async Task DisposeAsync()
        {
            if (_db != null) await _db.DisposeAsync();
            if (_tx != null) { await _tx.RollbackAsync(); await _tx.DisposeAsync(); }
            if (_conn != null) await _conn.DisposeAsync();
        }

        // Every DB-backed test starts here: skipped, not failed, where the local database is not configured.
        private void Begin() => Skip.If(_skip != null, _skip);

        private async Task<int> PersonAsync(int companyId, int jobTitle)
        {
            var tag = "onb-test-" + Guid.NewGuid().ToString("N");
            await using (var cmd = new SqlCommand(@"INSERT INTO dbo.AspNetUsers (Id, UserName, IsEndUser, IsActive, EmailConfirmed,
                PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount) VALUES (@id, @id, 0, 1, 0, 0, 0, 0, 0)", _conn, _tx))
            {
                cmd.Parameters.AddWithValue("@id", tag);
                await cmd.ExecuteNonQueryAsync();
            }
            var e = new Employee
            {
                EmpCompanyID = companyId, IsActive = true,
                FullName = "E" + tag[^6..], FullNameEn = "E" + tag[^6..], FirstName = "E", LastName = tag[^6..],
                Email = tag + "@x.local", PhoneNumber = "09" + tag[^8..], Address = "", Gender = "F",
                MaritalStatus = "Single", ProfileImage = "", UserId = tag, JobTitleID = jobTitle,
                DateOfJoining = new DateTime(2026, 6, 1),
            };
            Db.Employee.Add(e);
            await Db.SaveChangesAsync();
            return e.ID;
        }

        private void GiveHrRole(int companyId, int employeeId, string role)
        {
            Db.Set<PlatformRoleAssignment>().Add(new()
            {
                CompanyID = companyId, Scope = EntityRegistry.ScopeHr,
                PrincipalType = PlatformPrincipalTypes.Employee, PrincipalId = employeeId,
                Role = role, IsActive = true,
            });
            Db.SaveChanges();
        }

        // Http, not Worker: ModuleAccessServiceBase refuses a Worker outright, which would make every
        // refusal below pass without exercising anything.
        private static BusinessContext Ctx(int companyId, int? employeeId) => new()
        {
            CompanyId = companyId, EmployeeId = employeeId,
            UserId = "u" + employeeId, Source = BusinessContextSource.Http,
        };

        // ---- validity convergence ------------------------------------------------------------
        //
        // Onboarding used to answer "is this document valid" itself, with five predicates copied from
        // the platform. The copy had drifted: it never asked for CurrentVersionId. A PlatformDocument
        // row with no current version is a document SHELL - a record saying a passport exists, with no
        // file behind it - and onboarding accepted one as satisfying a mandatory requirement, then
        // reported the employee ready to work.
        //
        // Nothing caught it because the test fixture built shells too, so the fixture and the defect
        // agreed with each other. These tests are the discriminating cases.

        [SkippableFact]
        public async Task A_document_with_no_current_version_does_not_satisfy_a_requirement()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            var typeId = AddDocType(CompanyA, "PASSPORT");
            AddTemplate(CompanyA, ("collect-passport", true, typeId));

            var svc = Svc(Ctx(CompanyA, Officer));
            var plan = (await svc.StartAsync(Alice, null, null)).Plan!;

            // Right company, right employee, right type, Active, unexpired - and no version. Before the
            // convergence this completed the requirement.
            AddDoc(CompanyA, EntityRegistry.Employee, Alice, typeId, withVersion: false);

            Assert.False((await svc.CompleteItemAsync(plan.Items.First().ID, null)).Ok);

            // ...and the same document with its version present does satisfy, so the refusal above is
            // about the missing version and nothing else.
            AddDoc(CompanyA, EntityRegistry.Employee, Alice, typeId);
            Assert.True((await svc.CompleteItemAsync(plan.Items.First().ID, null)).Ok);
        }

        [SkippableFact]
        public async Task A_submitted_document_is_received_evidence_and_does_not_satisfy()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            var typeId = AddDocType(CompanyA, "CONTRACT");
            AddTemplate(CompanyA, ("collect-contract", true, typeId));

            var svc = Svc(Ctx(CompanyA, Officer));
            var plan = (await svc.StartAsync(Alice, null, null)).Plan!;

            // Submitted is a person having handed something IN. It is not verified, so it cannot be
            // what makes an employee ready - that is the whole reason Submitted is not Active.
            AddDoc(CompanyA, EntityRegistry.Employee, Alice, typeId, status: "Submitted");
            Assert.False((await svc.CompleteItemAsync(plan.Items.First().ID, null)).Ok);
        }

        [Fact]
        public async Task Onboarding_asks_the_platform_rather_than_carrying_its_own_predicate()
        {
            var source = System.IO.File.ReadAllText(System.IO.Path.Combine(
                RepoRoot(), "CrossBuy", "BL", "Hr", "EmployeeOnboardingService.cs"));
            var code = string.Join("\n", source.Split('\n')
                .Where(l => !l.TrimStart().StartsWith("//", System.StringComparison.Ordinal)));

            // The copy is gone in BOTH paths - the checklist resolver and the completion check each had
            // their own, independently drifted, version of the same rule.
            Assert.DoesNotContain("d.Status == \"Active\"", code, System.StringComparison.Ordinal);
            Assert.Contains("FindValidDocumentAsync", code, System.StringComparison.Ordinal);
            Assert.Contains("_documents.HasValidDocumentAsync", code, System.StringComparison.Ordinal);
        }

        private static string RepoRoot()
        {
            var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
            while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "CrossBuy.sln")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return dir!.FullName;
        }

        private EmployeeOnboardingService Svc(BusinessContext? ctx)
        {
            var hr = new HrAccessService(Db,
                new PlatformRoleDirectory(Db, NullLogger<PlatformRoleDirectory>.Instance),
                new OrgHierarchy(Db, NullLogger<OrgHierarchy>.Instance),
                new BootstrapAccessPolicyReader(Db, NullLogger<BootstrapAccessPolicyReader>.Instance),
                NullLogger<HrAccessService>.Instance);

            var accessor = ctx == null ? StubContextAccessor.Unresolved() : new StubContextAccessor(ctx);

            // The REAL platform document service, not a stub. Onboarding no longer carries its own
            // validity predicate, so these tests only mean something if the thing answering is the
            // thing production asks: a stub here would let the drift this batch removed reappear
            // without a single test noticing.
            var documents = new CrossBuy.BL.Documents.PlatformDocumentService(
                Db,
                accessor,
                new DocumentAccessResolver(
                    new IDocumentOwnerResolver[] { new EmployeeDocumentOwnerResolver(Db) },
                    new IModuleAccessService[] { hr },
                    new EntityRegistry(Db),
                    NullLogger<DocumentAccessResolver>.Instance),
                new LocalDocumentStorage(System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    "cb-onb-" + System.Guid.NewGuid().ToString("n"))),
                new EntityRegistry(Db));
            return new EmployeeOnboardingService(Db, accessor, hr, new FixedClock(), documents);
        }

        private long AddDocType(int? companyId, string code)
        {
            var t = new PlatformDocumentType
            {
                CompanyID = companyId, Code = code, NameAr = code, NameEn = code,
                AppliesToEntityTypes = EntityRegistry.Employee,
                DefaultConfidentiality = DocumentConfidentiality.Internal,
            };
            Db.Set<PlatformDocumentType>().Add(t);
            Db.SaveChanges();
            return t.Id;
        }

        // A REAL document: a row AND the version that holds its bytes.
        //
        // This helper used to create the row alone, leaving CurrentVersionId null - a document shell
        // with no file behind it. Onboarding accepted those because its own validity predicate never
        // asked, which is exactly the drift this batch removed. Now that the canonical service
        // answers, a shell is correctly refused, so the fixture has to build what production builds.
        //
        // `withVersion: false` deliberately keeps the old shape available - one test uses it to prove
        // the shell is refused, which is the whole point.
        private PlatformDocument AddDoc(int companyId, string entityType,
            int entityId, long? typeId, DateTime? expiry = null, string status = "Active",
            bool withVersion = true)
        {
            var d = new PlatformDocument
            {
                CompanyID = companyId, EntityType = entityType, EntityId = entityId,
                DocumentTypeId = typeId, Confidentiality = DocumentConfidentiality.Internal,
                ExpiryDate = expiry, Status = status, CreatedBy = 1, CreatedAt = Today,
            };
            Db.Set<PlatformDocument>().Add(d);
            Db.SaveChanges();

            if (!withVersion) return d;

            var v = new PlatformDocumentVersion
            {
                CompanyID = companyId, DocumentId = d.Id, VersionNo = 1,
                StorageKey = System.Guid.NewGuid().ToString("n"),
                FileName = "scan.pdf", ContentType = "application/pdf", SizeBytes = 4,
                UploadedBy = 1, UploadedAt = Today,
            };
            Db.Set<PlatformDocumentVersion>().Add(v);
            Db.SaveChanges();

            d.CurrentVersionId = v.Id;
            Db.SaveChanges();
            return d;
        }

        private int AddTemplate(int companyId, params (string key, bool mandatory, long? docType)[] items)
        {
            var t = new OnboardingTemplate
            {
                CompanyID = companyId, NameAr = "قالب", NameEn = "Template",
                IsActive = true, IsDefault = true, DefaultDurationDays = 30,
            };
            int i = 0;
            foreach (var (key, mandatory, docType) in items)
            {
                t.Items.Add(new OnboardingTemplateItem
                {
                    CompanyID = companyId, ItemKey = key, TitleAr = key, TitleEn = key,
                    IsMandatory = mandatory, RequiredDocumentTypeID = docType,
                    Responsibility = OnboardingResponsibility.Hr, SortOrder = i++, DueOffsetDays = 7,
                });
            }
            Db.OnboardingTemplates.Add(t);
            Db.SaveChanges();
            return t.ID;
        }

        // =========================================================================================
        // §27 — DOMAIN
        // =========================================================================================

        [SkippableFact]
        public async Task An_authorized_hr_officer_can_start_onboarding()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            AddTemplate(CompanyA, ("collect-id", true, null), ("issue-laptop", false, null));

            var result = await Svc(Ctx(CompanyA, Officer)).StartAsync(Alice, null, null);

            Assert.True(result.Ok);
            Assert.Equal(OnboardingStatus.InProgress, result.Plan!.Status);
            Assert.Equal(2, result.Plan.Items.Count);

            // The template's day-offset became a real date, anchored on the joining date, once.
            Assert.All(result.Plan.Items, i => Assert.Equal(new DateTime(2026, 6, 8), i.DueDate));
        }

        [SkippableFact]
        public async Task Starting_twice_returns_the_same_plan_rather_than_creating_a_second()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            AddTemplate(CompanyA, ("collect-id", true, null));

            var svc = Svc(Ctx(CompanyA, Officer));
            var first = await svc.StartAsync(Alice, null, null);
            var second = await svc.StartAsync(Alice, null, null);

            Assert.True(first.Ok && second.Ok);
            Assert.Equal(first.Plan!.ID, second.Plan!.ID);
            Assert.Single(Db.EmployeeOnboardings.Where(o => o.EmployeeID == Alice));
        }

        [SkippableFact]
        public async Task An_unresolved_business_context_fails_closed()
        {
            Begin();
            AddTemplate(CompanyA, ("collect-id", true, null));

            var svc = Svc(null);
            Assert.False((await svc.StartAsync(Alice, null, null)).Ok);
            Assert.Null(await svc.GetAsync(Alice));
        }

        [SkippableFact]
        public async Task Company_A_cannot_read_company_B_onboarding_by_exact_employee_id()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            GiveHrRole(CompanyB, Mallory, HrRoles.HrOfficer);
            AddTemplate(CompanyB, ("collect-id", true, null));

            // Company B genuinely has a plan — so a missing predicate would return it.
            var made = await Svc(Ctx(CompanyB, Mallory)).StartAsync(Mallory, null, null);
            Assert.True(made.Ok);

            Assert.Null(await Svc(Ctx(CompanyA, Officer)).GetAsync(Mallory));
        }

        [SkippableFact]
        public async Task A_cross_company_employee_cannot_be_attached_to_onboarding()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            AddTemplate(CompanyA, ("collect-id", true, null));

            // Mallory is a real, active employee — of somebody else's company.
            var result = await Svc(Ctx(CompanyA, Officer)).StartAsync(Mallory, null, null);

            Assert.False(result.Ok);
            Assert.Empty(Db.EmployeeOnboardings.Where(o => o.EmployeeID == Mallory));
        }

        [SkippableFact]
        public async Task An_employee_with_no_hr_authority_is_denied()
        {
            Begin();
            // A configured role for somebody ELSE, so the module is not bootstrap-open.
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            AddTemplate(CompanyA, ("collect-id", true, null));

            // Alice holds nothing. She is a real employee of the right company: only the right is missing.
            Assert.False((await Svc(Ctx(CompanyA, Alice)).StartAsync(Alice, null, null)).Ok);
        }

        [SkippableFact]
        public async Task A_plan_cannot_complete_while_a_mandatory_item_is_outstanding()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            AddTemplate(CompanyA, ("collect-id", true, null), ("optional-tour", false, null));

            var svc = Svc(Ctx(CompanyA, Officer));
            var plan = (await svc.StartAsync(Alice, null, null)).Plan!;

            var result = await svc.CompleteAsync(plan.ID);

            Assert.False(result.Ok);
            Assert.Equal("mandatory_items_outstanding", result.Error);
            Assert.Equal(OnboardingStatus.InProgress,
                Db.EmployeeOnboardings.Single(o => o.ID == plan.ID).Status);
        }

        [SkippableFact]
        public async Task A_plan_completes_once_every_mandatory_item_is_satisfied()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            AddTemplate(CompanyA, ("collect-id", true, null), ("optional-tour", false, null));

            var svc = Svc(Ctx(CompanyA, Officer));
            var plan = (await svc.StartAsync(Alice, null, null)).Plan!;
            var mandatory = plan.Items.Single(i => i.IsMandatory);

            Assert.True((await svc.CompleteItemAsync(mandatory.ID, null)).Ok);

            var done = await svc.CompleteAsync(plan.ID);

            // The OPTIONAL item is still Pending and does not block. That is what optional means.
            Assert.True(done.Ok);
            Assert.Equal(OnboardingStatus.Completed,
                Db.EmployeeOnboardings.Single(o => o.ID == plan.ID).Status);
        }

        [SkippableFact]
        public async Task Completion_records_the_actor_and_the_moment_from_server_identity()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            AddTemplate(CompanyA, ("collect-id", true, null));

            var svc = Svc(Ctx(CompanyA, Officer));
            var plan = (await svc.StartAsync(Alice, null, null)).Plan!;
            await svc.CompleteItemAsync(plan.Items.First().ID, "done");

            var item = Db.EmployeeOnboardingItems.Single(i => i.OnboardingID == plan.ID);
            Assert.Equal(Officer, item.CompletedBy);   // from BusinessContext, not from any parameter
            Assert.Equal(Today, item.CompletedAt);
        }

        // ---- waiver ------------------------------------------------------------------------------

        [SkippableFact]
        public async Task A_waiver_requires_a_reason()
        {
            Begin();
            GiveHrRole(CompanyA, Manager, HrRoles.HrManager);
            AddTemplate(CompanyA, ("collect-id", true, null));

            var svc = Svc(Ctx(CompanyA, Manager));
            var plan = (await svc.StartAsync(Alice, null, null)).Plan!;

            var result = await svc.WaiveItemAsync(plan.Items.First().ID, "   ");

            Assert.False(result.Ok);
            Assert.Equal("waiver_reason_required", result.Error);
            Assert.Equal(OnboardingItemStatus.Pending,
                Db.EmployeeOnboardingItems.Single(i => i.CompanyID == CompanyA).Status);
        }

        [SkippableFact]
        public async Task A_waiver_requires_more_authority_than_completing_an_item()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            AddTemplate(CompanyA, ("collect-id", true, null));

            var officer = Svc(Ctx(CompanyA, Officer));
            var plan = (await officer.StartAsync(Alice, null, null)).Plan!;
            var itemId = plan.Items.First().ID;

            // The officer may COMPLETE — proving the denial below is about the waiver, not about the
            // officer being unable to touch onboarding at all.
            var waive = await officer.WaiveItemAsync(itemId, "joiner exempt");
            Assert.False(waive.Ok);

            GiveHrRole(CompanyA, Manager, HrRoles.HrManager);
            var manager = Svc(Ctx(CompanyA, Manager));
            Assert.True((await manager.WaiveItemAsync(itemId, "joiner exempt")).Ok);

            var item = Db.EmployeeOnboardingItems.Single(i => i.CompanyID == CompanyA);
            Assert.Equal(OnboardingItemStatus.Waived, item.Status);
            Assert.Equal(Manager, item.WaivedBy);
            Assert.Equal("joiner exempt", item.WaiverReason);
            Assert.Equal(Today, item.WaivedAt);
        }

        // =========================================================================================
        // §28 — DOCUMENTS, against the real platform
        // =========================================================================================

        [Fact]
        public void Employee_supports_files_in_the_entity_registry()
        {
            // The premise everything below rests on. If Employee stopped supporting files, the document
            // requirements would be unreachable and these tests would be asserting about a dead path.
            // A context with no provider: the definitions are code, and nothing here may reach a database.
            using var none = new CrossBuy.Models.Context.CrossDbContext(
                new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>().Options, new CompanyScopeHolder());
            var registry = new EntityRegistry(none);
            Assert.True(registry.TryGetDefinition(EntityRegistry.Employee, out var entry));
            Assert.True(entry!.SupportsFiles);
            Assert.Equal(EntityRegistry.ScopeHr, entry.PermissionScope);
        }

        [SkippableFact]
        public async Task A_document_item_stays_incomplete_while_no_document_exists()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            var typeId = AddDocType(CompanyA, "CIVIL_ID");
            AddTemplate(CompanyA, ("collect-civil-id", true, typeId));

            var svc = Svc(Ctx(CompanyA, Officer));
            var plan = (await svc.StartAsync(Alice, null, null)).Plan!;

            // THE TICK BOX IS REFUSED. This is the line between a checklist and a control.
            var attempt = await svc.CompleteItemAsync(plan.Items.First().ID, null);
            Assert.False(attempt.Ok);
            Assert.Equal("required_document_missing", attempt.Error);

            var view = await svc.GetAsync(Alice);
            Assert.False(view!.IsReady);
            Assert.Equal(0, view.DocumentsPresent);
            Assert.Equal(1, view.DocumentsRequired);
        }

        [SkippableFact]
        public async Task The_correct_document_satisfies_the_requirement()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            var typeId = AddDocType(CompanyA, "CIVIL_ID");
            AddTemplate(CompanyA, ("collect-civil-id", true, typeId));

            var svc = Svc(Ctx(CompanyA, Officer));
            var plan = (await svc.StartAsync(Alice, null, null)).Plan!;
            AddDoc(CompanyA, EntityRegistry.Employee, Alice, typeId);

            Assert.True((await svc.CompleteItemAsync(plan.Items.First().ID, null)).Ok);

            var view = await svc.GetAsync(Alice);
            Assert.Equal(1, view!.DocumentsPresent);
            Assert.True(view.IsReady);
        }

        [SkippableFact]
        public async Task A_document_of_the_wrong_type_does_not_satisfy()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            var civilId = AddDocType(CompanyA, "CIVIL_ID");
            var passport = AddDocType(CompanyA, "PASSPORT");
            AddTemplate(CompanyA, ("collect-civil-id", true, civilId));

            var svc = Svc(Ctx(CompanyA, Officer));
            var plan = (await svc.StartAsync(Alice, null, null)).Plan!;
            AddDoc(CompanyA, EntityRegistry.Employee, Alice, passport);

            Assert.False((await svc.CompleteItemAsync(plan.Items.First().ID, null)).Ok);
            Assert.Equal(0, (await svc.GetAsync(Alice))!.DocumentsPresent);
        }

        [SkippableFact]
        public async Task A_document_attached_to_another_employee_does_not_satisfy()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            var typeId = AddDocType(CompanyA, "CIVIL_ID");
            AddTemplate(CompanyA, ("collect-civil-id", true, typeId));

            var svc = Svc(Ctx(CompanyA, Officer));
            var plan = (await svc.StartAsync(Alice, null, null)).Plan!;

            // Same company, same type, right entity TYPE — wrong person.
            AddDoc(CompanyA, EntityRegistry.Employee, Officer, typeId);

            Assert.False((await svc.CompleteItemAsync(plan.Items.First().ID, null)).Ok);
        }

        [SkippableFact]
        public async Task A_document_from_another_company_does_not_satisfy()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            var typeId = AddDocType(CompanyA, "CIVIL_ID");
            AddTemplate(CompanyA, ("collect-civil-id", true, typeId));

            var svc = Svc(Ctx(CompanyA, Officer));
            var plan = (await svc.StartAsync(Alice, null, null)).Plan!;

            // Right type, right employee id — but stamped with the neighbour's company.
            AddDoc(CompanyB, EntityRegistry.Employee, Alice, typeId);

            Assert.False((await svc.CompleteItemAsync(plan.Items.First().ID, null)).Ok);
        }

        [SkippableFact]
        public async Task An_expired_document_does_not_satisfy()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            var typeId = AddDocType(CompanyA, "CIVIL_ID");
            AddTemplate(CompanyA, ("collect-civil-id", true, typeId));

            var svc = Svc(Ctx(CompanyA, Officer));
            var plan = (await svc.StartAsync(Alice, null, null)).Plan!;

            // Everything correct except that it lapsed yesterday. Nobody edited the onboarding item;
            // the requirement simply stopped being satisfied, which is the behaviour expiry must have.
            AddDoc(CompanyA, EntityRegistry.Employee, Alice, typeId, expiry: Today.AddDays(-1));

            Assert.False((await svc.CompleteItemAsync(plan.Items.First().ID, null)).Ok);

            // And a document expiring TODAY is still valid — the boundary, stated rather than assumed.
            AddDoc(CompanyA, EntityRegistry.Employee, Alice, typeId, expiry: Today);
            Assert.True((await svc.CompleteItemAsync(plan.Items.First().ID, null)).Ok);
        }

        // There is no "Superseded" document status: a replaced document becomes Archived, and the database's
        // CK_PlatformDocuments_Status admits only Draft, Submitted, Rejected, Active, Expired and Archived. This test once
        // used "Superseded", which the in-memory host accepted and the real database refuses; it now runs over every
        // real status but Active (Submitted has its own test above).
        [SkippableTheory]
        [InlineData("Draft")]
        [InlineData("Rejected")]
        [InlineData("Expired")]
        [InlineData("Archived")]
        public async Task A_document_in_any_state_but_active_does_not_satisfy(string status)
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            var typeId = AddDocType(CompanyA, "CIVIL_ID");
            AddTemplate(CompanyA, ("collect-civil-id", true, typeId));

            var svc = Svc(Ctx(CompanyA, Officer));
            var plan = (await svc.StartAsync(Alice, null, null)).Plan!;
            AddDoc(CompanyA, EntityRegistry.Employee, Alice, typeId, status: status);

            Assert.False((await svc.CompleteItemAsync(plan.Items.First().ID, null)).Ok);
        }

        [SkippableFact]
        public async Task A_document_on_a_different_entity_type_does_not_satisfy()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            var typeId = AddDocType(CompanyA, "CIVIL_ID");
            AddTemplate(CompanyA, ("collect-civil-id", true, typeId));

            var svc = Svc(Ctx(CompanyA, Officer));
            var plan = (await svc.StartAsync(Alice, null, null)).Plan!;

            // Same company, same numeric id, same type — but it is a document about a Project, not an
            // Employee. Without the EntityType predicate the id collision alone would satisfy it.
            AddDoc(CompanyA, EntityRegistry.Project, Alice, typeId);

            Assert.False((await svc.CompleteItemAsync(plan.Items.First().ID, null)).Ok);
        }

        [SkippableFact]
        public async Task A_legacy_employee_document_does_not_satisfy_a_governed_requirement()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            var typeId = AddDocType(CompanyA, "CIVIL_ID");
            AddTemplate(CompanyA, ("collect-civil-id", true, typeId));

            var svc = Svc(Ctx(CompanyA, Officer));
            var plan = (await svc.StartAsync(Alice, null, null)).Plan!;

            // The employee HAS a civil ID in the legacy HR table. There is no deterministic bridge from
            // a legacy DocType string to a governed PlatformDocumentType, so counting it would be a
            // guess dressed as compliance. It does not satisfy, and the report says so.
            Db.EmployeeDocuments.Add(new EmployeeDocument
            {
                CompanyID = CompanyA, EmployeeID = Alice, DocType = "CIVIL_ID",
            });
            Db.SaveChanges();

            Assert.False((await svc.CompleteItemAsync(plan.Items.First().ID, null)).Ok);
        }

        // =========================================================================================
        // §13 SELF-SERVICE. Alice has NO HR role at all — she is an ordinary employee.
        //
        // These two tests exist because I claimed the self-service read path "already works by
        // construction" after reading HrAccessService, and a claim read off a gate is not a result.
        // The asymmetry is the whole point: an employee may SEE what is being asked of her, and may
        // change none of it.
        // =========================================================================================

        [SkippableFact]
        public async Task An_employee_with_no_hr_role_can_read_their_own_onboarding()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            AddTemplate(CompanyA, ("collect-civil-id", true, null), ("issue-laptop", false, null));
            await Svc(Ctx(CompanyA, Officer)).StartAsync(Alice, null, null);

            // Alice, about Alice. No role assignment anywhere.
            var mine = await Svc(Ctx(CompanyA, Alice)).GetAsync(Alice);

            Assert.NotNull(mine);
            Assert.Equal(2, mine!.Requirements.Count);
        }

        [SkippableFact]
        public async Task An_employee_cannot_read_a_colleagues_onboarding()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            AddTemplate(CompanyA, ("collect-civil-id", true, null));
            await Svc(Ctx(CompanyA, Officer)).StartAsync(Manager, null, null);

            // Same company, no role, someone else's record.
            Assert.Null(await Svc(Ctx(CompanyA, Alice)).GetAsync(Manager));
        }

        [SkippableFact]
        public async Task An_employee_cannot_complete_or_waive_their_own_requirements()
        {
            Begin();
            GiveHrRole(CompanyA, Officer, HrRoles.HrOfficer);
            AddTemplate(CompanyA, ("collect-civil-id", true, null));
            var plan = (await Svc(Ctx(CompanyA, Officer)).StartAsync(Alice, null, null)).Plan!;
            var itemId = plan.Items.First().ID;

            var asAlice = Svc(Ctx(CompanyA, Alice));

            // Reading it is allowed (test above). Ticking it off is not: completing is an HR act, and
            // "it is my own onboarding" is not a claim to authority over it.
            Assert.False((await asAlice.CompleteItemAsync(itemId, null)).Ok);
            Assert.False((await asAlice.WaiveItemAsync(itemId, "I do not have one")).Ok);
            Assert.False((await asAlice.CompleteAsync(plan.ID)).Ok);

            // And nothing moved.
            var after = await Svc(Ctx(CompanyA, Officer)).GetAsync(Alice);
            Assert.Equal(OnboardingItemStatus.Pending, after!.Requirements.Single().Item.Status);
            Assert.False(after.IsReady);
        }
    }
}
