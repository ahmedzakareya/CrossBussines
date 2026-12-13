using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL;
using CrossBuy.BL.Platform;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.Models;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

namespace CrossBuy.Controllers
{
	// ==========================================================================================
	// THE ASSISTANT'S MICROPHONE — a recording in, the words out, and nothing else.
	//
	// ONE DOOR FOR EVERY PANEL. The panel sits on screens of eight modules; a copy of this endpoint
	// on each controller would be eight copies of the same twenty lines. The authority is still the
	// SCREEN'S OWN: the panel names its page, and the caller must hold that page's read action in
	// that page's module — the same pair the assistant asks before it says a word about the screen.
	//
	// THE WORDS ARE NOT AN ORDER. They come back to the panel's text box and travel the normal path
	// from there, so an act spoken aloud still becomes a plan the person must confirm. Nothing is
	// stored: no recording, no transcript.
	//
	// NO EXTERNAL AI. Whisper runs in the internal service (LocalSpeech); the browser's own recogniser
	// streams the voice to a vendor and is never used.
	// ==========================================================================================
	[SessionValidation]
	[Route("Ai/Hear")]
	public sealed class AiVoiceController : Controller
	{
		/// The same ceiling as the clinic scribe and voice messages: about a minute and a half.
		public const int MaxAudioBytes = 1_400_000;

		private readonly IEnumerable<IPageAi> _pages;
		private readonly IEnumerable<IModuleAccessService> _modules;
		private readonly IBusinessContextAccessor _context;

		public AiVoiceController(IEnumerable<IPageAi> pages, IEnumerable<IModuleAccessService> modules,
			IBusinessContextAccessor context)
		{
			_pages = pages;
			_modules = modules;
			_context = context;
		}

		[HttpPost("")]
		[ValidateAntiForgeryToken]
		[RequestSizeLimit(MaxAudioBytes + 64_000)]
		public async Task<IActionResult> Hear(string? page, IFormFile? audio,
			[FromServices] IAiService ai, [FromServices] IAiEgressPolicy egress,
			[FromServices] IAiProviderAuthority providers, [FromServices] IConfiguration config,
			CancellationToken ct = default)
		{
			// ---- THE SCREEN'S OWN AUTHORITY, written here where it can be read --------------------
			var screen = _pages.FirstOrDefault(p => string.Equals(p.Page, page, StringComparison.OrdinalIgnoreCase));
			if (screen == null) return NotFound();
			var business = await _context.TryGetCurrentAsync(ct);
			if (business is not { CompanyId: > 0 }) return Forbid();
			var module = _modules.FirstOrDefault(m => string.Equals(m.Scope, screen.Module, StringComparison.OrdinalIgnoreCase));
			// A module with no registered access service answers NOBODY.
			if (module == null) return Forbid();
			var action = screen.Action;
			PermissionTarget? target = null;
			// A self-service screen asks about the caller, exactly as the assistant's gate does.
			if (PageAuthority.IsSelf(action, out var bare))
			{
				if (business.EmployeeId is not int me || me <= 0) return Forbid();
				target = PermissionTarget.ForSubjectEmployee(me, business.CompanyId);
				action = bare;
			}
			if (!await module.CanAsync(business, action, target: target, cancellationToken: ct)) return Forbid();

			// ---- the recording ----------------------------------------------------------------
			if (audio == null || audio.Length == 0) return Json(new { ok = false, code = "empty" });
			if (audio.Length > MaxAudioBytes) return Json(new { ok = false, code = "too_long" });
			byte[] bytes;
			using (var ms = new MemoryStream())
			{
				await audio.CopyToAsync(ms, ct);
				bytes = ms.ToArray();
			}

			// The screen's language is the likeliest language of the voice; Whisper detects otherwise.
			var lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar" ? "ar" : null;
			var heard = await LocalSpeech.TranscribeAsync(ai, egress, providers, config, business.CompanyId, bytes, lang, ct, quick: true);
			if (heard.TooLong) return Json(new { ok = false, code = "too_long" });
			// The service answered nothing in time: it is working (one recording at a time), not down.
			if (heard.Status == -1 && heard.Refusal == nameof(TaskCanceledException)) return Json(new { ok = false, code = "busy" });
			if (!heard.Ok) return Json(new { ok = false, code = "not_available" });

			var text = (heard.Text ?? "").Trim();
			if (text.Length > 400) text = text[..400];   // the panel's own box limit
			return Json(new { ok = text.Length > 0, code = text.Length > 0 ? null : "nothing_heard", text });
		}
	}
}
