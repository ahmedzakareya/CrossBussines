using System.Text.RegularExpressions;
using CrossBuy.BL.Platform;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace CrossBuy.Tests;

// GAPS §21 0.8 — web hardening: security headers, HSTS, an HTTPS-only session cookie outside development, an
// antiforgery check on the sign-in POST, and a sign-out that only a POST performs. No database, no host.
public class Security21WebHardeningTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy", "CrossBuy.csproj"))) dir = dir.Parent;
        return dir!.FullName;
    }
    private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RepoRoot(), "CrossBuy" }.Concat(parts).ToArray()));

    [Fact]
    public void Every_response_gets_the_headers_it_did_not_set_itself()
    {
        var h = new HeaderDictionary();
        SecurityHeaders.Apply(h);
        Assert.Equal("nosniff", h["X-Content-Type-Options"]);
        Assert.Equal("strict-origin-when-cross-origin", h["Referrer-Policy"]);
        Assert.Equal("SAMEORIGIN", h["X-Frame-Options"]);

        var own = new HeaderDictionary { ["Referrer-Policy"] = "no-referrer" };
        SecurityHeaders.Apply(own);
        Assert.Equal("no-referrer", own["Referrer-Policy"]);
    }

    [Fact]
    public void An_endpoint_that_states_its_own_frame_policy_is_not_given_a_second_one()
    {
        // the public web forms and the inbox widget are embedded by other sites on purpose
        var h = new HeaderDictionary { ["Content-Security-Policy"] = "frame-ancestors *" };
        SecurityHeaders.Apply(h);
        Assert.False(h.ContainsKey("X-Frame-Options"));
    }

    [Fact]
    public void The_pipeline_sends_the_headers_and_HSTS_and_the_session_cookie_is_https_only_outside_development()
    {
        var program = Src("Program.cs");
        Assert.Contains("CrossBuy.BL.Platform.SecurityHeaders.Apply(ctx.Response.Headers)", program);
        Assert.Contains("if (!app.Environment.IsDevelopment()) app.UseHsts();", program);
        Assert.Contains("options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;", program);
        Assert.DoesNotContain("CookieSecurePolicy.None", program);
    }

    [Fact]
    public void The_sign_in_post_checks_the_token_and_only_a_post_signs_out()
    {
        var account = Src("Controllers", "AccountController.cs");
        var login = account.IndexOf("public async Task<IActionResult> Login(LoginViewModel model", StringComparison.Ordinal);
        var head = account.LastIndexOf("[HttpPost]", login, StringComparison.Ordinal);
        Assert.Contains("[ValidateAntiForgeryToken]", account[head..login]);

        var get = account.IndexOf("public IActionResult LogoutConfirm()", StringComparison.Ordinal);
        var post = account.IndexOf("public async Task<IActionResult> Logout()", StringComparison.Ordinal);
        Assert.True(get > 0 && post > get);
        Assert.DoesNotContain("SignOutAsync", account[get..post]);
        Assert.Contains("[HttpPost(\"/Account/Logout\")]", account[get..post]);
        Assert.Contains("[ValidateAntiForgeryToken]", account[get..post]);
    }

    [Fact]
    public void No_view_signs_out_with_a_link()
    {
        var views = Directory.GetFiles(Path.Combine(RepoRoot(), "CrossBuy", "Views"), "*.cshtml", SearchOption.AllDirectories);
        var link = new Regex(@"href=""(\.\./|/)?Account/Logout""|href=""@Url\.Action\(""Logout"", ""Account""\)""");
        var offenders = views.Where(v => link.IsMatch(File.ReadAllText(v))).Select(Path.GetFileName).ToList();
        Assert.True(offenders.Count == 0, "sign-out links left: " + string.Join(", ", offenders));
        var posts = views.Sum(v => Regex.Matches(File.ReadAllText(v), @"<form method=""post"" action=""/Account/Logout""").Count);
        Assert.True(posts >= 12, $"expected the twelve staff sign-out forms, found {posts}");
    }
}
