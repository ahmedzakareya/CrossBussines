using CrossBuy.BL.Documents;
using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Communication;

/// <summary>
/// §28/§28b (2026-12-26): the ONE way a chat file is kept and read. Every chat writer (a message attachment from the web or
/// the app, a video message and its poster, a group picture, a shared document's copy) puts the bytes on the document
/// platform, owned by the conversation, and lists them in the File Manager as a document item (StoredPath null). Nothing
/// is written under wwwroot any more; PrivateFileGate refuses the old chat folders to every static request.
///
/// Reading opens the document through the platform, which asks the conversation's own rule again on every open, so a
/// door that forgot its own check would still be refused. Files kept before this change (a StoredPath under
/// /uploads/library/{company}/chat/) are read on the server by path, after the door's membership check.
/// </summary>
public static class ChatFileStore
{
    public sealed record Kept(int LibraryItemId, long DocumentId);

    /// Keeps <paramref name="content"/> for conversation <paramref name="conversationId"/>; null when the platform refused
    /// (not a member, not allowed to send, store failure). The File Manager row is removed again if listing it fails.
    public static async Task<Kept?> KeepAsync(IPlatformDocumentService documents, IFileManagerService files,
        int companyId, int employeeId, string entityType, int conversationId, Stream content, string fileName,
        string contentType, long size, string reason, CancellationToken ct = default)
    {
        var upload = await documents.UploadAsync(new DocumentUploadRequest
        {
            EntityType = entityType, EntityId = conversationId, FileName = fileName, ContentType = contentType, Reason = reason,
        }, content, ct);
        if (!upload.Ok || upload.DocumentId <= 0) return null;
        var item = await files.AddDocumentFileAsync(companyId, employeeId, null, fileName, upload.DocumentId, contentType, size);
        return new Kept(item, upload.DocumentId);
    }

    /// The bytes of File Manager item <paramref name="itemId"/>, when it is a platform document (a new chat file). Null for
    /// an item kept the old way (use its StoredPath), for another company's item, or when the platform refuses.
    public static async Task<DocumentContent?> OpenDocumentAsync(CrossDbContext db, IPlatformDocumentService documents,
        int companyId, int itemId, CancellationToken ct = default)
    {
        var doc = await db.Set<CrossBuy.Models.Context.Library.LibraryItem>().AsNoTracking()
            .Where(i => i.Id == itemId && i.CompanyID == companyId).Select(i => i.DocumentId).FirstOrDefaultAsync(ct);
        return doc is long id ? await documents.OpenCurrentAsync(id, ct) : null;
    }

    /// The document behind File Manager item <paramref name="itemId"/>, or null when it was kept the old way.
    public static Task<long?> DocumentOfAsync(CrossDbContext db, int companyId, int itemId, CancellationToken ct = default)
        => db.Set<CrossBuy.Models.Context.Library.LibraryItem>().AsNoTracking()
            .Where(i => i.Id == itemId && i.CompanyID == companyId).Select(i => i.DocumentId).FirstOrDefaultAsync(ct);

    /// The File Manager item a message's attachment path names (…fileId=N), or null.
    public static int? FileIdOf(string? attachmentPath, string key = "fileId")
    {
        if (string.IsNullOrEmpty(attachmentPath)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(attachmentPath, @"[?&]" + key + @"=(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out var n) && n > 0 ? n : null;
    }

    /// Reads a stream to the end (the transcriber needs the bytes; a video door streams instead).
    public static async Task<byte[]> ReadAllAsync(Stream s, CancellationToken ct = default)
    {
        await using (s)
        {
            using var ms = new MemoryStream();
            await s.CopyToAsync(ms, ct);
            return ms.ToArray();
        }
    }
}
