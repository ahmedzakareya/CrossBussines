using System.Globalization;
using CrossBuy.BL.Comm;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Admin;
using CrossBuy.Models.Context.Hospital;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CrossBuy.BL.Hospital
{
	// ==========================================================================================
	// HOSPITAL — the consultant portal's second sign-in step. The consultant reads whole patient records from abroad, so
	// the company setting that asks the patient portal for a code by email (SQL-127, HospitalPortalSettings.SignInCode)
	// asks the consultant portal too. No table of its own: the code is ASP.NET Identity's email token for the user
	// (bound to the user's security stamp, so a password change ends it), and the browser holds a ticket for the second
	// step, protected by Data Protection: the user id, when it was issued, and a nonce.
	//   · the same rules as the patient portal (HospitalPortalCodeRules): 10 minutes, once, 5 wrong codes end the ticket,
	//     at most 5 codes an hour per user;
	//   · a consultant with no email signs in with the password alone (the hospital adds the email to turn the code on);
	//   · a code that cannot be sent refuses the sign-in: the setting promises a second step, so there is no silent skip.
	// The tries, the hourly count and the spent tickets live in the memory cache: one instance runs, and a restart can
	// only shorten an attacker's window (a new ticket still needs the password, and the password lockout still holds).
	// ==========================================================================================
	public static class HospitalConsultCodeRules
	{
		public const string Purpose = "CrossBuy.Hospital.ConsultSignInCode.v1";

		public static string Ticket(IDataProtector p, string userId, DateTime nowUtc, string nonce) =>
			p.Protect(userId + "|" + nowUtc.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + nonce);

		/// The ticket read back: the user, the nonce, or why it cannot be used now (a ticket that does not read is expired).
		public static (string? UserId, string? Nonce, string? Refusal) Read(IDataProtector p, string? ticket, DateTime nowUtc)
		{
			if (string.IsNullOrWhiteSpace(ticket)) return (null, null, HospitalPortalCodeRules.Expired);
			string plain;
			try { plain = p.Unprotect(ticket); } catch (Exception) { return (null, null, HospitalPortalCodeRules.Expired); }   // forged, garbled or of another key
			var parts = plain.Split('|');
			if (parts.Length != 3 || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)) return (null, null, HospitalPortalCodeRules.Expired);
			var age = nowUtc - new DateTime(ticks, DateTimeKind.Utc);
			if (age < TimeSpan.Zero || age > TimeSpan.FromMinutes(HospitalPortalCodeRules.Minutes)) return (null, null, HospitalPortalCodeRules.Expired);
			return (parts[0], parts[2], null);
		}
	}

	/// The step itself, apart from the database and the user store: what the service does, testable with a memory cache and
	/// a protector. The code is made and checked by the caller (ASP.NET Identity's email token in the service).
	public sealed class HospitalConsultCodeFlow
	{
		private readonly IDataProtector _p;
		private readonly IMemoryCache _cache;
		public HospitalConsultCodeFlow(IDataProtector p, IMemoryCache cache) { _p = p; _cache = cache; }

		private static string SentKey(string userId) => "consult-code-sent:" + userId;
		private static string TriesKey(string nonce) => "consult-code-tries:" + nonce;

		/// After the right password: null = sign in now (the setting off, or no email); a ticket and the masked address =
		/// ask for the code; a refusal = stop.
		public async Task<(string? Ticket, string? To, string? Refusal)?> StartAsync(bool on, string userId, string? email,
			Func<Task<string>> makeCode, Func<string, Task<bool>> send, DateTime nowUtc, Func<string, string>? mask = null)
		{
			if (!on || string.IsNullOrWhiteSpace(email)) return null;
			var sent = _cache.Get<List<DateTime>>(SentKey(userId)) ?? new List<DateTime>();
			sent.RemoveAll(t => t <= nowUtc.AddHours(-1));
			if (!HospitalPortalCodeRules.MaySend(sent.Count)) return (null, null, HospitalPortalCodeRules.TooMany);
			string code;
			try { code = await makeCode(); } catch (Exception) { return (null, null, HospitalPortalCodeRules.NotSent); }
			if (!await send(code)) return (null, null, HospitalPortalCodeRules.NotSent);
			return (Issue(userId, sent, nowUtc), (mask ?? HospitalPortalCodeRules.Mask)(email), null);
		}

		/// sg109: after the right password, for an account that answers with its authenticator app: a ticket and nothing
		/// sent. The same hourly cap, the same ten minutes and the same five tries as a sent code.
		public (string? Ticket, string? Refusal) StartApp(string userId, DateTime nowUtc)
		{
			var sent = _cache.Get<List<DateTime>>(SentKey(userId)) ?? new List<DateTime>();
			sent.RemoveAll(t => t <= nowUtc.AddHours(-1));
			if (!HospitalPortalCodeRules.MaySend(sent.Count)) return (null, HospitalPortalCodeRules.TooMany);
			return (Issue(userId, sent, nowUtc), null);
		}

		/// Whether a ticket is this flow's (it reads under this flow's protector), whatever its age.
		public bool Owns(string? ticket)
		{
			if (string.IsNullOrWhiteSpace(ticket)) return false;
			try { _p.Unprotect(ticket); return true; } catch (Exception) { return false; }
		}

		private string Issue(string userId, List<DateTime> sent, DateTime nowUtc)
		{
			sent.Add(nowUtc); _cache.Set(SentKey(userId), sent, TimeSpan.FromHours(1));
			var nonce = HospitalPortalCodeRules.NewTicket();
			_cache.Set(TriesKey(nonce), 0, TimeSpan.FromMinutes(HospitalPortalCodeRules.Minutes + 1));
			return HospitalConsultCodeRules.Ticket(_p, userId, nowUtc, nonce);
		}

		/// The second step: the user the ticket was given to when the code is right, or why not. A ticket works once.
		public async Task<(string? UserId, string? Refusal)> FinishAsync(string? ticket, string? code, Func<string, string, Task<bool>> verify, DateTime nowUtc)
		{
			var (userId, nonce, why) = HospitalConsultCodeRules.Read(_p, ticket, nowUtc);
			if (why != null) return (null, why);
			// a ticket is good while its count of tries is in the cache: used, ended or forgotten, it is expired
			if (!_cache.TryGetValue(TriesKey(nonce!), out int tries)) return (null, HospitalPortalCodeRules.Expired);
			if (tries >= HospitalPortalCodeRules.MaxTries) return (null, HospitalPortalCodeRules.Spent);
			var clean = HospitalPortalCodeRules.Clean(code);
			if (clean.Length != 6) return (null, HospitalPortalCodeRules.Enter);
			bool ok;
			try { ok = await verify(userId!, clean); } catch (Exception) { ok = false; }
			if (!ok)
			{
				_cache.Set(TriesKey(nonce!), tries + 1, TimeSpan.FromMinutes(HospitalPortalCodeRules.Minutes + 1));
				return (null, tries + 1 >= HospitalPortalCodeRules.MaxTries ? HospitalPortalCodeRules.Spent : HospitalPortalCodeRules.Wrong);
			}
			_cache.Remove(TriesKey(nonce!));
			return (userId, null);
		}
	}

	public sealed class HospitalConsultSignInCodeService
	{
		private readonly CrossDbContext _db;
		private readonly UserManager<Users> _users;
		private readonly HospitalConsultCodeFlow _flow;
		private readonly IHospitalPortalMailer _mailer;
		private readonly ISmsSender _sms;
		/// No SMS provider registered (today): the email path, exactly as before.
		public HospitalConsultSignInCodeService(CrossDbContext db, UserManager<Users> users, IDataProtectionProvider dp, IMemoryCache cache, IHospitalPortalMailer mailer, ISmsSender? sms = null)
		{ _db = db; _users = users; _flow = new HospitalConsultCodeFlow(dp.CreateProtector(HospitalConsultCodeRules.Purpose), cache); _mailer = mailer; _sms = sms ?? new NoSmsSender(); }

		/// Whether the consultant's company asks for the code (the patient portal's setting; off when it cannot be read).
		public async Task<bool> OnAsync(int companyId, CancellationToken ct = default)
		{
			try { return await _db.Set<HospitalPortalSettings>().AsNoTracking().Where(s => s.CompanyId == companyId).Select(s => (bool?)s.SignInCode).FirstOrDefaultAsync(ct) ?? false; }
			catch (Exception) { return false; }
		}

		/// The owner's second review: by text message when a provider is connected and the consultant has a phone, else by
		/// email as before. The code is the same Identity token either way: the channel only carries it.
		public async Task<(string? Ticket, string? To, string? Refusal)?> StartAsync(Users user, int companyId, Func<string, (string Subject, string Html)> mail, DateTime nowUtc, CancellationToken ct = default,
			Func<string, string>? text = null)
		{
			var channel = HospitalPortalCodeRules.Channel(_sms.Configured && text != null, user.PhoneNumber, user.Email);
			if (channel == HospitalPortalCodeRules.BySms)
			{
				var phone = HospitalSmsRules.Phone(user.PhoneNumber)!;
				return await _flow.StartAsync(await OnAsync(companyId, ct), user.Id, phone,
					() => _users.GenerateTwoFactorTokenAsync(user, TokenOptions.DefaultEmailProvider),
					async code => { try { return (await _sms.SendAsync(phone, text!(code), ct)).Ok; } catch (Exception) { return false; } }, nowUtc, HospitalPortalCodeRules.MaskPhone);
			}
			return await _flow.StartAsync(await OnAsync(companyId, ct), user.Id, channel == null ? null : user.Email,
				() => _users.GenerateTwoFactorTokenAsync(user, TokenOptions.DefaultEmailProvider),
				code => { var (subject, html) = mail(code); return _mailer.SendAsync(user.Email!, subject, html, ct); }, nowUtc);
		}

		public async Task<(Users? User, string? Refusal)> FinishAsync(string? ticket, string? code, DateTime nowUtc, CancellationToken ct = default)
		{
			Users? found = null;
			var (userId, why) = await _flow.FinishAsync(ticket, code, async (id, c) =>
			{
				found = await _users.FindByIdAsync(id);
				return found != null && await _users.VerifyTwoFactorTokenAsync(found, TokenOptions.DefaultEmailProvider, c);
			}, nowUtc);
			return userId == null ? (null, why) : (found, null);
		}
	}
}
