using CrossBuy.BL.Communication;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Communication;
using CrossBuy.Models.Context;
using CrossBuy.Models.Context.Tasks;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.TasksHub
{
	// ==========================================================================================================
	// Tasks hub §10.20 — SHARING A TASK WITH THE CUSTOMER (market gap: client-facing progress and replies).
	//
	// A customer asked for work from the portal (§10.15). Until now they saw a status line and nothing else: no
	// word from the people doing the work, and no way to answer a question about it. This adds ONE conversation per
	// portal request, between the team and the customer.
	//
	// NO SECOND STORE. The conversation lives on the Communication platform, the same tables the task's own
	// comments use, anchored on the REQUEST (EntityRegistry.TaskRequest), not on the task:
	//   · the task's thread is the team's internal discussion; the customer must never reach it. A separate anchor
	//     means a separate thread with its own ceiling, so an internal comment cannot leak through a mis-set flag;
	//   · the thread is opened at CommVisibility.Public, the only tier the external policy lets out, and every
	//     comment written here is Public. The customer side is the existing portal conversation API
	//     (ICommPortalService), which re-proves all five external conditions on every call;
	//   · CommExternalAccessPolicy resolves the customer from the request ROW (TaskRequests.CustomerId, channel
	//     Portal), so being a portal user of the same company is never enough.
	//
	// WHO SPEAKS FOR THE COMPANY. Only someone who may EDIT the task (the controller asks TaskGate before calling).
	// Reading follows task Read. Both are checked again by the platform's own access policy (TaskRequest resolves to
	// its task in TasksAccessService), so there is no ordering of calls that lets a reader of the module read a
	// request they could not read as a task.
	//
	// The portal user added to the thread is the one who made the request (TaskRequests.PortalUserId). A customer's
	// other portal logins are not added: the requester asked, and it is their conversation.
	// ==========================================================================================================

	public sealed record CustomerConversationMessage(long Id, string Body, DateTime? At, bool FromCustomer, string Author, string? AuthorAvatar);

	public sealed record CustomerConversation(int RequestId, string Subject, string CustomerName, long? ThreadId,
		IReadOnlyList<CustomerConversationMessage> Messages);

	public sealed record CustomerPostResult(bool Ok, string? ErrorAr, string? ErrorEn);

	public interface ITaskCustomerConversationService
	{
		/// The conversation for a task raised by a portal request; null when the task did not come from the portal
		/// (there is no customer to talk to). Never creates the thread: reading must not write.
		Task<CustomerConversation?> ForTaskAsync(BusinessContext context, int taskId, CancellationToken ct = default);

		/// Writes one Public message to the customer, opening the thread and adding the requester on first use.
		Task<CustomerPostResult> PostAsync(BusinessContext context, int taskId, string? body, CancellationToken ct = default);
	}

	public sealed class TaskCustomerConversationService : ITaskCustomerConversationService
	{
		public const int MaxBody = 4000, MaxMessages = 200;
		private readonly CrossDbContext _db;
		private readonly ICommThreadService _threads;
		private readonly ICommCommentService _comments;
		private readonly ICommParticipationService _participation;

		public TaskCustomerConversationService(CrossDbContext db, ICommThreadService threads, ICommCommentService comments,
			ICommParticipationService participation)
		{ _db = db; _threads = threads; _comments = comments; _participation = participation; }

		private sealed record Origin(int RequestId, string Subject, int PortalUserId, int CustomerId);

		/// The portal request behind a task, company-checked on the ROW. Internal requests have no customer.
		private async Task<Origin?> OriginAsync(int companyId, int taskId, CancellationToken ct)
		{
			if (companyId <= 0 || taskId <= 0) return null;
			var r = await _db.TaskRequests.AsNoTracking()
				.Where(x => x.CompanyId == companyId && x.TaskId == taskId && x.Channel == TaskRequestChannels.Portal
							&& x.PortalUserId != null && x.CustomerId != null)
				.OrderBy(x => x.ID)
				.Select(x => new { x.ID, x.Subject, x.PortalUserId, x.CustomerId })
				.FirstOrDefaultAsync(ct);
			return r == null ? null : new Origin(r.ID, r.Subject, r.PortalUserId!.Value, r.CustomerId!.Value);
		}

		private static CommEntityRef Anchor(int requestId) => new(EntityRegistry.TaskRequest, requestId);

		public async Task<CustomerConversation?> ForTaskAsync(BusinessContext context, int taskId, CancellationToken ct = default)
		{
			var o = await OriginAsync(context.CompanyId, taskId, ct);
			if (o == null) return null;
			bool ar = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
			string customer = await _db.Customers.AsNoTracking()
				.Where(c => c.ID == o.CustomerId && c.CompanyID == context.CompanyId)
				.Select(c => new { c.Name, c.NameEn }).FirstOrDefaultAsync(ct) is { } cn
				? (ar ? cn.Name : DisplayName.Of(cn.Name, cn.NameEn)) : (ar ? "العميل" : "Customer");

			var thread = (await _threads.ListForEntityAsync(context, Anchor(o.RequestId), ct))
				.FirstOrDefault(t => t.Kind == CommThreadKind.Discussion && t.ThreadKey == "" && t.Visibility == CommVisibility.Public);
			if (thread == null) return new CustomerConversation(o.RequestId, o.Subject, customer, null, Array.Empty<CustomerConversationMessage>());

			var page = await _comments.ListAsync(context, thread.ThreadId, new CommPageRequest { PageSize = MaxMessages }, ct);
			// Only Public comments are shown here, the same rule the customer's side applies, so the screen shows
			// exactly what the customer reads — nothing more.
			var msgs = page.Items.Where(c => !c.IsDeleted && c.Visibility == CommVisibility.Public)
				.Select(c => c.Author.EmployeeId > 0
					? new CustomerConversationMessage(c.CommentId, c.Body, c.CreatedAt, false, c.Author.Display(ar), c.Author.AvatarUrl)
					: new CustomerConversationMessage(c.CommentId, c.Body, c.CreatedAt, true, customer, null))
				.ToList();
			return new CustomerConversation(o.RequestId, o.Subject, customer, thread.ThreadId, msgs);
		}

		public async Task<CustomerPostResult> PostAsync(BusinessContext context, int taskId, string? body, CancellationToken ct = default)
		{
			string text = (body ?? "").Trim();
			if (text.Length == 0) return new(false, "اكتب الرسالة.", "Write the message.");
			if (text.Length > MaxBody) return new(false, $"الرسالة أطول من {MaxBody} حرف.", $"The message is longer than {MaxBody} characters.");
			var o = await OriginAsync(context.CompanyId, taskId, ct);
			if (o == null) return new(false, "هذه المهمة لم تأتِ من طلب عميل عبر البوابة.", "This task did not come from a customer's portal request.");

			var thread = await _threads.GetOrCreateAsync(context, new CommThreadRequest
			{
				Entity = Anchor(o.RequestId), Kind = CommThreadKind.Discussion, ThreadKey = "",
				SubjectAr = o.Subject, SubjectEn = o.Subject, Visibility = CommVisibility.Public,
			}, ct);
			// A thread found here with a stricter ceiling was not opened by this feature; writing to it would put a
			// message where the customer cannot see it while the sender believes they can.
			if (thread.Visibility != CommVisibility.Public)
				return new(false, "توجد محادثة داخلية على هذا الطلب؛ لا يمكن مشاركتها مع العميل.", "This request has an internal conversation; it cannot be shared with the customer.");

			await using (var tx = await CommTransaction.BeginAsync(_db, ct))
			{
				await _participation.EnsureActorAsync(context, thread, CommActor.PortalUser(o.PortalUserId),
					CommParticipantRole.Participant, CommParticipationSource.Explicit, ct);
				await tx.CommitAsync(ct);
			}

			await _comments.AddAsync(context, new CommCommentRequest
			{
				Entity = Anchor(o.RequestId), ThreadId = thread.Id, Body = text,
				BodyFormat = CommBodyFormat.Markdown, Visibility = CommVisibility.Public,
			}, ct);
			return new(true, null, null);
		}
	}
}
