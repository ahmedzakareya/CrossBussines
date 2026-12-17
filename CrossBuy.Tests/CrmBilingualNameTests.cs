using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace CrossBuy.Tests
{
    // SYSTEM-GAPS §7 item 4. A bilingual name read as `isEn ? (x.NameEn ?? x.Name) : x.Name` shows a BLANK name
    // when the English column holds "" rather than NULL, and the Arabic side never falls back. These reads sit
    // inside EF queries that are filtered and searched afterwards, so they cannot call DisplayName.Of; they use
    // its translatable form instead (an empty English name counts as not filled in). DB-free: reads the source.
    public class CrmBilingualNameTests
    {
        static readonly Regex NullOnlyFallback = new(@"\?\s*\(\s*(\w+)\.(\w+)En\s*\?\?\s*\1\.\2\s*\)\s*:\s*\1\.\2\b");

        static string[] CrmFiles()
        {
            var root = Path.Combine(TestSourceRoot.Find(), "CrossBuy");
            return Directory.GetFiles(Path.Combine(root, "BL"), "Crm*.cs", SearchOption.AllDirectories)
                .Concat(Directory.GetFiles(Path.Combine(root, "BL", "Crm"), "*.cs"))
                .Concat(Directory.GetFiles(Path.Combine(root, "Controllers"), "CrmController*.cs"))
                .Distinct().ToArray();
        }

        [Fact]
        public void No_CRM_read_falls_back_only_on_a_null_english_name()
        {
            var files = CrmFiles();
            Assert.True(files.Length > 20, $"only {files.Length} CRM files found: the scan is broken");
            var hits = files.SelectMany(f => File.ReadAllLines(f).Select((l, i) => (f, i, l)))
                .Where(x => NullOnlyFallback.IsMatch(x.l))
                .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}").ToList();
            Assert.True(hits.Count == 0, "null-only fallbacks left:\n" + string.Join("\n", hits));
        }

        [Fact]
        public void The_five_repaired_reads_use_the_empty_aware_form()
        {
            var root = Path.Combine(TestSourceRoot.Find(), "CrossBuy");
            var svc = File.ReadAllText(Path.Combine(root, "BL", "CrmService.cs"));
            Assert.Equal(3, Regex.Matches(svc, Regex.Escape(
                "isEn ? (a.NameEn != null && a.NameEn != \"\" ? a.NameEn : a.Name) : (a.Name != null && a.Name != \"\" ? a.Name : a.NameEn)")).Count);
            var ctl = File.ReadAllText(Path.Combine(root, "Controllers", "CrmController.cs"));
            Assert.Equal(2, Regex.Matches(ctl, Regex.Escape(
                "isEn ? (e.FullNameEn != null && e.FullNameEn != \"\" ? e.FullNameEn : e.FullName) : e.FullName")).Count);
            Assert.Contains("OrderBy(CrossBuy.BL.EmployeeNames.Display())", ctl);   // sorted by the name the reader sees
        }
    }
}
