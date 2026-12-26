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
	// External consultants (owner 2026-12-20: a doctor abroad reads a consenting patient's record). The rules, the slice,
	// and the doors: who may share, who may manage, and that the consultant's portal is the portal's lane.
	public sealed class HospitalExternalConsultTests
	{
		private static HospitalConsultShareInput Good() => new()
		{
			ConsultantId = 3, PatientId = 9, Question = "Please read the last week of NEWS2 and the troponin trend.", Days = 7,
			ConsentBy = "Fatima Ali", ConsentRelation = HospitalConsentRelation.Self, ConsentGiven = true,
		};

		[Fact]
		public void A_share_needs_a_question_a_window_within_the_limit_and_a_written_consent()
		{
			Assert.Null(HospitalConsultRules.ShareRefusal(Good(), 14));
			var g = Good(); g.ConsentGiven = false;
			Assert.Equal("ConsentGiven", HospitalConsultRules.ShareRefusal(g, 14)!.Field);   // never assumed
			g = Good(); g.ConsentBy = " ";
			Assert.Equal("ConsentBy", HospitalConsultRules.ShareRefusal(g, 14)!.Field);
			g = Good(); g.ConsentRelation = "neighbour";
			Assert.Equal("ConsentRelation", HospitalConsultRules.ShareRefusal(g, 14)!.Field);
			g = Good(); g.Days = 15;
			var r = HospitalConsultRules.ShareRefusal(g, 14)!;
			Assert.Equal("Days", r.Field);
			Assert.Equal(new object[] { 14 }, r.Args);   // the message names the company's own limit
			g = Good(); g.Days = 0;
			Assert.Equal("Days", HospitalConsultRules.ShareRefusal(g, 14)!.Field);
			g = Good(); g.Question = "help";
			Assert.Equal("Question", HospitalConsultRules.ShareRefusal(g, 14)!.Field);
			g = Good(); g.PatientId = 0;
			Assert.Equal("PatientId", HospitalConsultRules.ShareRefusal(g, 14)!.Field);
		}

		[Fact]
		public void The_fee_is_a_setting_with_a_per_consultant_override()
		{
			Assert.Null(HospitalConsultRules.FeeOf(null, 50m));                                                          // no rules saved = not charged
			Assert.Null(HospitalConsultRules.FeeOf(new HospitalConsultSetting { Paid = false, DefaultFee = 40m }, 50m));  // not charged, whatever the doctor's fee
			Assert.Equal(40m, HospitalConsultRules.FeeOf(new HospitalConsultSetting { Paid = true, DefaultFee = 40m }, null));
			Assert.Equal(50m, HospitalConsultRules.FeeOf(new HospitalConsultSetting { Paid = true, DefaultFee = 40m }, 50m));
			Assert.Equal("MaxDays", HospitalConsultRules.SettingsRefusal(new HospitalConsultSettingsInput { MaxDays = 91 })!.Field);
			Assert.Equal("DefaultFee", HospitalConsultRules.SettingsRefusal(new HospitalConsultSettingsInput { DefaultFee = -1, MaxDays = 14 })!.Field);
			Assert.Null(HospitalConsultRules.SettingsRefusal(new HospitalConsultSettingsInput { Paid = true, DefaultFee = 25.5m, MaxDays = 30 }));
		}

		[Fact]
		public void A_grant_is_live_only_inside_its_window_and_until_revoked()
		{
			var now = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
			var g = new HospitalConsultGrant { ValidFrom = now.AddDays(-1), ValidTo = now.AddDays(1) };
			Assert.True(HospitalConsultRules.Live(g, now));
			Assert.False(HospitalConsultRules.Live(g, now.AddDays(1)));        // the end is exclusive
			Assert.False(HospitalConsultRules.Live(g, now.AddDays(-2)));
			g.RevokedAt = now;
			Assert.False(HospitalConsultRules.Live(g, now));
			Assert.Equal("This access was already ended", HospitalConsultRules.RevokeRefusal(g, "no longer needed")!.Error);
			Assert.Equal("Reason", HospitalConsultRules.RevokeRefusal(new HospitalConsultGrant(), "no")!.Field);
		}

		[Fact]
		public void Declining_an_opinion_says_why_and_a_decision_is_made_once()
		{
			Assert.Null(HospitalConsultRules.DecideRefusal(HospitalConsultOpinionStatus.Pending, true, null));
			Assert.Equal("Note", HospitalConsultRules.DecideRefusal(HospitalConsultOpinionStatus.Pending, false, "")!.Field);
			Assert.Null(HospitalConsultRules.DecideRefusal(HospitalConsultOpinionStatus.Pending, false, "Not consistent with the echo"));
			Assert.NotNull(HospitalConsultRules.DecideRefusal(HospitalConsultOpinionStatus.Accepted, true, null));
			Assert.Equal("Body", HospitalConsultRules.OpinionRefusal("ok")!.Field);
			Assert.Null(HospitalConsultRules.OpinionRefusal("Start a beta blocker and repeat the troponin in 6 hours."));
		}

		[Fact]
		public void A_consultant_needs_a_name_and_a_country_and_a_sign_in_needs_a_password()
		{
			Assert.Null(HospitalConsultRules.ConsultantRefusal(new HospitalConsultantInput { Name = "Dr. Klaus Weber", Country = "Germany" }, false));
			Assert.Equal("Country", HospitalConsultRules.ConsultantRefusal(new HospitalConsultantInput { Name = "Dr. Klaus Weber" }, false)!.Field);
			Assert.Equal("Password", HospitalConsultRules.ConsultantRefusal(new HospitalConsultantInput { Name = "Dr. Klaus Weber", Country = "Germany", UserName = "kweber" }, false)!.Field);
			Assert.Equal("Email", HospitalConsultRules.ConsultantRefusal(new HospitalConsultantInput { Name = "Dr. Klaus Weber", Country = "Germany", Email = "weber" }, false)!.Field);
			Assert.Null(HospitalConsultRules.ConsultantRefusal(new HospitalConsultantInput { Name = "Dr. Klaus Weber", Country = "Germany", UserName = "x" }, true));   // has one: ignored
		}

		[Fact]
		public void The_tables_match_their_slice()
		{
			var model = HospitalSliceParity.Model(HospitalExternalConsultModel.Configure);
			// SQL-182 adds HospitalConsultSettings.IdleMinutes by ALTER
			var s = HospitalSliceParity.Slice("hospital_external_consult.sql") + "\n" + HospitalSliceParity.Slice("hospital_consult_idle_close.sql");
			foreach (var (t, name) in new[] { (typeof(HospitalConsultant), "HospitalConsultants"), (typeof(HospitalConsultGrant), "HospitalConsultGrants"),
				(typeof(HospitalConsultOpinion), "HospitalConsultOpinions"), (typeof(HospitalConsultSetting), "HospitalConsultSettings"), (typeof(HospitalConsultRead), "HospitalConsultReads") })
			{
				HospitalSliceParity.NamesItsTable(model, s, t, name);
				HospitalSliceParity.ColumnsMatch(model, s, t, name);
			}
			foreach (var st in HospitalConsultOpinionStatus.All) Assert.Contains("N'" + st + "'", s);
		}

		[Fact]
		public void Sharing_is_the_treating_doctors_and_managing_is_the_administrators()
		{
			string Perm(string action) => (string)typeof(HospitalController).GetMethod(action)!.GetCustomAttributesData().Single(a => a.AttributeType == typeof(HospitalPermAttribute)).ConstructorArguments[0].Value!;
			Assert.Equal(HospitalActions.Consult, Perm(nameof(HospitalController.ExternalConsult)));
			Assert.Equal(HospitalActions.Consult, Perm(nameof(HospitalController.ExternalConsultShare)));
			Assert.Equal(HospitalActions.Consult, Perm(nameof(HospitalController.ExternalConsultRevoke)));
			Assert.Equal(HospitalActions.Consult, Perm(nameof(HospitalController.ExternalConsultDecide)));
			Assert.Equal(HospitalActions.Consult, Perm(nameof(HospitalController.ExternalConsultPatients)));
			Assert.Equal(HospitalActions.Manage, Perm(nameof(HospitalController.ExternalConsultant)));
			Assert.Equal(HospitalActions.Manage, Perm(nameof(HospitalController.ExternalConsultantActive)));
			Assert.Equal(HospitalActions.Manage, Perm(nameof(HospitalController.ExternalConsultSettings)));
			foreach (var m in typeof(HospitalController).GetMethods().Where(m => m.Name.StartsWith("ExternalConsult", StringComparison.Ordinal) && m.GetCustomAttribute<HttpPostAttribute>() != null))
				Assert.NotNull(m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
		}

		[Fact]
		public void The_consultant_portal_is_on_the_portal_lane_and_only_its_door_is_open()
		{
			Assert.NotNull(typeof(ConsultPortalController).GetCustomAttribute<PortalAuthorizeAttribute>());
			Assert.Contains("/consultportal", PortalAuthenticationDefaults.SurfacePathPrefixes);
			var open = typeof(ConsultPortalController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
				.Where(m => m.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>() != null).Select(m => m.Name).Distinct().ToList();
			Assert.Equal(new[] { nameof(ConsultPortalController.Login), nameof(ConsultPortalController.LoginCode) }, open);   // the sign-in and its emailed-code step
			foreach (var m in typeof(ConsultPortalController).GetMethods().Where(m => m.GetCustomAttribute<HttpPostAttribute>() != null))
				Assert.NotNull(m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
		}

		[Fact]
		public void The_container_builds_the_service_with_the_user_manager()
		{
			// an OPTIONAL UserManager was never injected: making a consultant's sign-in failed on the live screen
			var ctor = typeof(HospitalExternalConsultService).GetConstructors().Single(c => c.GetCustomAttribute<Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructorAttribute>() != null);
			var users = ctor.GetParameters().Single(p => p.ParameterType == typeof(Microsoft.AspNetCore.Identity.UserManager<CrossBuy.Models.Context.Admin.Users>));
			Assert.False(users.IsOptional);
		}

		[Fact]
		public void The_whole_hospital_has_the_screen_and_a_merge_moves_the_shares()
		{
			Assert.Contains(MainMenu.Hospital().SelectMany(c => c.Items), i => i.Action == "ExternalConsult" && i.Controller == "Hospital");
			Assert.Contains("ExternalConsult", HospitalPracticeModeRules.DentalClinicActions);   // the dental clinic too
			string? src = null;
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && src == null; d = d.Parent)
			{
				var f = Path.Combine(d.FullName, "CrossBuy", "BL", "Hospital", "HospitalPatientMergeService.cs");
				if (File.Exists(f)) src = File.ReadAllText(f);
			}
			Assert.NotNull(src);
			Assert.Contains("(typeof(HospitalConsultGrant), \"HospitalConsultGrants\")", src);
		}
	}
}
