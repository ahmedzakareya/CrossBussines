using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Platform;
using Xunit;

namespace CrossBuy.Tests
{
	// A refused grant on Hospital › Staff roles printed the platform writer's technical English inside the Arabic
	// toast: «لم يُمنح شيء: No role is configured for scope 'Hospital' in this company…». The writer now says WHY as a
	// code and the page answers each code in its own resource sentence; the technical text stays in the log.
	public class HospitalGrantRefusalTextTests
	{
		static readonly string[] Codes = { PlatformGrantRefusals.FirstGrantNeedsCompanyAdmin, PlatformGrantRefusals.NoManageRight, null!, "some-future-code" };

		[Fact]
		public void Each_known_code_has_its_own_sentence_and_an_unknown_one_a_general_sentence()
		{
			var first = HospitalStaffRoleRules.RefusalKey(PlatformGrantRefusals.FirstGrantNeedsCompanyAdmin);
			var manage = HospitalStaffRoleRules.RefusalKey(PlatformGrantRefusals.NoManageRight);
			var other = HospitalStaffRoleRules.RefusalKey(null);
			Assert.Equal(3, new[] { first, manage, other }.Distinct().Count());
			Assert.Equal(other, HospitalStaffRoleRules.RefusalKey("some-future-code"));
		}

		[Fact]
		public void The_writer_result_carries_the_code()
		{
			var r = PlatformGrantResult.Denied("technical sentence", PlatformGrantRefusals.FirstGrantNeedsCompanyAdmin);
			Assert.Equal(PlatformGrantOutcome.Forbidden, r.Outcome);
			Assert.Equal(PlatformGrantRefusals.FirstGrantNeedsCompanyAdmin, r.ReasonCode);
			Assert.Null(PlatformGrantResult.Denied("x").ReasonCode);
		}

		[Theory]
		[InlineData("")]
		[InlineData(".en")]
		[InlineData(".ar")]
		[InlineData(".fr")]
		public void Every_sentence_is_translated_and_carries_no_technical_wording(string culture)
		{
			var path = Path.Combine(Root(), "CrossBuy", "Resources", "HospitalResources" + culture + ".resx");
			var values = XDocument.Load(path).Root!.Elements("data")
				.ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
			foreach (var key in Codes.Select(HospitalStaffRoleRules.RefusalKey).Distinct())
			{
				Assert.True(values.TryGetValue(key, out var v), $"missing in HospitalResources{culture}.resx: {key}");
				Assert.False(string.IsNullOrWhiteSpace(v));
				foreach (var banned in new[] { "scope", "bootstrap", "{0}", "Hospital'" })
					Assert.DoesNotContain(banned, v, StringComparison.OrdinalIgnoreCase);
				if (culture == ".ar") Assert.False(Regex.IsMatch(v, "[A-Za-z]"), "Latin text in the Arabic sentence: " + v);
			}
		}

		static string Root()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			return d?.FullName ?? throw new InvalidOperationException("repo root not found");
		}
	}
}
