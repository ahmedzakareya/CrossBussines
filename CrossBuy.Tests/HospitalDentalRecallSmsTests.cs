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
	/// Dental phase 3: the recall message — to a patient due and not booked, once per due date, an attempt when queued.
	public class HospitalDentalRecallSmsTests
	{
		private static readonly DateTime Now = new(2026, 12, 13, 9, 0, 0, DateTimeKind.Utc);
		private static readonly DateTime Today = new(2026, 12, 13);
		private static BusinessContext Ctx() => new() { CompanyId = 1, EmployeeId = 7, UserId = "u7", Roles = Array.Empty<string>(), CorrelationId = Guid.NewGuid() };

		[Theory]
		[InlineData("Overdue", -30, true)]
		[InlineData("NotDue", 14, true)]     // due within two weeks
		[InlineData("NotDue", 15, false)]
		[InlineData("Booked", -5, false)]    // a booked patient is not messaged
		public void Due_for_the_message(string state, int dueInDays, bool due)
			=> Assert.Equal(due, HospitalDentalRecallSmsRules.Due(state, Today.AddDays(dueInDays), Today));

		[Fact]
		public void The_recall_kind_has_a_template_with_known_placeholders_and_a_dedup_key_per_due_date()
		{
			Assert.Contains(HospitalSmsKind.Recall, HospitalSmsKind.Templated);
			var (ar, en) = HospitalSmsRules.DefaultTemplate(HospitalSmsKind.Recall);
			Assert.Null(HospitalSmsRules.UnknownPlaceholder(new HospitalSmsTemplateInput { Kind = HospitalSmsKind.Recall, BodyAr = ar, BodyEn = en }));
			Assert.Contains("{date}", ar); Assert.Contains("{date}", en);
			Assert.True(HospitalSmsKind.Recall.Length <= 10);   // the Kind column is nvarchar(10)
			Assert.NotEqual(HospitalDentalRecallSmsRules.Key(4, Today), HospitalDentalRecallSmsRules.Key(4, Today.AddMonths(6)));
		}

		private sealed record World(PlatformTestHost Host, HospitalDentalRecallSmsService Svc, HospitalSmsService Sms, int Overdue, int NoPhone, int Booked, int Later);

		private static async Task<World> Make(PlatformTestHost host)
		{
			var db = host.Db;
			var access = new HospitalAccessService(new PlatformRoleDirectory(db, NullLogger<PlatformRoleDirectory>.Instance), NullLogger<HospitalAccessService>.Instance);
			var patients = new HospitalPatientService(db, access);
			async Task<int> Patient(string en, string? phone) => (await patients.SaveAsync(Ctx(), new HospitalPatientInput { Name = "م " + en, NameEn = en, Sex = "M", Phone = phone }, 7, Now)).Id!.Value;
			int p1 = await Patient("Overdue", "+96550001111"), p2 = await Patient("NoPhone", null), p3 = await Patient("Booked", "+96550002222"), p4 = await Patient("Later", "+96550003333");
			HospitalDentalRecall R(int p, int days) => new() { CompanyId = 1, PatientId = p, DueDate = Today.AddDays(days), UpdatedAt = Now };
			var r1 = R(p1, -10); var r2 = R(p2, 3); var r3 = R(p3, -2); var r4 = R(p4, 60);
			db.AddRange(r1, r2, r3, r4);
			var chair = new HospitalDentalChair { CompanyId = 1, Code = "C1", Name = "ك", NameEn = "Chair" };
			db.Add(chair); await db.SaveChangesAsync();
			var ap = new HospitalAppointment { CompanyId = 1, PatientId = p3, PractitionerId = 1, AppointmentDate = Today.AddDays(2), StartMinute = 600, DurationMinutes = 30, Status = HospitalAppointmentStatus.Booked, CreatedAt = Now };
			db.Add(ap); await db.SaveChangesAsync();
			db.Add(new HospitalDentalVisit { CompanyId = 1, AppointmentId = ap.ID, ChairId = chair.ID }); await db.SaveChangesAsync();
			return new World(host, new HospitalDentalRecallSmsService(db, access), new HospitalSmsService(db, access), r1.ID, r2.ID, r3.ID, r4.ID);
		}

		private static Task<HospitalDentalRecall> Recall(World w, int id) => w.Host.Db.Set<HospitalDentalRecall>().AsNoTracking().FirstAsync(r => r.ID == id);

		[Fact]
		public async Task A_due_patient_is_messaged_once_per_due_date_and_it_counts_as_an_attempt()
		{
			using var host = new PlatformTestHost(); var w = await Make(host);
			var r = await w.Svc.SendAsync(Ctx(), w.Overdue, 7, Now, Today);
			Assert.True(r.Ok, r.Error);
			var m = await host.Db.Set<HospitalSmsMessage>().AsNoTracking().FirstAsync(x => x.ID == r.Id);
			Assert.Equal((HospitalSmsKind.Recall, HospitalSmsStatus.Queued, "+96550001111", "DentalRecall"), (m.Kind, m.Status, m.Phone, m.SourceType));
			Assert.Contains("03/12/2026", m.Body);   // the due date put in
			Assert.Equal(1, (await Recall(w, w.Overdue)).Attempts);
			Assert.Equal(HospitalDentalRecallSmsRules.Already, (await w.Svc.SendAsync(Ctx(), w.Overdue, 7, Now, Today)).Error);
			Assert.Equal(1, (await Recall(w, w.Overdue)).Attempts);
		}

		[Fact]
		public async Task No_mobile_is_skipped_with_why_and_is_no_attempt_and_booked_or_later_is_refused()
		{
			using var host = new PlatformTestHost(); var w = await Make(host);
			Assert.Equal("No valid mobile number on the patient's file", (await w.Svc.SendAsync(Ctx(), w.NoPhone, 7, Now, Today)).Error);
			Assert.Equal(0, (await Recall(w, w.NoPhone)).Attempts);
			Assert.Equal(HospitalDentalRecallSmsRules.NotDue, (await w.Svc.SendAsync(Ctx(), w.Booked, 7, Now, Today)).Error);
			Assert.Equal(HospitalDentalRecallSmsRules.NotDue, (await w.Svc.SendAsync(Ctx(), w.Later, 7, Now, Today)).Error);
		}

		[Fact]
		public async Task Sending_to_all_reaches_only_the_due_and_unbooked_and_a_second_run_sends_nothing_new()
		{
			using var host = new PlatformTestHost(); var w = await Make(host);
			Assert.Equal(new HospitalRecallSmsRun(1, 1, 0, 0), await w.Svc.SendAllAsync(Ctx(), 7, Now, Today));
			Assert.Equal(new HospitalRecallSmsRun(0, 0, 2, 0), await w.Svc.SendAllAsync(Ctx(), 7, Now, Today));
			Assert.Equal(2, await host.Db.Set<HospitalSmsMessage>().CountAsync(m => m.Kind == HospitalSmsKind.Recall));
		}

		[Fact]
		public async Task Turned_off_on_the_sms_screen_nothing_is_written()
		{
			using var host = new PlatformTestHost(); var w = await Make(host);
			var (ar, en) = HospitalSmsRules.DefaultTemplate(HospitalSmsKind.Recall);
			Assert.True((await w.Sms.SaveTemplateAsync(Ctx(), new HospitalSmsTemplateInput { Kind = HospitalSmsKind.Recall, BodyAr = ar, BodyEn = en, IsActive = false }, 7, Now)).Ok);
			Assert.Equal(HospitalDentalRecallSmsRules.Off, (await w.Svc.SendAsync(Ctx(), w.Overdue, 7, Now, Today)).Error);
			Assert.Equal(0, await host.Db.Set<HospitalSmsMessage>().CountAsync());
		}
	}
}
