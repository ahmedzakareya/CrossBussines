using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Menu;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	/// Dental phase 3j: the standalone dental clinic. What must never happen: a dental clinic losing a dental screen, a
	/// dental clinic shown the wards and the emergency board, a screen renamed in the hospital menu silently dropping
	/// out of the clinic's, or a mode stored that the database refuses.
	public class HospitalPracticeModeTests
	{
		private static BusinessContext Ctx() => new() { CompanyId = 1, EmployeeId = 7, UserId = "u7", Roles = Array.Empty<string>(), CorrelationId = Guid.NewGuid() };
		private static IEnumerable<string> Actions(IEnumerable<MenuCategory> m) => m.SelectMany(c => c.Items).Select(i => i.Action);

		[Fact]
		public void A_hospital_keeps_its_menu_and_a_dental_clinic_sees_dentistry_first_and_none_of_the_wards()
		{
			var hospital = MainMenu.Hospital();
			Assert.Same(hospital, HospitalPracticeModeRules.Menu(null, hospital));
			Assert.Same(hospital, HospitalPracticeModeRules.Menu(HospitalPracticeMode.Hospital, hospital));

			var source = MainMenu.Hospital(); int before = Actions(source).Count();
			var clinic = HospitalPracticeModeRules.Menu(HospitalPracticeMode.DentalClinic, source);
			Assert.Equal(before, Actions(source).Count());   // filtering builds a new menu; the one it read is not changed
			Assert.Contains("Emergency", Actions(source));
			var dental = Actions(hospital).Where(a => a.StartsWith("Dental")).ToList();
			Assert.Equal(dental, clinic[0].Items.Select(i => i.Action));   // every dental screen, first
			foreach (var a in new[] { "FrontDesk", "Appointments", "Radiology", "Bills", "Insurance", "Payers", "PortalSettings", "Fees", "Surveys", "BillingSettings" }) Assert.Contains(a, Actions(clinic));
			foreach (var a in new[] { "Emergency", "Nursing", "Index", "Dashboard", "Lab", "LabourWard", "Kitchen", "Theatre", "Icu", "BloodBank" }) Assert.DoesNotContain(a, Actions(clinic));
			Assert.DoesNotContain(clinic, c => c.Items.Count == 0);
		}

		[Fact]
		public void Every_screen_the_dental_clinic_keeps_is_still_in_the_hospital_menu()
		{
			var all = Actions(MainMenu.Hospital()).ToHashSet();
			Assert.Empty(HospitalPracticeModeRules.DentalClinicActions.Where(a => !all.Contains(a)));   // a renamed screen fails here, not silently
		}

		[Fact]
		public async Task The_mode_is_a_managers_choice_of_two_and_a_hospital_is_stored_as_none()
		{
			using var host = new PlatformTestHost();
			var db = host.Db;
			var access = new HospitalAccessService(new PlatformRoleDirectory(db, NullLogger<PlatformRoleDirectory>.Instance), NullLogger<HospitalAccessService>.Instance);
			Assert.Null(await HospitalPracticeModeRules.ModeAsync(db, 1));   // no settings row yet: a hospital
			Assert.Equal(HospitalPracticeModeRules.UnknownMode, (await HospitalPracticeModeRules.SetAsync(db, access, Ctx(), "Spa", 7)).Error);
			Assert.Equal(HospitalPracticeModeRules.UnknownMode, (await HospitalPracticeModeRules.SetAsync(db, access, Ctx(), null, 7)).Error);
			Assert.True((await HospitalPracticeModeRules.SetAsync(db, access, Ctx(), HospitalPracticeMode.DentalClinic, 7)).Ok);   // the row is made
			Assert.Equal(HospitalPracticeMode.DentalClinic, await HospitalPracticeModeRules.ModeAsync(db, 1));
			Assert.Null(await HospitalPracticeModeRules.ModeAsync(db, 2));   // another company is not touched
			Assert.True((await HospitalPracticeModeRules.SetAsync(db, access, Ctx(), HospitalPracticeMode.Hospital, 7)).Ok);
			Assert.Null(await HospitalPracticeModeRules.ModeAsync(db, 1));
			Assert.Equal(1, await db.Set<HospitalBillingSettings>().CountAsync());
		}

		[Fact]
		public void The_slice_adds_the_column_the_model_reads_and_allows_exactly_the_two_modes()
		{
			var sql = HospitalSliceParity.Slice("hospital_dental_p3j_practice_mode.sql");
			Assert.Contains("ALTER TABLE dbo.HospitalBillingSettings ADD PracticeMode varchar(20) NULL;", sql);
			var p = HospitalSliceParity.Model(HospitalBillingModel.Configure).FindEntityType(typeof(HospitalBillingSettings))!.FindProperty(nameof(HospitalBillingSettings.PracticeMode))!;
			Assert.Equal((20, false), (p.GetMaxLength(), p.IsUnicode()));
			foreach (var m in HospitalPracticeMode.All) Assert.Contains($"''{m}''", sql);
			Assert.Contains("SET LOCK_TIMEOUT 60000;", sql);
		}

		[Fact]
		public async Task The_tooth_numbering_is_a_managers_choice_of_three_and_FDI_is_stored_as_none()
		{
			using var host = new PlatformTestHost();
			var db = host.Db;
			var access = new HospitalAccessService(new PlatformRoleDirectory(db, NullLogger<PlatformRoleDirectory>.Instance), NullLogger<HospitalAccessService>.Instance);
			Assert.Equal(HospitalToothNotation.Fdi, await HospitalToothNotation.NotationAsync(db, 1));   // no settings row yet: FDI
			Assert.Equal(HospitalToothNotation.UnknownNotation, (await HospitalToothNotation.SetAsync(db, access, Ctx(), "Roman", 7)).Error);
			Assert.True((await HospitalToothNotation.SetAsync(db, access, Ctx(), HospitalToothNotation.Palmer, 7)).Ok);   // the row is made
			Assert.Equal(HospitalToothNotation.Palmer, await HospitalToothNotation.NotationAsync(db, 1));
			Assert.Equal(HospitalToothNotation.Fdi, await HospitalToothNotation.NotationAsync(db, 2));   // another company is not touched
			Assert.True((await HospitalToothNotation.SetAsync(db, access, Ctx(), HospitalToothNotation.Fdi, 7)).Ok);
			Assert.Null(await db.Set<HospitalBillingSettings>().Where(s => s.CompanyId == 1).Select(s => s.ToothNotation).SingleAsync());
			Assert.Equal(1, await db.Set<HospitalBillingSettings>().CountAsync());
		}

		[Fact]
		public void The_notation_slice_adds_the_column_the_model_reads_and_allows_exactly_the_three()
		{
			var sql = HospitalSliceParity.Slice("hospital_dental_p1a_tooth_notation.sql");
			Assert.Contains("ALTER TABLE dbo.HospitalBillingSettings ADD ToothNotation varchar(10) NULL;", sql);
			var p = HospitalSliceParity.Model(HospitalBillingModel.Configure).FindEntityType(typeof(HospitalBillingSettings))!.FindProperty(nameof(HospitalBillingSettings.ToothNotation))!;
			Assert.Equal((10, false), (p.GetMaxLength(), p.IsUnicode()));
			foreach (var n in HospitalToothNotation.All) Assert.Contains($"''{n}''", sql);
			Assert.Contains("SET LOCK_TIMEOUT 60000;", sql);
		}
	}
}
