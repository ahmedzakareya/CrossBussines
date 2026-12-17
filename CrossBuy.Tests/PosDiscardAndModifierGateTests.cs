using System.Reflection;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.Controllers;
using CrossBuy.Models.Context.Pos;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Xunit;

namespace CrossBuy.Tests
{
    /// SYSTEM-GAPS-MASTER §10 0.1 and 0.2, without a database.
    ///
    /// 0.1: the till's whole-order cancel checked only CanOrder, so a waiter could make an order the kitchen had
    /// already cooked disappear, with no reason and no name. Now (PosDiscardPolicy) an order with any line sent to
    /// the kitchen needs a manager's approval and a reason, and PosOrder.Voided records who, who approved and why.
    /// The kitchen guard is the ONE expression RemoveLineAsync uses (PosOrderService.ReachedKitchen).
    ///
    /// 0.2: six modifier writes and AckSyncConflict in PosController had no gate. The test below walks EVERY
    /// [HttpPost] action of PosController by reflection and calls it as a caller the POS service refuses; the
    /// setup services are null, so an action that reaches one before asking throws, and the test names it.
    public sealed class PosDiscardAndModifierGateTests
    {
        // ------------------------------------------------------------------ 0.1 the policy

        [Fact]
        public void Nothing_sent_to_the_kitchen_cancels_without_a_manager_or_a_reason()
        {
            Assert.Null(PosDiscardPolicy.Refusal(reachedKitchen: false, actorEmployeeId: 11, approverEmployeeId: null, reasonCode: null));
        }

        [Fact]
        public void A_sent_order_needs_a_manager_then_a_reason()
        {
            Assert.Equal(PosDiscardPolicy.NeedsManager, PosDiscardPolicy.Refusal(true, 11, null, PosDiscardReasons.CustomerLeft));
            Assert.Equal(PosDiscardPolicy.NeedsManager, PosDiscardPolicy.Refusal(true, 11, 0, PosDiscardReasons.CustomerLeft));
            Assert.Equal(PosDiscardPolicy.NeedsReason, PosDiscardPolicy.Refusal(true, 11, 12, null));
            Assert.Equal(PosDiscardPolicy.NeedsReason, PosDiscardPolicy.Refusal(true, 11, 12, "because"));
            Assert.Null(PosDiscardPolicy.Refusal(true, 11, 12, PosDiscardReasons.Complaint));
        }

        [Fact]
        public void Nobody_cancels_anonymously_sent_or_not()
        {
            Assert.Equal(PosDiscardPolicy.NoActor, PosDiscardPolicy.Refusal(false, 0, null, null));
            Assert.Equal(PosDiscardPolicy.NoActor, PosDiscardPolicy.Refusal(true, 0, 12, PosDiscardReasons.Other));
        }

        [Fact]
        public void The_kitchen_guard_is_one_rule_sent_quantity_above_zero()
        {
            var reached = PosOrderService.ReachedKitchen.Compile();
            Assert.False(reached(new PosOrderLine { Qty = 2, SentQty = 0 }));
            Assert.True(reached(new PosOrderLine { Qty = 2, SentQty = 1 }));
        }

        [Fact]
        public void The_voided_record_names_the_actor_the_approver_and_the_reason_and_nothing_free_text()
        {
            var r = PosDiscardPolicy.VoidedRecord(7, 501, 11, 12, PosDiscardReasons.WrongOrder, reachedKitchen: true);
            Assert.Equal(EntityRegistry.PosOrder, r.EntityCode);
            Assert.Equal(PosDiscardPolicy.VoidedEvent, r.EventType);
            Assert.True(BusinessEventTypes.TryValidate(r.EventType, r.EntityCode, out var err), err);
            Assert.Equal(501, r.EntityId);
            Assert.Equal(7, r.CompanyIdOverride);
            Assert.Equal(11, r.ActorEmployeeIdOverride);
            var json = System.Text.Json.JsonSerializer.Serialize(r.Payload);
            Assert.Contains("\"approvedByEmployeeId\":12", json);
            Assert.Contains("\"reasonCode\":\"WrongOrder\"", json);
            Assert.Contains("\"reachedKitchen\":true", json);
        }

        // ------------------------------------------------------------------ 0.1 the service refuses before it reads

        private sealed class NoOpenInterceptor : Microsoft.EntityFrameworkCore.Diagnostics.DbConnectionInterceptor
        {
            public int Opens;
            public override Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult ConnectionOpening(System.Data.Common.DbConnection c,
                Microsoft.EntityFrameworkCore.Diagnostics.ConnectionEventData e, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult r)
            { Opens++; throw new InvalidOperationException("the database was reached"); }
            public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult> ConnectionOpeningAsync(System.Data.Common.DbConnection c,
                Microsoft.EntityFrameworkCore.Diagnostics.ConnectionEventData e, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult r, CancellationToken ct = default)
            { Opens++; throw new InvalidOperationException("the database was reached"); }
        }

        private sealed class CapturingEvents : IBusinessEventService
        {
            public readonly List<BusinessEventRecord> Records = new();
            public Task<long> RecordAsync(BusinessEventRecord record, CancellationToken cancellationToken = default)
            { Records.Add(record); return Task.FromResult(1L); }
            public BusinessEventEnvelope BuildEnvelope(CrossBuy.Models.Context.Platform.BusinessEvent stored) => throw new NotSupportedException();
        }

        private static (PosOrderService Svc, NoOpenInterceptor Spy, CrossBuy.Models.Context.CrossDbContext Db) Orders(IBusinessEventService? events)
        {
            var spy = new NoOpenInterceptor();
            var db = new CrossBuy.Models.Context.CrossDbContext(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
                .UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").AddInterceptors(spy).Options);
            var svc = new PosOrderService(db, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!,
                Microsoft.Extensions.Options.Options.Create(new PosCompanyOptions()), events);
            return (svc, spy, db);
        }

        [Fact]
        public async Task An_anonymous_cancel_is_refused_before_the_order_is_read()
        {
            var (svc, spy, db) = Orders(new CapturingEvents());
            using var _ = db;
            var (ok, err) = await svc.DiscardOrderAsync(7, 501, 0, null, null);
            Assert.False(ok);
            Assert.Equal(PosDiscardPolicy.NoActor, err);
            Assert.Equal(0, spy.Opens);
            Assert.Empty(db.ChangeTracker.Entries());
        }

        [Fact]
        public async Task A_cancel_that_could_not_be_recorded_is_refused_before_the_order_is_read()
        {
            var (svc, spy, db) = Orders(null);
            using var _ = db;
            var (ok, _) = await svc.DiscardOrderAsync(7, 501, 11, 12, PosDiscardReasons.Other);
            Assert.False(ok);
            Assert.Equal(0, spy.Opens);
        }

        [Fact]
        public async Task An_identified_cancel_goes_on_to_read_the_order()
        {
            var (svc, spy, db) = Orders(new CapturingEvents());
            using var _ = db;
            await Assert.ThrowsAnyAsync<Exception>(() => svc.DiscardOrderAsync(7, 501, 11, null, null));
            Assert.Equal(1, spy.Opens);
        }

        // ------------------------------------------------------------------ 0.2 every POST in PosController asks first

        private sealed class Company7 : IRequestCompanyResolver
        {
            public Task<CompanyResolution> ResolveAsync(int? requestSuppliedCompanyId = null, CancellationToken cancellationToken = default)
                => Task.FromResult(CompanyResolution.Resolved(7, 11, null));
        }

        private sealed class KeyLocalizer : IStringLocalizer<CrossBuy.SharedResources>
        {
            public LocalizedString this[string name] => new(name, name);
            public LocalizedString this[string name, params object[] arguments] => new(name, string.Format(name, arguments));
            public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => Array.Empty<LocalizedString>();
        }

        private sealed class NoOpTempData : Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataProvider
        {
            public IDictionary<string, object?> LoadTempData(Microsoft.AspNetCore.Http.HttpContext c) => new Dictionary<string, object?>();
            public void SaveTempData(Microsoft.AspNetCore.Http.HttpContext c, IDictionary<string, object?> v) { }
        }

        private static PosController DeniedController()
        {
            // The POS service refuses a context with no AspNetUser id before it reads anything, so the real
            // PosAccessService answers "no" here with a database that does not exist.
            var noDb = new CrossBuy.Models.Context.CrossDbContext(new DbContextOptionsBuilder<CrossBuy.Models.Context.CrossDbContext>()
                .UseSqlServer("Server=none.invalid;Database=none;Integrated Security=true").Options);
            var access = new PosAccessService(noDb, Microsoft.Extensions.Options.Options.Create(new PosCompanyOptions()));
            var c = new PosController(pos: null!, warehouses: null!, context: null!, orders: null!, receivables: null!,
                posAccess: access, company: new Company7(),
                businessContexts: new StubContextAccessor(new BusinessContext { CompanyId = 7, EmployeeId = 11, Source = BusinessContextSource.Test }),
                accounting: null!, localizer: new KeyLocalizer(), rounding: null!, analytics: null!, selfOrder: null!, giftCards: null!);
            var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
            c.ControllerContext = new ControllerContext { HttpContext = http };
            c.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(http, new NoOpTempData());
            return c;
        }

        private static object? ArgFor(ParameterInfo p)
        {
            var t = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
            if (t == typeof(int) || t == typeof(long)) return Convert.ChangeType(1, t);   // a real-looking branch / id, so a gate has to ASK
            if (t == typeof(decimal)) return 1m;
            if (t == typeof(bool)) return false;
            if (t == typeof(string)) return "x";
            if (t == typeof(DateTime)) return new DateTime(2026, 12, 16);
            if (t == typeof(CancellationToken)) return CancellationToken.None;
            if (t.IsValueType) return Activator.CreateInstance(t);
            return null;
        }

        public static IEnumerable<object[]> PostActions() =>
            typeof(PosController).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttribute<HttpPostAttribute>() != null)
                .Select(m => new object[] { m.Name + "(" + string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name)) + ")" });

        [Fact]
        public void The_walk_finds_the_modifier_writes_and_the_conflict_acknowledgement()
        {
            var names = PostActions().Select(a => (string)a[0]).ToList();
            foreach (var n in new[] { "SaveModifierGroup", "DeleteModifierGroup", "SaveModifierOption", "DeleteModifierOption", "AttachModifierItemJson", "DetachModifierItem", "AckSyncConflict" })
                Assert.Contains(names, x => x.StartsWith(n + "(", StringComparison.Ordinal));
            Assert.True(names.Count >= 40, $"only {names.Count} POST actions found");
        }

        [Theory]
        [MemberData(nameof(PostActions))]
        public async Task Every_post_refuses_a_caller_the_pos_service_refuses_before_it_does_anything(string signature)
        {
            var method = typeof(PosController).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
                .Single(m => m.GetCustomAttribute<HttpPostAttribute>() != null
                    && m.Name + "(" + string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name)) + ")" == signature);
            // A door guarded by a permission FILTER (PosPerm, ApiPerm) is refused by MVC before the action runs, which a
            // reflection call cannot show; for those the filter itself is the assertion (AiRun, KdsAiRun, CustomerQuickAdd).
            var filter = method.GetCustomAttributes(true).Select(a => a.GetType().Name)
                .FirstOrDefault(n => n is "PosPermAttribute" or "ApiPermAttribute");
            if (filter != null) return;

            var c = DeniedController();
            object? raw;
            try { raw = method.Invoke(c, method.GetParameters().Select(ArgFor).ToArray()); }
            catch (TargetInvocationException e) { throw new Xunit.Sdk.XunitException($"{signature} threw before refusing: {e.InnerException}"); }
            IActionResult result;
            try { result = raw is Task<IActionResult> t ? await t : (IActionResult)raw!; }
            catch (Exception e) { throw new Xunit.Sdk.XunitException($"{signature} reached past its gate: {e.GetType().Name}: {e.Message}"); }

            const string denied = "You do not have permission to perform this action";
            switch (result)
            {
                case RedirectToActionResult:
                    // the general refusal, or a door's own words for it (the gift cards say who may issue or void)
                    var err = c.TempData["PosErr"]?.ToString();
                    Assert.False(string.IsNullOrEmpty(err), $"{signature} redirected without a refusal");
                    Assert.True(err == denied || err!.StartsWith("You are not authorized", StringComparison.Ordinal),
                        $"{signature} redirected with \"{err}\", not a refusal");
                    break;
                case JsonResult j:
                    var json = System.Text.Json.JsonSerializer.Serialize(j.Value);
                    Assert.Contains("\"ok\":false", json);
                    break;
                default:
                    Assert.Fail($"{signature} answered {result.GetType().Name}, not a refusal");
                    break;
            }
        }
    }
}
