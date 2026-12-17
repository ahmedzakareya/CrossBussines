using Xunit;
using CrossBuy.Controllers;
using Microsoft.AspNetCore.Mvc;
using System.Reflection;

namespace CrossBuy.Tests.Communication;

public sealed class ChatMessageAccessibilityTests
{
    // The chat page moved its message actions into wwwroot/js/comm/comm.js: Edit and Delete are rows of the message's
    // "more" menu, each a <button> whose visible text is the localized label (the view hands the keys to CB_COMM).
    [Theory]
    [InlineData("pencil", "Edit", "edit")]
    [InlineData("trash-2", "Delete", "delete")]
    public void Own_message_actions_have_localized_accessible_names(string icon, string resourceKey, string action)
    {
        var root = RepoRoot();
        var js = File.ReadAllText(Path.Combine(root, "CrossBuy", "wwwroot", "js", "comm", "comm.js"));
        var view = File.ReadAllText(Path.Combine(root, "CrossBuy", "Views", "Chat", "Index.cshtml"));

        Assert.Contains($"rows.push(['{icon}', t('{resourceKey}'), '{action}']);", js, StringComparison.Ordinal);
        // every menu row is a button whose name is its visible, escaped label
        Assert.Contains("'\" data-more=\"' + r[2] + '\" style=\"padding:8px 12px\">' + ico(r[0], 16) + '<span class=\"fs-7 fw-semibold\">' + esc(r[1]) + '</span></button>'", js, StringComparison.Ordinal);
        Assert.Contains($"\"{resourceKey}\"", view, StringComparison.Ordinal);
    }

    private static string RepoRoot() => TestSourceRoot.Find();   // CROSSBUY_REPO_ROOT, then up from bin, then from cwd
}

public sealed class ChatControllerAntiforgeryTests
{
    [Fact]
    public void Chat_controller_validates_antiforgery_for_all_unsafe_actions()
    {
        Assert.Contains(typeof(AutoValidateAntiforgeryTokenAttribute),
            typeof(ChatController).GetCustomAttributes(inherit: true).Select(attribute => attribute.GetType()));
    }

    static readonly System.Text.RegularExpressions.Regex HeaderKey =
        new(@"headers:\s*\{[^}]*?(?<![\w_])['""]?RequestVerificationToken['""]?\s*:");

    // The page's requests live in wwwroot/js/comm/*.js since the Communication rewrite. The view renders the token;
    // every POST in those scripts sends it as the RequestVerificationToken header (the GETs need none).
    [Fact]
    public void Chat_page_sends_the_razor_antiforgery_token_with_post_requests()
    {
        var root = RepoRoot();
        var view = File.ReadAllText(Path.Combine(root, "CrossBuy", "Views", "Chat", "Index.cshtml"));
        Assert.Contains("@Html.AntiForgeryToken()", view, StringComparison.Ordinal);
        Assert.Contains("<script src=\"~/js/comm/comm.js\"", view, StringComparison.Ordinal);

        var comm = File.ReadAllText(Path.Combine(root, "CrossBuy", "wwwroot", "js", "comm", "comm.js"));
        Assert.Contains("var tokenEl = document.querySelector('input[name=\"__RequestVerificationToken\"]');", comm, StringComparison.Ordinal);

        var posts = 0;
        foreach (var file in Directory.GetFiles(Path.Combine(root, "CrossBuy", "wwwroot", "js", "comm"), "*.js"))
            foreach (var line in File.ReadLines(file))
            {
                Assert.DoesNotContain("XMLHttpRequest", line, StringComparison.Ordinal);
                Assert.DoesNotContain("sendBeacon", line, StringComparison.Ordinal);
                if (!line.Contains("method: 'POST'", StringComparison.Ordinal) && !line.Contains("method:'POST'", StringComparison.Ordinal)) continue;
                posts++;
                // the header KEY, not just the word: the token's own selector (input[name="__RequestVerificationToken"]) sits on
                // the same line in comm-plus.js and would satisfy a plain Contains even with the header gone
                Assert.True(HeaderKey.IsMatch(line),
                    Path.GetFileName(file) + ": a POST without the antiforgery header: " + line.Trim());
            }
        Assert.True(posts >= 3, "expected the shared post() helper, /Chat/Send and /Chat/SendVideo; found " + posts);
    }

    private static string RepoRoot() => TestSourceRoot.Find();   // CROSSBUY_REPO_ROOT, then up from bin, then from cwd
}

public sealed class CommunicationMailAntiforgeryTests
{
    [Fact]
    public void Star_endpoint_requires_antiforgery_validation()
    {
        var action = typeof(CommController).GetMethod(nameof(CommController.Star));
        Assert.NotNull(action);
        Assert.NotEmpty(action!.GetCustomAttributes<ValidateAntiForgeryTokenAttribute>(inherit: true));
    }

    [Fact]
    public void Mail_star_ajax_request_sends_the_page_antiforgery_token()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "CrossBuy", "Views", "Comm", "Index.cshtml"));
        Assert.Contains("@Html.AntiForgeryToken()", source, StringComparison.Ordinal);
        Assert.Contains("'RequestVerificationToken': tok ? tok.value : ''", source, StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "CrossBuy.sln")))
            root = root.Parent;

        Assert.NotNull(root);
        return root!.FullName;
    }
}
