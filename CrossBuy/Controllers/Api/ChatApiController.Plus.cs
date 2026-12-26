using CrossBuy.BL;
using CrossBuy.BL.Communication;
using CrossBuy.Models.Context;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Platform;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.Controllers.Api
{
	// ==========================================================================================
	// COMMUNICATION v2 for the app (owner 2026-11-19: "finish everything"): what the browser's chat does beyond plain
	// messages — threads, pin, save, forward, polls, scheduled messages, status and do-not-disturb, channels, catch-up —
	// behind the app's token. The same ChatPlusService and the same authority questions as ChatController.Plus: read
	// a conversation to look at it, send in it to change it; nothing here decides anything itself.
	// ==========================================================================================
	public partial class ChatApiController
	{
		private static List<int> Ids(string? csv) => (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => int.TryParse(s, out var n) ? n : 0).Where(n => n > 0).Distinct().ToList();
		private static DateTime? Utc(string? iso) => DateTime.TryParse(iso, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;
		private async Task<int> ConvOfAsync(int messageId, CancellationToken ct) => await _db.ChatMessages.AsNoTracking().Where(m => m.ID == messageId).Select(m => m.ConversationId).FirstOrDefaultAsync(ct);
		private async Task<bool> MayAsync(BusinessContext me, string action, int c, CancellationToken ct) => c > 0 && await _comm.CanAsync(me, action, In(c), ct);

		// ---------------- threads ----------------
		[HttpGet("thread")]
		public async Task<IActionResult> Thread(int c, int root, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await MayAsync(me, CommunicationActions.Read, c, ct)) return NotFound(Missing);
			return Ok(await Plus.ThreadAsync(me.CompanyId, c, root, me.EmployeeId!.Value));
		}

		[HttpPost("thread")]
		public async Task<IActionResult> ThreadReply([FromForm] int c, [FromForm] int root, [FromForm] string body, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await MayAsync(me, CommunicationActions.Send, c, ct)) return NotFound(Missing);
			var m = await Plus.PostAsync(me.CompanyId, c, me.EmployeeId!.Value, new ChatPlusService.PostInput { Body = body, ThreadRootId = root });
			return m == null ? BadRequest(new { ok = false }) : Ok(await Plus.DtoAsync(m, me.EmployeeId!.Value));
		}

		// ---------------- pin, save, forward ----------------
		[HttpPost("pin")]
		public async Task<IActionResult> Pin([FromQuery] int id, [FromQuery] bool on, CancellationToken ct)
		{
			var me = await MeAsync(ct); int c = await ConvOfAsync(id, ct);
			if (me == null || !await MayAsync(me, CommunicationActions.Send, c, ct)) return NotFound(Missing);
			return Ok(new { ok = await Plus.PinAsync(me.CompanyId, c, me.EmployeeId!.Value, id, on) });
		}

		[HttpPost("save")]
		public async Task<IActionResult> Save([FromQuery] int id, [FromQuery] bool on, CancellationToken ct)
		{
			var me = await MeAsync(ct); int c = await ConvOfAsync(id, ct);
			if (me == null || !await MayAsync(me, CommunicationActions.Read, c, ct)) return NotFound(Missing);
			return Ok(new { ok = await Plus.SaveAsync(me.CompanyId, me.EmployeeId!.Value, id, on) });
		}

		[HttpGet("saved")]
		public async Task<IActionResult> Saved(CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await _comm.CanAsync(me, CommunicationActions.Read, null, ct)) return NotFound(Missing);
			return Ok(await Plus.SavedAsync(me.CompanyId, me.EmployeeId!.Value));
		}

		[HttpPost("forward")]
		public async Task<IActionResult> Forward([FromForm] int id, [FromForm] string to, [FromForm] string? note, CancellationToken ct)
		{
			var me = await MeAsync(ct); int c = await ConvOfAsync(id, ct);
			if (me == null || !await MayAsync(me, CommunicationActions.Read, c, ct)) return NotFound(Missing);
			var targets = new List<int>();
			foreach (var t in Ids(to)) if (await MayAsync(me, CommunicationActions.Send, t, ct)) targets.Add(t);
			return Ok(new { ok = true, sent = await Plus.ForwardAsync(me.CompanyId, me.EmployeeId!.Value, id, targets, note) });
		}

		// ---------------- polls ----------------
		[HttpPost("poll")]
		public async Task<IActionResult> CreatePoll([FromForm] int c, [FromForm] string question, [FromForm] string options, [FromForm] bool multi, [FromForm] bool anonymous, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await MayAsync(me, CommunicationActions.Send, c, ct)) return NotFound(Missing);
			var m = await Plus.CreatePollAsync(me.CompanyId, c, me.EmployeeId!.Value, question, (options ?? "").Split('\n').ToList(), multi, anonymous, null);
			return m == null ? BadRequest(new { ok = false }) : Ok(await Plus.DtoAsync(m, me.EmployeeId!.Value));
		}

		// ---------------- scheduled messages ----------------
		[HttpPost("schedule")]
		public async Task<IActionResult> Schedule([FromForm] int c, [FromForm] string body, [FromForm] string sendAt, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await MayAsync(me, CommunicationActions.Send, c, ct)) return NotFound(Missing);
			var at = Utc(sendAt); if (at == null) return BadRequest(new { ok = false });
			int id = await Plus.ScheduleAsync(me.CompanyId, c, me.EmployeeId!.Value, body, at.Value);
			return Ok(new { ok = id > 0, id });
		}

		[HttpGet("scheduled")]
		public async Task<IActionResult> Scheduled(int c, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await MayAsync(me, CommunicationActions.Read, c, ct)) return NotFound(Missing);
			return Ok(await Plus.ScheduledAsync(me.CompanyId, c, me.EmployeeId!.Value));
		}

		[HttpPost("scheduled/cancel")]
		public async Task<IActionResult> CancelScheduled([FromQuery] int id, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await _comm.CanAsync(me, CommunicationActions.Send, null, ct)) return NotFound(Missing);
			return Ok(new { ok = await Plus.CancelScheduledAsync(me.CompanyId, me.EmployeeId!.Value, id) });
		}

		// ---------------- status and do-not-disturb ----------------
		[HttpGet("statuses")]
		public async Task<IActionResult> Statuses(string? ids, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null) return NotFound(Missing);
			return Ok(new { me = me.EmployeeId!.Value, statuses = await Plus.StatusesAsync(me.CompanyId, Ids(ids).Append(me.EmployeeId!.Value)) });
		}

		[HttpPost("status")]
		public async Task<IActionResult> SetStatus([FromForm] string? emoji, [FromForm] string? text, [FromForm] string? until, [FromForm] bool dnd, [FromForm] string? dndUntil, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await _comm.CanAsync(me, CommunicationActions.Send, null, ct)) return NotFound(Missing);
			await Plus.SetStatusAsync(me.CompanyId, me.EmployeeId!.Value, emoji, text, Utc(until), dnd, Utc(dndUntil));
			return Ok(new { ok = true });
		}

		// ---------------- channels ----------------
		[HttpGet("channels")]
		public async Task<IActionResult> Channels(string? q, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await _comm.CanAsync(me, CommunicationActions.Read, null, ct)) return NotFound(Missing);
			return Ok(await Plus.BrowseChannelsAsync(me.CompanyId, me.EmployeeId!.Value, q));
		}

		[HttpPost("channels")]
		public async Task<IActionResult> CreateChannel([FromForm] string title, [FromForm] string? description, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await _comm.CanAsync(me, CommunicationActions.Send, null, ct)) return NotFound(Missing);
			int id = await Plus.CreateChannelAsync(me.CompanyId, me.EmployeeId!.Value, title, description);
			return id > 0 ? Ok(new { ok = true, id }) : BadRequest(new { ok = false });
		}

		[HttpPost("channels/join")]
		public async Task<IActionResult> JoinChannel([FromQuery] int c, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await _comm.CanAsync(me, CommunicationActions.Send, null, ct)) return NotFound(Missing);
			return Ok(new { ok = await Plus.JoinChannelAsync(me.CompanyId, me.EmployeeId!.Value, c) });
		}

		// ---------------- the assistant ----------------
		private ChatAssistant Assistant => ActivatorUtilities.CreateInstance<ChatAssistant>(_sp);

		[HttpPost("assist")]
		public async Task<IActionResult> Assist([FromForm] int c, [FromForm] string mode, [FromForm] string? question, [FromForm] int? root, [FromForm] int? since, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await MayAsync(me, CommunicationActions.Read, c, ct)) return NotFound(Missing);
			var r = await Assistant.StartAsync(me.CompanyId, me.EmployeeId!.Value, c, mode, question, root > 0 ? root : null, since > 0 ? since : null, ct);
			return Ok(new { ok = r.Ok, job = r.Job, code = r.Code });
		}

		[HttpGet("assist")]
		public async Task<IActionResult> AssistStatus(string job, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || string.IsNullOrEmpty(job)) return NotFound(Missing);
			var s = await Assistant.StatusAsync(me.CompanyId, me.EmployeeId!.Value, job, ct);
			return s == null ? NotFound(Missing) : Ok(s);
		}

		[HttpPost("translate")]
		public async Task<IActionResult> Translate([FromQuery] int id, [FromQuery] string? to, CancellationToken ct)
		{
			var me = await MeAsync(ct); int c = await ConvOfAsync(id, ct);
			if (me == null || !await MayAsync(me, CommunicationActions.Read, c, ct)) return NotFound(Missing);
			var r = await Assistant.TranslateAsync(me.CompanyId, me.EmployeeId!.Value, id, to, ct);
			return Ok(new { ok = r.Ok, text = r.Text, lang = r.Lang, code = r.Code, job = r.Job });
		}

		// ---------------- a video message recorded in the app (the web's SendVideo, behind the app's token) ----------------
		// The same rules: webm or mp4 declared as video, at most 75 MB, kept as the web's are (§28b): documents of the
		// conversation on the document platform, members only, listed in the File Manager. Its first picture (the camera
		// frame the app takes when recording starts; a phone gives it as PNG) is a second document named by posterId.
		[HttpPost("video")]
		[RequestSizeLimit(80 * 1024 * 1024)]
		public async Task<IActionResult> SendVideo([FromForm] int c, IFormFile? file, IFormFile? poster, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await MayAsync(me, CommunicationActions.Send, c, ct)) return NotFound(Missing);
			if (file == null || file.Length == 0) return BadRequest(new { ok = false });
			var ext = Path.GetExtension(file.FileName ?? "").ToLowerInvariant();
			if (ext is not (".webm" or ".mp4") || !(file.ContentType ?? "").StartsWith("video/", StringComparison.OrdinalIgnoreCase) || file.Length > 75 * 1024 * 1024)
				return BadRequest(new { ok = false, code = "video" });
			int co = me.CompanyId, emp = me.EmployeeId!.Value;
			var name = "video-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ext;
			var documents = _sp.GetRequiredService<CrossBuy.BL.Documents.IPlatformDocumentService>();
			var files = _sp.GetRequiredService<IFileManagerService>();
			ChatFileStore.Kept? video, still = null;
			await using (var content = file.OpenReadStream())
				video = await ChatFileStore.KeepAsync(documents, files, co, emp, CrossBuy.BL.Platform.EntityRegistry.ChatMessageFile, c,
					content, name, file.ContentType ?? "video/webm", file.Length, "Chat video message (app)", ct);
			if (video == null) return NotFound(Missing);
			var pt = (poster?.ContentType ?? "").ToLowerInvariant();
			if (poster != null && poster.Length > 0 && poster.Length <= 1024 * 1024 && (pt.StartsWith("image/jpeg") || pt.StartsWith("image/png")))
				await using (var ps = poster.OpenReadStream())
					still = await ChatFileStore.KeepAsync(documents, files, co, emp, CrossBuy.BL.Platform.EntityRegistry.ChatMessageFile, c,
						ps, Path.GetFileNameWithoutExtension(name) + (pt.StartsWith("image/png") ? "-poster.png" : "-poster.jpg"), pt.StartsWith("image/png") ? "image/png" : "image/jpeg",
						poster.Length, "Chat video message poster (app)", ct);
			var path = "/Chat/Attachment?messageId={messageId}&fileId=" + video.LibraryItemId + (still != null ? "&posterId=" + still.LibraryItemId : "");
			var m = await Plus.PostAsync(co, c, emp, new ChatPlusService.PostInput { AttachmentPath = path, AttachmentName = name, AttachmentType = "video" });
			if (m == null)
			{
				await files.DeleteChatAttachmentAsync(co, emp, video.LibraryItemId);
				if (still != null) await files.DeleteChatAttachmentAsync(co, emp, still.LibraryItemId);
				return BadRequest(new { ok = false });
			}
			return Ok(await Plus.DtoAsync(m, emp));
		}

		// ---------------- a task from a message (the assistant's "make it a task" in the app; same rules as the web's) ----------------
		[HttpPost("task")]
		public async Task<IActionResult> MakeTask([FromForm] int id, [FromForm] string? title, [FromForm] int? assignee, [FromForm] string? due, [FromForm] string? priority, CancellationToken ct)
		{
			var me = await MeAsync(ct); int c = await ConvOfAsync(id, ct);
			if (me == null || !await MayAsync(me, CommunicationActions.Read, c, ct)) return NotFound(Missing);
			var tasksAccess = _sp.GetService<ITasksAccessService>(); var tasks = _sp.GetService<ITaskService>();
			if (tasksAccess == null || tasks == null) return Ok(new { ok = false, error = "tasks" });
			if (!await tasksAccess.CanAsync(me, TasksActions.Create, null, ct)) return Ok(new { ok = false, error = "forbidden" });
			int emp = me.EmployeeId!.Value, who = assignee is int a && a > 0 ? a : emp;
			if (who != emp && !await tasksAccess.CanAsync(me, TasksActions.Assign, null, ct)) return Ok(new { ok = false, error = "assign" });
			var msg = await _db.ChatMessages.AsNoTracking().FirstAsync(m => m.ID == id, ct);
			var link = Url.Content("~/Chat") + $"?c={c}&m={id}" + (msg.ThreadRootId is int t ? $"&thread={t}" : "");
			var fallback = msg.Body ?? msg.AttachmentName ?? "-";
			var input = new TaskSaveInput
			{
				Title = string.IsNullOrWhiteSpace(title) ? fallback[..Math.Min(150, fallback.Length)] : title.Trim()[..Math.Min(200, title.Trim().Length)],
				Description = (msg.Body ?? "") + "\n\n" + link, AssigneeEmployeeId = who, Priority = priority is "High" or "Urgent" or "Low" ? priority : "Normal", DueDate = Utc(due),
			};
			var (ok, error, taskId) = await tasks.SaveAsync(me.CompanyId, input, emp);
			if (ok && taskId > 0)
				await Plus.PostAsync(me.CompanyId, c, emp, new ChatPlusService.PostInput { Body = "✅ " + input.Title + "\n" + Url.Content("~/Tasks/Detail/" + taskId), ThreadRootId = msg.ThreadRootId });
			return Ok(new { ok, error, id = taskId });
		}

		// ---------------- push to a closed phone (owner 2026-11-22: FCM, no content) ----------------
		// The app registers its FCM token after signing in and withdraws it on signing out. When Google wakes it (PushWake
		// sends only the kind of news), it asks "summary" what is new, over this signed-in connection, and shows it itself.
		[HttpPost("push/register")]
		public async Task<IActionResult> PushRegister([FromForm] string token, [FromForm] string? platform, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await _comm.CanAsync(me, CommunicationActions.Read, null, ct)) return NotFound(Missing);   // may use communication at all
			var store = _sp.GetService<ICommPushTokenStore>();
			if (store == null || !store.IsProvisioned) return Ok(new { ok = false, code = "not_provisioned" });
			var p = CrossBuy.Models.Communication.CommPushPlatform.Canonical(platform ?? "android");
			if (p == null || p == "web" || string.IsNullOrWhiteSpace(token) || token.Length > 512) return BadRequest(new { ok = false });
			var t = await store.RegisterAsync(me.CompanyId, me.EmployeeId!.Value, p, token.Trim(), me.EmployeeId, ct);
			if (t != null && await PushWake.EnabledAsync(_sp)) CrossBuy.Hubs.HospitalCallHub.SetPhone(me.EmployeeId!.Value, true);   // callable with the app closed
			return Ok(new { ok = t != null });
		}

		[HttpPost("push/unregister")]
		public async Task<IActionResult> PushUnregister([FromForm] string token, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await _comm.CanAsync(me, CommunicationActions.Read, null, ct)) return NotFound(Missing);   // may use communication at all
			var store = _sp.GetService<ICommPushTokenStore>();
			if (store == null || !store.IsProvisioned || string.IsNullOrWhiteSpace(token)) return Ok(new { ok = false });
			// only my own device: a token registered to someone else is not mine to withdraw
			var mine = (await store.ForRecipientAsync(me.CompanyId, me.EmployeeId!.Value, ct)).Any(x => x.Token == token.Trim());
			var ok = mine && await store.RevokeAsync(me.CompanyId, token.Trim(), "signed_out", me.EmployeeId, ct);
			if (ok && !(await store.ForRecipientAsync(me.CompanyId, me.EmployeeId!.Value, ct)).Any(x => x.Platform != "web")) CrossBuy.Hubs.HospitalCallHub.SetPhone(me.EmployeeId!.Value, false);
			return Ok(new { ok });
		}

		/// What a woken phone shows: unread conversations that are not muted (newest first), a call ringing for me now,
		/// and calls I missed in the last 15 minutes.
		[HttpGet("push/summary")]
		public async Task<IActionResult> PushSummary(CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await _comm.CanAsync(me, CommunicationActions.Read, null, ct)) return NotFound(Missing);   // may use communication at all
			int emp = me.EmployeeId!.Value;
			var convs = (await _chat.MyConversationsAsync(me.CompanyId, emp)).Where(c => c.Unread > 0 && !c.Muted).OrderByDescending(c => c.LastAt).Take(6)
				.Select(c => new { conversationId = c.Id, title = c.Title, group = c.Kind != "Direct", preview = c.Preview, unread = c.Unread, lastAt = c.LastAt }).ToList();
			object? call = null;
			if (CrossBuy.Hubs.HospitalCallHub.RingingFor(emp) is var (callId, callerId, video))
			{
				var who = await _db.Employee.AsNoTracking().Where(e => e.ID == callerId).Select(e => new { e.FullName, e.FullNameEn, e.ProfileImage }).FirstOrDefaultAsync(ct);
				call = new { callId, video, from = who == null ? "" : DisplayName.Or(who.FullNameEn, who.FullName), fromAr = who?.FullName, photo = who?.ProfileImage };
			}
			var since = DateTime.UtcNow.AddMinutes(-15);
			var missed = await (from h in _db.Set<CrossBuy.Models.Context.Hospital.HospitalCall>().AsNoTracking()
								join e in _db.Employee.AsNoTracking() on h.CallerEmployeeId equals e.ID
								where h.CompanyId == me.CompanyId && h.CalleeEmployeeId == emp && h.Status == CrossBuy.Models.Context.Hospital.HospitalCallStatus.Missed && h.StartedAt >= since
								orderby h.StartedAt descending
								select new { callId = h.ID, video = h.IsVideo, fromAr = e.FullName, fromEn = e.FullNameEn ?? e.FullName, at = h.StartedAt }).Take(5).ToListAsync(ct);
			return Ok(new { messages = convs, call, missed = missed.Select(m => new { m.callId, m.video, m.fromAr, @from = m.fromEn, at = DateTime.SpecifyKind(m.at, DateTimeKind.Utc) }) });
		}

		// ---------------- what I missed ----------------
		[HttpGet("catchup")]
		public async Task<IActionResult> CatchUp(int c, int since, CancellationToken ct)
		{
			var me = await MeAsync(ct); if (me == null || !await MayAsync(me, CommunicationActions.Read, c, ct)) return NotFound(Missing);
			var self = await _db.Employee.AsNoTracking().Where(e => e.ID == me.EmployeeId).Select(e => new { e.FullName, e.FullNameEn }).FirstOrDefaultAsync(ct);
			var r = await Plus.CatchUpAsync(me.CompanyId, c, me.EmployeeId!.Value, since, self?.FullName, self?.FullNameEn);
			return r == null ? NotFound(Missing) : Ok(r);
		}
	}
}
