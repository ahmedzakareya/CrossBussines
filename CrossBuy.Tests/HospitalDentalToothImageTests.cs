using CrossBuy.BL;
using System.Reflection;
using CrossBuy.BL.Hospital;
using CrossBuy.Controllers;
using CrossBuy.Models;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL — dental phase 2b, a tooth's images, with no database: which orders show a tooth (an exact FDI number,
	// never a substring), in what order, and that the list is clinical-read.
	// ==========================================================================================
	public class HospitalDentalToothImageTests
	{
		private static HospitalToothImageOrder Row(int id, DateTime at, string teeth) =>
			new(id, "RAD-" + id, "صورة", "Image", "XR", "Reported", at, HospitalToothImageRules.Teeth(teeth), Array.Empty<HospitalRadImageRow>());

		[Fact]
		public void The_tagged_teeth_are_valid_FDI_numbers_each_once()
		{
			Assert.Equal(new[] { 11, 21, 36 }, HospitalToothImageRules.Teeth("11, 21,36,11"));
			Assert.Equal(new[] { 55, 85 }, HospitalToothImageRules.Teeth("55,19,85,x,,99"));   // primary teeth kept; 19, 99 and text are not teeth
			Assert.Empty(HospitalToothImageRules.Teeth(null));
			Assert.Empty(HospitalToothImageRules.Teeth("  "));
		}

		[Theory]
		[InlineData("11", 11, true)]
		[InlineData("21,11,46", 11, true)]
		[InlineData("111", 11, false)]
		[InlineData("21,114", 11, false)]
		[InlineData("31,41", 1, false)]
		[InlineData("36", 63, false)]
		[InlineData(null, 11, false)]
		public void An_order_shows_a_tooth_only_by_its_exact_number(string? teeth, int tooth, bool shows) =>
			Assert.Equal(shows, HospitalToothImageRules.Shows(teeth, tooth));

		[Fact]
		public void The_newest_order_comes_first_and_an_older_one_is_kept()
		{
			var d = new DateTime(2026, 12, 16);
			var rows = HospitalToothImageRules.Order(new[] { Row(1, d.AddYears(-3), "36"), Row(3, d, "36"), Row(2, d, "36,37"), Row(4, d.AddDays(-40), "36") });
			Assert.Equal(new[] { 3, 2, 4, 1 }, rows.Select(r => r.Id));
		}

		[Fact]
		public void A_tooths_images_need_clinical_read()
		{
			var m = typeof(HospitalController).GetMethod(nameof(HospitalController.DentalToothImages))!;
			var perm = m.GetCustomAttribute<HospitalPermAttribute>()!;
			Assert.Equal(HospitalActions.ClinicalRead, perm.PermissionAction);
			Assert.Null(m.GetCustomAttribute<HospitalReceptionAllowedAttribute>());
		}
	}
}
