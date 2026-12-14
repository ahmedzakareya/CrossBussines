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
	/// Dental phase 3g: after the treatment — the care-instructions SMS (no clinical text, once per session), the
	/// instructions in the portal for the account's own people, and the patient rating the session (H65, kind Dental).
	public class HospitalDentalAfterCareTests
	{
		private static readonly DateTime Now = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);
		private static BusinessContext Staff() => new() { CompanyId = 1, EmployeeId = 7, UserId = "u7", Roles = Array.Empty<string>(), CorrelationId = Guid.NewGuid() };
		private static BusinessContext Portal(string user) => new() { CompanyId = 1, EmployeeId = null, UserId = user, Roles = Array.Empty<string>(), CorrelationId = Guid.NewGuid() };

		[Fact]
		public void The_aftercare_kind_has_a_template_without_clinical_text_and_fits_its_column()
		{
			Assert.Contains(HospitalSmsKind.AfterCare, HospitalSmsKind.Templated);
			Assert.True(HospitalSmsKind.AfterCare.Length <= 10);   // nvarchar(10)
			Assert.True(HospitalSurveyKind.Dental.Length <= 10);
			var (ar, en) = HospitalSmsRules.DefaultTemplate(HospitalSmsKind.AfterCare);
			Assert.Null(HospitalSmsRules.UnknownPlaceholder(new HospitalSmsTemplateInput { Kind = HospitalSmsKind.AfterCare, BodyAr = ar, BodyEn = en }));
			Assert.Contains("{date}", ar); Assert.Contains("{date}", en);
			Assert.Contains("portal", en);
			Assert.Equal(5, HospitalSurveyRules.Standard().Count(q => q.Kind == HospitalSurveyKind.Dental));
		}

		private sealed record World(PlatformTestHost Host, HospitalDentalAfterCareService After, HospitalSurveyService Surveys, HospitalPortalBookingService Booking,
			int Mine, int Other, int MyAccount, int OtherAccount, int Session, int Bare, int OtherSession);

		private static async Task<World> Make(PlatformTestHost host)
		{
			var db = host.Db;
			var access = new HospitalAccessService(new PlatformRoleDirectory(db, NullLogger<PlatformRoleDirectory>.Instance), NullLogger<HospitalAccessService>.Instance);
			var patients = new HospitalPatientService(db, access);
			int mine = (await patients.SaveAsync(Staff(), new HospitalPatientInput { Name = "م", NameEn = "Mona", Sex = "F", Phone = "+96550004444" }, 7, Now)).Id!.Value;
			int other = (await patients.SaveAsync(Staff(), new HospitalPatientInput { Name = "س", NameEn = "Sami", Sex = "M", Phone = "+96550005555" }, 7, Now)).Id!.Value;
			var a1 = new HospitalPortalAccount { CompanyId = 1, UserId = "p1", PatientId = mine, Status = HospitalPortalAccountStatus.Verified, Name = "م", NameEn = "Mona", CreatedAt = Now };
			var a2 = new HospitalPortalAccount { CompanyId = 1, UserId = "p2", PatientId = other, Status = HospitalPortalAccountStatus.Verified, Name = "س", NameEn = "Sami", CreatedAt = Now };
			db.AddRange(a1, a2);
			HospitalDentalSession S(string no, int pat, string? care) => new() { CompanyId = 1, SessionNo = no, PatientId = pat, SessionAt = Now.AddHours(-2), PostOpInstructions = care, SignedAt = Now.AddHours(-1), SignedByEmployeeId = 7 };
			var s1 = S("DS-1", mine, "لا تأكل لمدة ساعتين. Avoid hot drinks today."); var s2 = S("DS-2", mine, null); var s3 = S("DS-3", other, "Rinse with salt water.");
			db.AddRange(s1, s2, s3);
			await db.SaveChangesAsync();
			var surveys = new HospitalSurveyService(db, access);
			Assert.True((await surveys.AddStandardAsync(Staff())).Ok);
			return new World(host, new HospitalDentalAfterCareService(db, access), surveys, new HospitalPortalBookingService(db, access), mine, other, a1.ID, a2.ID, s1.ID, s2.ID, s3.ID);
		}

		[Fact]
		public async Task The_message_is_written_once_per_session_and_only_when_there_are_instructions()
		{
			using var host = new PlatformTestHost(); var w = await Make(host);
			var r = await w.After.SendAsync(Staff(), w.Session, 7, Now);
			Assert.True(r.Ok, r.Error);
			var m = await host.Db.Set<HospitalSmsMessage>().AsNoTracking().FirstAsync(x => x.ID == r.Id);
			Assert.Equal((HospitalSmsKind.AfterCare, HospitalSmsStatus.Queued, (string?)"DentalSession", (int?)w.Session), (m.Kind, m.Status, m.SourceType, m.SourceId));
			Assert.DoesNotContain("salt", m.Body); Assert.DoesNotContain("hot drinks", m.Body);   // nothing clinical travels by SMS
			Assert.Equal(HospitalDentalAfterCareRules.Already, (await w.After.SendAsync(Staff(), w.Session, 7, Now)).Error);
			Assert.Equal(HospitalDentalAfterCareRules.NoInstructions, (await w.After.SendAsync(Staff(), w.Bare, 7, Now)).Error);
			Assert.Equal(new[] { w.Session }, (await w.After.SentAsync(Staff(), new[] { w.Session, w.Bare, w.OtherSession })).ToArray());
		}

		[Fact]
		public async Task The_portal_shows_the_own_peoples_instructions_and_rates_a_session_once()
		{
			using var host = new PlatformTestHost(); var w = await Make(host);
			var people = await w.Booking.ClinicalPeopleAsync(Portal("p1"), w.MyAccount);
			var rateable = await w.Surveys.DentalRateableAsync(Portal("p1"), people.Select(p => p.PatientId).ToList(), Now);
			var list = await w.After.ForPeopleAsync(Portal("p1"), people, rateable, Now);
			var one = Assert.Single(list);   // the session without instructions is not shown, nor another patient's
			Assert.Equal((w.Session, true), (one.SessionId, one.CanRate));
			Assert.Contains("hot drinks", one.Instructions);

			var qs = await w.Surveys.PortalQuestionsAsync(Portal("p1"), HospitalSurveyKind.Dental);
			Assert.Equal(5, qs.Count);
			HospitalSurveyInput Input(int session, int score, int recommend) => new() { Kind = HospitalSurveyKind.Dental, EpisodeId = session, Recommend = recommend, Scores = qs.ToDictionary(q => q.ID, _ => score) };
			var mineIds = people.Select(p => p.PatientId).ToList();
			// another patient's session is not reached; a missing answer is refused; then a low rating opens a follow-up
			Assert.Equal("not_found", (await w.Surveys.TakeFromPortalAsync(Portal("p1"), w.MyAccount, mineIds, Input(w.OtherSession, 5, 10), Now)).Error);
			var partial = Input(w.Session, 5, 10); partial.Scores.Remove(qs[0].ID);
			Assert.Equal("Answer every question", (await w.Surveys.TakeFromPortalAsync(Portal("p1"), w.MyAccount, mineIds, partial, Now)).Error);
			var r = await w.Surveys.TakeFromPortalAsync(Portal("p1"), w.MyAccount, mineIds, Input(w.Session, 2, 4), Now);
			Assert.True(r.Ok, r.Error);
			var row = await host.Db.Set<HospitalSurveyResponse>().AsNoTracking().FirstAsync(x => x.ID == r.Id);
			Assert.Equal((HospitalSurveyKind.Dental, (int?)w.Session, (int?)w.MyAccount, (int?)null, w.Mine, HospitalSurveyFollowUp.Open),
				(row.Kind, row.DentalSessionId, row.PortalAccountId, row.CollectedByEmployeeId, row.PatientId, row.FollowUp));
			Assert.Equal("This visit was already surveyed, or is too old to survey", (await w.Surveys.TakeFromPortalAsync(Portal("p1"), w.MyAccount, mineIds, Input(w.Session, 5, 10), Now)).Error);
			Assert.Equal(new[] { w.Bare }, (await w.Surveys.DentalRateableAsync(Portal("p1"), mineIds, Now)).ToArray());   // the rated one leaves; a session without instructions may still be rated
			// the tablet in the hospital takes the other patient's session, with the employee who handed it over
			var t = await w.Surveys.TakeAsync(Staff(), Input(w.OtherSession, 5, 10), 7, Now);
			Assert.True(t.Ok, t.Error);
			var tr = await host.Db.Set<HospitalSurveyResponse>().AsNoTracking().FirstAsync(x => x.ID == t.Id);
			Assert.Equal(((int?)7, (int?)null, HospitalSurveyFollowUp.None), (tr.CollectedByEmployeeId, tr.PortalAccountId, tr.FollowUp));
		}

		[Fact]
		public async Task A_session_older_than_the_survey_window_is_shown_but_not_rated()
		{
			using var host = new PlatformTestHost(); var w = await Make(host);
			var later = Now.AddDays(HospitalSurveyRules.WindowDays + 1);
			var people = await w.Booking.ClinicalPeopleAsync(Portal("p1"), w.MyAccount);
			var rateable = await w.Surveys.DentalRateableAsync(Portal("p1"), people.Select(p => p.PatientId).ToList(), later);
			Assert.Empty(rateable);
			Assert.False(Assert.Single(await w.After.ForPeopleAsync(Portal("p1"), people, rateable, later)).CanRate);
			Assert.Empty(await w.After.ForPeopleAsync(Portal("p1"), people, rateable, Now.AddDays(HospitalDentalAfterCareRules.PortalDays + 1)));
		}
	}
}
