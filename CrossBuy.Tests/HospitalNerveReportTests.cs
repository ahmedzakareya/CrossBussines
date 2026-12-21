using CrossBuy.BL.Hospital;
using CrossBuy.BL.Reporting;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// SQL-117 printing: a signed nerve function test prints through Report Studio (owner rule: printing only through
	// Report Studio). The words the paper carries are the system's: means, asymmetry, the grade and its cut-offs.
	public class HospitalNerveReportTests
	{
		private static HospitalNerveStudy S() => new()
		{
			HandLeft = 66m, HandRight = 64m, FootLeft = 71m, FootRight = 45m, CanRisk = 28, Grade = HospitalNerveGrade.Moderate, Status = HospitalNerveStatus.Reported,
		};

		[Fact]
		public void The_readings_print_each_side_with_its_mean_and_asymmetry()
		{
			var en = HospitalNerveReportText.Readings(S(), false).Split('\n');
			Assert.Equal("Hands: left 66 · right 64 · mean 65 · asymmetry 3%", en[0]);
			Assert.Equal("Feet: left 71 · right 45 · mean 58 · asymmetry 37%", en[1]);
			Assert.StartsWith("اليدان: يسار 66 · يمين 64 · المتوسط 65", HospitalNerveReportText.Readings(S(), true));
		}

		[Fact]
		public void The_result_names_the_kept_grade_each_side_the_risk_and_the_cut_offs()
		{
			var en = HospitalNerveReportText.Result(S(), false).Split('\n');
			Assert.Equal("Moderate dysfunction (feet: Moderate dysfunction · hands: Normal)", en[0]);
			Assert.Equal("Cardiac autonomic neuropathy risk: 28%", en[1]);
			Assert.Equal("Manufacturer's cut-offs: feet 70 or more normal, below 50 severe; hands 60 or more normal, below 40 severe", en[2]);
			var noRisk = S(); noRisk.CanRisk = null;
			Assert.Equal(2, HospitalNerveReportText.Result(noRisk, false).Split('\n').Length);
			Assert.StartsWith("اعتلال متوسط (القدمان: اعتلال متوسط · اليدان: طبيعي)", HospitalNerveReportText.Result(S(), true));
		}

		[Fact]
		public void The_report_is_bound_to_the_nerve_screen_and_registered()
		{
			Assert.Contains(HospitalDocumentDatasets.All(), d => d.DatasetCode == HospitalDocumentDatasetCodes.NerveReport);
			Assert.NotNull(HospitalDeskLayouts.For(HospitalDocumentDatasetCodes.NerveReport));
			Assert.Equal("Hospital.NerveReport", HospitalDocumentDatasetCodes.NerveReport);   // dotted PascalCase: a bad code 500s the whole catalogue
		}
	}
}
