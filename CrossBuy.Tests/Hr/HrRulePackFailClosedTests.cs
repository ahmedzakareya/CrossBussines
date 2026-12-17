using CrossBuy.BL.Hr;
using CrossBuy.Models.Context.Admin;
using Xunit;

namespace CrossBuy.Tests.Hr
{
	// ============================================================================================
	// §8 PHASE 0 item 2 (2026-12-16): a company without its own rule pack used to run on KUWAIT's template, because the
	// lookup ordered KW first. A Saudi, Egyptian or Canadian company was charged PIFSS. The template is now chosen by the
	// company's own country, matched by name against the pack's NationalCountryName, and no match means no pack: payroll
	// refuses (fail closed). Pure: no database.
	// ============================================================================================
	public class HrRulePackFailClosedTests
	{
		private static HrRulePack Template(int id, string code, string nationalCountryName, int? companyId = null) => new()
		{
			ID = id, CountryCode = code, CompanyID = companyId, NameAr = code, NameEn = code,
			RulesJson = HrRulePackService.Serialize(new HrRules { NationalCountryName = nationalCountryName }),
		};

		// the four shipped templates, Kuwait first by id as in the database
		private static readonly HrRulePack[] Shipped =
		{
			Template(1, "KW", "Kuwait"), Template(2, "SA", "Saudi Arabia"), Template(3, "AE", "United Arab Emirates"), Template(4, "EG", "Egypt"),
		};

		[Theory]
		[InlineData("Kuwait", "KW")] [InlineData("Saudi Arabia", "SA")] [InlineData("United Arab Emirates", "AE")] [InlineData("Egypt", "EG")]
		public void Each_country_gets_its_own_template(string country, string expected) =>
			Assert.Equal(expected, HrRulePackService.PickTemplate(Shipped, country)?.CountryCode);

		[Theory]
		[InlineData("Canada")] [InlineData("Albania")] [InlineData("Andorra")] [InlineData("Bahrain")]
		public void A_country_without_a_template_gets_no_pack_not_kuwait(string country) =>
			Assert.Null(HrRulePackService.PickTemplate(Shipped, country));

		[Theory]
		[InlineData(null)] [InlineData("")] [InlineData("   ")]
		public void A_company_without_a_country_gets_no_pack(string? country) =>
			Assert.Null(HrRulePackService.PickTemplate(Shipped, country));

		[Fact]
		public void The_match_ignores_case_and_surrounding_spaces() =>
			Assert.Equal("EG", HrRulePackService.PickTemplate(Shipped, "  egypt ")?.CountryCode);

		[Fact]
		public void Another_company_s_copy_is_never_taken_as_a_template()
		{
			var withCopy = Shipped.Append(Template(9, "KW", "Canada", companyId: 71)).ToArray();
			Assert.Null(HrRulePackService.PickTemplate(withCopy, "Canada"));
		}

		[Fact]
		public void No_templates_means_no_pack() => Assert.Null(HrRulePackService.PickTemplate(Array.Empty<HrRulePack>(), "Kuwait"));
	}
}
