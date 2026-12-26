using System.Globalization;
using System.Xml.Linq;
using CrossBuy.BL.Reporting;
using Xunit;

namespace CrossBuy.Tests;

/// <summary>
/// The report viewer's frame: the breadcrumb and the date boxes. A hospital report opened in the
/// viewer read "Inventory - Reports Center - Hospital", the Arabic breadcrumb showed the raw code "Hospital",
/// and a "today-365" default left the From box blank. (The tab title comes from the shared inventory shell,
/// the recorded visual authority; changing it needs a baseline re-bless, so it is not part of this fix.) Each pin below is one of
/// those, so none can come back. No database.
/// </summary>
public class ReportViewerShellTests
{
    [Theory]
    [InlineData("Hospital", true, "المستشفى")]
    [InlineData("Hospital", false, "Hospital")]
    [InlineData("hr", true, "الموارد البشرية")]
    [InlineData("Accounting", false, "Accounting")]
    public void A_module_code_reads_as_its_name_in_the_readers_language(string code, bool arabic, string expected) =>
        Assert.Equal(expected, ReportModuleNames.Of(code, arabic));

    [Fact]
    public void An_unknown_module_code_shows_as_itself() =>
        Assert.Equal("Brand-new", ReportModuleNames.Of("Brand-new", true));

    [Fact]
    public void The_viewer_breadcrumb_names_the_module_and_has_no_inventory_crumb()
    {
        var viewer = Read("CrossBuy", "Views", "Reports", "Viewer.cshtml");
        Assert.Contains("@ReportModuleNames.Of(Model.Module, isAr)", viewer);
        Assert.DoesNotContain("@Model.Module</li>", viewer);
        Assert.DoesNotContain("Url.Action(\"Index\",\"Inventory\")", viewer);
    }

    [Fact]
    public void Report_studio_reads_the_same_module_map_rather_than_a_copy()
    {
        var studio = Read("CrossBuy", "Views", "Reports", "Studio.cshtml");
        Assert.Contains("ReportModuleNames.Of(code, arabic)", studio);
        Assert.DoesNotContain("var moduleNames = new Dictionary", studio);
    }

    [Theory]
    [InlineData("today-365", "2025-12-27")]
    [InlineData("today-120", "2026-08-29")]
    [InlineData("today", "2026-12-27")]
    public void A_relative_date_default_resolves_to_a_date_the_box_can_show(string token, string expected)
    {
        Assert.True(ReportValues.TryResolveDateToken(token, new DateTime(2026, 12, 27, 9, 0, 0), out var date));
        Assert.Equal(expected, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void The_viewer_presenter_resolves_date_tokens_before_they_reach_a_date_input()
    {
        var presenter = Read("CrossBuy", "BL", "Reporting", "ReportsCenterPresenter.cs");
        Assert.Contains("Value = ShownValue(p.Type,", presenter);
        Assert.Contains("ReportValues.TryResolveDateToken(value, now, out var date)", presenter);
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    private static string RepoRoot()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("CROSSBUY_REPO_ROOT");
        if (!string.IsNullOrWhiteSpace(fromEnvironment) && File.Exists(Path.Combine(fromEnvironment, "CrossBuy.sln")))
            return fromEnvironment;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
