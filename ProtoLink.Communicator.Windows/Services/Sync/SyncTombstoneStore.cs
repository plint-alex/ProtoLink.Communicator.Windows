using System.IO;
using System.Text.Json;

namespace ProtoLink.Communicator.Windows.Services.Sync;

/// <summary>
/// NDR1 durable tombstones. Present binds stay in <c>cloud-sync-metadata.json</c> Items.
/// Sidecar lives next to that store and survives meta quarantine / WarmLoad.
/// </summary>
public sealed class SyncTombstoneStore
{
    public const string FileName = "cloud-sync-tombstones.json";
    public const string KindDelete = "delete";
    public const string KindNoResurrect = "no-resurrect";
    public const string KindHide = "hide";

    private readonly string _filePath;
    private readonly object _gate = new();
    private List<SyncTombstone> _rows = new();
    private bool _loaded;
    private int _batchDepth;
    private bool _dirty;

    public SyncTombstoneStore(string directoryPath)
    {
        Directory.CreateDirectory(directoryPath);
        _filePath = Path.Combine(directoryPath, FileName);
        DirectoryPath = directoryPath;
    }

    public string DirectoryPath { get; }
    public string FilePath => _filePath;

    public void WarmLoad() => EnsureLoaded();

    public void BeginBatch()
    {
        EnsureLoaded();
        lock (_gate)
            _batchDepth++;
    }

    public void EndBatch()
    {
        lock (_gate)
        {
            if (_batchDepth <= 0)
                throw new InvalidOperationException("EndBatch without BeginBatch");
            _batchDepth--;
            if (_batchDepth == 0 && _dirty)
            {
                SaveUnlocked();
                _dirty = false;
            }
        }
    }

    public void Persist(SyncTombstone row)
    {
        if (row.RemoteId == Guid.Empty && string.IsNullOrWhiteSpace(row.RelativePath))
            return;
        EnsureLoaded();
        lock (_gate)
        {
            var keyPath = SyncPathUtil.Normalize(row.RelativePath ?? "");
            _rows.RemoveAll(r =>
                SameMapping(r.MappingId, row.MappingId)
                && (r.RemoteId == row.RemoteId && row.RemoteId != Guid.Empty
                    || string.Equals(SyncPathUtil.Normalize(r.RelativePath), keyPath, StringComparison.OrdinalIgnoreCase)));
            _rows.Add(new SyncTombstone
            {
                MappingId = row.MappingId,
                RelativePath = keyPath,
                RemoteId = row.RemoteId,
                IsFolder = row.IsFolder,
                Kind = string.IsNullOrWhiteSpace(row.Kind) ? KindDelete : row.Kind
            });
            MarkDirtyOrSaveUnlocked();
        }
    }

    public void PersistDelete(string mappingId, string relativePath, Guid remoteId, bool isFolder) =>
        Persist(new SyncTombstone
        {
            MappingId = mappingId,
            RelativePath = relativePath,
            RemoteId = remoteId,
            IsFolder = isFolder,
            Kind = KindDelete
        });

    public void PersistNoResurrect(string mappingId, string relativePath, Guid remoteId, bool isFolder) =>
        Persist(new SyncTombstone
        {
            MappingId = mappingId,
            RelativePath = relativePath,
            RemoteId = remoteId,
            IsFolder = isFolder,
            Kind = KindNoResurrect
        });

    public void PersistHide(string mappingId, string relativePath, Guid remoteId, bool isFolder) =>
        Persist(new SyncTombstone
        {
            MappingId = mappingId,
            RelativePath = relativePath,
            RemoteId = remoteId,
            IsFolder = isFolder,
            Kind = KindHide
        });

    public string? KindOf(string mappingId, string? relativePath, Guid remoteId)
    {
        EnsureLoaded();
        lock (_gate)
            return FindUnlocked(mappingId, relativePath, remoteId)?.Kind;
    }

    public bool IsHideTombstone(string mappingId, string? relativePath, Guid remoteId) =>
        string.Equals(KindOf(mappingId, relativePath, remoteId), KindHide, StringComparison.OrdinalIgnoreCase);

    public bool Contains(string mappingId, string? relativePath, Guid remoteId)
    {
        EnsureLoaded();
        lock (_gate)
            return FindUnlocked(mappingId, relativePath, remoteId) != null;
    }

    public bool IsUnderTombstone(string mappingId, string? relativePath)
    {
        EnsureLoaded();
        var path = SyncPathUtil.Normalize(relativePath ?? "");
        lock (_gate)
        {
            foreach (var row in _rows)
            {
                if (!SameMapping(row.MappingId, mappingId)) continue;
                var root = SyncPathUtil.Normalize(row.RelativePath);
                if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (!string.IsNullOrEmpty(root)
                    && path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    public bool BlocksAddEntity(string mappingId, string? relativePath) =>
        Contains(mappingId, relativePath, Guid.Empty) || IsUnderTombstone(mappingId, relativePath);

    public void LiftPath(string mappingId, string? relativePath)
    {
        EnsureLoaded();
        var path = SyncPathUtil.Normalize(relativePath ?? "");
        lock (_gate)
        {
            var n = _rows.RemoveAll(r =>
                SameMapping(r.MappingId, mappingId)
                && string.Equals(SyncPathUtil.Normalize(r.RelativePath), path, StringComparison.OrdinalIgnoreCase));
            if (n > 0)
                MarkDirtyOrSaveUnlocked();
        }
    }

    public void LiftRemoteId(Guid remoteId)
    {
        if (remoteId == Guid.Empty) return;
        EnsureLoaded();
        lock (_gate)
        {
            var n = _rows.RemoveAll(r => r.RemoteId == remoteId);
            if (n > 0)
                MarkDirtyOrSaveUnlocked();
        }
    }

    public void ClearMapping(string mappingId)
    {
        if (string.IsNullOrWhiteSpace(mappingId)) return;
        EnsureLoaded();
        lock (_gate)
        {
            var n = _rows.RemoveAll(r => SameMapping(r.MappingId, mappingId));
            if (n > 0)
                MarkDirtyOrSaveUnlocked();
        }
    }

    public IReadOnlyList<SyncTombstone> Snapshot()
    {
        EnsureLoaded();
        lock (_gate)
            return _rows.Select(Clone).ToList();
    }

    internal void ClearForTests()
    {
        lock (_gate)
        {
            _rows = new List<SyncTombstone>();
            _loaded = true;
            _dirty = false;
            try
            {
                if (File.Exists(_filePath))
                    File.Delete(_filePath);
            }
            catch (IOException)
            {
            }
        }
    }

    private SyncTombstone? FindUnlocked(string mappingId, string? relativePath, Guid remoteId)
    {
        var path = SyncPathUtil.Normalize(relativePath ?? "");
        foreach (var row in _rows)
        {
            if (!SameMapping(row.MappingId, mappingId) && !string.IsNullOrEmpty(mappingId))
                continue;
            if (remoteId != Guid.Empty && row.RemoteId == remoteId)
                return row;
            if (!string.IsNullOrEmpty(path)
                && string.Equals(SyncPathUtil.Normalize(row.RelativePath), path, StringComparison.OrdinalIgnoreCase))
                return row;
        }

        return null;
    }

    private void EnsureLoaded()
    {
        if (_loaded) return;
        lock (_gate)
        {
            if (_loaded) return;
            LoadUnlocked();
            _loaded = true;
        }
    }

    private void LoadUnlocked()
    {
        if (!File.Exists(_filePath))
        {
            _rows = new List<SyncTombstone>();
            return;
        }

        try
        {
            var text = File.ReadAllText(_filePath);
            if (string.IsNullOrWhiteSpace(text) || text[0] == '\0')
            {
                _rows = new List<SyncTombstone>();
                return;
            }

            var dto = JsonSerializer.Deserialize<FileDto>(text);
            _rows = dto?.Tombstones ?? new List<SyncTombstone>();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _rows = new List<SyncTombstone>();
        }
    }

    private void MarkDirtyOrSaveUnlocked()
    {
        if (_batchDepth > 0)
        {
            _dirty = true;
            return;
        }

        SaveUnlocked();
        _dirty = false;
    }

    private void SaveUnlocked()
    {
        var dto = new FileDto { Tombstones = _rows };
        var json = JsonSerializer.Serialize(dto);
        var tmp = _filePath + ".tmp";
        File.WriteAllText(tmp, json);
        if (File.Exists(_filePath))
            File.Replace(tmp, _filePath, destinationBackupFileName: null);
        else
            File.Move(tmp, _filePath);
    }

    private static bool SameMapping(string? a, string? b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static SyncTombstone Clone(SyncTombstone row) => new()
    {
        MappingId = row.MappingId,
        RelativePath = row.RelativePath,
        RemoteId = row.RemoteId,
        IsFolder = row.IsFolder,
        Kind = row.Kind
    };

    private sealed class FileDto
    {
        public List<SyncTombstone> Tombstones { get; set; } = new();
    }
}

public sealed class SyncTombstone
{
    public string MappingId { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public Guid RemoteId { get; set; }
    public bool IsFolder { get; set; }
    public string Kind { get; set; } = SyncTombstoneStore.KindDelete;
}
