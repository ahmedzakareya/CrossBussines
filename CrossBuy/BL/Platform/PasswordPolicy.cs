using System.Security.Cryptography;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models.Context.Admin;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;

namespace CrossBuy.BL.Platform
{
    // GAPS §21 0.10 — the password rule, after NIST SP 800-63B-4 (single factor):
    //   · LENGTH, not composition: 15 characters by default ("Security:Passwords:MinimumLength", never below 8),
    //     at most 128; no "one digit, one capital, one symbol" rule, which only produces Admin@123;
    //   · a blocklist: the passwords every guessing list starts with, the product's own name, one character or a
    //     short run repeated, and the user's own name or mailbox. The list ships with the product: no lookup leaves
    //     the server (no external service, owner rule);
    //   · a temporary password is random (16 characters, no look-alikes) and must be changed at the first sign-in:
    //     the user carries MustChangeClaim until the change, and the session gate lets such a session reach only the
    //     password screen.
    // The rule applies when a password is SET (created, changed, reset); a password already in use keeps working.
    public static class PasswordPolicy
    {
        public const string SettingKey = "Security:Passwords:MinimumLength";
        public const int DefaultMinimum = 15, Floor = 8, Maximum = 128;
        public const string MustChangeClaim = "cb_must_change_password";
        public const string MustChangeSessionKey = "PwMustChange";
        public const string AuditCategory = "PasswordReset";

        public static int MinimumLength(IConfiguration? config)
        {
            var raw = config?[SettingKey];
            return int.TryParse(raw, out var n) ? Math.Clamp(n, Floor, 64) : DefaultMinimum;
        }

        private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
        {
            "password", "passw0rd", "p@ssw0rd", "p@ssword", "password1", "password123", "password1234", "passwordpassword",
            "123456", "1234567", "12345678", "123456789", "1234567890", "12345678910", "123456789012", "1234567890123",
            "12345678901234", "123456789012345", "1234567890123456", "123123123123123", "111111111111111", "000000000000000",
            "987654321", "9876543210", "0987654321", "147258369", "qwerty", "qwerty123", "qwertyuiop", "qwertyuiopasdfg",
            "qwertyuiopasdfgh", "1q2w3e4r5t6y7u8i", "1qaz2wsx3edc4rfv", "1q2w3e4r5t", "zaq12wsxcde34rfv", "asdfghjkl",
            "asdfghjklzxcvbn", "zxcvbnm", "iloveyou", "iloveyouiloveyou", "letmein", "letmeinletmein", "welcome",
            "welcome123", "welcome@123", "welcome1234567", "admin", "admin123", "admin@123", "admin@1234", "administrator",
            "administrator1", "changeme", "changeme123", "changemechangeme", "default", "monkey", "dragon", "football",
            "baseball", "superman", "sunshine", "princess", "trustno1", "master", "secret", "abc123", "abcdefghijklmno",
            "abcdefghijklmnop", "abcdefg123456789", "qazwsxedcrfvtgb", "pakistan", "egypt123", "kuwait123", "saudi123",
            "mohamed", "mohammed", "muhammad", "ahmed", "allah", "bismillah", "alhamdulillah", "test", "test1234",
            "testtesttesttest", "user", "user1234", "guest", "guest1234", "login", "login1234", "company", "company123",
        };

        private static readonly string[] ProductWords = { "univora", "crossbuy", "crossbusiness", "cross business", "cross buy" };

        /// <summary>Null when the password may be set; otherwise the refusal in three languages.</summary>
        public static AskText? Refusal(string? password, string? userName, string? email, int minimum)
        {
            var p = password ?? "";
            if (p.Length < minimum)
                return AskText.Of($"كلمة المرور قصيرة: {minimum} حرفًا على الأقل. تصلح عبارة من عدة كلمات يسهل تذكّرها.",
                                  $"The password is too short: at least {minimum} characters. A phrase of several words you can remember works well.",
                                  $"Le mot de passe est trop court : {minimum} caractères au moins. Une phrase de plusieurs mots fait l'affaire.");
            if (p.Length > Maximum)
                return AskText.Of($"كلمة المرور أطول من {Maximum} حرفًا.", $"The password is longer than {Maximum} characters.", $"Le mot de passe dépasse {Maximum} caractères.");

            var lower = p.ToLowerInvariant();
            var bare = lower.Trim();
            if (Common.Contains(bare) || IsRepetition(bare) || ProductWords.Any(w => lower.Contains(w)))
                return AskText.Of("هذه كلمة مرور شائعة يجرّبها المخترقون أولًا؛ اختر غيرها.",
                                  "This is a common password that attackers try first; choose another.",
                                  "Ce mot de passe est courant et figure en tête des listes d'attaque ; choisissez-en un autre.");

            foreach (var own in OwnNames(userName, email))
                if (lower.Contains(own))
                    return AskText.Of("لا تحتوي كلمة المرور على اسم المستخدم أو البريد.",
                                      "The password must not contain the user name or the e-mail address.",
                                      "Le mot de passe ne doit pas contenir le nom d'utilisateur ni l'adresse e-mail.");
            return null;
        }

        /// <summary>One character, or a run of up to four, repeated to fill the password ("aaaa…", "abcabc…", "1212…").</summary>
        public static bool IsRepetition(string s)
        {
            if (s.Length < 2) return true;
            for (var run = 1; run <= 4 && run < s.Length; run++)
            {
                var ok = true;
                for (var i = run; i < s.Length && ok; i++) ok = s[i] == s[i % run];
                if (ok) return true;
            }
            // a plain ascending or descending run of digits or letters ("123456789012345", "abcdefghijklmno")
            var asc = true; var desc = true;
            for (var i = 1; i < s.Length; i++)
            {
                var d = s[i] - s[i - 1];
                if (d != 1 && !(s[i] == '0' && s[i - 1] == '9')) asc = false;
                if (d != -1 && !(s[i] == '9' && s[i - 1] == '0')) desc = false;
            }
            return asc || desc;
        }

        private static IEnumerable<string> OwnNames(string? userName, string? email)
        {
            foreach (var raw in new[] { userName, email })
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var v = raw.Trim().ToLowerInvariant();
                var at = v.IndexOf('@');
                var local = at > 0 ? v[..at] : v;
                if (local.Length >= 4) yield return local;
            }
        }

        // No 0/O, 1/l/I: a temporary password is read off a screen and typed.
        private const string Alphabet = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";

        /// <summary>A random 16-character temporary password, in four groups of four for reading aloud.</summary>
        public static string Temporary()
        {
            var chars = new char[19];
            for (var i = 0; i < 19; i++)
                chars[i] = (i % 5 == 4) ? '-' : Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            return new string(chars);
        }
    }

    /// <summary>The rule above as an Identity validator, so every password Identity sets passes it.</summary>
    public sealed class CrossBuyPasswordValidator : IPasswordValidator<Users>
    {
        private readonly IConfiguration _config;
        public CrossBuyPasswordValidator(IConfiguration config) => _config = config;

        public Task<IdentityResult> ValidateAsync(UserManager<Users> manager, Users user, string? password)
        {
            var refusal = PasswordPolicy.Refusal(password, user?.UserName, user?.Email, PasswordPolicy.MinimumLength(_config));
            return Task.FromResult(refusal == null
                ? IdentityResult.Success
                : IdentityResult.Failed(new IdentityError { Code = "CrossBuyPasswordPolicy", Description = refusal.ForCulture(System.Globalization.CultureInfo.CurrentUICulture) }));
        }
    }
}
