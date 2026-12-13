using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrossBuy.BL.Platform.Ai;
using CrossBuy.BL.Portal;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CrossBuy.Controllers
{
	// THE PORTAL'S ASSISTANT DOOR — the five URLs the shared panel (_PageAi) calls, answered for a
	// CUSTOMER. A partial of ClientPortalController on purpose: it inherits [PortalAuthorize] (the
	// portal scheme alone, never the employee cookie) and every guard the portal's tests already hold
	// over this controller — no identity parameter, anti-forgery on the one POST.
	//
	// Nothing here takes a company, a customer or a portal user: IPortalAssistant resolves them from
	// the signed-in portal row, on the plan AND again on the run.
	public partial class ClientPortalController
	{
		private IPortalAssistant PortalAi => HttpContext.RequestServices.GetRequiredService<IPortalAssistant>();
		private static bool Ar => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
		private static string Say(AskText? t) => t == null ? "" : t.ForCulture(CultureInfo.CurrentUICulture);

		public sealed class PortalAiRunInput { public string? PlanId { get; set; } public string? Page { get; set; } }

		[HttpGet("Ai/Report")]
		public async Task<IActionResult> AiReport(CancellationToken ct = default)
		{
			var r = await PortalAi.ReportAsync(ct);
			return Json(new
			{
				ok = r.Answered,
				code = r.Refusal.ToString(),
				message = Say(r.Message),
				spoken = Say(r.Spoken),
				figures = r.Figures.Select(f => new { key = f.Key, label = Say(f.Label), value = f.Value, attention = f.Attention }).ToList(),
				findings = r.Findings.Select(f => new { text = Say(f.Text), attention = f.Attention }).ToList(),
				at = r.AtUtc,
				authority = r.Provenance.Authority,
				sources = r.Provenance.Sources,
			});
		}

		[HttpGet("Ai/Actions")]
		public async Task<IActionResult> AiActions(CancellationToken ct = default)
		{
			var acts = await PortalAi.ActionsAsync(ct);
			return Json(new
			{
				ok = true,
				lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName,
				actions = acts.Select(a => new { key = a.Key, title = Say(a.Title), example = Say(a.Example) }).ToList(),
			});
		}

		/// What it WOULD do — nothing is written.
		[HttpGet("Ai/Plan")]
		public async Task<IActionResult> AiPlan(string? q, CancellationToken ct = default)
		{
			if (string.IsNullOrWhiteSpace(q) || q.Length > 400)
				return Json(new { ok = false, lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, code = "NotUnderstood",
					message = Ar ? "اكتب ما تريد تنفيذه في جملة أقصر." : "Say what you want done, in a shorter sentence." });
			ReplyLanguage.Follow(q);   // answer in the language the customer wrote in
			return Json(PageAiEndpoints.PlanShape(await PortalAi.PlanAsync(q.Trim(), ct)));
		}

		/// The conversation box. No model: an act goes to the plan; anything else is answered from the
		/// customer's own figures. Same event names as the staff door, so the same panel reads it.
		[HttpGet("Ai/Chat")]
		public async Task AiChat(string? q, CancellationToken ct = default)
		{
			Response.ContentType = "text/event-stream; charset=utf-8";
			Response.Headers["Cache-Control"] = "no-cache";
			Response.Headers["X-Accel-Buffering"] = "no";
			async Task Send(string name, object payload)
			{
				await Response.WriteAsync($"event: {name}\ndata: {System.Text.Json.JsonSerializer.Serialize(payload)}\n\n", ct);
				await Response.Body.FlushAsync(ct);
			}

			if (string.IsNullOrWhiteSpace(q) || q.Length > 400)
			{
				await Send("token", new { t = Ar ? "اكتب سؤالًا أقصر." : "Ask a shorter question." });
				await Send("done", new { ok = false });
				return;
			}
			ReplyLanguage.Follow(q);
			var (isAct, reply) = await PortalAi.ConverseAsync(q.Trim(), ct);
			if (isAct) await Send("act", new { question = q.Trim(), lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName });
			else await Send("token", new { t = Say(reply) });
			await Send("done", new { ok = true });
		}

		/// The only one of the five that writes — and only a plan this portal user was shown and confirmed.
		[HttpPost("Ai/Run")]
		[ValidateAntiForgeryToken]
		public async Task<IActionResult> AiRun([FromBody] PortalAiRunInput? input, CancellationToken ct = default)
		{
			var done = await PortalAi.RunAsync(input?.PlanId ?? "", ct);
			return Json(new { ok = done.Ok, lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, code = done.Code,
				message = Say(done.Message), id = done.Id, url = done.Url });
		}
	}
}
