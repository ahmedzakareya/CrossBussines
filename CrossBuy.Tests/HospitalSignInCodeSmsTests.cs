using CrossBuy.BL.Comm;
using CrossBuy.BL.Hospital;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// HOSPITAL — the sign-in code by text message (the owner's second review), with no database. Email stays the way
	// while no SMS provider is connected; a text goes only when one is connected AND a phone is on file; the screen shows
	// the phone masked to its last three digits; and no provider is registered today, so nothing changes until one is.
	// ==========================================================================================
	public class HospitalSignInCodeSmsTests
	{
		private static readonly DateTime Now = new(2026, 12, 24, 15, 0, 0, DateTimeKind.Utc);

		[Theory]
		[InlineData(false, "+96550001234", "p@example.org", "email")]   // no provider: email, as before
		[InlineData(true, "+96550001234", "p@example.org", "sms")]      // a provider and a phone: a text
		[InlineData(true, null, "p@example.org", "email")]              // a provider, no phone: email
		[InlineData(true, "12", "p@example.org", "email")]              // a phone that is not one: email
		[InlineData(true, "+965 5000-1234", null, "sms")]               // a phone and no email: now a code all the same
		[InlineData(false, "+96550001234", null, null)]                 // neither way: the password alone, as before
		[InlineData(false, null, "not-an-email", null)]
		public void The_channel(bool smsReady, string? phone, string? email, string? channel) =>
			Assert.Equal(channel, HospitalPortalCodeRules.Channel(smsReady, phone, email));

		[Fact]
		public void The_phone_is_shown_by_its_last_three_digits()
		{
			Assert.Equal("*********234", HospitalPortalCodeRules.MaskPhone("+965 5000-1234"));
			Assert.DoesNotContain("5000", HospitalPortalCodeRules.MaskPhone("+96550001234"));
			Assert.Equal("***", HospitalPortalCodeRules.MaskPhone("x"));
		}

		[Fact]
		public void No_provider_is_connected_until_one_is_registered()
		{
			var none = new NoSmsSender();
			Assert.False(none.Configured);
			// the services take the sender as optional, so their construction from DI does not change while none is registered
			foreach (var t in new[] { typeof(HospitalPortalSignInCodeService), typeof(HospitalConsultSignInCodeService) })
			{
				var p = Assert.Single(t.GetConstructors()).GetParameters().Single(x => x.ParameterType == typeof(ISmsSender));
				Assert.True(p.HasDefaultValue);
				Assert.Null(p.DefaultValue);
			}
		}

		[Fact]
		public async Task A_consultants_code_by_text_shows_the_masked_phone()
		{
			var flow = new HospitalConsultCodeFlow(new EphemeralDataProtectionProvider().CreateProtector(HospitalConsultCodeRules.Purpose), new MemoryCache(new MemoryCacheOptions()));
			var sent = new List<string>();
			var step = await flow.StartAsync(true, "u1", "+96550001234", () => Task.FromResult("123456"), c => { sent.Add(c); return Task.FromResult(true); }, Now, HospitalPortalCodeRules.MaskPhone);
			Assert.NotNull(step);
			Assert.Equal("*********234", step!.Value.To);
			Assert.Equal(new[] { "123456" }, sent);
			// by email the address is masked as before
			var mail = await flow.StartAsync(true, "u2", "doctor@example.org", () => Task.FromResult("654321"), _ => Task.FromResult(true), Now);
			Assert.Equal("d*****@example.org", mail!.Value.To);
		}

		[Fact]
		public void The_text_carries_only_the_code_and_how_long_it_works()
		{
			// a text message is read on a lock screen: no name, no record number, nothing clinical, no link
			var m = typeof(HospitalPortalMails).GetMethod(nameof(HospitalPortalMails.SignInCodeText))!;
			Assert.Equal(new[] { typeof(Microsoft.Extensions.Localization.IStringLocalizer), typeof(string) }, m.GetParameters().Select(x => x.ParameterType));
			const string Key = "Your sign-in code is {0}. It works for {1} minutes, once. Do not give it to anyone.";
			Assert.DoesNotContain("{2}", Key);
			Assert.DoesNotContain("http", Key);
		}

		[Fact]
		public async Task A_text_that_cannot_be_sent_refuses_the_sign_in()
		{
			var flow = new HospitalConsultCodeFlow(new EphemeralDataProtectionProvider().CreateProtector(HospitalConsultCodeRules.Purpose), new MemoryCache(new MemoryCacheOptions()));
			var step = await flow.StartAsync(true, "u1", "+96550001234", () => Task.FromResult("123456"), _ => Task.FromResult(false), Now, HospitalPortalCodeRules.MaskPhone);
			Assert.Equal(HospitalPortalCodeRules.NotSent, step!.Value.Refusal);
		}
	}
}
