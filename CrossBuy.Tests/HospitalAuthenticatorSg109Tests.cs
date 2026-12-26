using System.Xml.Linq;
using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace CrossBuy.Tests
{
	// sg109 (SQL-191): the sign-in code from an authenticator app. No database: the rules, the local QR code, the app's
	// ticket flow, the slice, the source of the screens that show the key, and the strings in the three languages.
	// The key and the 6-digit check are ASP.NET Identity's own; they are proven on the running app.
	public class HospitalAuthenticatorSg109Tests
	{
		private static readonly DateTime Now = new(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc);
		private static IDataProtector P(string purpose = HospitalAuthenticatorRules.Purpose) => new EphemeralDataProtectionProvider().CreateProtector(purpose);
		private static HospitalConsultCodeFlow Flow(IDataProtector? p = null) => new(p ?? P(), new MemoryCache(new MemoryCacheOptions()));

		[Fact]
		public void The_app_code_is_asked_only_when_the_sign_in_code_is_on_and_by_app()
		{
			Assert.Equal(new[] { "email", "app" }, HospitalPortalSignInBy.All);
			Assert.Equal(HospitalPortalSignInBy.Email, new HospitalPortalSettings().SignInCodeBy);   // every company as before
			Assert.False(HospitalAuthenticatorRules.AppCode(null));
			Assert.False(HospitalAuthenticatorRules.AppCode(new HospitalPortalSettings { SignInCode = false, SignInCodeBy = HospitalPortalSignInBy.App }));
			Assert.False(HospitalAuthenticatorRules.AppCode(new HospitalPortalSettings { SignInCode = true, SignInCodeBy = HospitalPortalSignInBy.Email }));
			Assert.True(HospitalAuthenticatorRules.AppCode(new HospitalPortalSettings { SignInCode = true, SignInCodeBy = HospitalPortalSignInBy.App }));
		}

		[Theory]
		[InlineData("email", true)]
		[InlineData("app", true)]
		[InlineData("sms", false)]
		[InlineData("App", false)]
		[InlineData("", false)]
		public void The_setting_is_one_of_its_codes_refused_under_its_field(string by, bool ok)
		{
			var r = HospitalAuthenticatorRules.SettingRefusal(new HospitalPortalSettings { SignInCodeBy = by });
			Assert.Equal(ok, r == null);
			if (!ok) { Assert.Equal("signInCodeBy", r!.Field); Assert.Equal(HospitalAuthenticatorRules.ChooseBy, r.Error); }
		}

		[Fact]
		public void The_key_uri_is_what_every_authenticator_app_reads()
		{
			var uri = HospitalAuthenticatorRules.KeyUri("pt.test@x", "ABCDEFGHIJKLMNOP");
			Assert.StartsWith("otpauth://totp/" + Uri.EscapeDataString(HospitalAuthenticatorRules.Issuer) + ":pt.test%40x?", uri);
			Assert.Contains("secret=ABCDEFGHIJKLMNOP", uri);
			Assert.Contains("&issuer=" + Uri.EscapeDataString(HospitalAuthenticatorRules.Issuer), uri);
			Assert.Contains("&digits=6&period=30", uri);
		}

		[Fact]
		public void The_qr_code_is_an_svg_drawn_here_with_nothing_fetched()
		{
			var svg = HospitalAuthenticatorRules.QrSvg(HospitalAuthenticatorRules.KeyUri("pt.test", "ABCDEFGHIJKLMNOP"));
			Assert.Contains("<svg", svg);
			Assert.DoesNotContain("<image", svg);
			Assert.DoesNotContain("href", svg);
			Assert.DoesNotContain("<script", svg);
			Assert.DoesNotContain("ABCDEFGHIJKLMNOP", svg);   // the key is in the modules, never as text
		}

		[Theory]
		[InlineData("abcdefghijklmnop", "ABCD EFGH IJKL MNOP")]
		[InlineData("ABCDEFGHIJ", "ABCD EFGH IJ")]
		[InlineData("AB CD", "ABCD")]
		public void The_key_is_shown_in_groups_of_four(string key, string shown) => Assert.Equal(shown, HospitalAuthenticatorRules.Grouped(key));

		// ---- the second step's ticket: the consultant portal's flow under the patient portal's own protector ----

		[Fact]
		public async Task An_app_ticket_works_once_with_the_right_code()
		{
			var f = Flow();
			var (ticket, why) = f.StartApp("u1", Now);
			Assert.Null(why);
			Assert.True(f.Owns(ticket));
			var (user, refusal) = await f.FinishAsync(ticket, "123 456", (u, c) => Task.FromResult(u == "u1" && c == "123456"), Now.AddMinutes(1));
			Assert.Equal("u1", user); Assert.Null(refusal);
			var again = await f.FinishAsync(ticket, "123456", (_, _) => Task.FromResult(true), Now.AddMinutes(2));
			Assert.Null(again.UserId); Assert.Equal(HospitalPortalCodeRules.Expired, again.Refusal);
		}

		[Fact]
		public async Task Five_wrong_codes_end_the_ticket_and_ten_minutes_expire_it()
		{
			var f = Flow();
			var (ticket, _) = f.StartApp("u1", Now);
			for (int i = 1; i <= 4; i++)
				Assert.Equal(HospitalPortalCodeRules.Wrong, (await f.FinishAsync(ticket, "000000", (_, _) => Task.FromResult(false), Now)).Refusal);
			Assert.Equal(HospitalPortalCodeRules.Spent, (await f.FinishAsync(ticket, "000000", (_, _) => Task.FromResult(false), Now)).Refusal);
			Assert.Equal(HospitalPortalCodeRules.Spent, (await f.FinishAsync(ticket, "123456", (_, _) => Task.FromResult(true), Now)).Refusal);

			var (late, _) = f.StartApp("u2", Now);
			Assert.Equal(HospitalPortalCodeRules.Expired, (await f.FinishAsync(late, "123456", (_, _) => Task.FromResult(true), Now.AddMinutes(11))).Refusal);
			Assert.Equal(HospitalPortalCodeRules.Enter, (await f.FinishAsync(f.StartApp("u3", Now).Ticket, "12345", (_, _) => Task.FromResult(true), Now)).Refusal);
		}

		[Fact]
		public void At_most_five_tickets_an_hour_per_account()
		{
			var f = Flow();
			for (int i = 0; i < 5; i++) Assert.Null(f.StartApp("u1", Now.AddMinutes(i)).Refusal);
			Assert.Equal(HospitalPortalCodeRules.TooMany, f.StartApp("u1", Now.AddMinutes(6)).Refusal);
			Assert.Null(f.StartApp("u2", Now.AddMinutes(6)).Refusal);   // another account is not held up
			Assert.Null(f.StartApp("u1", Now.AddMinutes(61)).Refusal);   // an hour later, again
		}

		[Fact]
		public void A_ticket_of_another_purpose_or_an_emailed_code_is_not_the_apps()
		{
			var app = Flow();
			var consultant = Flow(new EphemeralDataProtectionProvider().CreateProtector(HospitalConsultCodeRules.Purpose));
			Assert.False(app.Owns(consultant.StartApp("u1", Now).Ticket));
			Assert.False(app.Owns(HospitalPortalCodeRules.NewTicket()));   // the emailed code's ticket (stored hashed) reads as no app ticket
			Assert.False(app.Owns(null));
			Assert.False(app.Owns(""));
			Assert.NotEqual(HospitalConsultCodeRules.Purpose, HospitalAuthenticatorRules.Purpose);
		}

		// ---- SQL-191 ----

		[Fact]
		public void The_slice_adds_the_choice_with_its_default_and_check()
		{
			var s = HospitalSliceParity.Slice("hospital_portal_authenticator.sql");
			Assert.Contains("SignInCodeBy varchar(5) NOT NULL", s);
			Assert.Contains("DEFAULT 'email'", s);
			Assert.Contains("CHECK (SignInCodeBy IN ('email', 'app'))", s);
			Assert.Contains("THROW 53891", s);
		}

		// ---- the screens: the key shown only while setting up, never stored, the QR drawn here ----

		[Fact]
		public void The_setup_page_is_never_stored_and_fetches_no_outside_qr()
		{
			var ctl = Repo("CrossBuy", "Controllers", "PatientPortalController.Security.cs");
			Assert.Contains("no-store", ctl);
			Assert.Equal(2, Count(ctl, "NoStore();"));   // the page and its confirm
			var view = Repo("CrossBuy", "Views", "PatientPortal", "Security.cshtml");
			Assert.Contains("@Html.Raw(Model.QrSvg)", view);
			foreach (var outside in new[] { "googleapis", "qrserver", "quickchart", "<img" }) Assert.DoesNotContain(outside, view);
			Assert.Contains("Swal.fire", view);   // a confirm before it is turned on
			Assert.Contains("cbFieldError.refusal", view);   // a refusal in red under the code
			var svc = Repo("CrossBuy", "BL", "Hospital", "HospitalAuthenticator.cs");
			foreach (var leak in new[] { "ILogger", "_log", "Console.", "SendAsync" }) Assert.DoesNotContain(leak, svc);   // the key is never logged or sent
		}

		[Fact]
		public void One_lock_counts_wrong_passwords_and_wrong_app_codes()
		{
			foreach (var f in new[] { Repo("CrossBuy", "BL", "Hospital", "HospitalPortalIdentityService.cs"), Repo("CrossBuy", "BL", "Hospital", "HospitalExternalConsultService.cs") })
			{
				Assert.Contains("HospitalPortalLockout.FailedAsync(_users, user)", f);
				Assert.DoesNotContain("SetLockoutEndDateAsync", f);   // the lock lives in one place
			}
			var svc = Repo("CrossBuy", "BL", "Hospital", "HospitalAuthenticator.cs");
			Assert.Equal(2, Count(svc, "await HospitalPortalLockout.FailedAsync(_users, user);"));   // a wrong code when setting up, and at sign-in
		}

		[Fact]
		public void Every_new_string_is_translated()
		{
			var keys = new[]
			{
				HospitalAuthenticatorRules.ChooseBy, HospitalAuthenticatorRules.NotOffered, HospitalAuthenticatorRules.AlreadySet, HospitalAuthenticatorRules.NotSetUp,
				HospitalAuthenticatorRules.ResetNotTold, "sb:" + HospitalPortalSignInBy.Email, "sb:" + HospitalPortalSignInBy.App, "Sign-in security",
				"Enter the code from your authenticator app", "Turn off the authenticator app", "The authenticator app of your patient portal was turned off",
				"Turn off {0}'s authenticator app? The sign-in code goes by email until they set it up again, and they are told by email.",
			};
			foreach (var lang in new[] { "en", "ar", "fr" })
			{
				var data = XDocument.Parse(Repo("CrossBuy", "Resources", $"HospitalResources.{lang}.resx")).Root!.Elements("data")
					.ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
				foreach (var k in keys)
				{
					Assert.True(data.TryGetValue(k, out var v) && v.Trim().Length > 0, $"{lang}: «{k}» has no value");
					Assert.Equal(System.Text.RegularExpressions.Regex.Matches(k, @"\{\d\}").Count, System.Text.RegularExpressions.Regex.Matches(v!, @"\{\d\}").Count);
				}
				Assert.DoesNotContain("by email", data["A code by email at sign-in"]);   // the switch no longer promises email only (value changed, key kept)
			}
		}

		private static int Count(string s, string what) { int n = 0, i = 0; while ((i = s.IndexOf(what, i, StringComparison.Ordinal)) >= 0) { n++; i += what.Length; } return n; }

		private static string Repo(params string[] parts)
		{
			for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
			{
				var f = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
				if (File.Exists(f)) return File.ReadAllText(f);
			}
			throw new FileNotFoundException(string.Join("/", parts));
		}
	}
}
