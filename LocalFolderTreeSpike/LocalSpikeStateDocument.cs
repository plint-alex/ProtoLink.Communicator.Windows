namespace LocalFolderTreeSpike;

/// <summary>
/// On-disk spike state: roots, item metadata + statuses, and local-first phase evidence.
/// </summary>
public sealed class LocalSpikeStateDocument
{
    public int Version { get; set; } = 2;

    public List<string> RootPaths { get; set; } = new();

    /// <summary>Keyed by full path (OrdinalIgnoreCase on load/save normalize).</summary>
    public Dictionary<string, LocalItemRecord> Items { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Last completed paint/update phase for Soft Ready evidence (local-paint → local-scan → cloud-reconcile).</summary>
    public string LastPaintPhase { get; set; } = "";

    /// <summary>Ordered phase markers for local-first proof (persisted for cold-start inspect).</summary>
    public List<string> PhaseLog { get; set; } = new();
}
