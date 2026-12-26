using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Hospital;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using QRCoder;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL sg109 (SQL-191) — the sign-in code from an authenticator app (the second review, item 6: the code went by
	// email only). Where the company asks for the sign-in code (SQL-127) AND chooses the app (HospitalPortalSettings
	// .SignInCodeBy = 'app'), an account that has set up its app answers the second step with the app's code instead of
	// an emailed one. Nothing new is invented:
	//   · the key and the check are ASP.NET Identity's own authenticator (the key in AspNetUserTokens, the 6-digit
	//     time-based code, the "enabled" flag on the user);
	//   · the QR code is drawn here, on the server, as an SVG (QRCoder, already in the product); no outside service;
	//   · the key is shown only while the account is setting up; after that the screen says it is set up and nothing
	//     more. It is never logged or emailed, and the page that shows it is not stored by the browser;
	//   · a wrong code counts toward the same lock as a wrong password (H47: five in a row, fifteen minutes);
	//   · the ticket of the second step is the consultant portal's flow (HospitalConsultCodeFlow) under a protector of
	//     its own: 10 minutes, once, five wrong codes, at most five tickets an hour per account;
	//   · an account that has not set up its app keeps the emailed code, so switching the setting locks no one out;
	//   · a lost phone: staff who manage portal accounts reset the app (audited in SecurityAuditLog, the patient told by
	//     email); the account signs in with the emailed code again until it sets up the app anew.
	// ==========================================================================================
	public sealed record HospitalAuthenticatorPage(bool Offered, bool Enrolled, string? Key, string? QrSvg);

	public sealed class HospitalAuthenticatorConfirmInput { public string? Code { get; set; } }

	public static class HospitalAuthenticatorRules
	{
		/// The data-protection purpose of the patient portal's app ticket: never readable as a consultant's ticket.
		public const string Purpose = "CrossBuy.Hospital.PortalAppCode.v1";
		/// The name the app shows above the code.
		public const string Issuer = CrossBuy.BL.Platform.ProductIdentity.Name;
		/// SecurityAuditLog.Category of a reset by staff.
		public const string ResetCategory = "AuthenticatorReset";

		public const string ChooseBy = "Choose how the sign-in code reaches the patient";
		public const string NotOffered = "The hospital does not use an authenticator app for the sign-in code";
		public const string AlreadySet = "Your authenticator app is already set up";
		public const string NotSetUp = "This account has no authenticator app set up";
		/// the reset stands; the patient could not be emailed about it
		public const string ResetNotTold = "The app was turned off, but the patient could not be emailed: tell them by phone";

		/// Whether the company asks for the app's code (the sign-in code on, by app).
		public static bool AppCode(HospitalPortalSettings? s) => s is { SignInCode: true } && s.SignInCodeBy == HospitalPortalSignInBy.App;

		public static HospitalResult? SettingRefusal(HospitalPortalSettings s) =>
			HospitalPortalSignInBy.All.Contains(s.SignInCodeBy ?? "") ? null : HospitalResult.FailAt("signInCodeBy", ChooseBy);

		/// The key URI every authenticator app reads (RFC 6238 defaults: SHA-1, 6 digits, 30 seconds).
		public static string KeyUri(string account, string key) =>
			"otpauth://totp/" + Uri.EscapeDataString(Issuer) + ":" + Uri.EscapeDataString(account) +
			"?secret=" + Uri.EscapeDataString(key) + "&issuer=" + Uri.EscapeDataString(Issuer) + "&digits=6&period=30";

		/// The key URI as a QR code, an SVG drawn here. Never cached: it carries the key.
		public static string QrSvg(string keyUri)
		{
			using var generator = new QRCodeGenerator();
			using var data = generator.CreateQrCode(keyUri, QRCodeGenerator.ECCLevel.M);
			return new SvgQRCode(data).GetGraphic(5);
		}

		/// The key as typed by hand: groups of four.
		public static string Grouped(string key)
		{
			var k = key.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
			return string.Join(' ', Enumerable.Range(0, (k.Length + 3) / 4).Select(i => k.Substring(i * 4, Math.Min(4, k.Length - i * 4))));
		}
	}

	/// H47's lock in one place: the password check of both portals and the app code count failures the same way —
	/// five in a row lock the sign-in for fifteen minutes.
	public static class HospitalPortalLockout
	{
		public static async Task FailedAsync(UserManager<Users> users, Users user)
		{
			if (await users.GetAccessFailedCountAsync(user) + 1 >= HospitalPortalPasswordRules.MaxFailures)
			{
				await users.SetLockoutEnabledAsync(user, true);
				await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(HospitalPortalPasswordRules.LockMinutes));
				await users.ResetAccessFailedCountAsync(user);
			}
			else await users.AccessFailedAsync(user);
		}

		public static async Task SucceededAsync(UserManager<Users> users, Users user)
		{
			if (await users.GetAccessFailedCountAsync(user) > 0) await users.ResetAccessFailedCountAsync(user);
		}
	}

	public sealed class HospitalAuthenticatorService
	{
		private readonly CrossDbContext _db;
		private readonly UserManager<Users> _users;
		public HospitalAuthenticatorService(CrossDbContext db, UserManager<Users> users) { _db = db; _users = users; }

		/// The company's choice, read so that a database without SQL-191 (or SQL-127) behaves as before (no app code).
		public async Task<bool> AppCodeAsync(int companyId, CancellationToken ct = default)
		{
			try
			{
				var s = await _db.Set<HospitalPortalSettings>().AsNoTracking().Where(x => x.CompanyId == companyId)
					.Select(x => new { x.SignInCode, x.SignInCodeBy }).FirstOrDefaultAsync(ct);
				return s != null && s.SignInCode && s.SignInCodeBy == HospitalPortalSignInBy.App;
			}
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return false; }
		}

		public Task<bool> EnrolledAsync(Users user) => _users.GetTwoFactorEnabledAsync(user);

		/// The setting-up page: the QR code and the key while the account is not set up (the key made on the first visit
		/// and kept until confirmed), nothing of the key once it is.
		public async Task<HospitalAuthenticatorPage> PageAsync(Users user, bool offered)
		{
			if (await EnrolledAsync(user)) return new(offered, true, null, null);
			if (!offered) return new(false, false, null, null);
			var key = await _users.GetAuthenticatorKeyAsync(user);
			if (string.IsNullOrEmpty(key)) { await _users.ResetAuthenticatorKeyAsync(user); key = await _users.GetAuthenticatorKeyAsync(user); }
			if (string.IsNullOrEmpty(key)) return new(true, false, null, null);
			return new(true, false, HospitalAuthenticatorRules.Grouped(key), HospitalAuthenticatorRules.QrSvg(HospitalAuthenticatorRules.KeyUri(user.UserName ?? user.Id, key)));
		}

		/// The first code from the app turns it on. A wrong code is refused under the field and counts toward the lock.
		public async Task<HospitalResult> ConfirmAsync(Users user, string? code)
		{
			if (await EnrolledAsync(user)) return HospitalResult.Fail(HospitalAuthenticatorRules.AlreadySet);
			var c = HospitalPortalCodeRules.Clean(code);
			if (c.Length != 6) return HospitalResult.FailAt("code", HospitalPortalCodeRules.Enter);
			if (string.IsNullOrEmpty(await _users.GetAuthenticatorKeyAsync(user))) return HospitalResult.Fail(HospitalAuthenticatorRules.NotSetUp);
			if (!await VerifyAsync(user, c)) { await HospitalPortalLockout.FailedAsync(_users, user); return HospitalResult.FailAt("code", HospitalPortalCodeRules.Wrong); }
			await HospitalPortalLockout.SucceededAsync(_users, user);
			await _users.SetTwoFactorEnabledAsync(user, true);
			return HospitalResult.Success(null);
		}

		/// The second step of a sign-in: true when the app's code is right. A wrong one counts toward the same lock as a
		/// wrong password.
		public async Task<bool> SignInCheckAsync(Users user, string code)
		{
			if (!await EnrolledAsync(user) || await _users.IsLockedOutAsync(user)) return false;
			if (!await VerifyAsync(user, code)) { await HospitalPortalLockout.FailedAsync(_users, user); return false; }
			await HospitalPortalLockout.SucceededAsync(_users, user);
			return true;
		}

		/// A lost phone: the key replaced and the app code off; the account signs in with the emailed code again.
		public async Task<bool> ResetAsync(Users user)
		{
			if (!await EnrolledAsync(user)) return false;
			await _users.SetTwoFactorEnabledAsync(user, false);
			await _users.ResetAuthenticatorKeyAsync(user);
			return true;
		}

		private Task<bool> VerifyAsync(Users user, string code) =>
			_users.VerifyTwoFactorTokenAsync(user, _users.Options.Tokens.AuthenticatorTokenProvider, code);
	}
}
