using CrossBuy.BL.Platform;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CrossBuy.Tests;

// GAPS §21 0.4 — an external sign-in links an existing account on e-mail only for a domain the operator listed, and
// neither persists the cookie nor passes a second factor. No database, no host.
public class Security21SsoLinkTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy", "CrossBuy.csproj"))) dir = dir.Parent;
        return dir!.FullName;
    }

    [Theory]
    [InlineData("ali@contoso.com", true)]
    [InlineData("ALI@CONTOSO.COM", true)]
    [InlineData("ali@mail.contoso.com", false)]     // a sub-domain is another domain
    [InlineData("ali@contoso.com.evil.io", false)]
    [InlineData("ali@gmail.com", false)]
    [InlineData("contoso.com", false)]
    [InlineData("ali@", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_a_listed_domain_links_on_e_mail(string? email, bool links)
        => Assert.Equal(links, ExternalSignInPolicy.MayAutoLink(email, new[] { "contoso.com", "@fabrikam.org" }));

    [Fact]
    public void An_empty_list_the_default_links_nobody()
    {
        Assert.False(ExternalSignInPolicy.MayAutoLink("ali@contoso.com", Array.Empty<string>()));
        Assert.False(ExternalSignInPolicy.MayAutoLink("ali@contoso.com", null));
        var none = new ConfigurationBuilder().Build();
        Assert.Empty(ExternalSignInPolicy.Domains(none));
    }

    [Fact]
    public void The_list_reads_as_an_array_or_one_separated_value()
    {
        var array = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["Authentication:AutoLinkDomains:0"] = "contoso.com", ["Authentication:AutoLinkDomains:1"] = " fabrikam.org " }).Build();
        Assert.Equal(new[] { "contoso.com", "fabrikam.org" }, ExternalSignInPolicy.Domains(array));
        var single = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["Authentication:AutoLinkDomains"] = "contoso.com; fabrikam.org" }).Build();
        Assert.Equal(new[] { "contoso.com", "fabrikam.org" }, ExternalSignInPolicy.Domains(single));
    }

    [Fact]
    public void The_callback_asks_the_policy_before_linking_and_never_persists_or_skips_a_second_factor()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "CrossBuy", "Controllers", "AccountController.cs"));
        var start = src.IndexOf("public async Task<IActionResult> ExternalLoginCallback", StringComparison.Ordinal);
        var end = src.IndexOf("private IActionResult SignInFailed", start, StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        var body = src[start..end];
        Assert.DoesNotContain("isPersistent: true", body);
        Assert.DoesNotContain("bypassTwoFactor: true", body);
        var ask = body.IndexOf("ExternalSignInPolicy.MayAutoLink", StringComparison.Ordinal);
        var link = body.IndexOf("AddLoginAsync", StringComparison.Ordinal);
        Assert.True(ask > 0 && link > ask, "the domain must be checked before the link is written");
    }
}
