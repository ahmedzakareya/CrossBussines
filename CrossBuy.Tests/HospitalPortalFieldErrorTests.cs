using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests;

// Owner rule (validation under the field): a patient-portal refusal that a field owns is shown in red under that
// field, not in a box above the form. HospitalPortalFormRules.FieldOf names the field; the views put it there.
// No database, no host.
public class HospitalPortalFieldErrorTests
{
    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    [Theory]
    [InlineData("Enter your name", "name")]
    [InlineData("Enter your phone number", "phone")]
    [InlineData("The civil ID is digits only", "nationalId")]
    [InlineData("A user name has at least 4 characters", "userName")]
    [InlineData("This user name is taken", "userName")]
    [InlineData("This user name cannot be used", "userName")]
    [InlineData("Choose a password", "password")]
    [InlineData("The two passwords are not the same", "again")]
    public void A_refusal_a_field_owns_names_that_field(string refusal, string field) =>
        Assert.Equal(field, HospitalPortalFormRules.FieldOf(refusal));

    [Theory]
    [InlineData("Registration online is not open: please visit the hospital")]
    [InlineData("The sign-in could not be created")]
    [InlineData("The password could not be set")]
    [InlineData(HospitalInsuranceService.ConcurrentChange)]
    [InlineData("expired")]
    [InlineData("")]
    [InlineData(null)]
    public void A_refusal_no_field_owns_stays_in_the_box(string? refusal) =>
        Assert.Null(HospitalPortalFormRules.FieldOf(refusal));

    [Fact]
    public void The_password_rule_in_its_own_words_belongs_to_the_password() =>
        Assert.Equal("password", HospitalPortalFormRules.FieldOf("كلمة المرور قصيرة: 15 حرفًا على الأقل."));

    [Fact]
    public void Portal_forms_use_the_field_helper_and_no_browser_bubble()
    {
        var root = RepoRoot();
        foreach (var f in new[] { "CrossBuy/Views/PatientPortal/Login.cshtml", "CrossBuy/Views/PatientPortal/Register.cshtml" })
        {
            var text = File.ReadAllText(Path.Combine(root, f));
            Assert.Contains("crossbuy-field-errors.js", text);
            Assert.Contains("cbFieldError.show(form, res.field", text);
            Assert.DoesNotContain(" required />", text);   // the browser's own bubble is not the house rule
        }
        Assert.True(File.Exists(Path.Combine(root, "CrossBuy/wwwroot/Backend-assets/js/crossbuy-field-errors.js")));
    }

    [Fact]
    public void Every_empty_field_message_is_translated()
    {
        var root = RepoRoot();
        var keys = new[] { "Enter your user name", "Enter your password", "Enter your user name or email", "Type the password again", "Choose a password" };
        foreach (var lang in new[] { "", ".en", ".ar", ".fr" })
        {
            var xml = File.ReadAllText(Path.Combine(root, "CrossBuy", "Resources", $"HospitalResources{lang}.resx"));
            foreach (var k in keys) Assert.True(xml.Contains($"<data name=\"{k}\""), $"{k} missing in HospitalResources{lang}.resx");
        }
    }
}
