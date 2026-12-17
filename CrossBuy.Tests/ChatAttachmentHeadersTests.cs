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
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "CrossBuy", "CrossBuy.csproj"))) d = d.Parent;
            var s = File.ReadAllText(Path.Combine(d?.FullName ?? throw new InvalidOperationException("repo root not found"),
                "CrossBuy", "Controllers", "ChatController.cs"));
            var action = s.IndexOf("public async Task<IActionResult> Attachment(int messageId", StringComparison.Ordinal);
            Assert.True(action > 0);
            var apply = s.IndexOf("UploadTypePolicy.ApplyServingHeaders(Response.Headers, item.Name, contentType);", action, StringComparison.Ordinal);
            var firstFile = s.IndexOf("return PhysicalFile(", action, StringComparison.Ordinal);
            Assert.True(apply > action && apply < firstFile, "the headers must be set before the first PhysicalFile in Attachment");
        }
    }
}
