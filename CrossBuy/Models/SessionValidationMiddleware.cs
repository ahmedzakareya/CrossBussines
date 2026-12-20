namespace CrossBuy.Models
{
	public class SessionValidationMiddleware
	{
		private readonly RequestDelegate _next;

		public SessionValidationMiddleware(RequestDelegate next)
		{
			_next = next;
		}

		public async Task InvokeAsync(HttpContext context)
		{
			var path = context.Request.Path.Value?.ToLower() ?? string.Empty;

			// استثناء صفحات تسجيل الدخول والخروج وتغيير اللغة
			// وكذلك واجهات الـ API (الموبايل) لأنها تعتمد على JWT وليس على الجلسة
			// The independent cashier app (/pos/login, /pos/start, /pos/terminal, /pos/order/*, /pos/orders/*,
			// /pos/tables/*, /pos/logout) is gated by its OWN session key ("PosCtx") inside PosAppController —
			// NOT the admin "Employee" gate. (Admin POS setup screens live under /Pos/Setup, ... and stay gated below.)
			bool isCashierApp = path.StartsWith("/pos/login") || path.StartsWith("/pos/start")
				|| path.StartsWith("/pos/terminal") || path.StartsWith("/pos/order") || path.StartsWith("/pos/table") || path.StartsWith("/pos/item") || path.StartsWith("/pos/shift") || path.StartsWith("/pos/offline") || path.StartsWith("/pos/sync")
				|| path.StartsWith("/pos/customer") || path.StartsWith("/pos/delivery") || path.StartsWith("/pos/drivers") || path.StartsWith("/pos/reservation") || path.StartsWith("/pos/kds") || path.StartsWith("/pos/kitchen") || path.StartsWith("/pos/logout");

			// The PUBLIC e-commerce storefront is end-user facing: browse without any login, on its own visitor session
			// (NOT the staff "Employee" gate). Covers the catalog (/Home/Store) + product/category pages (/Store/*).
			bool isStorefront = path == "/home/store" || path.StartsWith("/store");

			// QR SELF-ORDERING guest lane (/order/{token}) — a seated guest with no Employee row, exactly like the
			// storefront and cashier lanes. THIS GRANTS NOTHING: the surface is refused by its OWN control, the opaque
			// table token resolved in SelfOrderController/SelfOrderService (an invalid token answers a "closed" page),
			// and its one mutating endpoint is [AnonymousByDesign]. Without this bypass every guest scan would redirect
			// to the internal staff login.
			bool isSelfOrder = path.StartsWith("/order/") || path == "/order" || path.StartsWith("/t/");

			// HM-0: the INDEPENDENT hypermarket lane at /hyper/pos has its OWN gate (session "HyperCtx") inside
			// HyperPosController — same pattern as the restaurant /pos cashier app. The bypass is granted ONLY to
			// /hyper/pos (StartsWith), NOT to /hyper — the hyper BACK-OFFICE (/hyper) stays behind the Employee gate.
			bool isHyperLane = path.StartsWith("/hyper/pos");

			// 3A-0A: the CLIENT PORTAL lane. An external customer has no Employee row and therefore no
			// employee session blob, so this gate would redirect every portal request to the INTERNAL
			// login - which is how the portal came to be reachable only by someone who was also staff.
			//
			// THIS GRANTS NOTHING. It removes the portal surface from ONE question - does this request
			// carry an employee session - and leaves it refused by its own control, exactly as the
			// cashier app is refused by PosCtx and the hyper lane by HyperCtx. The portal-s control is
			// the dedicated CrossBuy.Portal authentication scheme plus the PortalUser row that
			// PortalContextAccessor demands; neither is reachable from here, and both fail closed.
			//
			// WHY IT IS A PATH TEST AND NOT A PRINCIPAL TEST, which is the thing worth knowing before
			// anyone tries to improve it: this middleware runs BEFORE UseAuthorization, and the portal
			// scheme is NOT the default one, so the portal principal has not been resolved at this point
			// in the pipeline. A bypass conditioned on it would never match, and would fail OPEN into
			// the employee redirect - a portal that silently stops working rather than loudly.
			//
			// The prefixes come from PortalAuthenticationDefaults so the lane and the scheme cannot drift
			// apart by one being edited without the other.
			bool isClientPortal = CrossBuy.Models.Platform.PortalAuthenticationDefaults.SurfacePathPrefixes
				.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal));

			if (!isCashierApp &&
				!isClientPortal &&
				!isHyperLane &&
				!isStorefront &&
				!isSelfOrder &&
				!path.StartsWith("/api") &&
				!path.StartsWith("/swagger") &&
				!path.StartsWith("/hubs") &&
				!path.Contains("/account/login") &&
				!path.Contains("/account/logout") &&
				!path.Contains("/account/setlanguage"))
			{
				// التحقق من وجود جلسة الموظف
				if (string.IsNullOrEmpty(context.Session.GetString("Employee")))
				{
					// "REMEMBER ME" ENDS HERE, and this is where it used to die.
					//
					// Signing in writes TWO independent records: the ASP.NET identity cookie, which
					// PasswordSignInAsync makes PERSISTENT (14 days) when the box is ticked, and this
					// "Employee" blob, which lives in CrossBuy.Session - a session cookie, always, that
					// dies the moment the browser closes. Every page in the product passes this gate, and
					// the gate read only the blob. So the persistent cookie was issued, kept, and sent back
					// correctly for fourteen days, and never once consulted: the user ticked a box that
					// changed nothing they could see.
					//
					// Rebuilding the blob from the identity the request already carries OPENS NO NEW DOOR.
					// A user who did NOT tick the box gets a session-scoped identity cookie too, so it is
					// gone on the next launch and there is nothing here to rebuild from. This can only ever
					// restore what the user asked to have remembered, for as long as that cookie lives.
					if (await TryRestoreFromIdentityAsync(context))
					{
						await _next(context);
						return;
					}
					
					// نحتفظ بالصفحة التي كان عليها المستخدم لنعيده إليها بعد إعادة تسجيل الدخول.
					// نلتقط returnUrl فقط لطلبات الصفحات (GET وغير Ajax) حتى لا نعيد المستخدم
					// إلى نقطة نهاية Ajax/JSON بدلًا من صفحة فعلية.
					var isAjax = context.Request.Headers["X-Requested-With"] == "XMLHttpRequest";
					if (HttpMethods.IsGet(context.Request.Method) && !isAjax)
					{
						var returnUrl = context.Request.Path + context.Request.QueryString;
						context.Response.Redirect("/Account/Login?returnUrl=" + Uri.EscapeDataString(returnUrl));
					}
					else
					{
						context.Response.Redirect("/Account/Login");
					}
					return;
				}

				// GAPS §21 0.6: a session outlives nothing it was built on. At most once a minute the account
				// behind the blob is read again; a disabled user or employee, or a moved security stamp, ends it.
				if (!await StillValidAsync(context))
				{
					context.Response.Redirect("/Account/Login");
					return;
				}

				// GAPS §21 0.10: a session signed in with a temporary password reaches the password screen and nothing
				// else until the password is changed. A page is sent there; any other request is refused.
				if (context.Session.GetString(CrossBuy.BL.Platform.PasswordPolicy.MustChangeSessionKey) == "1"
					&& path != "/account/settings" && path != "/account/changepassword")
				{
					var ajax = context.Request.Headers["X-Requested-With"] == "XMLHttpRequest";
					if (HttpMethods.IsGet(context.Request.Method) && !ajax) context.Response.Redirect("/Account/Settings");
					else context.Response.StatusCode = StatusCodes.Status403Forbidden;
					return;
				}
			}

			await _next(context);
		}

		private static async Task<bool> StillValidAsync(HttpContext context)
		{
			var session = context.Session;
			var now = DateTime.UtcNow;
			if (!CrossBuy.BL.Platform.SessionRecheck.Due(now, session.GetString(CrossBuy.BL.Platform.SessionRecheck.CheckedAtKey))) return true;

			var userId = CrossBuy.BL.Platform.SessionRecheck.UserIdOf(session.GetString("Employee"));
			CrossBuy.BL.Platform.SessionRecheck.Account account;
			var mustChange = false;
			if (userId == null)
				account = new(false, false, false, false, null);   // a blob naming nobody cannot be checked: it ends
			else
			{
				var services = context.RequestServices;
				if (services == null) return true;   // nothing to read the account with: as when the identity services are absent
				var users = services.GetService(typeof(Microsoft.AspNetCore.Identity.UserManager<CrossBuy.Models.Context.Admin.Users>))
					as Microsoft.AspNetCore.Identity.UserManager<CrossBuy.Models.Context.Admin.Users>;
				var db = services.GetService(typeof(CrossBuy.Models.Context.CrossDbContext)) as CrossBuy.Models.Context.CrossDbContext;
				if (users == null || db == null) return true;
				try
				{
					var user = await users.FindByIdAsync(userId);
					// Employee carries no company filter by design (CompanyQueryFilters.DeliberatelyUnfiltered: the company is
					// resolved FROM it), so this reads THIS user's own row whichever company it sits in, with no bypass.
					var employeeActive = user != null && await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(
						db.Employee, e => e.UserId == userId && e.IsActive);
					account = new(user != null, user?.IsActive == true, user?.IsEndUser == true, employeeActive, user?.SecurityStamp);
					// GAPS §21 0.10: the must-change mark is read with the account, so a session restored from a
					// remembered cookie is held at the password screen like a fresh sign-in.
					mustChange = user != null && (await users.GetClaimsAsync(user)).Any(c => c.Type == CrossBuy.BL.Platform.PasswordPolicy.MustChangeClaim);
				}
				catch
				{
					// A database that cannot be reached is not an authorization decision; the next request asks again.
					return true;
				}
			}

			var recorded = userId == null ? null
				: CrossBuy.BL.Platform.SessionRecheck.StampFor(session.GetString(CrossBuy.BL.Platform.SessionRecheck.StampKey), userId);
			var outcome = CrossBuy.BL.Platform.SessionRecheck.Decide(account, recorded);
			if (outcome == CrossBuy.BL.Platform.SessionRecheck.Outcome.End)
			{
				// Only the staff keys: a cashier lane in the same browser keeps its own state.
				session.Remove("Employee");
				session.Remove(CrossBuy.BL.Platform.SessionRecheck.CheckedAtKey);
				session.Remove(CrossBuy.BL.Platform.SessionRecheck.StampKey);
				if (context.User?.Identity?.IsAuthenticated == true
					&& context.RequestServices.GetService(typeof(Microsoft.AspNetCore.Identity.SignInManager<CrossBuy.Models.Context.Admin.Users>))
						is Microsoft.AspNetCore.Identity.SignInManager<CrossBuy.Models.Context.Admin.Users> signIn)
					await signIn.SignOutAsync();
				return false;
			}
			if (mustChange) session.SetString(CrossBuy.BL.Platform.PasswordPolicy.MustChangeSessionKey, "1");
			else session.Remove(CrossBuy.BL.Platform.PasswordPolicy.MustChangeSessionKey);
			if (recorded == null)
				session.SetString(CrossBuy.BL.Platform.SessionRecheck.StampKey, CrossBuy.BL.Platform.SessionRecheck.Pack(userId!, account.Stamp));
			session.SetString(CrossBuy.BL.Platform.SessionRecheck.CheckedAtKey, now.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
			return true;
		}

		// Rebuild the session blob for a request that is already authenticated.
		//
		// IT IS BUILT THE SAME WAY THE LOGIN BUILDS IT - IEmployeeService.GetEmployeeByUserIdAsync,
		// serialized whole - because a second, differently-shaped blob is a bug waiting to happen:
		// every access service in the product deserializes this string and would silently read
		// nulls out of a hand-rolled one.
		//
		// FAIL CLOSED. A fourteen-day-old cookie must not outlive the account it names, so the
		// same two conditions the login enforces are re-checked here: the user is still active and
		// still an end user, and an employee row still exists. Any of them failing leaves the blob
		// empty and the caller redirects to the login page exactly as before.
		private static async Task<bool> TryRestoreFromIdentityAsync(HttpContext context)
		{
			if (context.User?.Identity?.IsAuthenticated != true) { return false; }

			var userId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
			if (string.IsNullOrEmpty(userId)) { return false; }

			// This middleware is a SINGLETON, so every scoped service has to come from the request.
			var services = context.RequestServices;
			var users = services.GetService(typeof(Microsoft.AspNetCore.Identity.UserManager<CrossBuy.Models.Context.Admin.Users>))
				as Microsoft.AspNetCore.Identity.UserManager<CrossBuy.Models.Context.Admin.Users>;
			var employees = services.GetService(typeof(CrossBuy.BL.IEmployeeService)) as CrossBuy.BL.IEmployeeService;
			if (users == null || employees == null) { return false; }

			try
			{
				var user = await users.FindByIdAsync(userId);
				if (user == null || !user.IsActive || !user.IsEndUser) { return false; }

				var employee = await employees.GetEmployeeByUserIdAsync(userId);
				if (employee == null) { return false; }

				context.Session.SetString("Employee",
					System.Text.Json.JsonSerializer.Serialize(employee));
				return true;
			}
			catch
			{
				// A database that cannot be reached is not an authorization decision. Refusing to
				// restore sends the user to the login page, which is the same answer they got before.
				return false;
			}
		}

	}

}
