namespace LocalFolderTreeSpike;

/// <summary>
/// On-disk spike state: chosen roots plus known item metadata. Local-only — no sync/Api.
/// </summary>
public sealed class LocalSpikeStateDocument
{
    public int Version { get; set; } = 1;

    public List<string> RootPaths { get; set; } = new();

    /// <summary>Keyed by full path (OrdinalIgnoreCase on load/save normalize).</summary>
    public Dictionary<string, LocalItemRecord> Items { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}
