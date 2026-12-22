using CrossBuy.BL.Hospital;
using CrossBuy.Models.Context.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	// Assessment report, Phase B (SQL-127): two-step sign-in to the patient portal, a code by email after the right
	// password, where the company turns it on. Pure: no database.
	public class HospitalPortalSignInCodeTests
	{
		private static readonly DateTime T0 = new(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc);

		private static HospitalPortalSignInCode Row(string code, int tries = 0, DateTime? used = null) => new()
		{
			AccountId = 1, CompanyId = 1, TicketHash = HospitalPortalCodeRules.Hash("ticket"), CodeHash = HospitalPortalCodeRules.Hash(code),
			CreatedAt = T0, ExpiresAt = T0.AddMinutes(HospitalPortalCodeRules.Minutes), Tries = tries, UsedAt = used,
		};

		[Fact]
		public void The_right_code_in_time_signs_in()
		{
			Assert.Null(HospitalPortalCodeRules.Refusal(Row("123456"), "123456", T0.AddMinutes(9)));
		}

		[Fact]
		public void A_wrong_code_counts_a_try_and_the_fifth_ends_the_ticket()
		{
			Assert.Equal((HospitalPortalCodeRules.Wrong, true), HospitalPortalCodeRules.Refusal(Row("123456"), "654321", T0));
			Assert.Equal((HospitalPortalCodeRules.Spent, true), HospitalPortalCodeRules.Refusal(Row("123456", tries: 4), "654321", T0));
			// once spent, even the right code is refused, and it does not count again
			Assert.Equal((HospitalPortalCodeRules.Spent, false), HospitalPortalCodeRules.Refusal(Row("123456", tries: 5), "123456", T0));
		}

		[Fact]
		public void An_expired_used_or_unknown_ticket_is_refused_without_a_try()
		{
			Assert.Equal((HospitalPortalCodeRules.Expired, false), HospitalPortalCodeRules.Refusal(Row("123456"), "123456", T0.AddMinutes(10)));
			Assert.Equal((HospitalPortalCodeRules.Expired, false), HospitalPortalCodeRules.Refusal(Row("123456", used: T0), "123456", T0));
			Assert.Equal((HospitalPortalCodeRules.Expired, false), HospitalPortalCodeRules.Refusal(null, "123456", T0));
		}

		[Fact]
		public void A_code_that_is_not_six_digits_asks_for_six_digits_without_a_try()
		{
			Assert.Equal((HospitalPortalCodeRules.Enter, false), HospitalPortalCodeRules.Refusal(Row("123456"), "12345", T0));
			Assert.Equal((HospitalPortalCodeRules.Enter, false), HospitalPortalCodeRules.Refusal(Row("123456"), "", T0));
		}

		[Fact]
		public void The_code_is_read_as_the_patient_types_it()
		{
			Assert.Equal("123456", HospitalPortalCodeRules.Clean(" 123-456 "));
			Assert.Equal("123456", HospitalPortalCodeRules.Clean("١٢٣٤٥٦"));     // Arabic-Indic
			Assert.Equal("123456", HospitalPortalCodeRules.Clean("۱۲۳۴۵۶"));     // extended (Persian) digits
			Assert.Equal("", HospitalPortalCodeRules.Clean(null));
		}

		[Fact]
		public void A_new_code_is_six_digits_and_a_ticket_is_long_and_url_safe()
		{
			for (int i = 0; i < 50; i++)
			{
				var c = HospitalPortalCodeRules.NewCode();
				Assert.Matches("^[0-9]{6}$", c);
				var t = HospitalPortalCodeRules.NewTicket();
				Assert.Matches("^[A-Za-z0-9_-]{40,}$", t);
			}
			Assert.NotEqual(HospitalPortalCodeRules.NewTicket(), HospitalPortalCodeRules.NewTicket());
		}

		[Fact]
		public void Only_hashes_are_kept_and_they_fit_the_column()
		{
			var h = HospitalPortalCodeRules.Hash("123456");
			Assert.NotEqual("123456", h);
			Assert.True(h.Length <= 64);
		}

		[Fact]
		public void The_address_shown_keeps_only_the_first_letter_and_the_domain()
		{
			Assert.Equal("p******@example.com", HospitalPortalCodeRules.Mask("patient@example.com"));
			Assert.Equal("a***@x.org", HospitalPortalCodeRules.Mask("ab@x.org"));
			Assert.Equal("***", HospitalPortalCodeRules.Mask("no-at-sign"));
		}

		[Fact]
		public void At_most_five_codes_an_hour_per_account()
		{
			Assert.True(HospitalPortalCodeRules.MaySend(4));
			Assert.False(HospitalPortalCodeRules.MaySend(5));
		}

		[Fact]
		public void The_sign_in_asks_for_the_code_before_signing_in_and_the_second_step_checks_the_person_again()
		{
			var d = new DirectoryInfo(AppContext.BaseDirectory);
			while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
			string root = d?.FullName ?? throw new InvalidOperationException("repo root not found");
			var c = File.ReadAllText(Path.Combine(root, "CrossBuy/Controllers/PatientPortalController.cs"));
			int login = c.IndexOf("public async Task<IActionResult> Login(", StringComparison.Ordinal);
			int start = c.IndexOf("Codes.StartAsync(", login, StringComparison.Ordinal), sign = c.IndexOf("SignInAsync(", login, StringComparison.Ordinal);
			Assert.True(login > 0 && start > login && start < sign, "the code is asked for before the sign-in");
			int code = c.IndexOf("public async Task<IActionResult> LoginCode(", StringComparison.Ordinal);
			int locked = c.IndexOf("IsLockedOutAsync(", code, StringComparison.Ordinal), sign2 = c.IndexOf("SignInAsync(", code, StringComparison.Ordinal);
			Assert.True(code > 0 && locked > code && locked < sign2, "the second step checks the person again before signing in");
			var v = File.ReadAllText(Path.Combine(root, "CrossBuy/Views/Hospital/PortalSettings.cshtml"));
			Assert.Contains("signInCode", v);
		}
	}
}
