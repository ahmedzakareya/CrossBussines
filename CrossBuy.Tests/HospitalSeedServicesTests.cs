using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL H272 — the standard services, added again later. The eye and allergy clinics were added after the catalogue
	// was loaded, so they had no consultation service and their visits were billed as a general consultation; the button
	// that adds the standard services showed only on an empty catalogue. It adds what is missing, and says how many.
	// ==========================================================================================
	public class HospitalSeedServicesTests
	{
		private static BusinessContext Ctx() => new() { CompanyId = 1, EmployeeId = 7, UserId = "u7", Roles = Array.Empty<string>(), CorrelationId = Guid.NewGuid() };

		private sealed class NoLedger : IHospitalLedger
		{
			public Task<(bool Ok, string? Error, int? EntryId)> PostAsync(BusinessContext ctx, DateTime date, string description, string descriptionEn, string sourceType, int sourceId, IReadOnlyList<HospitalLedgerLine> lines, CancellationToken ct = default)
				=> Task.FromResult<(bool, string?, int?)>((true, null, 1));
		}

		[Fact]
		public async Task A_clinic_added_later_gets_its_consultation_and_nothing_else_changes()
		{
			using var host = new PlatformTestHost();
			var access = new HospitalAccessService(new PlatformRoleDirectory(host.Db, NullLogger<PlatformRoleDirectory>.Instance), NullLogger<HospitalAccessService>.Instance);
			var billing = new HospitalBillingService(host.Db, access, new NoLedger());
			host.Seed.HospitalDepartments.Add(new HospitalDepartment { CompanyId = 1, Code = "IM", Name = "الباطنة", NameEn = "Internal medicine", IsActive = true, CreatedAt = DateTime.UtcNow });
			await host.Seed.SaveChangesAsync();

			var first = await billing.SeedDefaultServicesAsync(Ctx(), 7);
			Assert.True(first.Ok, first.Error);
			Assert.True(first.Id > 2);
			Assert.True(await host.Db.HospitalServices.AnyAsync(s => s.Code == "CONS-IM"));

			// the owner's price on a loaded service stays as it is
			await host.Db.HospitalServices.Where(s => s.Code == "LAB-HBA1C").ExecuteUpdateAsync(u => u.SetProperty(s => s.Price, 11m));

			host.Seed.HospitalDepartments.Add(new HospitalDepartment { CompanyId = 1, Code = "OPH", Name = "العيون", NameEn = "Ophthalmology", IsActive = true, CreatedAt = DateTime.UtcNow });
			await host.Seed.SaveChangesAsync();
			var second = await billing.SeedDefaultServicesAsync(Ctx(), 7);
			Assert.True(second.Ok, second.Error);
			Assert.Equal(1, second.Id);
			var oph = await host.Db.HospitalServices.AsNoTracking().SingleAsync(s => s.Code == "CONS-OPH");
			Assert.Equal(HospitalServiceCategories.Consultation, oph.Category);
			Assert.NotNull(oph.DepartmentId);
			Assert.Equal(11m, await host.Db.HospitalServices.Where(s => s.Code == "LAB-HBA1C").Select(s => s.Price).SingleAsync());

			Assert.Equal(0, (await billing.SeedDefaultServicesAsync(Ctx(), 7)).Id);
		}
	}
}
