namespace LocalFolderTreeSpike;

/// <summary>
/// One persisted local item (file or folder). stateUpdatedAt is when this row was added/changed in local state — not raw FS mtime.
/// </summary>
public sealed record LocalItemRecord
{
    public string FullPath { get; init; } = "";

    public string Name { get; init; } = "";

    public bool IsDirectory { get; init; }

    /// <summary>File byte length; null for directories.</summary>
    public long? SizeBytes { get; init; }

    /// <summary>Content hash for files; null for directories.</summary>
    public string? ContentHash { get; init; }

    public DateTimeOffset StateUpdatedAt { get; init; }
}
