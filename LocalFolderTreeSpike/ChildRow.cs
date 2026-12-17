namespace LocalFolderTreeSpike;

/// <summary>Right-panel row for a direct child of the selected folder.</summary>
public sealed class ChildRow
{
    public required string Name { get; init; }

    /// <summary>File size as string, or "—" for folders.</summary>
    public required string SizeDisplay { get; init; }

    /// <summary>Content hash for files, or "—" for folders.</summary>
    public required string HashDisplay { get; init; }

    public required DateTimeOffset StateUpdatedAt { get; init; }

    public required string FullPath { get; init; }

    public required bool IsDirectory { get; init; }

    public required string StatusDisplay { get; init; }

    public required string BytePlanDisplay { get; init; }

    public required SpikeChromeKind Chrome { get; init; }
}
