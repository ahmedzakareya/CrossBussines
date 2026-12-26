using System.Text.RegularExpressions;
using CrossBuy.BL;
using CrossBuy.BL.Construction;
using CrossBuy.BL.Platform;
using Xunit;

namespace CrossBuy.Tests
{
	// ==========================================================================================
	// D2 (SQL-180, Primary 2026-12-26): a daily site report's attachment is a platform document owned by the report, and
	// the library item carries the document instead of a path under wwwroot. Reading it needs sitereport-read on the
	// report's project. These pins hold every door that serves a library item's bytes to the document path, so no door
	// reads StoredPath for an item that has a DocumentId. No database: the resolver's mapping is pure, the rest is source.
	// ==========================================================================================
	public class DailySiteReportDocumentTests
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
		public void The_report_owns_its_files_under_its_projects_site_report_permissions()
		{
			var r = new DailySiteReportDocumentOwnerResolver(null!);
			Assert.Equal(EntityRegistry.DailySiteReport, r.EntityType);
			Assert.Equal(ProjectsActions.SiteReportRead, r.ModuleActionFor(DocumentAction.View));
			Assert.Equal(ProjectsActions.SiteReportRead, r.ModuleActionFor(DocumentAction.Download));
			Assert.Equal(ProjectsActions.SiteReportCreate, r.ModuleActionFor(DocumentAction.Upload));
			Assert.Equal(ProjectsActions.SiteReportCreate, r.ModuleActionFor(DocumentAction.Replace));
			Assert.Equal(ProjectsActions.SiteReportCreate, r.ModuleActionFor(DocumentAction.Delete));
			foreach (var a in new[] { DocumentAction.Submit, DocumentAction.Manage })
				Assert.DoesNotContain(r.ModuleActionFor(a), ProjectsActions.All);   // an unknown action: the module refuses it
			var src = Src("BL", "Construction", "DailySiteReportDocumentOwnerResolver.cs");
			Assert.Contains("PermissionTarget.ForProject(p, companyId)", src, StringComparison.Ordinal);   // the report's project decides
		}

		[Fact]
		public void The_entity_is_registered_in_both_steps_and_its_resolver_is_wired()
		{
			var reg = Src("BL", "Platform", "EntityRegistry.cs");
			int def = reg.IndexOf("Code = DailySiteReport,", StringComparison.Ordinal);
			Assert.True(def > 0);
			var block = reg[def..reg.IndexOf("new EntityDefinition", def, StringComparison.Ordinal)];
			Assert.Contains("SupportsFiles = true,", block, StringComparison.Ordinal);   // the platform refuses files on a family without it
			Assert.Contains("PermissionScope = ScopeProjects,", block, StringComparison.Ordinal);
			Assert.Matches(new Regex(@"case DailySiteReport:\s+label = await _db\.Set<CrossBuy\.Models\.Context\.Construction\.ConstructionDailySiteReport>\(\)\.AsNoTracking\(\)\s+\.Where\(x => x\.ID == entityId && x\.CompanyID == companyId\)"), reg);
			Assert.Contains("services.AddScoped<CrossBuy.BL.Platform.IDocumentOwnerResolver, CrossBuy.BL.Construction.DailySiteReportDocumentOwnerResolver>();",
				Src("BL", "Documents", "DocumentPlatformRegistration.cs"), StringComparison.Ordinal);
		}

		[Fact]
		public void An_upload_goes_to_the_document_platform_never_under_wwwroot()
		{
			var up = Method(Src("Controllers", "ConstructionDailySiteReportsController.cs"), "public async Task<IActionResult> UploadAttachment(");
			Assert.DoesNotContain("WebRootPath", up, StringComparison.Ordinal);
			Assert.DoesNotContain("uploads", up, StringComparison.Ordinal);
			Assert.DoesNotContain("FileStream", up, StringComparison.Ordinal);
			Assert.DoesNotContain("AddFileAsync(", up, StringComparison.Ordinal);
			Assert.Contains("EntityType = EntityRegistry.DailySiteReport, EntityId = reportId", up, StringComparison.Ordinal);
			Assert.True(up.IndexOf("HasExpectedSignature(", StringComparison.Ordinal) is var sig and > 0
				&& sig < up.IndexOf("documents.UploadAsync(", StringComparison.Ordinal));   // the type is proved before anything is stored
			Assert.True(up.IndexOf("documents.UploadAsync(", StringComparison.Ordinal) < up.IndexOf("files.AddDocumentFileAsync(", StringComparison.Ordinal));
			var svc = Src("BL", "Construction", "ConstructionDailySiteReportService.cs");
			// a report accepts a document only if it is ITS document, and never offers one report's file to another
			Assert.Contains("d.EntityType == EntityRegistry.DailySiteReport && d.EntityId == reportId", svc, StringComparison.Ordinal);
			Assert.Contains("x.StoredPath != null && x.DocumentId == null)   // D2", svc, StringComparison.Ordinal);
		}

		[Fact]
		public void Every_door_to_a_library_items_bytes_takes_the_document_path_first()
		{
			// The library's one byte door: the list, the preview and the download all point at FileManager/Download.
			var dl = Method(Src("Controllers", "FileManagerController.cs"), "public async Task<IActionResult> Download(");
			int doc = dl.IndexOf("if (file.DocumentId is long documentId)", StringComparison.Ordinal);
			Assert.True(doc > 0 && doc < dl.IndexOf("TryResolveLibraryFile", StringComparison.Ordinal) && doc < dl.IndexOf("PhysicalFile(", StringComparison.Ordinal));
			var branch = dl[doc..dl.IndexOf("if (string.IsNullOrEmpty(file.StoredPath)) return NotFound();", doc, StringComparison.Ordinal)];
			Assert.Contains("docs.OpenCurrentAsync(documentId", branch, StringComparison.Ordinal);
			Assert.Contains("if (doc == null) return NotFound();", branch, StringComparison.Ordinal);   // refused = absent: one bare 404
			Assert.DoesNotContain("StoredPath", branch, StringComparison.Ordinal);
			Assert.Contains("r.IsFolder ? null : $\"/FileManager/Download?id={r.Id}\"", Src("BL", "FileManagerService.cs"), StringComparison.Ordinal);
			// Mail from the library (both senders): a document-backed file is refused, never mailed past its owner, never dropped.
			foreach (var f in new[] { Src("Controllers", "Api", "MailApiController.cs"), Src("Controllers", "CommController.cs") })
				Assert.True(f.IndexOf("chosen.Any(lf => lf.DocumentId != null)", StringComparison.Ordinal) is var refuse and > 0
					&& refuse < f.IndexOf("foreach (var lf in chosen)", StringComparison.Ordinal));
			// Chat (§28b): a chat file is a conversation's document now; Attachment opens the document BEFORE it looks at a path.
			var att = Method(Src("Controllers", "ChatController.cs"), "public async Task<IActionResult> Attachment(");
			int chatDoc = att.IndexOf("if (item.DocumentId is long)", StringComparison.Ordinal);
			Assert.True(chatDoc > 0 && chatDoc < att.IndexOf("string.IsNullOrWhiteSpace(item.StoredPath)", StringComparison.Ordinal));
			Assert.Contains("if (string.IsNullOrEmpty(rel) || !rel.StartsWith(\"/uploads/\", StringComparison.Ordinal)", Src("BL", "Communication", "ChatTranscriber.cs"), StringComparison.Ordinal);
			// A NEW reader of StoredPath must come through here: the files that read it today, each checked above or not a
			// LibraryItem (Report Studio's archive and assets have their own StoredPath).
			var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
			{
				"BL/Communication/ChatTranscriber.cs", "BL/Construction/ConstructionDailySiteReportService.cs", "BL/FileManagerPaths.cs",
				"BL/FileManagerService.cs", "BL/Reporting/ReportArchiveService.cs", "BL/Reporting/ReportAssetService.cs",
				"Controllers/Api/MailApiController.cs", "Controllers/ChatController.cs", "Controllers/CommController.cs",
				"Controllers/FileManagerController.cs",
			};
			var app = Path.Combine(Root(), "CrossBuy");
			var readers = Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories)
				.Select(f => Path.GetRelativePath(app, f).Replace('\\', '/'))
				.Where(f => !f.StartsWith("bin/", StringComparison.Ordinal) && !f.StartsWith("obj/", StringComparison.Ordinal) && !f.StartsWith("Migrations/", StringComparison.Ordinal))
				.Where(f => Regex.IsMatch(File.ReadAllText(Path.Combine(app, f)), @"\.StoredPath\b"))
				.ToList();
			Assert.Empty(readers.Where(f => !known.Contains(f)));
		}

		[Fact]
		public void The_column_and_its_slice_agree()
		{
			var p = typeof(CrossBuy.Models.Context.Library.LibraryItem).GetProperty("DocumentId");
			Assert.NotNull(p);
			Assert.Equal(typeof(long?), p!.PropertyType);
			var sql = Src("deploy", "sql", "library_item_document.sql");
			Assert.Contains("ALTER TABLE dbo.LibraryItems ADD DocumentId bigint NULL;", sql, StringComparison.Ordinal);
			Assert.Contains("FOREIGN KEY (DocumentId) REFERENCES dbo.PlatformDocuments (Id)", sql, StringComparison.Ordinal);
			Assert.Contains("CHECK (DocumentId IS NULL OR (IsFolder = 0 AND StoredPath IS NULL))", sql, StringComparison.Ordinal);
			Assert.Contains("WHERE DocumentId IS NOT NULL", sql, StringComparison.Ordinal);
			Assert.Contains("\"slice\": \"library_item_document.sql\"", File.ReadAllText(Path.Combine(Root(), "governance", "registry", "sql-slices.json")), StringComparison.Ordinal);
		}
	}
}
