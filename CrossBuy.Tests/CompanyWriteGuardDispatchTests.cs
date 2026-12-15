using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Platform;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Xunit;

namespace CrossBuy.Tests
{
    // ==========================================================================================
    // THE DISPATCH RIGHT COVERS NOTIFICATION AND BUSINESSEVENT, NOT THE WHOLE SAVE.
    //
    // NotificationService.NotifyAsync takes a PlatformDispatch bypass whenever none is active and
    // then saves the request's SHARED context. The guard used to wave the whole save through under
    // that bypass, so any other company-scoped entity pending in the request was flushed with no
    // company check. Now only the two entities the right exists for may land in any company.
    //
    // NO DATABASE, NOT EVEN IN MEMORY (owner: «لا تقم باي قاعدة بيانات جديدة ابدا»): the context is
    // built on SQL Server at a host that cannot exist, entries are only TRACKED (Add never connects),
    // and the guard's check is called directly.
    // ==========================================================================================
    public class CompanyWriteGuardDispatchTests
    {
        private sealed class ListLogger : ILogger<CompanyWriteGuardInterceptor>
        {
            public readonly List<string> Warnings = new();
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> fmt)
            { if (level == LogLevel.Warning) Warnings.Add(fmt(state, ex)); }
        }

        private static (CrossDbContext Db, CompanyScopeHolder Holder) Context(int? company)
        {
            var holder = new CompanyScopeHolder();
            if (company is int c) holder.Set(c, null);
            var options = new DbContextOptionsBuilder<CrossDbContext>()
                .UseSqlServer("Server=none.invalid;Database=none;Connect Timeout=1;TrustServerCertificate=True")
                .Options;
            return (new CrossDbContext(options, holder), holder);
        }

        private static IDisposable Dispatch(CompanyScopeHolder holder) => holder.ApplyBypass(new CompanyBypassGrant
        {
            Kind = CompanyBypassKind.PlatformDispatch, Reason = "test: notification delivery", GrantedAtUtc = DateTime.UtcNow,
        });

        private static Notification Note(int company) => new() { RecipientEmployeeID = 7, CompanyID = company, Type = "zz", CreatedAt = DateTime.UtcNow };
        private static Tag ZzTag(int company) => new() { CompanyID = company, Name = "zz-guard", NormalizedName = "ZZ-GUARD" };

        [Fact]
        public void The_worker_shape_may_write_notifications_events_and_queue_rows_in_any_company()
        {
            var (db, holder) = Context(company: null);   // the outbox worker: no company of its own
            using var _ = db;
            using var lease = Dispatch(holder);
            var guard = new CompanyWriteGuardInterceptor(new ListLogger());

            db.Add(Note(2));
            db.Add(new BusinessEvent { CompanyID = 3, EntityType = "ZZ", EntityId = 1, EventType = "ZZ.Created", EventUid = Guid.NewGuid() });
            db.Add(new BusinessEventDispatch { EventId = 1, Consumer = "zz", Status = "Pending" });

            guard.Enforce(db);   // nothing refused

            // The queue is not guarded at all. If it ever gains a company filter it must join DispatchEntities,
            // or the worker's own saves are refused - this line is the tripwire for that.
            Assert.False(CompanyQueryFilters.IsGuarded(db.Model.FindEntityType(typeof(BusinessEventDispatch))!));
        }

        [Fact]
        public void Under_the_dispatch_right_any_other_company_scoped_entity_is_still_checked()
        {
            var (db, holder) = Context(company: null);
            using var _ = db;
            using var lease = Dispatch(holder);
            var log = new ListLogger();
            var guard = new CompanyWriteGuardInterceptor(log);

            db.Add(Note(2));
            db.Add(ZzTag(2));   // the rider: before this fix it was flushed with no check

            Assert.Throws<CompanyWriteDeniedException>(() => guard.Enforce(db));
            Assert.Contains(log.Warnings, w => w.Contains(nameof(Tag), StringComparison.Ordinal));
        }

        [Fact]
        public void A_request_notifying_another_company_cannot_carry_a_write_into_that_company_with_it()
        {
            var (db, holder) = Context(company: 1);   // a request operating as company 1 calls NotifyAsync
            using var _ = db;
            using var lease = Dispatch(holder);
            var log = new ListLogger();
            var guard = new CompanyWriteGuardInterceptor(log);

            db.Add(Note(2));      // a recipient in company 2: allowed, that is what the right is for
            db.Add(ZzTag(1));     // the request's own company: allowed, but said in the log
            guard.Enforce(db);
            Assert.Contains(log.Warnings, w => w.Contains(nameof(Tag), StringComparison.Ordinal));

            db.Add(new Tag { CompanyID = 2, Name = "zz-guard-2", NormalizedName = "ZZ-GUARD-2" });   // another company: refused
            Assert.Throws<CompanyWriteDeniedException>(() => guard.Enforce(db));
        }

        [Fact]
        public void Without_a_bypass_nothing_changes()
        {
            var (db, _) = Context(company: 1);
            using var __ = db;
            var guard = new CompanyWriteGuardInterceptor(new ListLogger());

            db.Add(ZzTag(1));
            guard.Enforce(db);

            db.Add(Note(2));     // no dispatch right: a notification for another company is refused like anything else
            Assert.Throws<CompanyWriteDeniedException>(() => guard.Enforce(db));
        }
    }
}
