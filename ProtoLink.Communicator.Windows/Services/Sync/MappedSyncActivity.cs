using System.IO;
using System.Text;

namespace ProtoLink.Communicator.Windows.Services.Sync;

/// <summary>LFB1 AT-LFB1-7: file-bytes direction shown on the global Sync status line.</summary>
public enum MappedSyncByteDirection
{
    None = 0,
    Download = 1,
    Upload = 2
}

/// <summary>Live mapped-Sync activity: current root folder, pipeline step, optional file + direction, nested relative path.</summary>
public readonly record struct MappedSyncLiveStatus(
    string FolderName,
    MappedSyncPipelineStep Step,
    string? FileName,
    MappedSyncByteDirection Direction,
    string RelativePath = "",
    string? LockedFileName = null);

/// <summary>
/// Formats LFB1 pipeline status. Lines start with <c>Syncing</c> so BF1 Cancel stays available.
/// Cite CLOSED CMS1 per-item chrome — this is global pipeline status, not a CMS1 remint.
/// </summary>
public static class MappedSyncStatusFormat
{
    public static string FolderLabel(SyncMappingInfo mapping)
    {
        if (!string.IsNullOrWhiteSpace(mapping.CloudFolderName))
            return mapping.CloudFolderName.Trim();
        if (string.IsNullOrWhiteSpace(mapping.LocalRootPath))
            return "folder";
        var name = Path.GetFileName(mapping.LocalRootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrWhiteSpace(name) ? "folder" : name;
    }

    public static string StepLabel(MappedSyncPipelineStep step) => step switch
    {
        MappedSyncPipelineStep.LocalStore => "local",
        MappedSyncPipelineStep.CloudMeta => "cloud meta",
        MappedSyncPipelineStep.FileBytes => "file bytes",
        _ => "sync"
    };

    public static string DirectionLabel(MappedSyncByteDirection direction) => direction switch
    {
        MappedSyncByteDirection.Download => "download",
        MappedSyncByteDirection.Upload => "upload",
        _ => ""
    };

    /// <summary>SPS1: relative path under the map root with <c>/</c> separators.</summary>
    public static string DisplayRelativePath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return "";
        return relativePath.Replace('\\', '/').Trim('/');
    }

    public static string FormatStatus(MappedSyncLiveStatus live)
    {
        var folder = string.IsNullOrWhiteSpace(live.FolderName) ? "folder" : live.FolderName.Trim();
        var step = StepLabel(live.Step);
        var rel = DisplayRelativePath(live.RelativePath);
        var nested = string.IsNullOrEmpty(rel) ? folder : $"{folder} · {rel}";
        string text;
        if (live.Step == MappedSyncPipelineStep.FileBytes
            && live.Direction != MappedSyncByteDirection.None
            && !string.IsNullOrWhiteSpace(live.FileName))
        {
            text = $"Syncing {nested} · {step} · {DirectionLabel(live.Direction)} · {live.FileName.Trim()}";
        }
        else
        {
            text = $"Syncing {nested} · {step}";
        }

        if (!string.IsNullOrWhiteSpace(live.LockedFileName))
            return $"{text} · locked · {live.LockedFileName.Trim()}";
        return text;
    }

    public static string FormatLogLine(MappedSyncLiveStatus live, DateTime localNow)
    {
        var status = FormatStatus(live);
        var detail = status.StartsWith("Syncing ", StringComparison.Ordinal)
            ? status["Syncing ".Length..]
            : status;
        return $"{localNow:HH:mm:ss} {detail}";
    }
}

/// <summary>In-memory Sync log of recent pipeline steps and file transfers (AT-LFB1-8).</summary>
public sealed class MappedSyncLog
{
    public const int DefaultCapacity = 200;

    private readonly object _gate = new();
    private readonly Queue<string> _lines = new();
    private readonly int _capacity;
    private string _lastBody = "";

    public MappedSyncLog(int capacity = DefaultCapacity)
    {
        _capacity = capacity < 1 ? DefaultCapacity : capacity;
    }

    public event Action? Changed;

    public void Append(MappedSyncLiveStatus live, DateTime? localNow = null)
    {
        var body = MappedSyncStatusFormat.FormatLogLine(live, localNow ?? DateTime.Now);
        // Drop the timestamp when de-duping identical consecutive steps.
        var key = body.Length > 9 ? body[9..] : body;
        if (!string.IsNullOrWhiteSpace(live.LockedFileName))
            key = key + " · wait";
        lock (_gate)
        {
            if (string.Equals(_lastBody, key, StringComparison.Ordinal))
                return;
            _lastBody = key;
            _lines.Enqueue(body);
            while (_lines.Count > _capacity)
                _lines.Dequeue();
        }

        Changed?.Invoke();
    }

    public void AppendNote(string note, DateTime? localNow = null)
    {
        if (string.IsNullOrWhiteSpace(note))
            return;
        var body = $"{(localNow ?? DateTime.Now):HH:mm:ss} {note.Trim()}";
        lock (_gate)
        {
            _lastBody = note.Trim();
            _lines.Enqueue(body);
            while (_lines.Count > _capacity)
                _lines.Dequeue();
        }

        Changed?.Invoke();
    }

    public string SnapshotText()
    {
        lock (_gate)
        {
            if (_lines.Count == 0)
                return "No Sync log yet.";
            var sb = new StringBuilder();
            foreach (var line in _lines)
            {
                if (sb.Length > 0)
                    sb.AppendLine();
                sb.Append(line);
            }

            return sb.ToString();
        }
    }
}
