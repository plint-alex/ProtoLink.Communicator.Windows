namespace LocalFolderTreeSpike;

/// <summary>
/// One persisted local item (file or folder). Includes sync/status chrome for tree + folder view (LFS1).
/// stateUpdatedAt is when this row was added/changed in local state — not raw FS mtime.
/// </summary>
public sealed record LocalItemRecord
{
    public string FullPath { get; init; } = "";

    public string Name { get; init; } = "";

    public bool IsDirectory { get; init; }

    /// <summary>File byte length; null for directories or cloud-only Add rows.</summary>
    public long? SizeBytes { get; init; }

    /// <summary>Content hash for files; null for directories or cloud-only Add rows.</summary>
    public string? ContentHash { get; init; }

    public DateTimeOffset StateUpdatedAt { get; init; }

    /// <summary>True when scanner enumerated this folder's direct children (FTM1 Incomplete until true).</summary>
    public bool ChildrenMetaKnown { get; init; }

    /// <summary>True after cloud fixture reconcile for this item.</summary>
    public bool CloudMetaKnown { get; init; }

    public long? CloudSizeBytes { get; init; }

    public string? CloudContentHash { get; init; }

    public BytePlanKind BytePlan { get; init; }

    /// <summary>Persisted chrome for tree + folder view (gray Incomplete until complete).</summary>
    public SpikeChromeKind Chrome { get; init; } = SpikeChromeKind.Incomplete;
}
