using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// p143: the interface screen's health line and silence alarm covered only the results kinds, so a pump gateway or an
	// imaging interface that stopped sending showed an empty column even though both log every message. They are watched
	// now; another system reading the record (ClinicalRead) logs nothing and stays without a health line. Pure: no database.
	public class HospitalInterfaceWatchedTests
	{
		private static string Src(params string[] p)
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			return File.ReadAllText(Path.Combine(new[] { root, "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");   // a Windows checkout is CRLF
		}

		[Theory]
		[InlineData(HospitalInterfaceKind.LabResults)]
		[InlineData(HospitalInterfaceKind.CardioResults)]
		[InlineData(HospitalInterfaceKind.NerveResults)]
		[InlineData(HospitalInterfaceKind.VitalSigns)]
		[InlineData(HospitalInterfaceKind.TherapyDevices)]
		[InlineData(HospitalInterfaceKind.ImagingWorklist)]
		public void Logged_kinds_are_watched(string kind) => Assert.True(HospitalInterfaceHealthRules.Watched(kind));

		[Theory]
		[InlineData(HospitalInterfaceKind.ClinicalRead)]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("Unknown")]
		public void Others_are_not(string? kind) => Assert.False(HospitalInterfaceHealthRules.Watched(kind));

		[Fact]
		public void The_tester_takes_results_and_pumps_not_imaging()
		{
			Assert.True(HospitalHl7TesterRules.Takes(HospitalInterfaceKind.TherapyDevices));   // p148
			Assert.False(HospitalHl7TesterRules.Takes(HospitalInterfaceKind.ImagingWorklist));
		}

		[Fact]
		public void List_and_alarm_use_the_watched_rule()
		{
			var s = Src("BL", "Hospital", "HospitalInterfaceService.cs");
			Assert.Contains("HealthAsync(ctx.CompanyId, rows.Where(r => HospitalInterfaceHealthRules.Watched(r.Kind)).ToList()", s);
			Assert.Contains("if (i == null || !HospitalInterfaceHealthRules.Watched(i.Kind)) return HospitalResult.Fail(\"not_found\");", s);
			Assert.DoesNotContain("HospitalHl7TesterRules.Takes(r.Kind)", s);
		}
	}
}
