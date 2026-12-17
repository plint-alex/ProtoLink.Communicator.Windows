namespace LocalFolderTreeSpike;

/// <summary>One cloud-side file row in a Soft Ready disposable fixture (no SyncEngine).</summary>
public sealed record CloudFileSnapshot
{
    /// <summary>Path relative to the mapped root (forward or backslash accepted).</summary>
    public string RelativePath { get; init; } = "";

    public long SizeBytes { get; init; }

    public string ContentHash { get; init; } = "";

    /// <summary>
    /// Soft Ready disposable body for LBS1 Apply (Add/Update). Null = meta-only mark.
    /// </summary>
    public byte[]? Payload { get; init; }
}
