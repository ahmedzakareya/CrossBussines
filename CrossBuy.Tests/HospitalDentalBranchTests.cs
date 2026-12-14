using CrossBuy.BL;
using CrossBuy.BL.Hospital;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Hospital;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CrossBuy.Tests
{
	/// Dental phase 3i: clinic chains. What must never happen: a chair saved in another company's branch, a visit that
	/// changes branch when its chair is moved later, a branch's board showing another branch's chairs, or a branch's
	/// figures counting another branch's visits.
	public class HospitalDentalBranchTests
	{
		private static readonly DateTime Now = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);
		private static readonly DateTime Today = new(2026, 12, 14);
		private static BusinessContext Ctx(int? branch = null) => new() { CompanyId = 1, EmployeeId = 7, UserId = "u7", BranchId = branch, Roles = Array.Empty<string>(), CorrelationId = Guid.NewGuid() };

		[Fact]
		public void The_board_opens_on_the_users_branch_only_when_chairs_stand_in_it()
		{
			var with = new[] { 10, 20 };
			Assert.Equal(10, HospitalDentalBranchRules.Board(null, 10, with));     // the user's own
			Assert.Null(HospitalDentalBranchRules.Board(null, 30, with));          // no chairs there: every branch
			Assert.Null(HospitalDentalBranchRules.Board(null, null, with));
			Assert.Equal(20, HospitalDentalBranchRules.Board(20, 10, with));       // asked for
			Assert.Null(HospitalDentalBranchRules.Board(HospitalDentalBranchRules.AllBranches, 10, with));
			Assert.Null(HospitalDentalBranchRules.Board(99, 10, with));            // a branch with no chairs is not a board
			Assert.True(HospitalDentalBranchRules.Shows(null, 10));                // the facility's chair shows everywhere
			Assert.True(HospitalDentalBranchRules.Shows(10, 10));
			Assert.False(HospitalDentalBranchRules.Shows(20, 10));
			Assert.True(HospitalDentalBranchRules.Shows(20, null));
		}

		[Fact]
		public void A_chair_refusal_names_the_control_it_is_shown_under()
		{
			Assert.Equal("code", HospitalDentalBranchRules.ChairField("Another chair uses this code"));
			Assert.Equal("code", HospitalDentalBranchRules.ChairField("Enter a code of up to 20 characters"));
			Assert.Equal("name", HospitalDentalBranchRules.ChairField("Enter the name in both languages"));
			Assert.Equal("branchId", HospitalDentalBranchRules.ChairField(HospitalDentalBranchRules.NotABranch));
			Assert.Equal("", HospitalDentalBranchRules.ChairField("not_found"));
		}

		private sealed record World(PlatformTestHost Host, HospitalDentalPracticeService Practice, HospitalDentalKpiService Kpis, int Doc, int Patient, int Salmiya, int Hawalli, int Foreign);

		private static async Task<World> Make(PlatformTestHost host)
		{
			var db = host.Db;
			var access = new HospitalAccessService(new PlatformRoleDirectory(db, NullLogger<PlatformRoleDirectory>.Instance), NullLogger<HospitalAccessService>.Instance);
			var dental = new HospitalDentalService(db, access, new HospitalInsuranceService(db, access), new HospitalPricingService(db, access));
			var op = new HospitalOutpatientService(db, access);
			db.Branches.Add(new Branch { ID = 9301, CompanyID = 1, Name = "Salmiya", NameAr = "السالمية", Location = "-", CountryID = 1, PhoneNumber = "-", Email = "-", Description = "-" });
			db.Branches.Add(new Branch { ID = 9302, CompanyID = 1, Name = "Hawalli", NameAr = "حولي", Location = "-", CountryID = 1, PhoneNumber = "-", Email = "-", Description = "-" });
			db.Branches.Add(new Branch { ID = 9303, CompanyID = 2, Name = "Elsewhere", NameAr = "أخرى", Location = "-", CountryID = 1, PhoneNumber = "-", Email = "-", Description = "-" });
			await db.SaveChangesAsync();
			int doc = (await op.SavePractitionerAsync(Ctx(), new HospitalPractitionerInput { Name = "د", NameEn = "Dr", WorkDays = new() { 0, 1, 2, 3, 4, 5, 6 }, SessionStartMinute = 480, SessionEndMinute = 960 }, 7)).Id!.Value;
			int pat = (await new HospitalPatientService(db, access).SaveAsync(Ctx(), new HospitalPatientInput { Name = "م", NameEn = "Mona", Sex = "F" }, 7, Now)).Id!.Value;
			return new World(host, new HospitalDentalPracticeService(db, access, op, dental), new HospitalDentalKpiService(db, access, dental), doc, pat, 9301, 9302, 9303);
		}

		private static HospitalChairInput Chair(string code, int? branch) => new() { Code = code, Name = "ك " + code, NameEn = "Chair " + code, BranchId = branch };

		[Fact]
		public async Task A_chair_name_typed_with_Arabic_Indic_digits_is_saved_with_the_digits_the_board_shows()
		{
			// «كرسي ٥» rendered as «كرسي 0» on the chair board (the ٥ glyph is a ring): the chair keeps Western digits
			using var host = new PlatformTestHost(); var w = await Make(host);
			var input = new HospitalChairInput { Code = "c٥", Name = "كرسي ٥", NameEn = "Chair ٥" };
			int id = (await w.Practice.SaveChairAsync(Ctx(), input)).Id!.Value;
			var c = await host.Db.Set<HospitalDentalChair>().AsNoTracking().SingleAsync(x => x.ID == id);
			Assert.Equal(("C5", "كرسي 5", "Chair 5"), (c.Code, c.Name, c.NameEn));
		}

		[Fact]
		public async Task A_chair_stands_in_a_branch_of_its_own_company_and_a_visit_keeps_the_branch_it_was_booked_in()
		{
			using var host = new PlatformTestHost(); var w = await Make(host);
			Assert.Equal(HospitalDentalBranchRules.NotABranch, (await w.Practice.SaveChairAsync(Ctx(), Chair("X1", w.Foreign))).Error);
			Assert.Equal(HospitalDentalBranchRules.NotABranch, (await w.Practice.SaveChairAsync(Ctx(), Chair("X2", 123456))).Error);
			int s1 = (await w.Practice.SaveChairAsync(Ctx(), Chair("S1", w.Salmiya))).Id!.Value;
			int h1 = (await w.Practice.SaveChairAsync(Ctx(), Chair("H1", w.Hawalli))).Id!.Value;
			int any = (await w.Practice.SaveChairAsync(Ctx(), Chair("A1", null))).Id!.Value;

			var r = await w.Practice.BookAsync(Ctx(), new HospitalChairBookingInput { ChairId = s1, PatientId = w.Patient, PractitionerId = w.Doc, Date = Today, StartMinute = 540 }, 7, Today);
			Assert.True(r.Ok, r.Error);
			var visit = await host.Db.Set<HospitalDentalVisit>().AsNoTracking().SingleAsync(v => v.AppointmentId == r.Id);
			Assert.Equal(w.Salmiya, visit.BranchId);

			// the chair moves to Hawalli: the visit stays in Salmiya
			var moved = Chair("S1", w.Hawalli); moved.Id = s1;
			Assert.True((await w.Practice.SaveChairAsync(Ctx(), moved)).Ok);
			Assert.Equal(w.Salmiya, (await host.Db.Set<HospitalDentalVisit>().AsNoTracking().SingleAsync(v => v.AppointmentId == r.Id)).BranchId);

			// Hawalli's board: its chairs and the facility's; every branch: all of them
			var hawalli = await w.Practice.DayAsync(Ctx(), Today, Now, default, w.Hawalli);
			Assert.Equal(new[] { any, h1, s1 }.OrderBy(x => x), hawalli.Chairs.Select(c => c.Chair.ID).OrderBy(x => x));
			var salmiya = await w.Practice.DayAsync(Ctx(), Today, Now, default, w.Salmiya);
			Assert.Equal(new[] { any }, salmiya.Chairs.Select(c => c.Chair.ID));
			Assert.Equal(0, salmiya.Appointments);   // the booking sits on a chair Salmiya no longer shows
			Assert.Equal(3, (await w.Practice.DayAsync(Ctx(), Today, Now)).Chairs.Count);
		}

		[Fact]
		public async Task A_lab_case_keeps_the_prescribers_branch_only_when_it_is_a_real_branch()
		{
			using var host = new PlatformTestHost(); var w = await Make(host);
			var lab = new HospitalDentalLab { CompanyId = 1, Name = "م", NameEn = "Lab", IsActive = true };
			host.Db.Add(lab); await host.Db.SaveChangesAsync();
			HospitalLabCaseInput In() => new() { PatientId = w.Patient, LabId = lab.ID, CaseType = "Crown", Material = "Zirconia", DueDate = Today.AddDays(7), Cost = 10m, ImpressionKind = HospitalLabImpression.Digital };
			int a = (await w.Practice.CreateCaseAsync(Ctx(w.Hawalli), In(), 7, Now)).Id!.Value;
			int b = (await w.Practice.CreateCaseAsync(Ctx(w.Foreign), In(), 7, Now)).Id!.Value;   // another company's branch is never recorded
			int c = (await w.Practice.CreateCaseAsync(Ctx(), In(), 7, Now)).Id!.Value;
			var got = await host.Db.Set<HospitalDentalLabCase>().AsNoTracking().Where(x => new[] { a, b, c }.Contains(x.ID)).ToDictionaryAsync(x => x.ID, x => x.BranchId);
			Assert.Equal((int?)w.Hawalli, got[a]);
			Assert.Null(got[b]);
			Assert.Null(got[c]);
		}

		[Fact]
		public async Task The_indicators_count_each_visit_in_its_own_branch()
		{
			using var host = new PlatformTestHost(); var w = await Make(host);
			Assert.Empty((await w.Kpis.KpisAsync(Ctx(), 30, Now, Today))!.Branches);   // no chair in a branch yet: no breakdown
			int s1 = (await w.Practice.SaveChairAsync(Ctx(), Chair("S1", w.Salmiya))).Id!.Value;
			int h1 = (await w.Practice.SaveChairAsync(Ctx(), Chair("H1", w.Hawalli))).Id!.Value;
			var db = host.Db;
			async Task Visit(int chair, int? branch, string status, int minutes, int start)
			{
				var ap = new HospitalAppointment { CompanyId = 1, PatientId = w.Patient, PractitionerId = w.Doc, AppointmentDate = Today.AddDays(-1), StartMinute = start, DurationMinutes = minutes, Status = status, CreatedAt = Now };
				db.Add(ap); await db.SaveChangesAsync();
				db.Add(new HospitalDentalVisit { CompanyId = 1, AppointmentId = ap.ID, ChairId = chair, BranchId = branch }); await db.SaveChangesAsync();
			}
			await Visit(s1, w.Salmiya, HospitalAppointmentStatus.Done, 60, 480);
			await Visit(s1, w.Salmiya, HospitalAppointmentStatus.NoShow, 30, 600);
			await Visit(h1, w.Hawalli, HospitalAppointmentStatus.Done, 120, 720);   // one dentist: each visit at its own time
			var k = (await w.Kpis.KpisAsync(Ctx(), 30, Now, Today))!;
			var s = k.Branches.Single(b => b.BranchId == w.Salmiya);
			var h = k.Branches.Single(b => b.BranchId == w.Hawalli);
			Assert.Equal(("السالمية", "Salmiya", 1, 1, 60, 1, (int?)50), (s.Name, s.NameEn, s.Chairs, s.Visits, s.BookedMinutes, s.NoShows, s.NoShowPct));
			Assert.Equal((1, 120, 0, (int?)25), (h.Visits, h.BookedMinutes, h.NoShows, h.UtilisationPct));   // 120 of one chair's 480 minutes
			Assert.DoesNotContain(k.Branches, b => b.BranchId == null);   // nothing outside a branch
		}
	}
}
