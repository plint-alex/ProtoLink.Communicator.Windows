namespace ProtoLink.Communicator.Windows.Services.Sync;

/// <summary>
/// Before Sync AddEntity/AddFile, reuse an existing CloudFile/CloudFolder sibling under the
/// same parent with the same display name (Cloud can hold same-name siblings; local FS cannot).
/// Prefer newest UpdateTime, then Id — matches devops cleanup keep-newest for files.
/// </summary>
public static class SameNamedCloudSibling
{
    /// <summary>
    /// Match-before-create outcome. <see cref="MatchBeforeCreateDecision.Skip"/> must never
    /// fall through to AddEntity — that minted same-name Cloud siblings after PreferExisting
    /// + WouldCollapse null-and-create (MyNotesFolder regrowth / tip 1.1.26 Soft Ready class).
    /// </summary>
    public enum MatchBeforeCreateDecision
    {
        /// <summary>No same-name sibling under parent; listing proved absence.</summary>
        Create,
        /// <summary>Reuse PreferExisting id (update/adopt into meta).</summary>
        Adopt,
        /// <summary>Sibling exists but unsafe to adopt, or listing failed — refuse create.</summary>
        Skip
    }

    public static RemoteEntryInfo? PreferExisting(
        Guid parentId,
        string displayName,
        bool isFolder,
        IEnumerable<RemoteEntryInfo> siblings)
    {
        var name = displayName.Trim();
        if (name.Length == 0 || parentId == Guid.Empty)
            return null;

        RemoteEntryInfo? best = null;
        foreach (var s in siblings)
        {
            if (s.ParentId != parentId) continue;
            if (s.IsFolder != isFolder) continue;
            if (string.IsNullOrWhiteSpace(s.Name)) continue;
            if (!string.Equals(s.Name.Trim(), name, StringComparison.OrdinalIgnoreCase))
                continue;
            // Skip synthetic file-{guid} labels — not a real display-name match.
            if (!isFolder &&
                string.Equals(s.Name.Trim(), $"file-{s.Id:N}", StringComparison.OrdinalIgnoreCase))
                continue;
            if (best == null || ComparePrefer(s, best) < 0)
                best = s;
        }

        return best;
    }

    /// <summary>
    /// Decide create vs adopt vs skip. When a same-name sibling exists but meta WouldCollapse
    /// blocks adopt, returns Skip — never Create (no blind same-name mint).
    /// </summary>
    public static MatchBeforeCreateDecision DecideMatchBeforeCreate(
        RemoteEntryInfo? preferExisting,
        bool listingOk,
        bool wouldCollapseIfAdopted)
    {
        if (preferExisting != null)
            return wouldCollapseIfAdopted
                ? MatchBeforeCreateDecision.Skip
                : MatchBeforeCreateDecision.Adopt;
        if (!listingOk)
            return MatchBeforeCreateDecision.Skip;
        return MatchBeforeCreateDecision.Create;
    }

    /// <summary>Newer UpdateTime wins; then smaller Id. Returns &lt;0 when a is preferred over b.</summary>
    private static int ComparePrefer(RemoteEntryInfo a, RemoteEntryInfo b)
    {
        var aTime = a.UpdateTime ?? DateTime.MinValue;
        var bTime = b.UpdateTime ?? DateTime.MinValue;
        var byTime = bTime.CompareTo(aTime); // newer first
        if (byTime != 0) return byTime;
        return a.Id.CompareTo(b.Id);
    }
}
