using System.IO;
using System.Text.Json;

namespace ProtoLink.Communicator.Windows.Services.Sync;

/// <summary>SRC1 per-mapped-root pass cursor. Sidecar, not the ~11 MB metadata JSON.</summary>
public sealed class MappedSyncResumeCursor
{
    public string MappingId { get; set; } = "";
    public MappedSyncPipelineStep Step { get; set; } = MappedSyncPipelineStep.LocalStore;
    public string RelativePath { get; set; } = "";
    public string Item { get; set; } = "";
    public List<string> SettledFolders { get; set; } = new();
    public List<string> SettledItems { get; set; } = new();
    public bool Complete { get; set; }
}

/// <summary>
/// SRC1: persist unfinished mapped-root cursors in <c>mapped-sync-resume-cursor.json</c>
/// next to the sync-meta store. Complete roots are removed so a later pass may from-start.
/// </summary>
public sealed class MappedSyncResumeCursorStore
{
    public const string FileName = "mapped-sync-resume-cursor.json";

    private readonly string _filePath;
    private readonly object _gate = new();
    private Dictionary<string, MappedSyncResumeCursor> _byId = new(StringComparer.Ordinal);
    private bool _loaded;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public MappedSyncResumeCursorStore(string directoryPath)
    {
        Directory.CreateDirectory(directoryPath);
        _filePath = Path.Combine(directoryPath, FileName);
    }

    public string FilePath => _filePath;

    public MappedSyncResumeCursor? TryGetUnsettled(string mappingId)
    {
        EnsureLoaded();
        lock (_gate)
        {
            if (!_byId.TryGetValue(mappingId, out var cursor))
                return null;
            if (cursor.Complete)
                return null;
            return Clone(cursor);
        }
    }

    public bool IsUnsettled(string mappingId) => TryGetUnsettled(mappingId) != null;

    public void Save(MappedSyncResumeCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        if (string.IsNullOrWhiteSpace(cursor.MappingId))
            throw new ArgumentException("MappingId is required.", nameof(cursor));

        EnsureLoaded();
        lock (_gate)
        {
            _byId[cursor.MappingId] = Clone(cursor);
            WriteUnlocked();
        }
    }

    public void Clear(string mappingId)
    {
        EnsureLoaded();
        lock (_gate)
        {
            if (!_byId.Remove(mappingId))
                return;
            WriteUnlocked();
        }
    }

    public void Flush()
    {
        EnsureLoaded();
        lock (_gate)
            WriteUnlocked();
    }

    private void EnsureLoaded()
    {
        if (_loaded) return;
        lock (_gate)
        {
            if (_loaded) return;
            _byId = ReadUnlocked();
            _loaded = true;
        }
    }

    private Dictionary<string, MappedSyncResumeCursor> ReadUnlocked()
    {
        if (!File.Exists(_filePath))
            return new Dictionary<string, MappedSyncResumeCursor>(StringComparer.Ordinal);
        try
        {
            var json = File.ReadAllText(_filePath);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, MappedSyncResumeCursor>>(json, JsonOpts);
            return parsed ?? new Dictionary<string, MappedSyncResumeCursor>(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new Dictionary<string, MappedSyncResumeCursor>(StringComparer.Ordinal);
        }
    }

    private void WriteUnlocked()
    {
        var tmp = _filePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_byId, JsonOpts));
        File.Copy(tmp, _filePath, overwrite: true);
        try { File.Delete(tmp); } catch (IOException) { /* next write replaces */ }
    }

    private static MappedSyncResumeCursor Clone(MappedSyncResumeCursor src) => new()
    {
        MappingId = src.MappingId,
        Step = src.Step,
        RelativePath = src.RelativePath ?? "",
        Item = src.Item ?? "",
        SettledFolders = src.SettledFolders?.ToList() ?? new List<string>(),
        SettledItems = src.SettledItems?.ToList() ?? new List<string>(),
        Complete = src.Complete
    };
}
