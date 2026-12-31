using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using System.Text;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>
/// Installed 1.2.107/1.2.109 cold start stayed generic Syncing… because same-named
/// heal GetEntities ignored the 12s bound and ran before first-root local status.
/// </summary>
[Trait("Category", "Offline")]
public class MappedSyncColdStartHealLfb1Tests
{
    private static readonly Guid UserId = Guid.Parse("a52b6095-7952-4535-90a1-ce8bdaf7f9c7");

    [Fact]
    public async Task GetEntities_HonorsCancellationToken()
    {
        var handler = new HangUntilCancelHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var api = new CloudApiService(http);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            api.GetEntitiesAsync(new[] { Guid.NewGuid() }, includeValues: false, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task SameNamedHeal_HangHttp_StopsWhenTokenCancels()
    {
        var handler = new HangUntilCancelHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
        var runner = new SameNamedCloudFolderHealRunner(new CloudApiService(http));
        var snapshot = new[]
        {
            new CloudSyncMapping
            {
                CloudFolderId = Guid.NewGuid(),
                LocalPath = Path.GetTempPath(),
                CloudFolderName = "User_Test_1"
            }
        };
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
        var started = DateTime.UtcNow;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.TryHealAsync(snapshot, UserId, cts.Token));

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3), "heal HTTP must honor cancel");
        Assert.True(handler.SendCount >= 1);
    }

    [Fact]
    public async Task RequestFullSync_HangHealHttp_StartsPipelineWithinBound()
    {
        var root = Path.Combine(Path.GetTempPath(), "pl-lfb1-heal-" + Guid.NewGuid().ToString("N"));
        var metaDir = Path.Combine(Path.GetTempPath(), "pl-lfb1-heal-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(metaDir);
        try
        {
            var handler = new HangUntilCancelHandler();
            using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sync-test.local/") };
            var api = new CloudApiService(http);
            var store = new JsonSyncMetadataStore(metaDir);
            var sync = new RecordingSync(api, store);
            var mapping = new CloudSyncMapping
            {
                CloudFolderId = Guid.NewGuid(),
                LocalPath = root,
                CloudFolderName = "User_Test_1"
            };
            var mappings = new ObservableCollection<CloudSyncMapping> { mapping };
            var statuses = new List<string>();
            var coordinator = new CloudMappedSyncCoordinator(
                sync,
                api,
                mappings,
                reloadCurrentFolderAsync: () => Task.CompletedTask,
                setStatus: s => { lock (statuses) statuses.Add(s); },
                syncFullErrorReporter: null,
                dispatcher: null,
                isAuthenticated: () => true,
                getUserId: () => UserId.ToString(),
                onAuthRequired: null,
                onSyncCompleted: null,
                startInterval: false,
                healRunner: new SameNamedCloudFolderHealRunner(api, store));
            coordinator.SameNamedHealTimeoutForTests = TimeSpan.FromMilliseconds(400);

            var started = DateTime.UtcNow;
            await coordinator.RequestFullSyncAsync().WaitAsync(TimeSpan.FromSeconds(8));
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(8));
            Assert.Equal(1, sync.SynchronizeAllCount);
            Assert.Contains(statuses, s => s.Contains("User_Test_1", StringComparison.Ordinal)
                                          && s.Contains("local", StringComparison.Ordinal));
            Assert.DoesNotContain("No Sync log yet.", sync.SyncLog.SnapshotText());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
            try { Directory.Delete(metaDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class RecordingSync : CloudFolderSynchronizer
    {
        public RecordingSync(CloudApiService api, JsonSyncMetadataStore store)
            : base(api, store)
        {
        }

        public int SynchronizeAllCount { get; private set; }

        public override Task<bool> SynchronizeAllAsync(
            IEnumerable<CloudSyncMapping> mappings,
            Action<string> reportStatus,
            Action<Exception>? reportFullError,
            Action? onAuthRequired = null,
            CancellationToken cancellationToken = default)
        {
            SynchronizeAllCount++;
            PrimeColdStartLocalStatus(mappings, reportStatus);
            reportStatus("Sync complete.");
            return Task.FromResult(true);
        }
    }

    private sealed class HangUntilCancelHandler : HttpMessageHandler
    {
        public int SendCount;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref SendCount);
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", Encoding.UTF8, "application/json")
            };
        }
    }
}
