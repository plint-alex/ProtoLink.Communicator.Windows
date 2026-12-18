namespace LocalFolderTreeSpike;

public enum CloudInventoryKind
{
    Fixture,
    Live
}

/// <summary>
/// THA1: live Cloud when Communicator login works and the local root is mapped;
/// Soft Ready fixture otherwise (offline tests / unmapped roots).
/// </summary>
public static class CloudInventorySelector
{
    public static CloudInventoryKind Choose(bool loginAvailable, bool mappingFound) =>
        loginAvailable && mappingFound ? CloudInventoryKind.Live : CloudInventoryKind.Fixture;

    /// <summary>LBS1 apply stays on Soft Ready fixture only — live compare must not rewrite mapped trees.</summary>
    public static bool ShouldApplyBytePlans(CloudInventoryKind kind) =>
        kind == CloudInventoryKind.Fixture;
}
