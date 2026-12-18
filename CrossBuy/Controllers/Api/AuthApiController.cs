using CrossBuy.BL;
using CrossBuy.Models.Context.Admin;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers.Api
{
	[ApiController]
	[Route("api/auth")]
	[Produces("application/json")]
	public class AuthApiController : ControllerBase
	{
		private readonly UserManager<Users> _userManager;
		private readonly IEmployeeService _employeeService;
		private readonly ITokenService _tokenService;

		public AuthApiController(
			UserManager<Users> userManager,
			IEmployeeService employeeService,
			ITokenService tokenService)
		{
			_userManager = userManager;
			_employeeService = employeeService;
			_tokenService = tokenService;
		}

		public class LoginRequest
		{
			public string UserName { get; set; } = string.Empty;
			public string Password { get; set; } = string.Empty;
		}

		// POST /api/auth/login
		[HttpPost("login")]
		// A MARKER ONLY (2026-12-18, approved by Primary): already anonymous (no [Authorize] on the class, no
		// fallback policy); behaviour is unchanged. Declared so the debt count holds only real gaps.
		[CrossBuy.Models.Platform.AnonymousByDesign(
			"This endpoint ISSUES the mobile app's bearer token: the app arrives holding no token and cannot obtain " +
			"one any other way, so requiring an identity would make sign-in impossible. The credential check itself, " +
			"behind the sign-in throttle and Identity lockout (§21 0.1), stands in for authorization.")]
		public async Task<IActionResult> Login([FromBody] LoginRequest model)
		{
			if (model == null || string.IsNullOrWhiteSpace(model.UserName) || string.IsNullOrWhiteSpace(model.Password))
				return BadRequest(new { success = false, message = "Username and password are required" });

			// §21 0.1: the same throttle as the web door (SignInThrottle), and Identity lockout counted here
			// too. CheckPasswordAsync alone never counted a failure and ignored a locked-out account.
			var throttle = CrossBuy.BL.Platform.SignInThrottle.Shared;
			var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
			if (throttle.IsBlocked(model.UserName, ip))
				return StatusCode(429, new { success = false, message = CrossBuy.BL.Platform.SignInThrottle.Message() });
			IActionResult Refuse(bool lockedOut = false)
			{
				throttle.RecordFailure(model.UserName, ip);
				return lockedOut || throttle.IsBlocked(model.UserName, ip)
					? StatusCode(429, new { success = false, message = CrossBuy.BL.Platform.SignInThrottle.Message() })
					: Unauthorized(new { success = false, message = "Invalid sign-in details" });
			}

			var user = await _userManager.FindByNameAsync(model.UserName);
			if (user == null || !user.IsActive || !user.IsEndUser)
				return Refuse();

			if (await _userManager.IsLockedOutAsync(user))
				return Refuse(lockedOut: true);

			var passwordOk = await _userManager.CheckPasswordAsync(user, model.Password);
			if (!passwordOk)
			{
				await _userManager.AccessFailedAsync(user);
				return Refuse(lockedOut: await _userManager.IsLockedOutAsync(user));
			}

			// One answer for every refusal: "no employee record" told a caller the password was right.
			var employee = await _employeeService.GetEmployeeByUserIdAsync(user.Id);
			if (employee == null)
				return Refuse();

			await _userManager.ResetAccessFailedCountAsync(user);
			throttle.RecordSuccess(model.UserName);

			var token = _tokenService.CreateToken(user, employee.ID);

			return Ok(new
			{
				success = true,
				token,
				employee = new
				{
					employee.ID,
					employee.FullName,
					employee.FullNameEn,
					employee.Email,
					employee.ProfileImage
				}
			});
		}

		// GET /api/auth/ping  — quick token check for the mobile app
		[HttpGet("ping")]
		[Microsoft.AspNetCore.Authorization.Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
		public IActionResult Ping() => Ok(new { success = true });
	}
}
