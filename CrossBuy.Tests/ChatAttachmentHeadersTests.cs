using System;
using System.IO;
using Xunit;

namespace CrossBuy.Tests
{
    // §4 item 5 follow-up: /Chat/Attachment is served by its controller, not by PrivateFileGate, so it set nosniff only
    // on the preview branch. Every file door now applies the same headers. DB-free: reads the controller.
    public class ChatAttachmentHeadersTests
    {
        [Fact]
        public void Chat_attachment_applies_the_shared_serving_headers_before_every_branch()
        {
            var d = new DirectoryInfo(TestSourceRoot.Find());   // CROSSBUY_REPO_ROOT, then up from bin, then from cwd
            var s = File.ReadAllText(Path.Combine(d?.FullName ?? throw new InvalidOperationException("repo root not found"),
                "CrossBuy", "Controllers", "ChatController.cs"));
            var action = s.IndexOf("public async Task<IActionResult> Attachment(int messageId", StringComparison.Ordinal);
            Assert.True(action > 0);
            // §28b: Attachment has three file branches (a platform document, a library file, a message from before the
            // document platform), and all three answer through ONE helper, Serve, which sets the headers before it returns
            // any bytes. Attachment itself returns no file of its own.
            var serve = s.IndexOf("private IActionResult Serve(Stream? stream, string? physicalPath, string name, string contentType,", action, StringComparison.Ordinal);
            Assert.True(serve > action, "Serve must follow Attachment");
            var body = s.Substring(action, serve - action);
            Assert.DoesNotContain("PhysicalFile(", body);
            Assert.DoesNotContain("return File(", body);
            Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(body, @"return Serve\(").Count);
            var apply = s.IndexOf("UploadTypePolicy.ApplyServingHeaders(Response.Headers, name, contentType);", serve, StringComparison.Ordinal);
            var firstFile = Math.Min(s.IndexOf("File(stream, contentType", serve, StringComparison.Ordinal), s.IndexOf("PhysicalFile(physicalPath!", serve, StringComparison.Ordinal));
            Assert.True(apply > serve && apply < firstFile, "the headers must be set before the first file in Serve");
        }
    }
}
