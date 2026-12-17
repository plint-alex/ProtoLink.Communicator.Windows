using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LocalFolderTreeSpike;

/// <summary>
/// Load/save <see cref="LocalSpikeStateDocument"/> as JSON under LocalApplicationData.
/// Default path: %LocalAppData%\ProtoLink\LocalFolderTreeSpike\state.json
/// </summary>
public sealed class LocalSpikeStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public LocalSpikeStateStore(string? stateFilePath = null)
    {
        StateFilePath = string.IsNullOrWhiteSpace(stateFilePath)
            ? DefaultStateFilePath()
            : stateFilePath;
    }

    public string StateFilePath { get; }

    public static string DefaultStateFilePath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ProtoLink",
            "LocalFolderTreeSpike",
            "state.json");

    public LocalSpikeStateDocument LoadOrEmpty()
    {
        if (!File.Exists(StateFilePath))
        {
            return new LocalSpikeStateDocument();
        }

        try
        {
            var json = File.ReadAllText(StateFilePath);
            var doc = JsonSerializer.Deserialize<LocalSpikeStateDocument>(json, JsonOptions);
            if (doc is null)
            {
                return new LocalSpikeStateDocument();
            }

            // Rebuild dictionary with case-insensitive keys.
            var items = new Dictionary<string, LocalItemRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in doc.Items)
            {
                var record = pair.Value;
                var key = string.IsNullOrWhiteSpace(record.FullPath) ? pair.Key : record.FullPath;
                items[key] = record;
            }

            doc.Items = items;
            doc.RootPaths ??= new List<string>();
            doc.PhaseLog ??= new List<string>();
            doc.LastPaintPhase ??= "";
            return doc;
        }
        catch (JsonException)
        {
            return new LocalSpikeStateDocument();
        }
        catch (IOException)
        {
            return new LocalSpikeStateDocument();
        }
    }

    public void Save(LocalSpikeStateDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var directory = Path.GetDirectoryName(StateFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(document, JsonOptions);
        File.WriteAllText(StateFilePath, json);
    }
}
