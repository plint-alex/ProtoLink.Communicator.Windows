namespace LocalFolderTreeSpike;

/// <summary>
/// Spike chrome mirroring CLOSED FTM1/MQI1 contract spirit (not Communicator remint).
/// Incomplete/Unknown = gray; Mapped green only when completely known/synced.
/// </summary>
public enum SpikeChromeKind
{
    Incomplete = 0,
    Local = 1,
    Cloud = 2,
    Mapped = 3,
    MappedNotSynced = 4
}
