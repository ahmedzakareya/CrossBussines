using CrossBuy.BL;
using CrossBuy.BL.TasksHub;
using Microsoft.AspNetCore.Mvc;

namespace CrossBuy.Controllers
{
	// Tasks hub §10.20: the conversation with the customer on a task raised by a portal request. Reading follows
	// task Read; writing to the customer follows task Edit (it speaks for the company). Both gates run in the action
	// body before anything else, and the Communication platform checks the request again as its task.
	public partial class TasksController
	{
		private ITaskCustomerConversationService CustomerConversations
			=> HttpContext.RequestServices.GetRequiredService<ITaskCustomerConversationService>();

		[HttpGet]
		public async Task<IActionResult> CustomerConversation(int taskId, CancellationToken ct = default)
		{
			var gate = await TaskGateAsync(TasksActions.Read, taskId);
			if (!gate.Ok) return Forbid();
			if (TryCommunication() == null) return CommunicationUnavailable();
			var ctx = await CommContextAsync(ct);
			if (ctx == null) return Unauthorized();

			var c = await CustomerConversations.ForTaskAsync(ctx, taskId, ct);
			if (c == null) return Json(new { portal = false });
			var canWrite = (await TaskGateAsync(TasksActions.Edit, taskId)).Ok;
			return Json(new
			{
				portal = true, requestId = c.RequestId, subject = c.Subject, customer = c.CustomerName, canWrite,
				messages = c.Messages.Select(m => new { id = m.Id, body = m.Body, at = m.At, fromCustomer = m.FromCustomer, author = m.Author, avatar = m.AuthorAvatar })
			});
		}

		[HttpPost]
		[ValidateAntiForgeryToken]
		public async Task<IActionResult> CustomerMessage(int taskId, string? body, CancellationToken ct = default)
		{
			var gate = await TaskGateAsync(TasksActions.Edit, taskId);
			if (!gate.Ok) return Json(new { ok = false, errors = new { body = T("ليست لديك صلاحية الكتابة للعميل في هذه المهمة.", "You may not write to the customer on this task.") } });
			if (TryCommunication() == null) return CommunicationUnavailable();
			var ctx = await CommContextAsync(ct);
			if (ctx == null) return Json(new { ok = false, errors = new { body = T("جلسة غير صالحة", "Invalid session") } });

			var r = await CustomerConversations.PostAsync(ctx, taskId, body, ct);
			return r.Ok ? Json(new { ok = true }) : Json(new { ok = false, errors = new { body = IsAr ? r.ErrorAr : r.ErrorEn } });
		}
	}
}
