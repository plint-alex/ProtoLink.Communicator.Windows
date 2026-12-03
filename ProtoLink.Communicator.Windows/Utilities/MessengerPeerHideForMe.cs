namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// NDC1 1:1 delete-from-list = durable local hide-for-me (not message DeleteEntity / Cloud revoke).
/// Keyed by partnerUserId for the actor; re-applied after contacts refresh.
/// </summary>
public static class MessengerPeerHideForMe
{
    public static IReadOnlyList<T> OmitHiddenPeers<T>(
        IEnumerable<T> contacts,
        IEnumerable<Guid> hiddenPartnerIds,
        Func<T, bool> isGroup,
        Func<T, Guid> idOf)
    {
        var hidden = hiddenPartnerIds.Where(id => id != Guid.Empty).ToHashSet();
        if (hidden.Count == 0)
            return contacts as IReadOnlyList<T> ?? contacts.ToList();
        return contacts.Where(row => isGroup(row) || !hidden.Contains(idOf(row))).ToList();
    }

    public static IReadOnlySet<Guid> WithHiddenPartner(
        IEnumerable<Guid> hiddenPartnerIds,
        Guid partnerUserId)
    {
        if (partnerUserId == Guid.Empty)
            return hiddenPartnerIds.Where(id => id != Guid.Empty).ToHashSet();
        return hiddenPartnerIds
            .Where(id => id != Guid.Empty)
            .Append(partnerUserId)
            .ToHashSet();
    }

    /// <summary>Groups and self-chat are not hide-for-me targets in cycle-1.</summary>
    public static bool CanHidePeer(bool isGroup, Guid? selfUserId, Guid partnerUserId)
    {
        if (isGroup) return false;
        if (partnerUserId == Guid.Empty) return false;
        if (selfUserId is Guid me && me == partnerUserId) return false;
        return true;
    }
}
