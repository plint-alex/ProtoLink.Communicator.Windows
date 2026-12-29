using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>LFB1 AT-LFB1-7…8: global pipeline status + Sync log. Not a CMS1 remint.</summary>
[Trait("Category", "Offline")]
public class MappedSyncStatusLogLfb1Tests
{
    [Fact]
    public void FormatStatus_FolderAndStep_StartsWithSyncing()
    {
        var live = new MappedSyncLiveStatus("User_Test_1", MappedSyncPipelineStep.CloudMeta, null, MappedSyncByteDirection.None);
        var text = MappedSyncStatusFormat.FormatStatus(live);
        Assert.Equal("Syncing User_Test_1 · cloud meta", text);
        Assert.True(CloudBigFolderOpControl.IsCancellableBusyStatus(text));
        Assert.False(text.Equals("Syncing…", StringComparison.Ordinal));
    }

    [Fact]
    public void FormatStatus_FileBytes_ShowsFileAndDirection()
    {
        var live = new MappedSyncLiveStatus(
            "Notes",
            MappedSyncPipelineStep.FileBytes,
            "photo.jpg",
            MappedSyncByteDirection.Download);
        Assert.Equal("Syncing Notes · file bytes · download · photo.jpg", MappedSyncStatusFormat.FormatStatus(live));
        Assert.True(CloudBigFolderOpControl.IsCancellableBusyStatus(MappedSyncStatusFormat.FormatStatus(live)));
    }

    [Fact]
    public void FormatStatus_LocalStep()
    {
        var mapping = new SyncMappingInfo
        {
            CloudFolderName = "",
            LocalRootPath = @"C:\maps\MyNotesFolder"
        };
        var live = new MappedSyncLiveStatus(
            MappedSyncStatusFormat.FolderLabel(mapping),
            MappedSyncPipelineStep.LocalStore,
            null,
            MappedSyncByteDirection.None);
        Assert.Equal("MyNotesFolder", MappedSyncStatusFormat.FolderLabel(mapping));
        Assert.Equal("Syncing MyNotesFolder · local", MappedSyncStatusFormat.FormatStatus(live));
    }

    [Fact]
    public void SyncLog_DedupesConsecutive_AndCaps()
    {
        var log = new MappedSyncLog(capacity: 3);
        var step = new MappedSyncLiveStatus("Root", MappedSyncPipelineStep.LocalStore, null, MappedSyncByteDirection.None);
        var t = new DateTime(2026, 12, 30, 3, 20, 0);
        log.Append(step, t);
        log.Append(step, t.AddSeconds(1));
        log.Append(new MappedSyncLiveStatus("Root", MappedSyncPipelineStep.CloudMeta, null, MappedSyncByteDirection.None), t.AddSeconds(2));
        log.Append(new MappedSyncLiveStatus("Root", MappedSyncPipelineStep.FileBytes, "a.txt", MappedSyncByteDirection.Upload), t.AddSeconds(3));
        log.AppendNote("Sync complete.", t.AddSeconds(4));

        var text = log.SnapshotText();
        Assert.DoesNotContain("local", text); // capacity 3 dropped the first local line
        Assert.Contains("cloud meta", text);
        Assert.Contains("upload · a.txt", text);
        Assert.Contains("Sync complete.", text);
        Assert.Equal(3, text.Split('\n').Length);
    }
}
