using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace CrossBuy.BL.Platform
{
    // GAPS §21 0.5 — a mobile token lived 7 days and nothing could take it back: validation checked the signature and
    // the expiry, never the account. Every token now carries a digest of the user's security stamp, and every request
    // that presents one re-reads the account: the user exists, is active and is an end user, an ACTIVE employee row
    // carries him, and the stamp digest still matches. Disabling the user or the employee, a password change, or
    // UserManager.UpdateSecurityStampAsync ("sign out everywhere") therefore ends every token at once.
    // A token issued before this change carries no digest and is refused: the user signs in once more.
    public static class MobileTokenCheck
    {
        public const string StampClaim = "cb_stamp";

        /// <summary>A digest, not the stamp itself: the token travels and can land in a log.</summary>
        public static string Digest(string? securityStamp)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(securityStamp ?? ""));
            return Convert.ToHexString(bytes, 0, 16);
        }

        public static string? UserIdOf(ClaimsPrincipal? principal)
            => principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value
               ?? principal?.FindFirst("sub")?.Value;

        /// <summary>null when the token may be used; otherwise why it is refused.</summary>
        public static string? Refusal(string? tokenStampDigest, bool userExists, bool isActive, bool isEndUser,
            bool employeeActive, string? currentStamp)
        {
            if (!userExists || !isActive || !isEndUser) return "account disabled";
            if (!employeeActive) return "employee inactive";
            if (string.IsNullOrEmpty(tokenStampDigest)) return "token predates revocation; sign in again";
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(tokenStampDigest), Encoding.ASCII.GetBytes(Digest(currentStamp))))
                return "token revoked";
            return null;
        }
    }
}
