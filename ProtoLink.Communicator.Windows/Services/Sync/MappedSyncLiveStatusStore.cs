using System.IO;
using System.Text.Json;

namespace ProtoLink.Communicator.Windows.Services.Sync;

/// <summary>
/// SPS1 / LDS1: sidecar live mapped-Sync status. Do not rewrite cloud-sync-metadata.json on folder ticks.
/// </summary>
public sealed class MappedSyncLiveStatusStore
{
    public const string FileName = "mapped-sync-live-status.json";

    private readonly string _filePath;
    private readonly object _gate = new();
    private string _lastStatusText = "";

    public MappedSyncLiveStatusStore(string? appDataDir = null)
    {
        var dir = appDataDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ProtoLinkCommunicator");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, FileName);
    }

    public string FilePath => _filePath;

    public void Write(MappedSyncLiveStatus live)
    {
        var statusText = MappedSyncStatusFormat.FormatStatus(live);
        lock (_gate)
        {
            if (string.Equals(_lastStatusText, statusText, StringComparison.Ordinal)
                && File.Exists(_filePath))
                return;
            _lastStatusText = statusText;
            var dto = new Dto
            {
                StatusText = statusText,
                FolderName = live.FolderName,
                RelativePath = MappedSyncStatusFormat.DisplayRelativePath(live.RelativePath),
                Step = live.Step.ToString(),
                FileName = live.FileName,
                Direction = live.Direction.ToString(),
                UpdatedUtc = DateTime.UtcNow
            };
            var json = JsonSerializer.Serialize(dto);
            var tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, json);
            if (File.Exists(_filePath))
                File.Replace(tmp, _filePath, destinationBackupFileName: null);
            else
                File.Move(tmp, _filePath);
        }
    }

    public string? ReadStatusText()
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath))
                return string.IsNullOrWhiteSpace(_lastStatusText) ? null : _lastStatusText;
            try
            {
                var dto = JsonSerializer.Deserialize<Dto>(File.ReadAllText(_filePath));
                var text = dto?.StatusText;
                if (!string.IsNullOrWhiteSpace(text))
                    _lastStatusText = text;
                return string.IsNullOrWhiteSpace(text) ? null : text;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                return string.IsNullOrWhiteSpace(_lastStatusText) ? null : _lastStatusText;
            }
        }
    }

    private sealed class Dto
    {
        public string StatusText { get; set; } = "";
        public string FolderName { get; set; } = "";
        public string RelativePath { get; set; } = "";
        public string Step { get; set; } = "";
        public string? FileName { get; set; }
        public string Direction { get; set; } = "";
        public DateTime UpdatedUtc { get; set; }
    }
}
