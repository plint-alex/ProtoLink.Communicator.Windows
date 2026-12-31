using System.Collections.ObjectModel;
using System.Net.Http;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>LDS1 AT-LDS1-1…6 offline: Sync writes store; UI paints store; chrome is stored.</summary>
[Trait("Category", "Offline")]
public class UiLocalDbSyncLds1Tests
{
    [Fact]
    public void ExclusiveSync_DoesNotReloadListingAsPipelineStep()
    {
        Assert.False(UiLocalDbSyncLds1.ExclusiveSyncReloadsListingAsPipelineStep);
        Assert.False(UiLocalDbSyncLds1.PipelineStepMarshalsUiRefresh);
    }

    [Fact]
    public void Nav_WhenStoreKnowsFolder_DoesNotAwaitGetEntities()
    {
        Assert.False(UiLocalDbSyncLds1.ShouldAwaitLiveGetEntitiesOnNav(listingCachePresent: true, metaKnown: false));
        Assert.False(UiLocalDbSyncLds1.ShouldAwaitLiveGetEntitiesOnNav(listingCachePresent: false, metaKnown: true));
        Assert.True(UiLocalDbSyncLds1.StoreKnowsListing(listingCachePresent: true, metaKnown: false));
        Assert.True(UiLocalDbSyncLds1.ShouldAwaitLiveGetEntitiesOnNav(listingCachePresent: false, metaKnown: false));
    }

    [Fact]
    public void ClickPath_DoesNotScanMappedDisk()
    {
        Assert.False(UiLocalDbSyncLds1.ShouldScanMappedDiskOnClickPath(storeHasFolder: true));
        Assert.False(UiLocalDbSyncLds1.ShouldScanMappedDiskOnClickPath(storeHasFolder: false));
    }

    [Fact]
    public async Task LocalPush_DoesNotInvokeListingReload()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-lds1-push-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var fake = new Lds1SyncFake();
            var mapping = new CloudSyncMapping
            {
                CloudFolderId = Guid.NewGuid(),
                LocalPath = root,
                CloudFolderName = "User_Test_1"
            };
            var mappings = new ObservableCollection<CloudSyncMapping> { mapping };
            var reloadCount = 0;
            var coordinator = new CloudMappedSyncCoordinator(
                fake,
                new CloudApiService(new HttpClient()),
                mappings,
                reloadCurrentFolderAsync: () =>
                {
                    Interlocked.Increment(ref reloadCount);
                    return Task.CompletedTask;
                },
                setStatus: _ => { },
                syncFullErrorReporter: null,
                dispatcher: null,
                isAuthenticated: () => true,
                getUserId: () => null,
                onAuthRequired: null,
                onSyncCompleted: null,
                startInterval: false);

            await coordinator.RequestLocalPushAsync().WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal(0, reloadCount);
            Assert.False(coordinator.IsSyncActiveForTests);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task FullSync_DoesNotInvokeListingReload_AndKeepsPipelineOrder()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-lds1-full-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var fake = new Lds1SyncFake();
            var mapping = new CloudSyncMapping
            {
                CloudFolderId = Guid.NewGuid(),
                LocalPath = root,
                CloudFolderName = "User_Test_1"
            };
            var mappings = new ObservableCollection<CloudSyncMapping> { mapping };
            var reloadCount = 0;
            var coordinator = new CloudMappedSyncCoordinator(
                fake,
                new CloudApiService(new HttpClient()),
                mappings,
                reloadCurrentFolderAsync: () =>
                {
                    Interlocked.Increment(ref reloadCount);
                    return Task.CompletedTask;
                },
                setStatus: _ => { },
                syncFullErrorReporter: null,
                dispatcher: null,
                isAuthenticated: () => true,
                getUserId: () => null,
                onAuthRequired: null,
                onSyncCompleted: null,
                startInterval: false);

            await coordinator.RequestFullSyncAsync().WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal(0, reloadCount);
            Assert.Equal(
                new[]
                {
                    MappedSyncPipelineStep.LocalStore,
                    MappedSyncPipelineStep.CloudMeta,
                    MappedSyncPipelineStep.FileBytes
                },
                fake.Steps);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void StoredChrome_PaintAndClick_DoNotRecalcWhenStoreHasRow()
    {
        Assert.False(UiLocalDbSyncLds1.ShouldRecalcStoredChromeOnPaint(storeHasField: true));
        Assert.True(UiLocalDbSyncLds1.ShouldRecalcStoredChromeOnPaint(storeHasField: false));
        Assert.False(UiLocalDbSyncLds1.ShouldProbeDiskForStoredChromeOnClick(storeHasRow: true));
        Assert.False(UiLocalDbSyncLds1.ShouldProbeDiskForStoredChromeOnClick(storeHasRow: false));
        Assert.False(UiLocalDbSyncLds1.ShouldRehashOnPaint(storeHasHash: true));
        Assert.True(FolderTreeStoredChrome.TryParsePresence(
            "Both", out var presence));
        Assert.Equal(CloudInteractiveListing.CloudPresenceKind.Both, presence);
        Assert.True(FolderTreeStoredChrome.TryParseContentKind(
            "NoteMixed", out var kind));
        Assert.Equal(CloudInteractiveListing.FolderContentKind.NoteMixed, kind);
        Assert.Equal(
            QuickStoreNotesPaneMode.Both,
            FolderTreeStoredChrome.NotesModeFromContentKind(kind));
    }

    [Fact]
    public void MissingMappedPath_SoftFailEmptyKids_Continues()
    {
        var missing = Path.Combine(Path.GetTempPath(), "pl-lds1-missing-" + Guid.NewGuid().ToString("N"));
        var kids = CloudInteractiveListing.TryListLocalChildren(missing);
        Assert.Empty(kids);
    }

    private sealed class Lds1SyncFake : CloudFolderSynchronizer
    {
        public Lds1SyncFake() : base(new CloudApiService(new HttpClient())) { }

        public List<MappedSyncPipelineStep> Steps { get; } = new();

        public override bool AnyMappingNeedsRemoteBootstrap(IEnumerable<CloudSyncMapping> mappings) =>
            false;

        public override async Task<int> PushLocalChangesAllAsync(
            IEnumerable<CloudSyncMapping> mappings,
            Action<string> reportStatus,
            Action<Exception>? reportFullError,
            Action? onAuthRequired = null,
            CancellationToken cancellationToken = default)
        {
            reportStatus("Uploading local changes…");
            await Task.Yield();
            reportStatus("No local changes to upload.");
            return 0;
        }

        public override void PrimeColdStartLocalStatus(
            IEnumerable<CloudSyncMapping> mappings,
            Action<string> reportStatus)
        {
            _ = mappings;
            _ = reportStatus;
        }

        public override async Task<bool> SynchronizeAllAsync(
            IEnumerable<CloudSyncMapping> mappings,
            Action<string> reportStatus,
            Action<Exception>? reportFullError,
            Action? onAuthRequired = null,
            CancellationToken cancellationToken = default)
        {
            reportStatus("Syncing…");
            if (OnPipelineUiRefreshAsync != null)
                await OnPipelineUiRefreshAsync().ConfigureAwait(false);
            Steps.Add(MappedSyncPipelineStep.LocalStore);
            if (OnPipelineUiRefreshAsync != null)
                await OnPipelineUiRefreshAsync().ConfigureAwait(false);
            Steps.Add(MappedSyncPipelineStep.CloudMeta);
            if (OnPipelineUiRefreshAsync != null)
                await OnPipelineUiRefreshAsync().ConfigureAwait(false);
            Steps.Add(MappedSyncPipelineStep.FileBytes);
            reportStatus("Sync complete.");
            await Task.Yield();
            return true;
        }
    }
}
