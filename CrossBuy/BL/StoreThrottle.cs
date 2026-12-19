using Microsoft.AspNetCore.Http;

namespace CrossBuy.BL
{
	// GAPS §22 0.6 — the anonymous storefront pages (/Store/..., /Home/Store) are open to anyone and read the catalogue on
	// every hit, so each client address may ask for them at most PermitPerMinute times a minute; past that it gets 429.
	// Staff screens, the APIs and static files are untouched by this rule.
	public static class StoreThrottle
	{
		public const int PermitPerMinute = 120;

		public static bool Applies(PathString path) =>
			path.StartsWithSegments("/Store", StringComparison.OrdinalIgnoreCase)
			|| path.StartsWithSegments("/Home/Store", StringComparison.OrdinalIgnoreCase);
	}
}
