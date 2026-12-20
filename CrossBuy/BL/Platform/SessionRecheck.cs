namespace CrossBuy.BL.Platform
{
    // GAPS §21 0.6 — a disabled user kept the web session. The staff gate (SessionValidationMiddleware) checked only
    // that the "Employee" blob existed, so an account disabled, an employee deactivated or a password changed went on
    // working for up to the 8-hour sliding session. The gate now re-reads the account at most once a minute per
    // session and ends the session when any of these no longer holds:
    //   · the Identity user exists, is active and is an end user (the login's own two gates);
    //   · an ACTIVE employee row still carries this user;
    //   · the security stamp is the one the session first saw - a password change, or the administrator's
    //     "sign out everywhere" (UserManager.UpdateSecurityStampAsync), moves it.
    // The decision is pure so it is tested without a host; the middleware supplies the facts.
    public static class SessionRecheck
    {
        public const string CheckedAtKey = "EmpCheckedAt";
        public const string StampKey = "EmpStamp";
        public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

        public enum Outcome { Recent, Valid, End }

        public sealed record Account(bool Exists, bool IsActive, bool IsEndUser, bool EmployeeActive, string? Stamp);

        /// <summary>Is a database read due for this session now?</summary>
        public static bool Due(DateTime nowUtc, string? checkedAtTicks)
            => !long.TryParse(checkedAtTicks, out var t) || t <= 0 || nowUtc.Ticks - t >= Interval.Ticks || t > nowUtc.Ticks;

        public static Outcome Decide(Account account, string? sessionStamp)
        {
            if (!account.Exists || !account.IsActive || !account.IsEndUser || !account.EmployeeActive) return Outcome.End;
            // The first check of a session records the stamp; a later different stamp ends it.
            if (sessionStamp != null && !string.Equals(sessionStamp, account.Stamp ?? "", StringComparison.Ordinal))
                return Outcome.End;
            return Outcome.Valid;
        }

        /// <summary>
        /// The stamp is stored with the user it belongs to ("userId|stamp"), so a different user signing in through
        /// the same browser session is never measured against the previous user's stamp.
        /// </summary>
        public static string Pack(string userId, string? stamp) => userId + "|" + (stamp ?? "");

        /// <summary>The stamp recorded for THIS user, or null when none was recorded for him.</summary>
        public static string? StampFor(string? packed, string userId)
        {
            if (string.IsNullOrEmpty(packed)) return null;
            var bar = packed.IndexOf('|');
            if (bar < 0 || !string.Equals(packed[..bar], userId, StringComparison.Ordinal)) return null;
            return packed[(bar + 1)..];
        }

        /// <summary>The user id inside the session blob, or null when the blob carries none.</summary>
        public static string? UserIdOf(string? employeeJson)
        {
            if (string.IsNullOrWhiteSpace(employeeJson)) return null;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(employeeJson);
                // a blob that is not an object (a bare number, a string, an array) names nobody: the session ends,
                // it does not throw a 500 out of the middleware
                if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
                foreach (var p in doc.RootElement.EnumerateObject())
                    if (string.Equals(p.Name, "UserId", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == System.Text.Json.JsonValueKind.String)
                        return string.IsNullOrWhiteSpace(p.Value.GetString()) ? null : p.Value.GetString();
            }
            catch (System.Text.Json.JsonException) { }
            return null;
        }
    }
}
