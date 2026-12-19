namespace CrossBuy.BL.Platform
{
    // GAPS §21 0.4 — an external (Microsoft / Google) identity is linked to an EXISTING account on e-mail only when the
    // e-mail's domain is one the operator listed in Authentication:AutoLinkDomains. Anybody can hold a personal
    // Microsoft or Google account whose e-mail claims any address; matching on the address alone let such an account
    // take over the employee who owns it. An empty list - the default - links nobody automatically: the administrator
    // links the account, and the provider's own sign-in then succeeds through the stored link.
    public static class ExternalSignInPolicy
    {
        public const string DomainsKey = "Authentication:AutoLinkDomains";

        public static bool MayAutoLink(string? email, IEnumerable<string?>? domains)
        {
            if (string.IsNullOrWhiteSpace(email) || domains == null) return false;
            var at = email.Trim().LastIndexOf('@');
            if (at <= 0 || at == email.Trim().Length - 1) return false;
            var domain = email.Trim()[(at + 1)..];
            return domains.Any(d => !string.IsNullOrWhiteSpace(d)
                && string.Equals(d.Trim().TrimStart('@'), domain, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The configured list: an array section, or one comma/semicolon separated value.</summary>
        public static IReadOnlyList<string> Domains(Microsoft.Extensions.Configuration.IConfiguration config)
        {
            var section = config.GetSection(DomainsKey);
            var list = section.GetChildren().Select(c => c.Value).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).ToList();
            if (list.Count == 0 && !string.IsNullOrWhiteSpace(section.Value))
                list = section.Value.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            return list;
        }
    }
}
