using System.IO;
using System.Linq;
using System.Net.Http;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Services.Sync;

namespace ProtoLink.Communicator.Windows.Services;

/// <summary>Adapter: runs shared SyncEngine for one or all mapped roots.</summary>
public class CloudFolderSynchronizer
{
    private readonly CloudApiService _api;
    private readonly JsonSyncMetadataStore _store;
    private readonly SyncEngine _engine;
    private Action<string>? _liveStatusSink;

    /// <summary>LFB1: default bytes-on. Metadata-only Sync when false.</summary>
    public Func<bool> FileBytesEnabled { get; set; } = () => true;

    /// <summary>LFB1: reload UI from local store after local and after cloud-meta steps.</summary>
    public Func<Task>? OnPipelineUiRefreshAsync { get; set; }

    /// <summary>LFB1 AT-LFB1-8: recent pipeline/file lines for the Sync log popup.</summary>
    public MappedSyncLog SyncLog { get; }

    public CloudFolderSynchronizer(
        CloudApiService api,
        JsonSyncMetadataStore? store = null,
        MappedSyncLog? syncLog = null)
    {
        _api = api;
        _store = store ?? new JsonSyncMetadataStore();
        _engine = new SyncEngine(_store, _api);
        SyncLog = syncLog ?? new MappedSyncLog();
    }

    private void ApplyPipelineHooks(Action<string> reportStatus)
    {
        _liveStatusSink = reportStatus;
        _engine.FileBytesEnabled = FileBytesEnabled();
        _engine.OnLiveStatus = live =>
        {
            _liveStatusSink?.Invoke(MappedSyncStatusFormat.FormatStatus(live));
            SyncLog.Append(live);
        };
        _engine.OnRootPipelineStepAsync = async (_, step) =>
        {
            if (OnPipelineUiRefreshAsync == null)
                return;
            if (step is MappedSyncPipelineStep.LocalStore or MappedSyncPipelineStep.CloudMeta)
                await OnPipelineUiRefreshAsync().ConfigureAwait(false);
        };
    }

    public virtual async Task<bool> SynchronizeAsync(
        Guid cloudFolderId,
        string localPath,
        Action<string> reportStatus,
        Action<Exception>? reportFullError,
        Action? onAuthRequired = null,
        string? mappedLocalRootPath = null,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(localPath))
        {
            reportStatus("Local path does not exist.");
            return false;
        }

        try
        {
            reportStatus("Syncing…");
            var mapping = new SyncMappingInfo
            {
                Id = cloudFolderId.ToString("N"),
                CloudFolderId = cloudFolderId,
                LocalRootPath = Path.GetFullPath(localPath),
                CloudFolderName = Path.GetFileName(Path.GetFullPath(localPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            };
            ApplyPipelineHooks(reportStatus);
            await PruneThenReconcileAsync(new[] { mapping }, cancellationToken);
            SyncLog.AppendNote("Sync complete.");
            reportStatus("Sync complete.");
            return true;
        }
        catch (OperationCanceledException)
        {
            reportStatus("Sync cancelled.");
            throw;
        }
        catch (Exception ex) when (IsAuthFailure(ex))
        {
            reportStatus("Please log in.");
            onAuthRequired?.Invoke();
            return false;
        }
        catch (Exception ex)
        {
            reportStatus(CloudStatusFormatting.FormatSyncFailureStatus(ex));
            reportFullError?.Invoke(ex);
            return false;
        }
    }

    public virtual async Task<bool> SynchronizeAllAsync(
        IEnumerable<CloudSyncMapping> mappings,
        Action<string> reportStatus,
        Action<Exception>? reportFullError,
        Action? onAuthRequired = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            reportStatus("Syncing…");
            var list = mappings
                .Where(m => !string.IsNullOrWhiteSpace(m.LocalPath) && Directory.Exists(m.LocalPath))
                .Select(m => new SyncMappingInfo
                {
                    Id = m.CloudFolderId.ToString("N"),
                    CloudFolderId = m.CloudFolderId,
                    LocalRootPath = Path.GetFullPath(m.LocalPath),
                    CloudFolderName = m.CloudFolderName ?? ""
                })
                .ToList();
            ApplyPipelineHooks(reportStatus);
            await PruneThenReconcileAsync(list, cancellationToken);
            SyncLog.AppendNote("Sync complete.");
            reportStatus("Sync complete.");
            return true;
        }
        catch (OperationCanceledException)
        {
            reportStatus("Sync cancelled.");
            throw;
        }
        catch (Exception ex) when (IsAuthFailure(ex))
        {
            reportStatus("Please log in.");
            onAuthRequired?.Invoke();
            return false;
        }
        catch (Exception ex)
        {
            reportStatus(CloudStatusFormatting.FormatSyncFailureStatus(ex));
            reportFullError?.Invoke(ex);
            return false;
        }
    }

    /// <summary>Local-only push (no remote scan). Returns ops applied, or -1 on failure.</summary>
    public virtual async Task<int> PushLocalChangesAllAsync(
        IEnumerable<CloudSyncMapping> mappings,
        Action<string> reportStatus,
        Action<Exception>? reportFullError,
        Action? onAuthRequired = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (!FileBytesEnabled())
            {
                reportStatus("Metadata-only Sync (file bytes off).");
                return 0;
            }

            reportStatus("Uploading local changes…");
            var list = mappings
                .Where(m => !string.IsNullOrWhiteSpace(m.LocalPath) && Directory.Exists(m.LocalPath))
                .Select(m => new SyncMappingInfo
                {
                    Id = m.CloudFolderId.ToString("N"),
                    CloudFolderId = m.CloudFolderId,
                    LocalRootPath = Path.GetFullPath(m.LocalPath),
                    CloudFolderName = m.CloudFolderName ?? ""
                })
                .ToList();
            // AutoPush may ReconcileAll bootstrap maps — keep LFB1 live status/log wired.
            ApplyPipelineHooks(reportStatus);
            var applied = await _engine.PushLocalChangesAsync(list, cancellationToken);
            reportStatus(applied > 0
                ? $"Uploaded local changes ({applied})."
                : "No local changes to upload.");
            return applied;
        }
        catch (OperationCanceledException)
        {
            reportStatus("Upload paused.");
            throw;
        }
        catch (Exception ex) when (IsAuthFailure(ex))
        {
            reportStatus("Please log in.");
            onAuthRequired?.Invoke();
            return -1;
        }
        catch (Exception ex)
        {
            reportStatus(CloudStatusFormatting.FormatSyncFailureStatus(ex));
            reportFullError?.Invoke(ex);
            return -1;
        }
    }

    public virtual async Task<bool> ForcePushAsync(
        CloudSyncMapping mapping,
        Action<string> reportStatus,
        Action<Exception>? reportFullError,
        Action? onAuthRequired = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            reportStatus("Force upload…");
            var info = ToMappingInfo(mapping);
            await _engine.ForcePushMappingAsync(info, cancellationToken);
            reportStatus("Force upload complete.");
            return true;
        }
        catch (OperationCanceledException)
        {
            reportStatus("Force upload cancelled.");
            throw;
        }
        catch (Exception ex) when (IsAuthFailure(ex))
        {
            reportStatus("Please log in.");
            onAuthRequired?.Invoke();
            return false;
        }
        catch (Exception ex)
        {
            reportStatus(CloudStatusFormatting.FormatForceFailureStatus(ex, "upload"));
            reportFullError?.Invoke(ex);
            return false;
        }
    }

    public virtual async Task<bool> ForcePullAsync(
        CloudSyncMapping mapping,
        Action<string> reportStatus,
        Action<Exception>? reportFullError,
        Action? onAuthRequired = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            reportStatus("Force download…");
            var info = ToMappingInfo(mapping);
            await _engine.ForcePullMappingAsync(info, cancellationToken);
            reportStatus("Force download complete.");
            return true;
        }
        catch (OperationCanceledException)
        {
            reportStatus("Force download cancelled.");
            throw;
        }
        catch (Exception ex) when (IsAuthFailure(ex))
        {
            reportStatus("Please log in.");
            onAuthRequired?.Invoke();
            return false;
        }
        catch (Exception ex)
        {
            reportStatus(CloudStatusFormatting.FormatForceFailureStatus(ex, "download"));
            reportFullError?.Invoke(ex);
            return false;
        }
    }

    /// <summary>
    /// AT-MHC hide prune must not abort the LFB1 per-root pipeline (installed FAIL 1.2.94:
    /// prune/network error left Sync log empty and AutoPush as the only live mapped Sync).
    /// </summary>
    private async Task PruneThenReconcileAsync(
        IReadOnlyList<SyncMappingInfo> mappings,
        CancellationToken cancellationToken)
    {
        try
        {
            await _engine.PruneHiddenMappedCloudFilesAsync(mappings, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (!IsAuthFailure(ex))
        {
            System.Diagnostics.Debug.WriteLine(
                $"LFB1 hide-prune soft-fail: {ex.GetType().Name}: {ex.Message}");
        }

        await _engine.ReconcileAllAsync(mappings, cancellationToken);
    }

    private static SyncMappingInfo ToMappingInfo(CloudSyncMapping m) => new()
    {
        Id = m.CloudFolderId.ToString("N"),
        CloudFolderId = m.CloudFolderId,
        LocalRootPath = Path.GetFullPath(m.LocalPath),
        CloudFolderName = m.CloudFolderName ?? ""
    };

    /// <summary>
    /// True when any mapped root has empty / folders-only / near-empty file meta that must
    /// heal via unlimited Reconcile — not under <c>AutoPushBudget</c> (1.0.120 live FAIL).
    /// </summary>
    public virtual bool AnyMappingNeedsRemoteBootstrap(IEnumerable<CloudSyncMapping> mappings)
    {
        foreach (var m in mappings)
        {
            if (string.IsNullOrWhiteSpace(m.LocalPath) || !Directory.Exists(m.LocalPath))
                continue;
            var id = m.CloudFolderId.ToString("N");
            var meta = _store.GetAll(id);
            if (SyncMetaInventoryHeal.NeedsRemoteBootstrap(meta, Path.GetFullPath(m.LocalPath)))
                return true;
        }

        return false;
    }

    internal static bool IsAuthFailure(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e is CloudAuthRequiredException) return true;
            if (e is HttpRequestException http)
            {
                var m = http.Message;
                if (m.Contains("User ID not found", StringComparison.OrdinalIgnoreCase)) return true;
                if (m.Contains("HTTP 401", StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }
}
