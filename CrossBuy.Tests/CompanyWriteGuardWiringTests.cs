using System.Text.RegularExpressions;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CrossBuy.Tests
{
    // ==========================================================================================
    // THE COMPANY WRITE GUARD IS WIRED INTO THE APP, NOT ONLY INTO THE TEST HOSTS.
    //
    // CompanyWriteGuardInterceptor (Stage 1 B4) existed and was tested for weeks while the running
    // app never attached it: Program.cs's only AddInterceptors call carried the H83 hospital
    // interceptor alone. Every test host wired the guard by hand (CalendarConflictTests,
    // ConstructionTestFixture, CrmOrchestrationFixture, ...), so the green suite hid that the
    // app enforced company isolation on READS only. Found by the accounting tab, 2026-12-15.
    //
    // No test here boots Program.cs (there is no WebApplicationFactory in this suite), so the
    // wiring is checked the way the other Program.cs tests check theirs: by reading the source,
    // comments stripped so a commented-out line cannot pass. The second test then proves the
    // same shape of registration hands the DI singleton to the context, first, with no database.
    // ==========================================================================================
    public class CompanyWriteGuardWiringTests
    {
        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy", "Program.cs"))) dir = dir.Parent;
            Assert.NotNull(dir);
            return dir!.FullName;
        }

        /// Program.cs with every // comment removed (a "//" inside a string such as a URL needs a
        /// space or line start before it to count, so "https://" is left alone).
        private static string ProgramCode()
        {
            var lines = File.ReadAllLines(Path.Combine(RepoRoot(), "CrossBuy", "Program.cs"));
            return string.Join("\n", lines.Select(l => Regex.Replace(l, @"(^|\s)//.*$", "")));
        }

        [Fact]
        public void The_app_registers_the_guard_and_attaches_it_first_to_its_only_CrossDbContext()
        {
            var code = ProgramCode();

            Assert.Matches(@"AddSingleton<(CrossBuy\.BL\.Platform\.)?CompanyWriteGuardInterceptor>\(\)", code);

            // ONE registration of the context, and no pool or factory beside it: a second way to build
            // a CrossDbContext would be a second way to build one without the guard.
            Assert.Equal(1, Regex.Matches(code, @"AddDbContext<CrossDbContext>\(").Count);
            Assert.DoesNotMatch(@"Add(DbContextPool|DbContextFactory|PooledDbContextFactory)<CrossDbContext>", code);

            int start = code.IndexOf("AddDbContext<CrossDbContext>(", StringComparison.Ordinal);
            int end = code.IndexOf("ServiceLifetime", start, StringComparison.Ordinal);
            Assert.True(end > start, "The AddDbContext<CrossDbContext> block could not be delimited.");
            var block = code[start..end];

            int interceptors = block.IndexOf("AddInterceptors(", StringComparison.Ordinal);
            Assert.True(interceptors >= 0, "AddDbContext<CrossDbContext> attaches no interceptors at all.");
            var attached = block[interceptors..];

            int guard = attached.IndexOf("CompanyWriteGuardInterceptor", StringComparison.Ordinal);
            Assert.True(guard >= 0, "CompanyWriteGuardInterceptor is not attached to the app's CrossDbContext.");

            // FIRST: a refused write must throw before any other interceptor stages a signal or an audit row.
            int hospital = attached.IndexOf("HospitalQueueSignalInterceptor", StringComparison.Ordinal);
            if (hospital >= 0) Assert.True(guard < hospital, "The guard must come before the hospital interceptor.");
        }

        // NO DATABASE, NOT EVEN IN MEMORY (owner: «لا تقم باي قاعدة بيانات جديدة ابدا»). The context is
        // built on SQL Server at a host that cannot exist, and only its options are read: building a
        // DbContext and its service provider opens no connection. Behaviour is proved by a smoke of the
        // running app, not here.
        [Fact]
        public void A_context_resolved_from_that_registration_carries_the_singleton_guard_first()
        {
            // The same shape as Program.cs: the guard is a singleton, resolved inside the options lambda.
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddScoped<ICompanyScopeHolder, CompanyScopeHolder>();
            services.AddSingleton<CompanyWriteGuardInterceptor>();
            services.AddDbContext<CrossDbContext>((sp, options) =>
                options.UseSqlServer("Server=none.invalid;Database=none;Connect Timeout=1;TrustServerCertificate=True")
                       .AddInterceptors(sp.GetRequiredService<CompanyWriteGuardInterceptor>()));

            using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CrossDbContext>();

            var core = db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>();
            Assert.NotNull(core);
            var interceptors = core!.Interceptors?.ToList() ?? new List<IInterceptor>();
            Assert.NotEmpty(interceptors);
            var guard = Assert.IsType<CompanyWriteGuardInterceptor>(interceptors[0]);
            Assert.Same(provider.GetRequiredService<CompanyWriteGuardInterceptor>(), guard);
        }
    }
}
