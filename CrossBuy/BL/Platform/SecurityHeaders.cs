using Microsoft.AspNetCore.Http;

namespace CrossBuy.BL.Platform
{
    // GAPS §21 0.8 — headers every response carries unless the endpoint set its own:
    //   · X-Content-Type-Options: nosniff - a browser never guesses a script out of an upload;
    //   · Referrer-Policy: strict-origin-when-cross-origin - a record's URL never leaves in a Referer;
    //   · X-Frame-Options: SAMEORIGIN - nobody frames a staff screen to click through it. NOT added when the
    //     response states its own frame policy (Content-Security-Policy frame-ancestors): the public web forms
    //     and the inbox widget are embedded by other sites on purpose and say so themselves.
    // No Content-Security-Policy is imposed here: the screens carry inline scripts, and a policy that breaks
    // them is worse than none until they are inventoried.
    public static class SecurityHeaders
    {
        public static void Apply(IHeaderDictionary headers)
        {
            if (!headers.ContainsKey("X-Content-Type-Options")) headers["X-Content-Type-Options"] = "nosniff";
            if (!headers.ContainsKey("Referrer-Policy")) headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            var csp = headers["Content-Security-Policy"].ToString();
            if (!headers.ContainsKey("X-Frame-Options") && csp.IndexOf("frame-ancestors", StringComparison.OrdinalIgnoreCase) < 0)
                headers["X-Frame-Options"] = "SAMEORIGIN";
        }
    }
}
