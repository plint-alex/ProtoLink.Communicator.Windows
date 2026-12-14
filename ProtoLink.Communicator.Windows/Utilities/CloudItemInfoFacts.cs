namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// QDN1 / CIP2 / FPI2 — facts-only body for the Quick store <c>Info</c> popup.
/// No Open/Download/Share/Map/Cancel/Retry actions belong here.
/// Order: Presence, Sync, Contents, Size, Synced mapping, Id (secondary), Note.
/// </summary>
public static class CloudItemInfoFacts
{
    public sealed record Snapshot(
        string Title,
        string? PresenceLabel,
        string? SyncLabel,
        string? IdText,
        string? ChildCountText,
        string? SizeText,
        string? MappingPath,
        string? ShareHint);

    public static IReadOnlyList<(string Label, string Value)> Rows(Snapshot snapshot)
    {
        var list = new List<(string, string)>(7);
        if (!string.IsNullOrWhiteSpace(snapshot.PresenceLabel))
            list.Add(("Presence", snapshot.PresenceLabel.Trim()));
        if (!string.IsNullOrWhiteSpace(snapshot.SyncLabel))
            list.Add(("Sync", snapshot.SyncLabel.Trim()));
        if (!string.IsNullOrWhiteSpace(snapshot.ChildCountText))
            list.Add(("Contents", snapshot.ChildCountText.Trim()));
        if (!string.IsNullOrWhiteSpace(snapshot.SizeText))
            list.Add(("Size", snapshot.SizeText.Trim()));
        if (!string.IsNullOrWhiteSpace(snapshot.MappingPath))
            list.Add(("Synced mapping", snapshot.MappingPath.Trim()));
        if (!string.IsNullOrWhiteSpace(snapshot.IdText))
            list.Add(("Id", snapshot.IdText.Trim()));
        if (!string.IsNullOrWhiteSpace(snapshot.ShareHint))
            list.Add(("Note", snapshot.ShareHint.Trim()));
        return list;
    }
}
