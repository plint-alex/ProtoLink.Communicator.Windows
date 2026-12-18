namespace LocalFolderTreeSpike;

/// <summary>One Communicator mapped folder (from cloud-sync-mappings.json).</summary>
public sealed class CloudSyncMapping
{
    public Guid CloudFolderId { get; set; }

    public string LocalPath { get; set; } = "";

    public string CloudFolderName { get; set; } = "";
}
