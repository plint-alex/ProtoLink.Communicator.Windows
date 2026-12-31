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
    private readonly MappedSyncLiveStatusStore _liveStatusStore;
    private Action<string>? _liveStatusSink;

    /// <summary>LFB1: default bytes-on. Metadata-only Sync when false.</summary>
    public Func<bool> FileBytesEnabled { get; set; } = () => true;

    /// <summary>
    /// LDS1: unused as a Sync pipeline step. UI observes the store; Sync must not marshal listing reload.
    /// </summary>
    public Func<Task>? OnPipelineUiRefreshAsync { get; set; }

    /// <summary>LFB1 AT-LFB1-8: recent pipeline/file lines for the Sync log popup.</summary>
    public MappedSyncLog SyncLog { get; }

    /// <summary>SRC1: mapping id of the mapped root currently walking, if any.</summary>
    public virtual string? CurrentMappingId => _engine.CurrentMappingId;

    /// <summary>SRC1: persist unfinished mapped-root cursor on shutdown / Cancel.</summary>
    public virtual void FlushResumeCursor() => _engine.FlushResumeCursor();

    public CloudFolderSynchronizer(
        CloudApiService api,
        JsonSyncMetadataStore? store = null,
        MappedSyncLog? syncLog = null)
    {
        _api = api;
        _store = store ?? new JsonSyncMetadataStore();
        _engine = new SyncEngine(_store, _api);
        _liveStatusStore = new MappedSyncLiveStatusStore(_store.DirectoryPath);
        SyncLog = syncLog ?? new MappedSyncLog();
    }

    private void ApplyPipelineHooks(Action<string> reportStatus)
    {
        _liveStatusSink = reportStatus;
        _engine.FileBytesEnabled = FileBytesEnabled();
        _engine.OnLiveStatus = live =>
        {
            // LDS1 / SPS1: UI paints the sidecar StatusText. Cheap dispatcher status-text paint only.
            var painted = _liveStatusStore.ReadStatusText()
                          ?? MappedSyncStatusFormat.FormatStatus(live);
            _liveStatusSink?.Invoke(painted);
            SyncLog.Append(live);
        };
        _engine.OnLockedDeferred = file => SyncLog.AppendNote($"locked deferred {file}");
        _engine.OnRootPipelineStepAsync = (_, _) => Task.CompletedTask;
    }

    /// <summary>
    /// LFB1: paint <c>Syncing {root} · local</c> (sidecar + Sync log) before same-named heal HTTP.
    /// </summary>
    public virtual void PrimeColdStartLocalStatus(
        IEnumerable<CloudSyncMapping> mappings,
        Action<string> reportStatus)
    {
        var first = mappings
            .Where(m => !string.IsNullOrWhiteSpace(m.LocalPath) && Directory.Exists(m.LocalPath))
            .Select(m => new SyncMappingInfo
            {
                Id = m.CloudFolderId.ToString("N"),
                CloudFolderId = m.CloudFolderId,
                LocalRootPath = Path.GetFullPath(m.LocalPath),
                CloudFolderName = m.CloudFolderName ?? ""
            })
            .FirstOrDefault();
        if (first == null)
            return;
        ApplyPipelineHooks(reportStatus);
        _engine.EmitColdStartLocalStatus(first);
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
            var mapping = new SyncMappingInfo
            {
                Id = cloudFolderId.ToString("N"),
                CloudFolderId = cloudFolderId,
                LocalRootPath = Path.GetFullPath(localPath),
                CloudFolderName = Path.GetFileName(Path.GetFullPath(localPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            };
            ApplyPipelineHooks(reportStatus);
            _engine.EmitColdStartLocalStatus(mapping);
            // LFB1: per-root pipeline first. All-maps hide-prune before ReconcileAll
            // left installed 1.2.96 on generic Syncing… with an empty Sync log.
            await _engine.ReconcileAllAsync(new[] { mapping }, cancellationToken);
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
            if (list.Count > 0)
                _engine.EmitColdStartLocalStatus(list[0]);
            else
                reportStatus("Syncing…");
            // LFB1: one root at a time. Do not by-id prune every mapped root
            // (Protolink.ru ~20k) before the first local/cloud-meta/file-bytes status.
            await _engine.ReconcileAllAsync(list, cancellationToken);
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
