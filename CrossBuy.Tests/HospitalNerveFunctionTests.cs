using System.Reflection;
using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.Controllers;
using CrossBuy.Models;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Menu;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace CrossBuy.Tests
{
	// Nerve function test (Sudoscan; owner 2026-12-20). The grade is the system's from the manufacturer's cut-offs; the
	// device's message is read by name; the slice matches the model; the doors are clinical-read and consult.
	public sealed class HospitalNerveFunctionTests
	{
		private static HospitalNerveReportInput Good() => new() { HandLeft = 72.0m, HandRight = 70.0m, FootLeft = 81.0m, FootRight = 79.0m, Interpretation = "Normal sudomotor function." };

		[Theory]
		[InlineData(70.0, 70.0, "Normal")]     // 70 is normal: "70 or more"
		[InlineData(69.9, 69.9, "Moderate")]
		[InlineData(50.0, 50.0, "Moderate")]   // 50 is moderate: severe is UNDER 50
		[InlineData(49.9, 49.9, "Severe")]
		public void The_feet_grade_follows_the_published_cut_offs(double l, double r, string grade)
		{
			var s = new HospitalNerveStudy { FootLeft = (decimal)l, FootRight = (decimal)r };
			Assert.Equal(grade, HospitalNerveRules.FeetGrade(s));
		}

		[Theory]
		[InlineData(60.0, 60.0, "Normal")]
		[InlineData(59.9, 59.9, "Moderate")]
		[InlineData(40.0, 40.0, "Moderate")]
		[InlineData(39.9, 39.9, "Severe")]
		public void The_hands_grade_follows_the_published_cut_offs(double l, double r, string grade)
		{
			var s = new HospitalNerveStudy { HandLeft = (decimal)l, HandRight = (decimal)r };
			Assert.Equal(grade, HospitalNerveRules.HandsGrade(s));
		}

		[Fact]
		public void The_mean_the_asymmetry_and_the_worse_grade_are_worked_out()
		{
			Assert.Equal(62.5m, HospitalNerveRules.Mean(60m, 65m));
			Assert.Equal(50.2m, HospitalNerveRules.Mean(50.1m, 50.2m));        // 50.15 rounds away from zero
			Assert.Null(HospitalNerveRules.Mean(60m, null));
			Assert.Equal(20, HospitalNerveRules.Asymmetry(80m, 64m));           // |80 − 64| / 80
			Assert.Equal(20, HospitalNerveRules.Asymmetry(64m, 80m));           // the same either side
			Assert.Equal(0, HospitalNerveRules.Asymmetry(0m, 0m));
			Assert.Equal(HospitalNerveGrade.Severe, HospitalNerveRules.Worst(HospitalNerveGrade.Normal, HospitalNerveGrade.Severe));
			Assert.Equal(HospitalNerveGrade.Moderate, HospitalNerveRules.Worst(HospitalNerveGrade.Moderate, HospitalNerveGrade.Normal));
			Assert.Equal(HospitalNerveGrade.Normal, HospitalNerveRules.Worst(null, HospitalNerveGrade.Normal));
			Assert.Null(HospitalNerveRules.Worst(null, null));
		}

		[Fact]
		public void A_report_needs_all_four_readings_in_range_and_an_interpretation()
		{
			var open = new HospitalNerveStudy { Status = HospitalNerveStatus.Requested };
			Assert.Null(HospitalNerveRules.ReportRefusal(open, Good()));
			var i = Good(); i.FootRight = null;
			Assert.Equal("FootRight", HospitalNerveRules.ReportRefusal(open, i)!.Field);
			i = Good(); i.HandLeft = 151m;
			Assert.Equal("HandLeft", HospitalNerveRules.ReportRefusal(open, i)!.Field);
			i = Good(); i.HandRight = -1m;
			Assert.Equal("HandRight", HospitalNerveRules.ReportRefusal(open, i)!.Field);
			i = Good(); i.CanRisk = 101;
			Assert.Equal("CanRisk", HospitalNerveRules.ReportRefusal(open, i)!.Field);
			i = Good(); i.Interpretation = " ";
			Assert.Equal("Interpretation", HospitalNerveRules.ReportRefusal(open, i)!.Field);
			Assert.NotNull(HospitalNerveRules.ReportRefusal(new HospitalNerveStudy { Status = HospitalNerveStatus.Reported }, Good()));   // signed once
			Assert.Equal("PatientId", HospitalNerveRules.RequestRefusal(new HospitalNerveRequestInput { Indication = "x" })!.Field);
			Assert.Equal("Indication", HospitalNerveRules.RequestRefusal(new HospitalNerveRequestInput { PatientId = 3 })!.Field);
		}

		[Theory]
		[InlineData("ESC_FEET_LEFT", "", "FootLeft")]
		[InlineData("", "Right foot ESC", "FootRight")]
		[InlineData("LH", "", "HandLeft")]
		[InlineData("ESC-HAND-R", "", "HandRight")]
		[InlineData("", "Feet R", "FootRight")]
		[InlineData("CAN", "CAN risk score", "CAN")]
		[InlineData("", "Interpretation", "TEXT")]
		[InlineData("HR", "Heart rate", null)]         // never a hand: HR is a heart rate
		[InlineData("FEET", "Feet mean", null)]        // a mean is never taken from a device: the system works it out
		public void The_device_message_is_read_by_name(string code, string text, string? field)
		{
			Assert.Equal(field, HospitalNerveRules.FieldOf(code, text));
		}

		[Fact]
		public void The_table_matches_its_slice_and_the_interfaces_take_the_new_kind()
		{
			var model = HospitalSliceParity.Model(HospitalNerveModel.Configure);
			var s = HospitalSliceParity.Slice("hospital_nerve_function.sql");
			HospitalSliceParity.NamesItsTable(model, s, typeof(HospitalNerveStudy), "HospitalNerveStudies");
			HospitalSliceParity.ColumnsMatch(model, s, typeof(HospitalNerveStudy), "HospitalNerveStudies");
			foreach (var g in HospitalNerveGrade.All) Assert.Contains("'" + g + "'", s);
			foreach (var k in HospitalInterfaceKind.All.Where(k => k is not (HospitalInterfaceKind.VitalSigns or HospitalInterfaceKind.TherapyDevices))) Assert.Contains("'" + k + "'", s);   // the widened CHECK keeps every earlier kind (SQL-121 adds VitalSigns, SQL-137 TherapyDevices)
		}

		[Fact]
		public void Reading_is_clinical_read_and_requesting_and_signing_are_consult()
		{
			string Perm(string action) => (string)typeof(HospitalController).GetMethod(action)!.GetCustomAttributesData().Single(a => a.AttributeType == typeof(HospitalPermAttribute)).ConstructorArguments[0].Value!;
			Assert.Equal(HospitalActions.ClinicalRead, Perm(nameof(HospitalController.NerveFunction)));
			Assert.Equal(HospitalActions.Consult, Perm(nameof(HospitalController.NerveFunctionRequest)));
			Assert.Equal(HospitalActions.Consult, Perm(nameof(HospitalController.NerveFunctionReport)));
			foreach (var m in typeof(HospitalController).GetMethods().Where(m => m.Name.StartsWith("NerveFunction", StringComparison.Ordinal) && m.GetCustomAttribute<HttpPostAttribute>() != null))
				Assert.NotNull(m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
			// the device's door: its key, one interface of the new kind, nothing else
			var nerve = typeof(HospitalInterfaceApiController).GetMethod(nameof(HospitalInterfaceApiController.Nerve))!;
			Assert.NotNull(nerve.GetCustomAttribute<AnonymousByDesignAttribute>());
			Assert.Contains(HospitalInterfaceKind.NerveResults, HospitalInterfaceKind.All);
		}

		[Fact]
		public void The_screen_is_on_the_menu_and_a_merge_moves_the_tests()
		{
			Assert.Contains(MainMenu.Hospital().SelectMany(c => c.Items), i => i.Action == "NerveFunction" && i.Controller == "Hospital");
			string? src = null;
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && src == null; d = d.Parent)
			{
				var f = Path.Combine(d.FullName, "CrossBuy", "BL", "Hospital", "HospitalPatientMergeService.cs");
				if (File.Exists(f)) src = File.ReadAllText(f);
			}
			Assert.NotNull(src);
			Assert.Contains("(typeof(HospitalNerveStudy), \"HospitalNerveStudies\")", src);
		}
	}
}
