using System.Security.Cryptography;
using CrossBuy.BL.Comm;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Hospital;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL SQL-127 — two-step sign-in to the patient portal (assessment report, Phase B: a code by email now, by text
	// message later once a provider is chosen). A company setting, OFF by default (the sign-in as before):
	//   · the right password no longer signs in by itself: a 6-digit code goes to the account's email, and the browser
	//     holds a ticket for the second step; only hashes of both are kept;
	//   · the code works for 10 minutes, once, and 5 wrong codes end it — the patient signs in again for a new one
	//     (the password lock of H47 still guards the first step);
	//   · at most 5 codes an hour per account, so a known password cannot draw fresh tickets without end;
	//   · an account with no email signs in with its password alone (the desk adds the email to turn the code on);
	//   · a code that cannot be sent refuses the sign-in: the setting promises a second step, so there is no silent skip.
	// The owner's second review (2026-12-24): the code goes by TEXT MESSAGE when an SMS provider is connected (an
	// ISmsSender registered in DI) AND the account has a phone; otherwise by email, as before. With no provider connected
	// nothing changes. The screen shows the phone masked to its last three digits, as it shows the email masked.
	// ==========================================================================================
	public static class HospitalPortalCodeRules
	{
		public const string BySms = "sms";
		public const string ByEmail = "email";

		/// Where the code goes: a text message when a provider is connected and the phone reads as one; else the email
		/// when there is one; else nowhere (null: the password alone, as before).
		public static string? Channel(bool smsReady, string? phone, string? email) =>
			smsReady && HospitalSmsRules.Phone(phone) != null ? BySms
			: HospitalPortalPasswordRules.LooksLikeEmail(email) ? ByEmail
			: null;

		/// What the screen shows of the phone the code went to: its last three digits.
		public static string MaskPhone(string phone)
		{
			var d = HospitalSmsRules.Phone(phone) ?? "";
			return d.Length < 3 ? "***" : new string('*', Math.Max(4, d.Length - 3)) + d[^3..];
		}

		public const int Minutes = 10;
		public const int MaxTries = 5;
		/// codes one account may be sent in an hour: with the password known, fresh tickets cannot be drawn without end
		public const int PerHour = 5;

		public const string NotSent = "The sign-in code could not be sent: try again in a moment, or call the hospital";
		public const string Wrong = "The code is not right";
		public const string Expired = "This code has expired: sign in again for a new one";
		public const string Spent = "Too many wrong codes: sign in again for a new one";
		public const string Enter = "Enter the 6-digit code";
		public const string TooMany = "Too many sign-in codes in one hour: try again later, or call the hospital";

		/// Whether one more code may be sent, given how many this account was sent in the last hour.
		public static bool MaySend(int sentLastHour) => sentLastHour < PerHour;

		public static string NewCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
		public static string NewTicket() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
		public static string Hash(string s) => HospitalPortalPasswordRules.Hash(s);

		/// What the patient sees of the address the code went to: the first letter and the domain.
		public static string Mask(string email)
		{
			var e = email.Trim(); int at = e.IndexOf('@');
			return at <= 0 ? "***" : e[0] + new string('*', Math.Max(3, at - 1)) + e[at..];
		}

		/// A code typed as the patient types it: spaces and dashes dropped, Arabic-Indic digits read as digits.
		public static string Clean(string? code)
		{
			var sb = new System.Text.StringBuilder();
			foreach (var ch in code ?? "")
			{
				if (ch is >= '0' and <= '9') sb.Append(ch);
				else if (ch is >= '\u0660' and <= '\u0669') sb.Append((char)('0' + (ch - '\u0660')));
				else if (ch is >= '\u06F0' and <= '\u06F9') sb.Append((char)('0' + (ch - '\u06F0')));
			}
			return sb.ToString();
		}

		/// Why this pending sign-in cannot be finished with this code now (and whether it counts as a wrong try), or null.
		public static (string Why, bool CountsTry)? Refusal(HospitalPortalSignInCode? row, string code, DateTime nowUtc)
		{
			if (code.Length != 6) return (Enter, false);
			if (row == null || row.UsedAt != null) return (Expired, false);
			if (nowUtc >= row.ExpiresAt) return (Expired, false);
			if (row.Tries >= MaxTries) return (Spent, false);
			if (!CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(Hash(code)), System.Text.Encoding.ASCII.GetBytes(row.CodeHash)))
				return (row.Tries + 1 >= MaxTries ? Spent : Wrong, true);
			return null;
		}
	}

	public sealed class HospitalPortalSignInCodeService
	{
		private readonly CrossDbContext _db;
		private readonly IHospitalPortalMailer _mail;
		private readonly ISmsSender _sms;
		/// No SMS provider registered (today): the email path, exactly as before.
		public HospitalPortalSignInCodeService(CrossDbContext db, IHospitalPortalMailer mail, ISmsSender? sms = null) { _db = db; _mail = mail; _sms = sms ?? new NoSmsSender(); }

		/// The setting, read so that a database without SQL-127 behaves as before (no code).
		public async Task<bool> OnAsync(int companyId, CancellationToken ct = default)
		{
			try { return await _db.Set<HospitalPortalSettings>().AsNoTracking().Where(s => s.CompanyId == companyId).Select(s => (bool?)s.SignInCode).FirstOrDefaultAsync(ct) ?? false; }
			catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 207 or 208) { return false; }
		}

		/// After the right password: null = no second step (sign in now); otherwise the ticket and the masked address,
		/// or a refusal when the code could not be sent.
		public async Task<(string? Ticket, string? To, string? Refusal)?> StartAsync(HospitalPortalAccount acc, Func<string, (string Subject, string Html)> mail, DateTime nowUtc, CancellationToken ct = default,
			Func<string, string>? text = null)
		{
			var channel = HospitalPortalCodeRules.Channel(_sms.Configured && text != null, acc.Phone, acc.Email);
			if (!await OnAsync(acc.CompanyId, ct) || channel == null) return null;
			var hourAgo = nowUtc.AddHours(-1);
			if (!HospitalPortalCodeRules.MaySend(await _db.Set<HospitalPortalSignInCode>().CountAsync(c => c.AccountId == acc.ID && c.CreatedAt > hourAgo, ct)))
				return (null, null, HospitalPortalCodeRules.TooMany);
			string code = HospitalPortalCodeRules.NewCode(), ticket = HospitalPortalCodeRules.NewTicket();
			// an older pending code for the same account ends: only the newest one works
			await _db.Set<HospitalPortalSignInCode>().Where(c => c.AccountId == acc.ID && c.UsedAt == null).ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedAt, (DateTime?)nowUtc), ct);
			var row = new HospitalPortalSignInCode { CompanyId = acc.CompanyId, AccountId = acc.ID, TicketHash = HospitalPortalCodeRules.Hash(ticket), CodeHash = HospitalPortalCodeRules.Hash(code),
				CreatedAt = nowUtc, ExpiresAt = nowUtc.AddMinutes(HospitalPortalCodeRules.Minutes) };
			_db.Add(row);
			await _db.SaveChangesAsync(ct);
			bool sent;
			if (channel == HospitalPortalCodeRules.BySms)
			{
				try { sent = (await _sms.SendAsync(HospitalSmsRules.Phone(acc.Phone)!, text!(code), ct)).Ok; } catch (Exception) { sent = false; }
			}
			else { var (subject, html) = mail(code); sent = await _mail.SendAsync(acc.Email!.Trim(), subject, html, ct); }
			if (!sent)
			{
				row.UsedAt = nowUtc; await _db.SaveChangesAsync(ct);
				return (null, null, HospitalPortalCodeRules.NotSent);
			}
			return (ticket, channel == HospitalPortalCodeRules.BySms ? HospitalPortalCodeRules.MaskPhone(acc.Phone!) : HospitalPortalCodeRules.Mask(acc.Email!), null);
		}

		/// The second step: the account whose code this is, or the refusal (the field is the code).
		public async Task<(HospitalPortalAccount? Account, string? Refusal)> FinishAsync(string? ticket, string? code, DateTime nowUtc, CancellationToken ct = default)
		{
			var c = HospitalPortalCodeRules.Clean(code);
			var hash = HospitalPortalCodeRules.Hash(ticket ?? "");
			var row = string.IsNullOrEmpty(ticket) ? null : await _db.Set<HospitalPortalSignInCode>().FirstOrDefaultAsync(x => x.TicketHash == hash, ct);
			if (HospitalPortalCodeRules.Refusal(row, c, nowUtc) is (string why, bool counts))
			{
				if (counts && row != null) { row.Tries++; await _db.SaveChangesAsync(ct); }
				return (null, why);
			}
			row!.UsedAt = nowUtc;
			await _db.SaveChangesAsync(ct);
			var acc = await _db.Set<HospitalPortalAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.ID == row.AccountId && a.Status != HospitalPortalAccountStatus.Disabled, ct);
			return acc == null ? (null, HospitalPortalCodeRules.Expired) : (acc, null);
		}
	}
}
