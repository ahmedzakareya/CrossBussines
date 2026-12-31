using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CrossBuy.BL.CrmIdentity;
using CrossBuy.BL.Platform;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrossBuy.Tests
{
    // SYSTEM-GAPS §7 item 3: every CRM table under the global company filter, except the four key tables the
    // anonymous doors resolve the company FROM (and CrmUserRole, read to decide permission). DB-free: source,
    // reflection and a provider-less model, no context is ever opened.
    public class CrmCompanyFilterTests
    {
        static string Root()
        {
            var d = new DirectoryInfo(TestSourceRoot.Find());   // CROSSBUY_REPO_ROOT, then up from bin, then from cwd
            return Path.Combine(d?.FullName ?? throw new InvalidOperationException("repo root not found"), "CrossBuy");
        }
        static string Src(string rel) => File.ReadAllText(Path.Combine(Root(), rel));

        // The CRM entities, read from the model files, with the spelling of their company column.
        static List<(string Name, string Column, string File)> CrmEntities()
        {
            var list = new List<(string, string, string)>();
            foreach (var f in Directory.GetFiles(Path.Combine(Root(), "Models", "Context", "Crm"), "*.cs"))
            {
                var parts = Regex.Split(File.ReadAllText(f), @"public class (\w+)");
                for (var i = 1; i < parts.Length; i += 2)
                {
                    var body = parts[i + 1].Split("public static void")[0];
                    var m = Regex.Match(body, @"public int\s+(CompanyI[Dd])\b");
                    list.Add((parts[i], m.Success ? m.Groups[1].Value : "", Path.GetFileName(f)));
                }
            }
            return list;
        }

        static readonly string[] KeyTables = { "CrmWebForm", "CrmChannel", "CrmBookingLink", "CrmTicketSurvey" };

        // ---- site 1: CompanyQueryFilters ----
        [Fact]
        public void Every_CRM_entity_is_filtered_or_unfiltered_for_a_stated_reason()
        {
            var ents = CrmEntities();
            Assert.True(ents.Count >= 54, $"only {ents.Count} CRM entities found: the scan is broken");
            Assert.Contains(ents, e => e.Name == "CrmAutomationRun");   // C10
            var unfiltered = CompanyQueryFilters.DeliberatelyUnfiltered.Select(x => x.Entity).ToHashSet();
            var filters = Src(Path.Combine("BL", "Platform", "CompanyQueryFilters.cs"));
            foreach (var (name, column, file) in ents)
            {
                Assert.True(column != "", $"{name} ({file}) has no company column");
                var isFiltered = CompanyQueryFilters.PilotEntities.Contains(name);
                Assert.True(isFiltered ^ unfiltered.Contains(name), $"{name}: must be EITHER filtered OR deliberately unfiltered");
                if (isFiltered)
                    Assert.Contains($"builder.Entity<{name}>().HasQueryFilter(e => db.CompanyScope.AllowsCrossCompany\n                || e.{column} == db.CompanyScope.FilterCompanyId);",
                        filters.Replace("\r\n", "\n"));
            }
            foreach (var k in KeyTables.Append("CrmUserRole")) Assert.Contains(k, unfiltered);
        }

        // ---- site 2: the entity's own Configure ----
        [Fact]
        public void No_CRM_model_declares_its_own_filter_and_the_central_filters_run_last()
        {
            foreach (var f in Directory.GetFiles(Path.Combine(Root(), "Models", "Context", "Crm"), "*.cs"))
                Assert.DoesNotContain("HasQueryFilter", File.ReadAllText(f));
            var ctx = Src(Path.Combine("Models", "Context", "CrossDbContext.cs"));
            var apply = ctx.IndexOf("CompanyQueryFilters.Apply(builder, this);", StringComparison.Ordinal);
            Assert.True(apply > 0);
            Assert.True(apply > ctx.LastIndexOf("Crm.CrmAutomationModel.Configure(builder);", StringComparison.Ordinal));
            Assert.True(apply > ctx.LastIndexOf("Crm.CrmIdentityModel.Configure(builder);", StringComparison.Ordinal));
        }

        // ---- the write guard reads either spelling ----
        class UpperE { public int ID { get; set; } public int CompanyID { get; set; } }
        class LowerE { public int ID { get; set; } public int CompanyId { get; set; } }
        class NoneE { public int ID { get; set; } }

        [Fact]
        public void Company_property_is_found_in_either_spelling_and_the_guard_uses_it()
        {
            var mb = new ModelBuilder();
            mb.Entity<UpperE>().Property(x => x.CompanyID);
            mb.Entity<LowerE>().Property(x => x.CompanyId);
            mb.Entity<NoneE>().Property(x => x.ID);
            Assert.Equal("CompanyID", CompanyQueryFilters.CompanyProperty(mb.Model.FindEntityType(typeof(UpperE))!)!.Name);
            Assert.Equal("CompanyId", CompanyQueryFilters.CompanyProperty(mb.Model.FindEntityType(typeof(LowerE))!)!.Name);
            Assert.Null(CompanyQueryFilters.CompanyProperty(mb.Model.FindEntityType(typeof(NoneE))!));

            var guard = Src(Path.Combine("BL", "Platform", "CompanyWriteGuardInterceptor.cs"));
            Assert.Contains("CompanyQueryFilters.CompanyProperty(entry.Metadata)", guard);
            Assert.DoesNotContain("p.Metadata.Name == \"CompanyID\"", guard);
        }

        // ---- THE CENSUS (Primary's ruling 1): which write-guarded entities spell the column CompanyId ----
        // Reading either spelling makes the guard bite on entities it used to skip by accident. This is the exact
        // list it newly covers, read from every HasQueryFilter in the code (both declaration sites). A new entry is
        // a conscious change: it starts being write-guarded the day it is added.
        static List<(string Entity, string Column)> AllFilters()
        {
            var res = new List<(string, string)>();
            foreach (var f in Directory.GetFiles(Root(), "*.cs", SearchOption.AllDirectories))
            {
                var norm = f.Replace('\\', '/');
                if (norm.Contains("/bin/") || norm.Contains("/obj/")) continue;
                var t = File.ReadAllText(f);
                if (!t.Contains("HasQueryFilter(")) continue;
                foreach (Match m in Regex.Matches(t, @"HasQueryFilter\(([^;]*?)\);", RegexOptions.Singleline))
                {
                    var col = Regex.Match(m.Groups[1].Value, @"\.(CompanyI[Dd])\s*==");
                    var ents = Regex.Matches(t[..m.Index], @"Entity<([\w.]+)>");
                    var ent = ents.Count == 0 ? "?" : ents[^1].Groups[1].Value.Split('.').Last();
                    res.Add((ent, col.Success ? col.Groups[1].Value : ""));
                }
            }
            return res;
        }

        static readonly string[] NewlyGuardedCompanyIdEntities =
        {
            "AiActPolicy", "AiActPolicyChange", "AiActRun",   // the AI tab's, filtered beside their own model
            // §7 item 3: the CRM entities that spell it CompanyId
            "CrmAutomationRun", "CrmBooking", "CrmConsent", "CrmConversation", "CrmConversationMessage",
            "CrmDealForecast", "CrmDiscountApproval", "CrmDiscountLimit", "CrmDuplicateDismissal", "CrmForecastSubmission",
            "CrmJourney", "CrmJourneyEvent", "CrmJourneyMember", "CrmKbArticle", "CrmLeadInsight", "CrmMerge",
            "CrmOpportunityContact", "CrmQuota", "CrmSegment", "CrmSegmentMember", "CrmSequence", "CrmSequenceEnrollment",
            "CrmSequenceEvent", "CrmSequenceStep", "CrmStageRequirement", "CrmTerritory", "CrmTerritoryMember",
            "CrmTicketMessage", "CrmWebSubmission",
            "HospitalHomeReading",   // p136: a patient's home readings, filtered in CompanyQueryFilters.Apply
            "HospitalHomeReadingLimit",   // p137: a patient's home-reading alert limits, the same
            "HospitalRestoreDrill", "HospitalRestoreDrillSettings",   // sg108: restore drills and the drill interval, the same
            "HospitalLabCorrection",   // sg111: the corrections of a verified lab result, the same
            "HospitalCodeStatus", "HospitalCodeStatusSettings",   // D1: code-status decisions and their settings, the same
            "HospitalMilkBag", "HospitalMilkSettings",   // sg115: breast-milk bags and their storage hours, the same
            "HospitalDowntimeEpisode",   // D2: the outages, the same
            "HospitalSuggestionDecision", "HospitalSuggestionSettings",   // AI plan phase 1: suggestion decisions and settings, the same
            "HospitalSuggestionEvaluation",   // AI plan phase 2: the model's measuring runs, the same
            "HospitalSuggestionClinicOff", "HospitalSuggestionShown",   // AI plan phase 3: the clinics with no suggestions and what was offered, the same
            "HospitalShiftCount",   // SQL-205: the counts of the cashiers' drawers, the same
            "HospitalDrugPairReference",   // SQL-207: the outside interaction list a hospital loaded, the same
        };

        [Fact]
        public void Census_of_write_guarded_entities_spelled_CompanyId_is_exact()
        {
            var filters = AllFilters();
            Assert.True(filters.Count >= 120, $"only {filters.Count} filters found: the scan is broken");
            var excluded = CompanyQueryFilters.GuardExclusions.Select(x => x.Entity).ToHashSet();
            var lower = filters.Where(x => x.Column == "CompanyId" && !excluded.Contains(x.Entity))
                .Select(x => x.Entity).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.Equal(NewlyGuardedCompanyIdEntities.OrderBy(x => x, StringComparer.Ordinal).ToArray(), lower);

            // Filters that compare no company column: Notification (NotificationCompanyPolicy, a company filter by
            // other means) and TaskItem (soft delete, NOT a company filter, so it is a stated guard exclusion).
            var noColumn = filters.Where(x => x.Column == "").Select(x => x.Entity).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.Equal(new[] { "Notification", "TaskItem" }, noColumn);
            Assert.Contains("TaskItem", excluded);
            Assert.Single(CompanyQueryFilters.GuardExclusions);
        }

        // ---- the anonymous doors pin the scope ----
        [Fact]
        public void Pin_sets_an_unresolved_scope_and_refuses_another_company()
        {
            var s = new CompanyScopeHolder();
            Assert.False(CrmPublicScope.TryPin(s, 0));
            Assert.False(s.IsResolved);
            Assert.True(CrmPublicScope.TryPin(s, 7));
            Assert.Equal(7, s.CompanyId);
            Assert.Equal(7, s.FilterCompanyId);
            Assert.False(s.AllowsCrossCompany);
            Assert.True(CrmPublicScope.TryPin(s, 7));
            Assert.False(CrmPublicScope.TryPin(s, 8));
            Assert.Equal(7, s.CompanyId);

            var signedIn = new CompanyScopeHolder();
            signedIn.Set(3, 11);
            Assert.True(CrmPublicScope.TryPin(signedIn, 3));
            Assert.Equal(11, signedIn.BranchId);   // the same company keeps its branch
            Assert.False(CrmPublicScope.TryPin(signedIn, 4));
        }

        [Theory]
        [InlineData("CrmCaptureService.cs", 1)]      // PublicFormAsync (SubmitAsync goes through it)
        [InlineData("CrmInboxService.cs", 1)]        // PublicChannelAsync (chat start/send/poll, WhatsApp verify/receive)
        [InlineData("CrmSequenceService.cs", 3)]     // PublicPageAsync, BookAsync, CalendarAsync
        [InlineData("CrmServiceDeskService.cs", 2)]  // SurveyByTokenAsync, AnswerByTokenAsync
        [InlineData("CrmJourneyService.cs", 2)]      // UnsubscribeInfoAsync, UnsubscribeAsync
        public void Each_public_lookup_pins_the_scope_to_the_row_it_opened(string file, int pins)
        {
            var s = Src(Path.Combine("BL", "Crm", file));
            Assert.Equal(pins, Regex.Matches(s, @"CrmPublicScope\.TryPin\(_db, ").Count);
        }

        [Fact]
        public void The_public_lookup_methods_pin_right_after_reading_the_key()
        {
            var seq = Src(Path.Combine("BL", "Crm", "CrmSequenceService.cs")).Replace("\r\n", "\n");
            Assert.Contains("l.PublicKey == key && l.IsActive);\n\t\t\tif (link == null || !CrmPublicScope.TryPin(_db, link.CompanyId)) return null;", seq);
            Assert.Contains("l.PublicKey == key && l.IsActive);\n\t\t\tif (link == null || !CrmPublicScope.TryPin(_db, link.CompanyId)) return (false, \"not_found\");", seq);
            Assert.Contains("l.CalendarToken == token);\n\t\t\tif (link == null || !CrmPublicScope.TryPin(_db, link.CompanyId)) return null;", seq);
            var desk = Src(Path.Combine("BL", "Crm", "CrmServiceDeskService.cs"));
            Assert.Contains("if (s == null || !CrmPublicScope.TryPin(_db, s.CompanyId)) return null;", desk);
            Assert.Contains("if (s == null || !CrmPublicScope.TryPin(_db, s.CompanyId)) return false;", desk);
            var j = Src(Path.Combine("BL", "Crm", "CrmJourneyService.cs"));
            Assert.Contains("if (Read(token) is not (int cid, int contactId) || !CrmPublicScope.TryPin(_db, cid)) return null;", j);
            Assert.Contains("if (Read(token) is not (int cid, int contactId) || !CrmPublicScope.TryPin(_db, cid)) return false;", j);
        }

        // ---- the four unfiltered key tables: every read names the company, or is one of the stated exceptions ----
        [Fact]
        public void Every_read_of_a_key_table_names_its_company()
        {
            var exceptions = new[]
            {
                "f.PublicKey == key && f.IsActive",            // the public form lookup, pinned
                "c.PublicKey == key && c.Kind == kind",        // the public channel lookup, pinned
                "l.PublicKey == key && l.IsActive",            // the booking page and booking, pinned
                "l.CalendarToken == token",                    // the calendar feed, pinned
                "x.TokenHash == h",                            // the CSAT link, pinned
                " on s.FormId equals f.ID",                    // joined to the filtered CrmWebSubmission
                " on c.ChannelId equals ch.ID",                // joined to the filtered CrmConversation
                "Where(x => x.ID == c.ChannelId).Select(x => x.Kind)",   // a conversation already read in-company
                ".Add(",                                       // an insert; the row carries the company it is given
            };
            var keyRead = new Regex(@"Set<(" + string.Join("|", KeyTables) + @")>\(\)");
            var offenders = new List<string>();
            foreach (var f in Directory.GetFiles(Path.Combine(Root(), "BL"), "*.cs", SearchOption.AllDirectories)
                         .Concat(Directory.GetFiles(Path.Combine(Root(), "Controllers"), "*.cs", SearchOption.AllDirectories)))
            {
                var lines = File.ReadAllLines(f);
                for (var i = 0; i < lines.Length; i++)
                {
                    if (!keyRead.IsMatch(lines[i])) continue;
                    var l = lines[i] + (i + 1 < lines.Length ? lines[i + 1] : "");
                    if (Regex.IsMatch(l, @"\bCompanyId == (cid|ctx\.CompanyId)\b")) continue;
                    if (exceptions.Any(e => l.Contains(e, StringComparison.Ordinal))) continue;
                    offenders.Add($"{Path.GetFileName(f)}:{i + 1}: {lines[i].Trim()}");
                }
            }
            Assert.True(offenders.Count == 0, "Key-table reads without a company predicate:\n" + string.Join("\n", offenders));
        }

        // ---- the automation worker stays per company (Primary's condition a) ----
        [Fact]
        public void CRM_automation_runs_only_inside_a_per_company_worker_scope()
        {
            var w = Src(Path.Combine("BL", "CrmReminderHostedService.cs"));
            Assert.Contains("WorkerCompanyRunner.ForEachCompanyAsync(", w);
            var dispatch = w.IndexOf("private async Task DispatchForCompanyAsync(int companyId", StringComparison.Ordinal);
            var scope = w.IndexOf("using var scope = WorkerScope.ForCompany(_scopes, companyId);", dispatch, StringComparison.Ordinal);
            var auto = w.IndexOf("scope.ServiceProvider.GetRequiredService<ICrmAutomationService>()", dispatch, StringComparison.Ordinal);
            Assert.True(dispatch > 0 && scope > dispatch && auto > scope, "automation must be resolved from the per-company scope");

            // and no other background service reaches the automation service without one
            foreach (var f in Directory.GetFiles(Path.Combine(Root(), "BL"), "*.cs", SearchOption.AllDirectories))
            {
                var s = File.ReadAllText(f);
                if (!s.Contains(": BackgroundService") || !s.Contains("ICrmAutomationService")) continue;
                Assert.Contains("WorkerScope.ForCompany(", s);
            }
        }
    }
}
