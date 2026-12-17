using Microsoft.AspNetCore.Http;

namespace CrossBuy.BL.Platform
{
    // ===== Attachment policy (F8-B) =====
    // A conservative allow-list for ordinary business files and images. Everything not named here is
    // refused, which is the safe default direction: a missing office format is an inconvenience, whereas a
    // missing entry in a block-list is a vulnerability.
    //
    // ACTIVE SAME-ORIGIN CONTENT IS ABSENT ON PURPOSE. .html, .htm, .svg, .xhtml, .js and friends are not
    // listed. Chat attachments are served through a membership-checked action from the company document
    // library; active same-origin content would still be a stored-XSS risk for conversation members.
    public static class UploadTypePolicy
    {
        private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".avif", ".jfif", ".tif", ".tiff" };

        private static readonly HashSet<string> Documents = new(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".txt", ".csv", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".zip", ".rtf", ".odt", ".ods" };

        // Declared content types that must never be accepted whatever the extension says. The browser's
        // Content-Type is attacker-controlled, so it is used only to REFUSE, never to permit — a mismatch
        // means one of the two is lying and the upload is not worth the risk either way.
        private static readonly string[] ActiveTypes =
        { "text/html", "application/xhtml", "image/svg", "application/javascript", "text/javascript",
          "application/x-httpd", "application/xml", "text/xml" };

        // Voice messages (Communication, owner 2026-11-18): recorded in the browser, passive audio only.
        private static readonly HashSet<string> Audio = new(StringComparer.OrdinalIgnoreCase)
        { ".webm", ".ogg", ".m4a", ".mp3", ".wav" };

        public static bool IsImage(string? ext) => ext != null && Images.Contains(ext);
        public static bool IsAudio(string? ext) => ext != null && Audio.Contains(ext);

        // Only passive, browser-previewable formats may be served inline from the same origin.
        // In particular SVG, HTML/XML and unknown types stay downloads even if their names look safe.
        public static bool IsSafeInlinePreview(string? fileName, string? contentType)
        {
            var ext = Path.GetExtension(fileName ?? string.Empty);
            var type = (contentType ?? string.Empty).Split(';', 2)[0].Trim();
            if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                return type.Equals("application/pdf", StringComparison.OrdinalIgnoreCase);
            if (ext.Equals(".txt", StringComparison.OrdinalIgnoreCase))
                return type.Equals("text/plain", StringComparison.OrdinalIgnoreCase);
            if (ext.Equals(".csv", StringComparison.OrdinalIgnoreCase))
                return type.Equals("text/csv", StringComparison.OrdinalIgnoreCase) ||
                       type.Equals("application/csv", StringComparison.OrdinalIgnoreCase) ||
                       type.Equals("text/plain", StringComparison.OrdinalIgnoreCase);

            var expectedImageType = ext.ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" or ".jfif" => "image/jpeg",
                ".png" => "image/png",
                ".gif" => "image/gif",
                ".bmp" => "image/bmp",
                ".webp" => "image/webp",
                ".avif" => "image/avif",
                ".tif" or ".tiff" => "image/tiff",
                _ => null,
            };
            if (Audio.Contains(ext))   // a voice message plays in place: audio types only (a recorded .webm is audio/webm)
                return type.StartsWith("audio/", StringComparison.OrdinalIgnoreCase);
            return expectedImageType != null && type.Equals(expectedImageType, StringComparison.OrdinalIgnoreCase);
        }

        // NAMED FOR WHAT IT IS. This was called IsAllowed, and CBA003 correctly flagged that: an
        // "IsAllowed" predicate inside a mutating endpoint reads as an authorization decision, and this is
        // not one — it is a file-type policy. The authorization for that endpoint is CanSendToAsync, called
        // immediately before it. Declaring this type as an authority would have made the analyzer quiet by
        // recording something untrue, so the misleading name was fixed instead.
        public static bool IsAcceptedType(string? ext, string? declaredContentType)
        {
            if (string.IsNullOrWhiteSpace(ext)) return false;                     // no extension: refuse
            if (!Images.Contains(ext) && !Documents.Contains(ext) && !Audio.Contains(ext)) return false;   // not on the list: refuse
            if (!string.IsNullOrWhiteSpace(declaredContentType))
            {
                var ct = declaredContentType.Trim().ToLowerInvariant();
                if (ActiveTypes.Any(a => ct.StartsWith(a, StringComparison.Ordinal))) return false;
                // An extension claiming to be an image while the browser declares something else is a
                // mismatch, and a mismatch is refused rather than reconciled.
                if (Images.Contains(ext) && !ct.StartsWith("image/", StringComparison.Ordinal)) return false;
                if (Audio.Contains(ext) && !ct.StartsWith("audio/", StringComparison.Ordinal)) return false;
            }
            return true;
        }
        // ---- §4 PHASE 0 item 5 (2026-12-16): the one place every upload door and every file response asks ----
        //
        // Moved here unchanged from ChatAttachments (BL/ChatService.cs keeps thin forwarders), so chat, mail,
        // tasks, the File Manager, documents and the image doors share ONE list instead of each keeping its own.

        // A logo may also be an SVG: company and branch logos only. It is served inert (see ApplyServingHeaders):
        // as an <img> a browser never runs its scripts, and opened directly it is a sandboxed download.
        public static bool IsAcceptedLogo(string? ext, string? declaredContentType)
        {
            if (string.Equals(ext, ".svg", StringComparison.OrdinalIgnoreCase))
            {
                var ct = (declaredContentType ?? "").Split(';', 2)[0].Trim();
                return ct.Length == 0 || ct.Equals("image/svg+xml", StringComparison.OrdinalIgnoreCase);
            }
            return IsImage(ext) && IsAcceptedType(ext, declaredContentType);
        }

        // An image-only door (item pictures, category icons, brand logos): a raster image and nothing else.
        public static bool IsAcceptedImage(string? ext, string? declaredContentType)
            => IsImage(ext) && IsAcceptedType(ext, declaredContentType);

        // Chat video messages and their posters: passive media the browser plays in place.
        public static bool IsPassiveVideo(string? fileName, string? contentType)
        {
            var ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
            var type = (contentType ?? string.Empty).Split(';', 2)[0].Trim();
            return (ext == ".mp4" && type.Equals("video/mp4", StringComparison.OrdinalIgnoreCase))
                || (ext == ".webm" && type.Equals("video/webm", StringComparison.OrdinalIgnoreCase));
        }

        // What the browser may render in place. Everything else downloads.
        public static bool ServeInline(string? fileName, string? contentType)
            => IsSafeInlinePreview(fileName, contentType) || IsPassiveVideo(fileName, contentType);

        public const string SandboxPolicy = "sandbox; default-src 'none'";

        // Every uploaded file response, old files and new: never sniffed; anything not safe to render in place is a
        // download that, even if opened, runs nothing (sandbox CSP). No file or row is changed for this.
        public static void ApplyServingHeaders(Microsoft.AspNetCore.Http.IHeaderDictionary headers, string? fileName, string? contentType)
        {
            headers["X-Content-Type-Options"] = "nosniff";
            if (ServeInline(fileName, contentType)) return;
            headers["Content-Disposition"] = "attachment";
            headers["Content-Security-Policy"] = SandboxPolicy;
        }
    }
}
