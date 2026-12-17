using System.Collections.Concurrent;

namespace CrossBuy.BL.Platform
{
    // =====================================================================================
    // SIGN-IN THROTTLE (§21 PHASE 0.1).
    //
    // The staff web sign-in called PasswordSignInAsync(..., lockoutOnFailure: false) and the mobile
    // api/auth/login called CheckPasswordAsync, which never counts a failure: guessing was unlimited
    // through both doors. Identity lockout now counts failures for real accounts, and this throttle sits
    // IN FRONT of both doors for every name typed, real or not.
    //
    // Why both: a lockout that exists only for real accounts answers differently for a real name than for
    // an invented one, which tells an attacker which names exist. The throttle trips on the same count
    // for any name, so the "too many attempts" answer arrives at the same moment either way.
    //
    //   per name : 5 failures within 15 minutes -> refused for 15 minutes
    //   per IP   : 30 failures within 15 minutes -> refused for 15 minutes (spraying many names)
    //
    // In memory, by design: one app instance (the house rule), and Identity's own lockout survives a
    // restart for real accounts. A success clears the name's count, never the IP's.
    // =====================================================================================
    public sealed class SignInThrottle
    {
        public const int MaxFailuresPerName = 5;
        public const int MaxFailuresPerIp = 30;
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

        public static readonly SignInThrottle Shared = new(() => DateTime.UtcNow);

        private readonly Func<DateTime> _now;
        private readonly ConcurrentDictionary<string, Counter> _counters = new(StringComparer.Ordinal);

        public SignInThrottle(Func<DateTime> now) { _now = now; }

        private sealed class Counter
        {
            public int Failures;
            public DateTime WindowStart;
            public DateTime BlockedUntil;
        }

        public static string NameKey(string? userName) => "n:" + (userName ?? "").Trim().ToUpperInvariant();
        public static string IpKey(string? ip) => "i:" + (ip ?? "");

        public bool IsBlocked(string? userName, string? ip)
        {
            var now = _now();
            return Blocked(NameKey(userName), now) || Blocked(IpKey(ip), now);
        }

        public void RecordFailure(string? userName, string? ip)
        {
            var now = _now();
            Bump(NameKey(userName), MaxFailuresPerName, now);
            Bump(IpKey(ip), MaxFailuresPerIp, now);
            if (_counters.Count > SweepAbove) Sweep(now);
        }

        // How many names and addresses are being counted now; bounded by the sweep (tests read it).
        public int TrackedKeys => _counters.Count;
        public const int SweepAbove = 50_000;

        public void RecordSuccess(string? userName) => _counters.TryRemove(NameKey(userName), out _);

        private bool Blocked(string key, DateTime now) =>
            _counters.TryGetValue(key, out var c) && c.BlockedUntil > now;

        private void Bump(string key, int max, DateTime now)
        {
            var c = _counters.GetOrAdd(key, _ => new Counter { WindowStart = now });
            lock (c)
            {
                if (now - c.WindowStart > Window) { c.Failures = 0; c.WindowStart = now; }
                c.Failures++;
                if (c.Failures >= max) c.BlockedUntil = now + Window;
            }
        }

        private void Sweep(DateTime now)
        {
            foreach (var kv in _counters)
                if (kv.Value.BlockedUntil <= now && now - kv.Value.WindowStart > Window)
                    _counters.TryRemove(kv.Key, out _);
        }

        // The answer for a throttled or locked-out sign-in, in the request's UI culture.
        public static string Message() =>
            CrossBuy.Resources.SharedResources.ResourceManager.GetString("SignInThrottled",
                System.Globalization.CultureInfo.CurrentUICulture)
            ?? "Too many sign-in attempts. Try again in 15 minutes.";
    }
}
