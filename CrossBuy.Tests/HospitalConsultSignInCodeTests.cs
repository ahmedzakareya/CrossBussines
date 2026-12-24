using System.Reflection;
using CrossBuy.BL.Hospital;
using CrossBuy.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Localization;
using Xunit;

namespace CrossBuy.Tests
{
	/// The consultant portal's second sign-in step: the ticket the browser holds between the password and the code, and
	/// the doors of the step. Pure: no database, no host.
	public class HospitalConsultSignInCodeTests
	{
		private static readonly DateTime Now = new(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc);
		private static IDataProtector P(string purpose = HospitalConsultCodeRules.Purpose) => new EphemeralDataProtectionProvider().CreateProtector(purpose);

		[Fact]
		public void A_ticket_reads_back_to_its_user_and_nonce_while_it_lasts()
		{
			var p = P();
			var t = HospitalConsultCodeRules.Ticket(p, "user-1", Now, "nonce-1");
			Assert.DoesNotContain("user-1", t);   // the browser cannot read whom it names
			Assert.Equal(("user-1", "nonce-1", (string?)null), HospitalConsultCodeRules.Read(p, t, Now.AddMinutes(HospitalPortalCodeRules.Minutes)));
		}

		[Fact]
		public void A_ticket_that_is_old_forged_or_from_elsewhere_is_expired()
		{
			var p = P();
			var t = HospitalConsultCodeRules.Ticket(p, "user-1", Now, "nonce-1");
			Assert.Equal(HospitalPortalCodeRules.Expired, HospitalConsultCodeRules.Read(p, t, Now.AddMinutes(HospitalPortalCodeRules.Minutes).AddSeconds(1)).Refusal);
			Assert.Equal(HospitalPortalCodeRules.Expired, HospitalConsultCodeRules.Read(p, t, Now.AddMinutes(-1)).Refusal);   // issued in the future
			Assert.Equal(HospitalPortalCodeRules.Expired, HospitalConsultCodeRules.Read(p, t[..10] + (t[10] == 'A' ? 'B' : 'A') + t[11..], Now).Refusal);
			Assert.Equal(HospitalPortalCodeRules.Expired, HospitalConsultCodeRules.Read(p, "", Now).Refusal);
			Assert.Equal(HospitalPortalCodeRules.Expired, HospitalConsultCodeRules.Read(p, null, Now).Refusal);
			// a ticket of another purpose (the patient portal, a reset link) is not a consultant ticket
			var other = new EphemeralDataProtectionProvider();
			var foreign = other.CreateProtector("CrossBuy.Other").Protect("user-1|" + Now.Ticks + "|n");
			Assert.Equal(HospitalPortalCodeRules.Expired, HospitalConsultCodeRules.Read(other.CreateProtector(HospitalConsultCodeRules.Purpose), foreign, Now).Refusal);
			Assert.Equal(HospitalPortalCodeRules.Expired, HospitalConsultCodeRules.Read(p, p.Protect("user-1|notticks|n"), Now).Refusal);
		}

		// ---- the step: a memory cache and a protector, the code made and checked by stand-ins ----
		private static HospitalConsultCodeFlow Flow(IDataProtector? p = null) => new(p ?? P(), new MemoryCache(new MemoryCacheOptions()));
		private static Func<Task<string>> Make(string code) => () => Task.FromResult(code);
		private static Func<string, Task<bool>> Send(List<string> box) => c => { box.Add(c); return Task.FromResult(true); };
		private static Func<string, string, Task<bool>> Verify(string good) => (_, c) => Task.FromResult(c == good);

		[Fact]
		public async Task The_setting_off_signs_in_as_before_and_sends_nothing()
		{
			var box = new List<string>(); bool made = false;
			Assert.Null(await Flow().StartAsync(false, "u1", "dr@example.org", () => { made = true; return Task.FromResult("123456"); }, Send(box), Now));
			Assert.False(made); Assert.Empty(box);
			// a consultant with no email signs in with the password alone
			Assert.Null(await Flow().StartAsync(true, "u1", null, Make("123456"), Send(box), Now));
			Assert.Empty(box);
		}

		[Fact]
		public async Task The_right_code_signs_in_once_and_a_reused_one_is_refused()
		{
			var f = Flow(); var box = new List<string>();
			var s = await f.StartAsync(true, "u1", "dr.weber@example.org", Make("123456"), Send(box), Now);
			Assert.NotNull(s); Assert.NotNull(s!.Value.Ticket); Assert.Null(s.Value.Refusal);
			Assert.Equal("d*******@example.org", s.Value.To);   // the address is masked
			Assert.Equal(new[] { "123456" }, box);
			Assert.Equal(("u1", (string?)null), await f.FinishAsync(s.Value.Ticket, "123 456", Verify("123456"), Now.AddMinutes(2)));
			// the same ticket and code a second time: spent
			Assert.Equal(((string?)null, HospitalPortalCodeRules.Expired), await f.FinishAsync(s.Value.Ticket, "123456", Verify("123456"), Now.AddMinutes(3)));
		}

		[Fact]
		public async Task A_wrong_code_is_refused_and_five_end_the_ticket()
		{
			var f = Flow();
			var t = (await f.StartAsync(true, "u1", "dr@example.org", Make("123456"), Send(new()), Now))!.Value.Ticket;
			for (int i = 1; i < HospitalPortalCodeRules.MaxTries; i++)
				Assert.Equal(HospitalPortalCodeRules.Wrong, (await f.FinishAsync(t, "000000", Verify("123456"), Now)).Refusal);
			Assert.Equal(HospitalPortalCodeRules.Spent, (await f.FinishAsync(t, "000000", Verify("123456"), Now)).Refusal);
			// ended: even the right code no longer works on this ticket
			Assert.Equal(HospitalPortalCodeRules.Spent, (await f.FinishAsync(t, "123456", Verify("123456"), Now)).Refusal);
			// not six digits is asked again, not counted
			var t2 = (await f.StartAsync(true, "u1", "dr@example.org", Make("654321"), Send(new()), Now))!.Value.Ticket;
			Assert.Equal(HospitalPortalCodeRules.Enter, (await f.FinishAsync(t2, "12", Verify("654321"), Now)).Refusal);
			Assert.Equal("u1", (await f.FinishAsync(t2, "654321", Verify("654321"), Now)).UserId);
		}

		[Fact]
		public async Task An_expired_ticket_is_refused_even_with_the_right_code()
		{
			var f = Flow();
			var t = (await f.StartAsync(true, "u1", "dr@example.org", Make("123456"), Send(new()), Now))!.Value.Ticket;
			Assert.Equal(((string?)null, HospitalPortalCodeRules.Expired), await f.FinishAsync(t, "123456", Verify("123456"), Now.AddMinutes(HospitalPortalCodeRules.Minutes + 1)));
			Assert.Equal(HospitalPortalCodeRules.Expired, (await f.FinishAsync("not-a-ticket", "123456", Verify("123456"), Now)).Refusal);
		}

		[Fact]
		public async Task Sending_is_limited_and_a_failed_send_refuses_the_sign_in()
		{
			var f = Flow();
			for (int i = 0; i < HospitalPortalCodeRules.PerHour; i++) Assert.Null((await f.StartAsync(true, "u1", "dr@example.org", Make("1"), Send(new()), Now.AddMinutes(i)))!.Value.Refusal);
			Assert.Equal(HospitalPortalCodeRules.TooMany, (await f.StartAsync(true, "u1", "dr@example.org", Make("1"), Send(new()), Now.AddMinutes(10)))!.Value.Refusal);
			Assert.Null((await f.StartAsync(true, "u1", "dr@example.org", Make("1"), Send(new()), Now.AddMinutes(61)))!.Value.Refusal);   // an hour on
			Assert.Null((await f.StartAsync(true, "u2", "x@example.org", Make("1"), Send(new()), Now))!.Value.Refusal);   // per user
			// no silent skip: a code that cannot be sent, or made, refuses
			Assert.Equal(HospitalPortalCodeRules.NotSent, (await Flow().StartAsync(true, "u3", "x@example.org", Make("1"), _ => Task.FromResult(false), Now))!.Value.Refusal);
			Assert.Equal(HospitalPortalCodeRules.NotSent, (await Flow().StartAsync(true, "u3", "x@example.org", () => throw new InvalidOperationException(), Send(new()), Now))!.Value.Refusal);
		}

		private sealed class Keys : IStringLocalizer
		{
			public LocalizedString this[string name] => new(name, name);
			public LocalizedString this[string name, params object[] arguments] => new(name, string.Format(name, arguments));
			public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => Array.Empty<LocalizedString>();
		}

		[Theory]
		[InlineData("ar", "rtl", "right")]
		[InlineData("en", "ltr", "left")]
		public void An_email_reads_in_the_direction_of_its_language_and_keeps_a_user_name_left_to_right(string culture, string dir, string align)
		{
			var was = System.Globalization.CultureInfo.CurrentUICulture;
			try
			{
				System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
				var (subject, html) = HospitalPortalMails.ConsultSignInCode(new Keys(), "123456");
				Assert.Equal("Your consultant portal sign-in code", subject);
				Assert.StartsWith("<div dir=\"" + dir + "\"", html);
				Assert.Contains("text-align:" + align, html);
				Assert.Contains("direction:ltr\">123456<", html);   // the code itself reads left to right
				var invite = HospitalPortalMails.Invite(new Keys(), "https://example.org/x", "dr.weber").Html;
				Assert.Contains("<b dir=\"ltr\" style=\"unicode-bidi:isolate\">dr.weber</b>", invite);
				Assert.StartsWith("<div dir=\"" + dir + "\"", invite);
			}
			finally { System.Globalization.CultureInfo.CurrentUICulture = was; }
		}

		[Fact]
		public void The_code_step_is_a_guarded_anonymous_post()
		{
			var m = typeof(ConsultPortalController).GetMethod(nameof(ConsultPortalController.LoginCode))!;
			Assert.Equal("Login/Code", m.GetCustomAttribute<HttpPostAttribute>()!.Template);
			Assert.NotNull(m.GetCustomAttribute<AllowAnonymousAttribute>());
			Assert.NotNull(m.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
			Assert.Contains(m.GetCustomAttributes(), a => a.GetType().Name == "AnonymousByDesignAttribute");
			// it takes the ticket and the code, never an id
			Assert.Equal(new[] { "ticket", "code", "ct" }, m.GetParameters().Select(x => x.Name));
		}

		[Fact]
		public void The_consultant_code_follows_the_patient_portal_rules()
		{
			// one setting, one set of limits: the consultant code is not a second, looser copy
			Assert.Equal(10, HospitalPortalCodeRules.Minutes);
			Assert.Equal(5, HospitalPortalCodeRules.MaxTries);
			Assert.Equal(5, HospitalPortalCodeRules.PerHour);
			Assert.Equal(typeof(Task<bool>), typeof(HospitalConsultSignInCodeService).GetMethod(nameof(HospitalConsultSignInCodeService.OnAsync))!.ReturnType);
			var why = typeof(ConsultPortalController).GetMethod(nameof(ConsultPortalController.LoginCode))!.GetCustomAttributes().First(a => a.GetType().Name == "AnonymousByDesignAttribute");
			Assert.Contains("ticket plus the emailed code", why.GetType().GetProperties().Select(x => x.GetValue(why)?.ToString() ?? "").Aggregate((a, b) => a + b));
		}
	}
}
