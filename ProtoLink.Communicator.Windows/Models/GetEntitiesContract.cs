namespace ProtoLink.Communicator.Windows.Models;

public class GetEntitiesContract
{
    public Guid[]? Ids { get; set; }
    public Guid[]? ParentIds { get; set; }
    public Guid[]? IdsToFindParents { get; set; }
    public int Skip { get; set; }
    public int? Take { get; set; }
    public bool IncludeValues { get; set; }

    /// <summary>
    /// When true with multiple ParentIds, match children of ANY parent (OR).
    /// Default false = historical AND (my CloudRoots = root kind + folder kind + me).
    /// </summary>
    public bool ParentIdsMatchAny { get; set; }

    /// <summary>
    /// Optional 1:1 conversation scope for Message entities: 1 id (self-chat) or 2 ids (pair).
    /// Server filters sender:/receiver: both directions, newest-first. Omit for legacy global list.
    /// XOR with <see cref="ConversationGroupId"/> (NFR-GRAPH-MGC1 / CHATS1).
    /// </summary>
    public Guid[]? ConversationUserIds { get; set; }

    /// <summary>
    /// Optional group conversation scope (MGC1). XOR with <see cref="ConversationUserIds"/>.
    /// </summary>
    public Guid? ConversationGroupId { get; set; }

    /// <summary>S6 Shared with me: list caller's direct share roots (no parentIds).</summary>
    public bool SharedWithMe { get; set; }
}
