using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.BL.Communication;
using CrossBuy.BL.Platform;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// §28/§28b (Primary 2026-12-26): a conversation's files are platform documents owned by the conversation, never files
	// under wwwroot. Proved live before the change: an employee who is not a member of a conversation opened its photo by
	// the static URL (200). Message files are members only (`read`); a group's picture also shows to the company when the
	// group is public (`group-picture-view`). The static gate refuses the old chat folders to every request, and the doors
	// read the files kept before the change on the server, after the membership check. No database: the mappings and the
	// gate are pure, the rest is source.
	// ==========================================================================================
	public class ChatDocumentTests
	{
		private static string Root()
		{
			for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
				if (Directory.Exists(Path.Combine(d.FullName, "CrossBuy", "deploy", "sql"))) return d.FullName;
			throw new InvalidOperationException("the repository root was not found");
		}
		private static string Src(params string[] p) => File.ReadAllText(Path.Combine(new[] { Root(), "CrossBuy" }.Concat(p).ToArray())).Replace("\r\n", "\n");

		private static string Method(string source, string signature)
		{
			int start = source.IndexOf(signature, StringComparison.Ordinal);
			Assert.True(start >= 0, signature);
			int open = source.IndexOf('{', start), depth = 0;
			for (int i = open; i < source.Length; i++)
			{
				if (source[i] == '{') depth++;
				else if (source[i] == '}' && --depth == 0) return source[start..(i + 1)];
			}
			throw new InvalidOperationException("unbalanced " + signature);
		}

		[Fact]
		public void Message_files_are_members_only_and_a_group_picture_follows_its_own_rule()
		{
			var file = new ChatMessageFileOwnerResolver(null!);
			Assert.Equal(EntityRegistry.ChatMessageFile, file.EntityType);
			Assert.Equal(CommunicationActions.Read, file.ModuleActionFor(DocumentAction.View));
			Assert.Equal(CommunicationActions.Read, file.ModuleActionFor(DocumentAction.Download));
			Assert.Equal(CommunicationActions.Send, file.ModuleActionFor(DocumentAction.Upload));
			Assert.Equal(CommunicationActions.Send, file.ModuleActionFor(DocumentAction.Replace));
			Assert.DoesNotContain(file.ModuleActionFor(DocumentAction.Delete), CommunicationActions.All);

			var picture = new ChatGroupPictureOwnerResolver(null!);
			Assert.Equal(EntityRegistry.ChatGroupPicture, picture.EntityType);
			Assert.Equal(CommunicationActions.GroupPictureView, picture.ModuleActionFor(DocumentAction.View));
			Assert.Equal(CommunicationActions.GroupPictureView, picture.ModuleActionFor(DocumentAction.Download));
			Assert.Equal(CommunicationActions.ManageGroup, picture.ModuleActionFor(DocumentAction.Upload));
			Assert.DoesNotContain(picture.ModuleActionFor(DocumentAction.Delete), CommunicationActions.All);

			// the public-group exception is the picture's only: read stays membership, and the new action is in the module
			Assert.Contains(CommunicationActions.GroupPictureView, CommunicationActions.All);
			var module = Src("BL", "CommunicationAccessService.cs");
			Assert.Contains("CommunicationActions.Read => isMember,", module, StringComparison.Ordinal);
			Assert.Contains("CommunicationActions.GroupPictureView => isMember || conv.IsPublic,", module, StringComparison.Ordinal);
			Assert.Single(Regex.Matches(module, @"conv\.IsPublic"));
		}

		[Fact]
		public void Both_families_are_registered_in_both_steps_and_wired()
		{
			var registry = Src("BL", "Platform", "EntityRegistry.cs");
			foreach (var code in new[] { "ChatMessageFile", "ChatGroupPicture" })
			{
				int def = registry.IndexOf("Code = " + code + ",", StringComparison.Ordinal);
				Assert.True(def > 0, code);
				var block = registry[def..registry.IndexOf("},", def, StringComparison.Ordinal)];
				Assert.Contains("SupportsFiles = true", block, StringComparison.Ordinal);
				Assert.Contains("PermissionScope = ScopeCommunication", block, StringComparison.Ordinal);
				Assert.Contains("case " + code + ":", registry, StringComparison.Ordinal);   // ResolveAsync: the second step
			}
			var di = Src("BL", "Documents", "DocumentPlatformRegistration.cs");
			Assert.Contains("CrossBuy.BL.Communication.ChatMessageFileOwnerResolver>()", di, StringComparison.Ordinal);
			Assert.Contains("CrossBuy.BL.Communication.ChatGroupPictureOwnerResolver>()", di, StringComparison.Ordinal);
		}

		[Theory]
		[InlineData("/uploads/library/1/chat/4d7f991469a3476897186ea851e1b3b4.jpg")]
		[InlineData("/uploads/library/1/chat/docs/12.md")]
		[InlineData("/uploads/library/7/chat-groups/a.png")]
		[InlineData("/UPLOADS/Library/1/Chat/x.webm")]
		[InlineData("/uploads//library/1//chat/x.webm.jpg")]
		public void The_old_chat_folders_are_never_served_statically(string path)
			=> Assert.Equal(PrivateFilePolicy.NeverServedStatically, PrivateFileGate.PolicyFor(path));

		[Theory]
		[InlineData("/uploads/library/1/report.pdf")]
		[InlineData("/uploads/library/1/chatter/x.png")]
		[InlineData("/uploads/library/1/docs/chat/x.png")]
		public void Other_library_files_keep_their_rule(string path)
			=> Assert.Equal(PrivateFilePolicy.RequireAuthenticated, PrivateFileGate.PolicyFor(path));

		[Fact]
		public void No_chat_writer_puts_a_file_under_wwwroot_and_each_keeps_it_for_its_conversation()
		{
			var chatSources = new[]
			{
				Src("Controllers", "ChatController.cs"), Src("Controllers", "ChatController.Plus.cs"),
				Src("Controllers", "Api", "ChatApiController.cs"), Src("Controllers", "Api", "ChatApiController.Plus.cs"),
				Src("BL", "Communication", "ChatDocs.cs"),
			};
			foreach (var s in chatSources)
			{
				Assert.DoesNotMatch(@"Path\.Combine\(_?env\.WebRootPath,\s*""uploads""", s);
				Assert.DoesNotContain("\"/uploads/library/\" +", s, StringComparison.Ordinal);
				Assert.DoesNotContain("AddFileAsync(", s, StringComparison.Ordinal);   // a path-backed library row
			}
			var web = Src("Controllers", "ChatController.cs");
			Assert.Contains("EntityRegistry.ChatMessageFile, c, content", Method(web, "public async Task<IActionResult> Send("), StringComparison.Ordinal);
			var plus = Src("Controllers", "ChatController.Plus.cs");
			var video = Method(plus, "public async Task<IActionResult> SendVideo(");
			Assert.Equal(2, Regex.Matches(video, @"EntityRegistry\.ChatMessageFile, c,").Count);   // the video and its poster
			Assert.Contains("EntityRegistry.ChatGroupPicture, c,", Method(plus, "public async Task<IActionResult> UpdateGroup("), StringComparison.Ordinal);
			var app = Src("Controllers", "Api", "ChatApiController.cs");
			Assert.Contains("EntityRegistry.ChatMessageFile, c,", Method(app, "public async Task<IActionResult> Send("), StringComparison.Ordinal);
			Assert.Equal(2, Regex.Matches(Method(Src("Controllers", "Api", "ChatApiController.Plus.cs"), "public async Task<IActionResult> SendVideo("), @"EntityRegistry\.ChatMessageFile, c,").Count);
			Assert.Contains("CrossBuy.BL.Platform.EntityRegistry.ChatMessageFile,", Src("BL", "Communication", "ChatDocs.cs"), StringComparison.Ordinal);
		}

		[Fact]
		public void Every_door_checks_membership_then_opens_the_document_first()
		{
			var att = Method(Src("Controllers", "ChatController.cs"), "public async Task<IActionResult> Attachment(");
			int member = att.IndexOf("!await _chat.CanReadAsync(message.ConversationId)", StringComparison.Ordinal);
			int legacy = att.IndexOf("if (legacy)", StringComparison.Ordinal);
			int doc = att.IndexOf("if (item.DocumentId is long)", StringComparison.Ordinal);
			Assert.True(member > 0 && member < legacy && legacy < doc && doc < att.IndexOf("TryResolveLibraryFile", StringComparison.Ordinal));
			Assert.Contains("message.AttachmentPath != expectedPath", att, StringComparison.Ordinal);   // a link pairs with its own message only

			var picture = Method(Src("Controllers", "ChatController.Plus.cs"), "public async Task<IActionResult> GroupPicture(");
			Assert.Contains("CommunicationActions.GroupPictureView, In(c)", picture, StringComparison.Ordinal);
			Assert.Contains("documents.OpenCurrentAsync(documentId", picture, StringComparison.Ordinal);
			// browser door only; the app has no group-picture path. The controller is [SessionValidation] (and the middleware
			// guards every path outside /api), so a bearer token never reaches it: no scheme list is claimed on the action. The
			// app is given no group AvatarPath (ChatService: a group's list and header avatar stay null) and draws its icon.
			var plusSrc = Src("Controllers", "ChatController.Plus.cs");
			int route = plusSrc.IndexOf("[HttpGet(\"/Chat/GroupPicture/{c:int}\")]", StringComparison.Ordinal);
			int action = plusSrc.IndexOf("public async Task<IActionResult> GroupPicture(", StringComparison.Ordinal);
			Assert.True(route > 0 && action > route);
			Assert.DoesNotContain("JwtBearer", plusSrc.Substring(route, action - route), StringComparison.Ordinal);
			Assert.Contains("[SessionValidation]", Src("Controllers", "ChatController.cs"), StringComparison.Ordinal);
			var chatService = Src("BL", "ChatService.cs");
			Assert.Contains("string title; string? avatar = null;", chatService, StringComparison.Ordinal);
			Assert.Contains("else { title = c.Title ?? \"-\"; }", chatService, StringComparison.Ordinal);
			Assert.DoesNotContain("AvatarPath", chatService, StringComparison.Ordinal);
			// one context (company + employee) and one membership rule, decided before the file is touched, and a refusal
			// answers exactly as a missing group does
			string body = plusSrc.Substring(plusSrc.IndexOf("public async Task<IActionResult> GroupPicture(", StringComparison.Ordinal));
			body = body.Substring(0, body.IndexOf("// ---------------- search", StringComparison.Ordinal));
			int gate = body.IndexOf("var me = await MeAsync(); var ctx = await CtxAsync();", StringComparison.Ordinal);
			int check = body.IndexOf("!await Comm.CanAsync(ctx, CommunicationActions.GroupPictureView, In(c), HttpContext.RequestAborted)) return NotFound();", StringComparison.Ordinal);
			Assert.True(gate >= 0 && check > gate);
			Assert.True(body.IndexOf("x.CompanyID == me.Value.companyId", StringComparison.Ordinal) > check);
			Assert.True(body.IndexOf("OpenCurrentAsync", StringComparison.Ordinal) > check);
			Assert.DoesNotContain("Forbid(", body, StringComparison.Ordinal);
			Assert.DoesNotContain("Unauthorized(", body, StringComparison.Ordinal);
			var access = Src("BL", "CommunicationAccessService.cs");
			Assert.Contains("CommunicationActions.GroupPictureView => isMember || conv.IsPublic,", access, StringComparison.Ordinal);
			// p129 follow-up (Primary 2026-12-26): a member-gated chat file is never kept by the browser (a shared desk would
			// show the last user's cached file to the next), on every door: the group picture, /Chat/Attachment's one Serve,
			// and the app's /api/chat/file
			const string NoStore = "Response.Headers[\"Cache-Control\"] = \"private, no-store\";";
			Assert.Contains(NoStore, body, StringComparison.Ordinal);
			var web = Src("Controllers", "ChatController.cs");
			int serve = web.IndexOf("private IActionResult Serve(", StringComparison.Ordinal);
			int noStore = web.IndexOf(NoStore, serve, StringComparison.Ordinal);
			Assert.True(serve > 0 && noStore > serve && noStore < web.IndexOf("File(stream, contentType", serve, StringComparison.Ordinal));
			var api = Src("Controllers", "Api", "ChatApiController.cs");
			foreach (var src in new[] { plusSrc, web, api, Src("Controllers", "Api", "ChatApiController.Plus.cs") })
				Assert.DoesNotContain("max-age", src, StringComparison.Ordinal);
			Assert.Equal(4, api.Split("CacheControl = \"private, no-store\"").Length - 1);

			var appFile = Method(Src("Controllers", "Api", "ChatApiController.cs"), "public async Task<IActionResult> File(");
			int read = appFile.IndexOf("CommunicationActions.Read, In(m.ConversationId)", StringComparison.Ordinal);
			int keptDoc = appFile.IndexOf("ChatFileStore.OpenDocumentAsync(", StringComparison.Ordinal);
			Assert.True(read > 0 && read < keptDoc && keptDoc < appFile.IndexOf("ChatAttachmentFiles.ResolveAsync(", StringComparison.Ordinal));

			// the transcriber opens a kept voice note through the platform before it reads any path
			var tr = Src("BL", "Communication", "ChatTranscriber.cs");
			Assert.True(tr.IndexOf("ChatFileStore.OpenDocumentAsync(", StringComparison.Ordinal) is var t and > 0
				&& t < tr.IndexOf("ChatAttachmentFiles.ResolveAsync(_db, _env, companyId", StringComparison.Ordinal));

			// a forward keeps its own copy for the other conversation; a document is never linked across conversations
			var plus = Src("BL", "Communication", "ChatPlusService.cs");
			Assert.Contains("AttachmentPath = path, AttachmentName = src.AttachmentName", Method(plus, "public async Task<int> ForwardAsync("), StringComparison.Ordinal);
			Assert.Contains("EntityRegistry.ChatMessageFile, toConv,", plus, StringComparison.Ordinal);
		}

		[Fact]
		public void A_conversations_documents_never_appear_in_the_company_file_list()
		{
			var fm = Src("BL", "FileManagerService.cs");
			var hide = Method(fm, "private IQueryable<LibraryItem> NotPrivateChatFiles(");
			Assert.Contains("!chatDocs.Contains(i.DocumentId.Value)", hide, StringComparison.Ordinal);
			Assert.Contains("CrossBuy.BL.Platform.EntityRegistry.ChatMessageFile, CrossBuy.BL.Platform.EntityRegistry.ChatGroupPicture", fm, StringComparison.Ordinal);
			Assert.Contains("await IsChatItemAsync(companyId, item)", Method(fm, "public async Task<LibraryItem?> GetChatAttachmentAsync("), StringComparison.Ordinal);
		}

		[Fact]
		public void The_page_reads_old_static_paths_through_the_door()
		{
			var js = Src("wwwroot", "js", "comm", "comm.js");
			Assert.Contains("'/Chat/Attachment?messageId=' + m.id + '&legacy=true'", js, StringComparison.Ordinal);
			Assert.DoesNotContain("esc(m.attachmentPath) + '.jpg'", js, StringComparison.Ordinal);
			Assert.DoesNotMatch(@"src=""' \+ esc\(m\.attachmentPath\)", js);
		}

		[Fact]
		public void The_false_comment_is_gone()
			=> Assert.DoesNotContain("The static-file gate denies that subfolder entirely", Src("Controllers", "ChatController.cs"), StringComparison.Ordinal);
	}
}
