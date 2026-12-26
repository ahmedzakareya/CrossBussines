using CrossBuy.BL.Platform;
using CrossBuy.Models.Context;
using CrossBuy.Models.Platform;
using Microsoft.EntityFrameworkCore;

namespace CrossBuy.BL.Communication;

/// <summary>
/// §28/§28b (2026-12-26): chat files on the document platform. They used to sit under wwwroot/uploads/library/{company}/chat/,
/// where any signed-in employee of the company could open a PRIVATE conversation's photo, video or voice note by its URL
/// (proved live: a non-member got 200). Now the platform keeps the bytes and these resolvers put each file under its
/// conversation, so the Communication module's own record rule decides every read. A conversation that does not exist, or
/// is another company's, has no owner: the platform answers with its one bare refusal.
/// </summary>
public abstract class ChatDocumentOwnerResolverBase(CrossDbContext db) : IDocumentOwnerResolver
{
    public abstract string EntityType { get; }

    public Task<int?> OwningCompanyIdAsync(int entityId, CancellationToken cancellationToken = default)
        => db.Conversations.AsNoTracking().Where(c => c.ID == entityId && entityId > 0)
            .Select(c => (int?)c.CompanyID).FirstOrDefaultAsync(cancellationToken);

    public PermissionTarget TargetFor(int entityId, int companyId) => PermissionTarget.ForConversation(entityId, companyId);

    public abstract string ModuleActionFor(DocumentAction action);
}

/// <summary>A file sent in a conversation: a message attachment, a video message and its poster, a voice note, a shared
/// document's File Manager copy. Members only (`read`), with NO public-group exception: a public group's messages are still
/// its members' messages. Adding one is sending (`send`).</summary>
public sealed class ChatMessageFileOwnerResolver(CrossDbContext db) : ChatDocumentOwnerResolverBase(db)
{
    public override string EntityType => EntityRegistry.ChatMessageFile;

    public override string ModuleActionFor(DocumentAction action) => action switch
    {
        DocumentAction.View or DocumentAction.Download => CommunicationActions.Read,
        DocumentAction.Upload or DocumentAction.Replace => CommunicationActions.Send,
        _ => "chat-document-unsupported",   // delete, submit, verify: a sent message's file is not withdrawn this way
    };
}

/// <summary>A group's picture. Seeing it follows `group-picture-view` (a member, or anyone in the company when the group is
/// public, since the public-groups list shows it); changing it needs `manage-group`, as the group settings do.</summary>
public sealed class ChatGroupPictureOwnerResolver(CrossDbContext db) : ChatDocumentOwnerResolverBase(db)
{
    public override string EntityType => EntityRegistry.ChatGroupPicture;

    public override string ModuleActionFor(DocumentAction action) => action switch
    {
        DocumentAction.View or DocumentAction.Download => CommunicationActions.GroupPictureView,
        DocumentAction.Upload or DocumentAction.Replace => CommunicationActions.ManageGroup,
        _ => "chat-document-unsupported",
    };
}
