using System.IdentityModel.Tokens.Jwt;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Admin;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CrossBuy.Tests;

// GAPS §21 0.5 — a mobile token is revocable: it carries a digest of the security stamp, and the bearer validation
// re-reads the account on every request. No database, no host.
public class Security21MobileTokenTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CrossBuy", "CrossBuy.csproj"))) dir = dir.Parent;
        return dir!.FullName;
    }

    [Fact]
    public void A_new_token_carries_the_stamp_digest_and_never_the_stamp()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Key"] = new string('k', 64), ["Jwt:Issuer"] = "i", ["Jwt:Audience"] = "a", ["Jwt:ExpireHours"] = "1",
        }).Build();
        var user = new Users { Id = "u-1", UserName = "ali", SecurityStamp = "STAMP-ONE" };
        var raw = new TokenService(config).CreateToken(user, 7);
        var token = new JwtSecurityTokenHandler().ReadJwtToken(raw);
        Assert.Equal(MobileTokenCheck.Digest("STAMP-ONE"), token.Claims.Single(c => c.Type == MobileTokenCheck.StampClaim).Value);
        Assert.DoesNotContain("STAMP-ONE", raw);
    }

    [Fact]
    public void The_token_is_used_only_while_the_account_and_the_stamp_still_hold()
    {
        var d = MobileTokenCheck.Digest("S1");
        Assert.Null(MobileTokenCheck.Refusal(d, true, true, true, true, "S1"));
        Assert.NotNull(MobileTokenCheck.Refusal(d, false, true, true, true, "S1"));
        Assert.NotNull(MobileTokenCheck.Refusal(d, true, false, true, true, "S1"));
        Assert.NotNull(MobileTokenCheck.Refusal(d, true, true, false, true, "S1"));
        Assert.NotNull(MobileTokenCheck.Refusal(d, true, true, true, false, "S1"));
        Assert.NotNull(MobileTokenCheck.Refusal(d, true, true, true, true, "S2"));   // password changed / sign out everywhere
        Assert.NotNull(MobileTokenCheck.Refusal(null, true, true, true, true, "S1")); // a token from before the change
    }

    [Fact]
    public void The_bearer_validation_asks_the_check_on_every_token()
    {
        var program = File.ReadAllText(Path.Combine(RepoRoot(), "CrossBuy", "Program.cs"));
        var bearer = program.IndexOf(".AddJwtBearer(JwtBearerDefaults.AuthenticationScheme", StringComparison.Ordinal);
        var validated = program.IndexOf("OnTokenValidated = async ctx =>", bearer, StringComparison.Ordinal);
        var refusal = program.IndexOf("MobileTokenCheck.Refusal(", validated, StringComparison.Ordinal);
        var fail = program.IndexOf("ctx.Fail(refusal)", refusal, StringComparison.Ordinal);
        Assert.True(bearer > 0 && validated > bearer && refusal > validated && fail > refusal);
    }
}
