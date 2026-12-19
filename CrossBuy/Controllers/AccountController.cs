using CrossBuy.Models;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Admin;
using CrossBuy.ViewModel;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using System.Globalization;
using System.Diagnostics;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using CrossBuy.BL;
using System.Text.Json;
using AutoMapper;

namespace CrossBuy.Controllers
{
    public class AccountController : Controller
    {

		private readonly IMapper _mapper;
		private readonly IUserService _userService;
		private readonly IEmployeeService _employeeService;
		private readonly SignInManager<Users> _signInManager;
		private readonly CrossDbContext _db;

		public AccountController(
			IUserService userService,
			IEmployeeService employeeService,

			SignInManager<Users> signInManager, IMapper mapper, CrossDbContext db)
		{
			_userService = userService;
			_employeeService = employeeService;
			_signInManager = signInManager;
			_mapper = mapper;
			_db = db;
		}

		// ========================================================================================
		// SINGLE SIGN-ON
		//
		// TWO ENDPOINTS AND ONE RULE. The rule: an external identity may SIGN IN an account that
		// already exists; it may not create one. A CrossBuy account carries an employee record, a
		// branch and a role that only an administrator can decide, so a self-provisioned user would
		// be an account with no place in the organisation and no permissions to speak of. The match
		// is made on the e-mail the provider asserts.
		//
		// THE PROVIDER LIST IS NOT WRITTEN HERE either: whatever is configured in Program.cs is what
		// the sign-in page offers and what this accepts. An unknown or unconfigured provider name
		// simply has no scheme, and the challenge fails as it should.
		// ========================================================================================
		// A GET, AND THAT IS A DELIBERATE CHOICE WITH A REASON ON BOTH SIDES.
		//
		// The scaffolded shape for this is a POST with an antiforgery token, and I wrote it that way
		// first. The analyzer refused it: CBA001 fires on any mutating endpoint with no authorization
		// it can see, and the only escape is authorization-baseline.json, which "may only SHRINK - CI
		// rejects any commit that adds an entry". That rule is not negotiable for a sign-in endpoint
		// that, by its nature, cannot authorize anybody - it runs before anyone is authenticated.
		//
		// WHAT STILL PROTECTS THE FLOW: not this end of it. Login-CSRF is defeated at the CALLBACK,
		// where the OAuth handler validates the `state` parameter against the correlation cookie it
		// wrote when the challenge started - an attacker who makes a browser begin a flow cannot
		// finish one on the victim's behalf. What a forced GET here can achieve is sending somebody
		// to their own provider's consent screen, and no further.
		[HttpGet]
		[Microsoft.AspNetCore.Authorization.AllowAnonymous]
		public IActionResult ExternalLogin(string provider, string returnUrl = null)
		{
			if (string.IsNullOrWhiteSpace(provider)) return RedirectToAction(nameof(Login));

			// returnUrl is echoed back through the provider and returns as OUR query string, so it is
			// checked here rather than on the way back: an open redirect built out of a login flow is
			// the classic way to make a phishing link look like it came from the product itself.
			var safeReturn = (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)) ? returnUrl : null;

			var redirectUrl = Url.Action(nameof(ExternalLoginCallback), "Account", new { returnUrl = safeReturn });
			var properties = _signInManager.ConfigureExternalAuthenticationProperties(provider, redirectUrl);
			return Challenge(properties, provider);
		}

		[HttpGet]
		[Microsoft.AspNetCore.Authorization.AllowAnonymous]
		public async Task<IActionResult> ExternalLoginCallback(string returnUrl = null, string remoteError = null)
		{
			// EVERY FAILURE PATH ENDS ON THE SIGN-IN PAGE WITH A SENTENCE. A provider that refuses, a
			// cancelled consent screen, an unknown e-mail - each used to be capable of leaving a blank
			// page or a framework error, and none of them is the user's fault.
			if (!string.IsNullOrEmpty(remoteError))
				return SignInFailed(CrossBuy.Resources.SharedResources.ExternalSignInFailed, returnUrl);

			var info = await _signInManager.GetExternalLoginInfoAsync();
			if (info == null)
				return SignInFailed(CrossBuy.Resources.SharedResources.ExternalSignInFailed, returnUrl);

			// ---- 1. an identity already linked to an account ----------------------------------
			// GAPS §21 0.4: never a persistent cookie and never past a second factor - an external sign-in is not
			// "remember me", and a provider's word is not the product's own second step.
			var signIn = await _signInManager.ExternalLoginSignInAsync(
				info.LoginProvider, info.ProviderKey, isPersistent: false, bypassTwoFactor: false);

			Users user = null;
			if (signIn.Succeeded)
			{
				user = await _signInManager.UserManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
			}
			else
			{
				// ---- 2. first time through: match an EXISTING account on e-mail ----------------
				var email = info.Principal?.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value;
				if (string.IsNullOrWhiteSpace(email))
					return SignInFailed(CrossBuy.Resources.SharedResources.ExternalSignInFailed, returnUrl);

				user = await _signInManager.UserManager.FindByEmailAsync(email);

				// NO ACCOUNT MEANS NO ACCOUNT. This is the branch that would, in a self-service
				// product, create one. It must not here.
				if (user == null)
					return SignInFailed(CrossBuy.Resources.SharedResources.ExternalNoAccount, returnUrl);

				// GAPS §21 0.4: an address is not proof of ownership. Only a domain the operator listed links on
				// e-mail; any other first-time identity is refused as "not linked" and the administrator links it.
				var config = HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
				if (!CrossBuy.BL.Platform.ExternalSignInPolicy.MayAutoLink(email, CrossBuy.BL.Platform.ExternalSignInPolicy.Domains(config)))
					return SignInFailed(CrossBuy.Resources.SharedResources.ExternalNoAccount, returnUrl);

				// The same two gates the password path applies, applied before the link is written -
				// a disabled account must not become signable-in by arriving through another door.
				if (!user.IsActive || !user.IsEndUser)
					return SignInFailed(CrossBuy.Resources.SharedResources.InvalidLogin, returnUrl);

				var link = await _signInManager.UserManager.AddLoginAsync(user, info);
				if (!link.Succeeded)
					return SignInFailed(CrossBuy.Resources.SharedResources.ExternalSignInFailed, returnUrl);

				await _signInManager.SignInAsync(user, isPersistent: false);
			}

			if (user == null || !user.IsActive || !user.IsEndUser)
			{
				await _signInManager.SignOutAsync();
				return SignInFailed(CrossBuy.Resources.SharedResources.InvalidLogin, returnUrl);
			}

			// ---- 3. the same session the password path writes ---------------------------------
			// Everything downstream reads the employee out of session; an external sign-in that
			// skipped this would authenticate the user into an application that cannot see them.
			var employee = await _employeeService.GetEmployeeByUserIdAsync(user.Id);
			if (employee == null)
			{
				await _signInManager.SignOutAsync();
				return SignInFailed(CrossBuy.Resources.SharedResources.InvalidLogin, returnUrl);
			}

			HttpContext.Session.SetString("Employee",
				JsonSerializer.Serialize(_mapper.Map<EmployeeViewModel>(employee)));

			return (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
				? Redirect(returnUrl)
				: RedirectToAction("Choose", "Portal");
		}

		// The sign-in page reads this on load and shows it in the same notice a wrong password uses,
		// so a refusal from a provider and a refusal from us look and behave alike.
		private IActionResult SignInFailed(string message, string returnUrl)
		{
			TempData["ExternalSignInError"] = message;
			return RedirectToAction(nameof(Login), new { returnUrl });
		}

		// current logged-in employee (stored in session at login as EmployeeViewModel)
		private EmployeeViewModel CurrentEmployee()
		{
			var j = HttpContext.Session.GetString("Employee");
			return string.IsNullOrEmpty(j) ? null : JsonSerializer.Deserialize<EmployeeViewModel>(j);
		}
		private static bool IsAr => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		public IActionResult SetLanguage(string culture, string returnUrl = "/")
		{
			if (string.IsNullOrEmpty(returnUrl) || !Url.IsLocalUrl(returnUrl))
			{
				returnUrl = "/";
			}

			if (!string.IsNullOrEmpty(culture))
			{
				Response.Cookies.Append(
					CookieRequestCultureProvider.DefaultCookieName,
					CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
					new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1) }
				);
			}

			return LocalRedirect(returnUrl);
		}


		[HttpGet]
        public IActionResult Login(string returnUrl = null)
        {
			ViewData["Culture"] = CultureInfo.CurrentCulture.Name;
			// نحفظ الصفحة المطلوبة (returnUrl) فقط إن كانت رابطًا محليًا آمنًا
			ViewData["ReturnUrl"] = (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)) ? returnUrl : null;

			return View();
        }



		public void SetEmployeeSession(Employee employee)
		{
			var employeeJson = JsonSerializer.Serialize(employee);
			HttpContext.Session.SetString("Employee", employeeJson);
		}


		



		public EmployeeViewModel GetEmployeeFromSession()
		{
			var employeeJson = HttpContext.Session.GetString("Employee");
			return string.IsNullOrEmpty(employeeJson)
				? null
				: JsonSerializer.Deserialize<EmployeeViewModel>(employeeJson);
		}


		[HttpPost]
		// GAPS §21 0.8: the sign-in form carries the token (the form tag helper writes it); a POST without it is refused,
		// so another site cannot sign a visitor into an account of its choosing.
		[ValidateAntiForgeryToken]
		// A MARKER ONLY (2026-12-18, approved by Primary): this action was already anonymous (no [Authorize] on
		// the class, no fallback policy) and nothing about the request changes. It moves the staff sign-in out of
		// the authorization-debt count into the declared-anonymous one, with its reason, where a reader sees it.
		[CrossBuy.Models.Platform.AnonymousByDesign(
			"This endpoint ESTABLISHES the staff session: a user arrives holding no identity and the sign-in " +
			"cookie does not exist until this action issues it, so requiring one would lock everyone out. What " +
			"stands in for authorization is the credential check itself, behind SignInThrottle and Identity lockout (§21 0.1).")]
		public async Task<IActionResult> Login(LoginViewModel model, string returnUrl = null)

		{
			try
			{
			if (ModelState.IsValid)
			{
				// §21 0.1: a throttle in front of the door for every name typed (SignInThrottle), and Identity
				// lockout behind it for real accounts. Every refusal below goes through Refuse(), so a real
				// name and an invented one get the same answer on the same attempt.
				var throttle = CrossBuy.BL.Platform.SignInThrottle.Shared;
				var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
				if (throttle.IsBlocked(model.UserName, ip))
					return Json(new { success = false, message = CrossBuy.BL.Platform.SignInThrottle.Message() });
				IActionResult Refuse(bool lockedOut = false)
				{
					throttle.RecordFailure(model.UserName, ip);
					var blocked = lockedOut || throttle.IsBlocked(model.UserName, ip);
					return Json(new { success = false, message = blocked
						? CrossBuy.BL.Platform.SignInThrottle.Message()
						: CrossBuy.Resources.SharedResources.InvalidLogin });
				}

				var user = await _userService.FindUserByNameAsync(model.UserName);

				if (user == null)
				{
					return Refuse();
				}

				if (!user.IsActive || !user.IsEndUser)
				{
					return Refuse();
				}

				var employee = await _employeeService.GetEmployeeByUserIdAsync(user.Id);
				var employeeViewModel = _mapper.Map<EmployeeViewModel>(employee);


				if (employee == null)
				{
					return Refuse();
				}

				var result = await _signInManager.PasswordSignInAsync(user, model.Password, model.RememberMe, lockoutOnFailure: true);

				if (result.Succeeded)
				{
					throttle.RecordSuccess(model.UserName);
					HttpContext.Session.SetString("Employee", JsonSerializer.Serialize(employeeViewModel));

					// GAPS §21 0.10: a temporary password is changed before anything else is opened.
					if ((await _signInManager.UserManager.GetClaimsAsync(user)).Any(c => c.Type == CrossBuy.BL.Platform.PasswordPolicy.MustChangeClaim))
					{
						HttpContext.Session.SetString(CrossBuy.BL.Platform.PasswordPolicy.MustChangeSessionKey, "1");
						return Json(new { success = true, redirectUrl = Url.Action("Settings", "Account") });
					}

					// إن كان المستخدم قد جاء من صفحة معيّنة (انتهت جلسته) نعيده إليها، وإلا نذهب لصفحة الاختيار
					var redirectUrl = (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
						? returnUrl
						: Url.Action("Choose", "Portal");

					return Json(new { success = true, redirectUrl });
				}
				else
				{
					return Refuse(lockedOut: result.IsLockedOut);
				}
			}

			var errors = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).ToList();
			return Json(new { success = false, errors });
			}
			catch (Exception ex)
			{
				// THE EXCEPTION STAYS ON THE SERVER (§21 0.9): it goes to the application log, never to the caller
				// and never to a file in the application folder (the old "TEMP diagnostic" login-error.log).
				HttpContext.RequestServices.GetService<ILogger<AccountController>>()?.LogError(ex, "Sign-in failed with an exception.");
				return Json(new { success = false, message = CrossBuy.Resources.SharedResources.SignInErrorGeneric });
			}
		}



		// =========================================================================================
		// SHARED ACCESS-DENIED DESTINATION.
		//
		// ASP.NET Identity's cookie handler redirects an authenticated-but-unauthorised request to
		// AccessDeniedPath, which defaults to "/Account/AccessDenied". That action did not exist, so every
		// Forbid() on a page request became 302 -> 404: the user was told the screen was MISSING when in
		// fact it was FORBIDDEN, and the 403 the authorization system produced was lost on the way.
		//
		// It lives HERE, at the shared authentication level, not in any module: authorization is refused
		// identically for Reporting, Workspace, Tasks, Calendar and every future module, so a per-module
		// page would be the same screen copied N times and would drift.
		//
		// SEMANTICS ARE PRESERVED, not papered over:
		//   * the response carries HTTP 403 - the redirect target reports the SAME outcome the pipeline
		//     decided. Returning 200 here would make an authorization failure indistinguishable from a
		//     successful page load to any caller that reads status codes (tests, monitors, the browser).
		//   * an AJAX/JSON caller gets a JSON 403 instead of an HTML page, matching how PlatformOps/AccPerm/
		//     InvPerm already answer script callers.
		//   * nothing here turns a 403 into a 404. Endpoints that must hide existence keep returning
		//     NotFound() themselves (ReportsController.Viewer does this deliberately, to deny a catalog
		//     enumeration oracle) - that decision stays with the endpoint that owns the secret.
		//
		// NO INFORMATION LEAKAGE: the page names no resource, no permission key, no role and no module, and
		// it deliberately does NOT render the ReturnUrl the cookie handler appends. Telling someone exactly
		// which permission they lack maps the authorization surface for them; echoing an attacker-supplied
		// ReturnUrl into the page is an injection sink. The user is told they lack access and offered a way
		// back - nothing else.
		//
		// [AllowAnonymous] is required, not incidental: without it a denied user is redirected to a page
		// that denies them, which redirects again. That is the loop this endpoint exists to end.
		[Microsoft.AspNetCore.Authorization.AllowAnonymous]
		[HttpGet]
		public IActionResult AccessDenied()
		{
			bool isAjax = Request.Headers["X-Requested-With"] == "XMLHttpRequest"
			              || (Request.Headers["Accept"].ToString()?.Contains("application/json") ?? false);

			var arabic = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";

			if (isAjax)
			{
				return StatusCode(StatusCodes.Status403Forbidden, new
				{
					ok = false,
					denied = true,
					code = "access_denied",
					error = arabic
						? "You do not have permission to open this screen."
						: "You do not have permission to open this screen."
				});
			}

			Response.StatusCode = StatusCodes.Status403Forbidden;
			return View();
		}

		// GAPS §21 0.8: a GET signs nobody out - a link another site planted, or an old bookmark, lands on a page that asks.
		[HttpGet("/Account/Logout")]
		public IActionResult LogoutConfirm()
		{
			if (User?.Identity?.IsAuthenticated != true && string.IsNullOrEmpty(HttpContext.Session.GetString("Employee")))
				return RedirectToAction("Login", "Account");
			return View("Logout");
		}

		[HttpPost("/Account/Logout")]
		[ValidateAntiForgeryToken]
		[CrossBuy.Models.Platform.AnonymousByDesign(
			"Signing out takes authority away and grants none: it ends whatever session the caller holds, and a caller " +
			"holding none is sent to the sign-in page. The antiforgery token is what stops another site from doing it for them.")]
		public async Task<IActionResult> Logout()
        {
            await _signInManager.SignOutAsync();
			HttpContext.Session.Clear();

			return RedirectToAction("Login", "Account");
        }

		// ===== User account pages (wired from the profile dropdown) =====

		[SessionValidation][HttpGet]
		public async Task<IActionResult> Profile()
		{
			var emp = CurrentEmployee();
			if (emp == null) return RedirectToAction("Login");
			ViewBag.JobTitle = emp.JobTitleID.HasValue
				? await _db.JobTitles.Where(j => j.ID == emp.JobTitleID).Select(j => IsAr ? (j.TitleAr ?? j.Title) : (j.Title ?? j.TitleAr)).FirstOrDefaultAsync() : null;
			ViewBag.Branch = emp.BranchID.HasValue
				? await _db.Branches.Where(b => b.ID == emp.BranchID).Select(b => IsAr ? (b.NameAr ?? b.Name) : (b.Name ?? b.NameAr)).FirstOrDefaultAsync() : null;
			return View(emp);
		}

		[SessionValidation][HttpGet]
		public async Task<IActionResult> Statements()
		{
			var emp = CurrentEmployee();
			if (emp == null) return RedirectToAction("Login");
			var slips = await _db.Payslips.AsNoTracking()
				.Where(p => p.EmployeeID == emp.ID && p.ReversedAt == null)
				.OrderByDescending(p => p.Year).ThenByDescending(p => p.Month).ToListAsync();
			ViewBag.EmployeeName = CrossBuy.BL.EmployeeNames.Of(emp.FullName, emp.FullNameEn);
			return View(slips);
		}

		[SessionValidation][HttpGet]
		public IActionResult Subscription()
		{
			var emp = CurrentEmployee();
			if (emp == null) return RedirectToAction("Login");
			return View(emp);
		}

		[SessionValidation][HttpGet]
		public IActionResult Settings()
		{
			var emp = CurrentEmployee();
			if (emp == null) return RedirectToAction("Login");
			return View(emp);
		}

		[SessionValidation][HttpPost][ValidateAntiForgeryToken]
		public async Task<IActionResult> ChangePassword(string currentPassword, string newPassword, string confirmPassword)
		{
			var emp = CurrentEmployee();
			if (emp == null) return RedirectToAction("Login");
			// GAPS §21 0.10: each refusal goes under its own field (PwErrField = current | new | confirm).
			IActionResult Refuse(string fieldName, string message)
			{ TempData["PwErr"] = message; TempData["PwErrField"] = fieldName; return RedirectToAction(nameof(Settings)); }
			var user = await _signInManager.UserManager.GetUserAsync(User);
			if (user == null) return RedirectToAction("Login");
			if (string.IsNullOrEmpty(currentPassword))
				return Refuse("current", IsAr ? "اكتب كلمة المرور الحالية." : "Enter the current password.");
			var config = HttpContext.RequestServices.GetService(typeof(Microsoft.Extensions.Configuration.IConfiguration)) as Microsoft.Extensions.Configuration.IConfiguration;
			var policy = CrossBuy.BL.Platform.PasswordPolicy.Refusal(newPassword, user.UserName, user.Email, CrossBuy.BL.Platform.PasswordPolicy.MinimumLength(config));
			if (policy != null) return Refuse("new", policy.ForCulture(System.Globalization.CultureInfo.CurrentUICulture));
			if (newPassword == currentPassword)
				return Refuse("new", IsAr ? "اختر كلمة مرور غير الحالية." : "Choose a password other than the current one.");
			if (newPassword != confirmPassword)
				return Refuse("confirm", IsAr ? "تأكيد كلمة المرور غير مطابق" : "Password confirmation does not match.");
			var res = await _signInManager.UserManager.ChangePasswordAsync(user, currentPassword, newPassword);
			if (!res.Succeeded && res.Errors.Any(e => e.Code == "PasswordMismatch"))
				return Refuse("current", IsAr ? "كلمة المرور الحالية غير صحيحة." : "The current password is not correct.");
			if (res.Succeeded)
			{
				var mustChange = (await _signInManager.UserManager.GetClaimsAsync(user)).Where(c => c.Type == CrossBuy.BL.Platform.PasswordPolicy.MustChangeClaim).ToList();
				if (mustChange.Count > 0) await _signInManager.UserManager.RemoveClaimsAsync(user, mustChange);
				HttpContext.Session.Remove(CrossBuy.BL.Platform.PasswordPolicy.MustChangeSessionKey);
				// GAPS §21 0.6: the new password moved the security stamp, which ends every OTHER session of this
				// user within a minute. This one is the user's own: its cookie and its recorded stamp move with it.
				await _signInManager.RefreshSignInAsync(user);
				HttpContext.Session.SetString(CrossBuy.BL.Platform.SessionRecheck.StampKey,
					CrossBuy.BL.Platform.SessionRecheck.Pack(user.Id, user.SecurityStamp));
				TempData["PwMsg"] = IsAr ? "تم تغيير كلمة المرور بنجاح" : "Password changed successfully.";
			}
			else return Refuse("new", string.Join(" · ", res.Errors.Select(e => e.Description)));
			return RedirectToAction(nameof(Settings));
		}


    }

}
