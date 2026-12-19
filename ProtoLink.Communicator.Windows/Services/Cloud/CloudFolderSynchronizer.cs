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

    public CloudFolderSynchronizer(
        CloudApiService api,
        JsonSyncMetadataStore? store = null)
    {
        _api = api;
        _store = store ?? new JsonSyncMetadataStore();
        _engine = new SyncEngine(_store, _api);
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
                LocalRootPath = Path.GetFullPath(localPath)
            };
            // AT-MHC: hide prune must not wait for leftover upload / sibling walk.
            await _engine.PruneHiddenMappedCloudFilesAsync(new[] { mapping }, cancellationToken);
            // MSC3: leftover mapped files must upload before Walk/Compare can hold the
            // exclusive lane (live PLRU LastSync froze while AutoPush never ran).
            try
            {
                await _engine.PushLocalChangesAsync(new[] { mapping }, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // Cloud-first pull must still run if leftover upload fails.
            }
            await _engine.ReconcileAllAsync(new[] { mapping }, cancellationToken);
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
            // AT-MHC: prune hidden mapped CloudFiles before leftover Protolink.ru Push.
            await _engine.PruneHiddenMappedCloudFilesAsync(list, cancellationToken);
            // MSC3: upload unset leftover (Agents churn) before the unlimited Walk batch.
            try
            {
                await _engine.PushLocalChangesAsync(list, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // Cloud-first pull must still run if leftover upload fails.
            }
            await _engine.ReconcileAllAsync(list, cancellationToken);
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
