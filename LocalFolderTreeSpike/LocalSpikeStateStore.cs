using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace LocalFolderTreeSpike;

/// <summary>
/// LDB1 SQLite store keyed by rootId + relative path.
/// Default: %LocalAppData%\ProtoLink\LocalFolderTreeSpike\store.db
/// One-shot migrates legacy state.json then stops writing JSON.
/// </summary>
public sealed class LocalSpikeStateStore : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly object _gate = new();
    private SqliteConnection? _connection;
    private bool _disposed;

    public LocalSpikeStateStore(string? databaseFilePath = null)
    {
        DatabaseFilePath = string.IsNullOrWhiteSpace(databaseFilePath)
            ? DefaultDatabaseFilePath()
            : databaseFilePath;
    }

    public string DatabaseFilePath { get; }

    /// <summary>Legacy JSON path (sibling of store.db). Used only for one-shot migrate.</summary>
    public string LegacyStateJsonPath =>
        Path.Combine(
            Path.GetDirectoryName(DatabaseFilePath) ?? DefaultStoreDirectory(),
            "state.json");

    /// <summary>Backward-compat alias for UI status text that previously showed StateFilePath.</summary>
    public string StateFilePath => DatabaseFilePath;

    public static string DefaultStoreDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ProtoLink",
            "LocalFolderTreeSpike");

    public static string DefaultDatabaseFilePath() =>
        Path.Combine(DefaultStoreDirectory(), "store.db");

    public static string DefaultStateFilePath() =>
        Path.Combine(DefaultStoreDirectory(), "state.json");

    public LocalSpikeStateDocument LoadOrEmpty()
    {
        lock (_gate)
        {
            EnsureOpen();
            TryMigrateLegacyJsonOnce();

            var doc = new LocalSpikeStateDocument
            {
                Version = ReadMetaVersion(),
                LastPaintPhase = ReadMetaString("last_paint_phase"),
                PhaseLog = ReadPhaseLog()
            };

            using (var cmd = _connection!.CreateCommand())
            {
                cmd.CommandText = "SELECT root_id, root_path FROM roots ORDER BY sort_order, root_path;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    doc.RootPaths.Add(reader.GetString(1));
                }
            }

            using (var cmd = _connection.CreateCommand())
            {
                cmd.CommandText =
                    """
                    SELECT r.root_path, i.relative_path, i.name, i.is_directory, i.size_bytes, i.content_hash,
                           i.state_updated_at, i.children_meta_known, i.cloud_meta_known,
                           i.cloud_size_bytes, i.cloud_content_hash, i.byte_plan, i.chrome
                    FROM items i
                    INNER JOIN roots r ON r.root_id = i.root_id;
                    """;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var rootPath = reader.GetString(0);
                    var relative = reader.GetString(1);
                    var fullPath = RelativePathKey.ToAbsolute(rootPath, relative);
                    var record = ReadItem(reader, fullPath, startOrdinal: 2);
                    doc.Items[fullPath] = record;
                }
            }

            return doc;
        }
    }

    public void Save(LocalSpikeStateDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        lock (_gate)
        {
            EnsureOpen();
            SaveUnlocked(document);
        }
    }

    /// <summary>
    /// Indexed children-of query by absolute parent folder path (LDB1 AC).
    /// </summary>
    public IReadOnlyList<LocalItemRecord> QueryDirectChildren(string folderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        lock (_gate)
        {
            EnsureOpen();

            if (!TryFindRootForPath(folderPath, out var rootId, out var rootPath))
            {
                return Array.Empty<LocalItemRecord>();
            }

            string parentRelative;
            try
            {
                parentRelative = RelativePathKey.ToRelative(rootPath, folderPath);
            }
            catch (ArgumentException)
            {
                return Array.Empty<LocalItemRecord>();
            }

            var rows = new List<LocalItemRecord>();
            using var cmd = _connection!.CreateCommand();
            cmd.CommandText =
                """
                SELECT relative_path, name, is_directory, size_bytes, content_hash,
                       state_updated_at, children_meta_known, cloud_meta_known,
                       cloud_size_bytes, cloud_content_hash, byte_plan, chrome
                FROM items
                WHERE root_id = $root AND parent_relative_path = $parent
                  AND relative_path <> $parent
                ORDER BY is_directory DESC, name COLLATE NOCASE;
                """;
            cmd.Parameters.AddWithValue("$root", rootId);
            cmd.Parameters.AddWithValue("$parent", parentRelative);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var relative = reader.GetString(0);
                var fullPath = RelativePathKey.ToAbsolute(rootPath, relative);
                rows.Add(ReadItem(reader, fullPath, startOrdinal: 1));
            }

            return rows;
        }
    }

    /// <summary>Lookup chrome for one absolute path without loading the whole document.</summary>
    public SpikeChromeKind? QueryChrome(string fullPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        lock (_gate)
        {
            EnsureOpen();
            if (!TryFindRootForPath(fullPath, out var rootId, out var rootPath))
            {
                return null;
            }

            string relative;
            try
            {
                relative = RelativePathKey.ToRelative(rootPath, fullPath);
            }
            catch (ArgumentException)
            {
                return null;
            }

            using var cmd = _connection!.CreateCommand();
            cmd.CommandText =
                "SELECT chrome FROM items WHERE root_id = $root AND relative_path = $rel LIMIT 1;";
            cmd.Parameters.AddWithValue("$root", rootId);
            cmd.Parameters.AddWithValue("$rel", relative);
            var scalar = cmd.ExecuteScalar();
            if (scalar is null or DBNull)
            {
                return null;
            }

            return (SpikeChromeKind)Convert.ToInt32(scalar);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_gate)
        {
            _connection?.Dispose();
            _connection = null;
            _disposed = true;
        }
    }

    private void EnsureOpen()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_connection is not null)
        {
            return;
        }

        var directory = Path.GetDirectoryName(DatabaseFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var connection = new SqliteConnection($"Data Source={DatabaseFilePath}");
        connection.Open();
        using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL;";
            pragma.ExecuteNonQuery();
        }

        CreateSchema(connection);
        _connection = connection;
    }

    private static void CreateSchema(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText =
            """
            CREATE TABLE IF NOT EXISTS meta (
              id INTEGER PRIMARY KEY CHECK (id = 1),
              version INTEGER NOT NULL,
              last_paint_phase TEXT NOT NULL,
              phase_log_json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS roots (
              root_id TEXT PRIMARY KEY,
              root_path TEXT NOT NULL COLLATE NOCASE UNIQUE,
              sort_order INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS items (
              root_id TEXT NOT NULL,
              relative_path TEXT NOT NULL,
              parent_relative_path TEXT NOT NULL,
              name TEXT NOT NULL,
              is_directory INTEGER NOT NULL,
              size_bytes INTEGER NULL,
              content_hash TEXT NULL,
              state_updated_at TEXT NOT NULL,
              children_meta_known INTEGER NOT NULL,
              cloud_meta_known INTEGER NOT NULL,
              cloud_size_bytes INTEGER NULL,
              cloud_content_hash TEXT NULL,
              byte_plan INTEGER NOT NULL,
              chrome INTEGER NOT NULL,
              PRIMARY KEY (root_id, relative_path),
              FOREIGN KEY (root_id) REFERENCES roots(root_id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS ix_items_parent
              ON items(root_id, parent_relative_path);
            INSERT OR IGNORE INTO meta(id, version, last_paint_phase, phase_log_json)
              VALUES (1, 3, '', '[]');
            """;
        cmd.ExecuteNonQuery();
    }

    private void TryMigrateLegacyJsonOnce()
    {
        if (!File.Exists(LegacyStateJsonPath))
        {
            return;
        }

        using (var countCmd = _connection!.CreateCommand())
        {
            countCmd.CommandText = "SELECT COUNT(*) FROM roots;";
            var count = Convert.ToInt32(countCmd.ExecuteScalar());
            if (count > 0)
            {
                TryDeleteLegacyJson();
                return;
            }
        }

        LocalSpikeStateDocument? legacy;
        try
        {
            var json = File.ReadAllText(LegacyStateJsonPath);
            legacy = JsonSerializer.Deserialize<LocalSpikeStateDocument>(json, JsonOptions);
        }
        catch (JsonException)
        {
            TryDeleteLegacyJson();
            return;
        }
        catch (IOException)
        {
            return;
        }

        if (legacy is null)
        {
            TryDeleteLegacyJson();
            return;
        }

        var items = new Dictionary<string, LocalItemRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in legacy.Items)
        {
            var record = pair.Value;
            var key = string.IsNullOrWhiteSpace(record.FullPath) ? pair.Key : record.FullPath;
            items[key] = record;
        }

        legacy.Items = items;
        legacy.RootPaths ??= new List<string>();
        legacy.PhaseLog ??= new List<string>();
        legacy.LastPaintPhase ??= "";
        legacy.Version = Math.Max(legacy.Version, 3);

        SaveUnlocked(legacy);
        TryDeleteLegacyJson();
    }

    private void TryDeleteLegacyJson()
    {
        try
        {
            if (File.Exists(LegacyStateJsonPath))
            {
                File.Delete(LegacyStateJsonPath);
            }
        }
        catch (IOException)
        {
            // Leave file; next open retries migrate skip via roots count.
        }
    }

    private void SaveUnlocked(LocalSpikeStateDocument document)
    {
        using var tx = _connection!.BeginTransaction();

        using (var clearItems = _connection.CreateCommand())
        {
            clearItems.Transaction = tx;
            clearItems.CommandText = "DELETE FROM items;";
            clearItems.ExecuteNonQuery();
        }

        using (var clearRoots = _connection.CreateCommand())
        {
            clearRoots.Transaction = tx;
            clearRoots.CommandText = "DELETE FROM roots;";
            clearRoots.ExecuteNonQuery();
        }

        var rootIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sort = 0;
        foreach (var rootPath in document.RootPaths)
        {
            if (string.IsNullOrWhiteSpace(rootPath))
            {
                continue;
            }

            string normalized;
            try
            {
                normalized = RelativePathKey.NormalizeRoot(rootPath);
            }
            catch (Exception)
            {
                continue;
            }

            var rootId = Guid.NewGuid().ToString("N");
            rootIds[normalized] = rootId;

            using var insertRoot = _connection.CreateCommand();
            insertRoot.Transaction = tx;
            insertRoot.CommandText =
                "INSERT INTO roots(root_id, root_path, sort_order) VALUES ($id, $path, $ord);";
            insertRoot.Parameters.AddWithValue("$id", rootId);
            insertRoot.Parameters.AddWithValue("$path", normalized);
            insertRoot.Parameters.AddWithValue("$ord", sort++);
            insertRoot.ExecuteNonQuery();
        }

        foreach (var item in document.Items.Values)
        {
            if (string.IsNullOrWhiteSpace(item.FullPath))
            {
                continue;
            }

            if (!TryResolveRoot(rootIds, item.FullPath, out var rootPath, out var rootId))
            {
                continue;
            }

            string relative;
            try
            {
                relative = RelativePathKey.ToRelative(rootPath, item.FullPath);
            }
            catch (ArgumentException)
            {
                continue;
            }

            InsertItem(tx, rootId, relative, item);
        }

        WriteMeta(tx, document);
        tx.Commit();
    }

    private void InsertItem(SqliteTransaction tx, string rootId, string relative, LocalItemRecord item)
    {
        using var cmd = _connection!.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            """
            INSERT INTO items(
              root_id, relative_path, parent_relative_path, name, is_directory,
              size_bytes, content_hash, state_updated_at, children_meta_known, cloud_meta_known,
              cloud_size_bytes, cloud_content_hash, byte_plan, chrome)
            VALUES (
              $root, $rel, $parent, $name, $isdir,
              $size, $hash, $stamp, $kids, $cloud,
              $csize, $chash, $plan, $chrome);
            """;
        cmd.Parameters.AddWithValue("$root", rootId);
        cmd.Parameters.AddWithValue("$rel", relative);
        cmd.Parameters.AddWithValue("$parent", RelativePathKey.ParentRelative(relative));
        cmd.Parameters.AddWithValue("$name", item.Name);
        cmd.Parameters.AddWithValue("$isdir", item.IsDirectory ? 1 : 0);
        cmd.Parameters.AddWithValue("$size", (object?)item.SizeBytes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$hash", (object?)item.ContentHash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$stamp", item.StateUpdatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$kids", item.ChildrenMetaKnown ? 1 : 0);
        cmd.Parameters.AddWithValue("$cloud", item.CloudMetaKnown ? 1 : 0);
        cmd.Parameters.AddWithValue("$csize", (object?)item.CloudSizeBytes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$chash", (object?)item.CloudContentHash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$plan", (int)item.BytePlan);
        cmd.Parameters.AddWithValue("$chrome", (int)item.Chrome);
        cmd.ExecuteNonQuery();
    }

    private void WriteMeta(SqliteTransaction tx, LocalSpikeStateDocument document)
    {
        using var cmd = _connection!.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            """
            UPDATE meta SET version = $ver, last_paint_phase = $phase, phase_log_json = $log
            WHERE id = 1;
            """;
        cmd.Parameters.AddWithValue("$ver", document.Version < 3 ? 3 : document.Version);
        cmd.Parameters.AddWithValue("$phase", document.LastPaintPhase ?? "");
        cmd.Parameters.AddWithValue("$log", JsonSerializer.Serialize(document.PhaseLog ?? new List<string>()));
        cmd.ExecuteNonQuery();
    }

    private int ReadMetaVersion()
    {
        using var cmd = _connection!.CreateCommand();
        cmd.CommandText = "SELECT version FROM meta WHERE id = 1;";
        return Convert.ToInt32(cmd.ExecuteScalar() ?? 3);
    }

    private string ReadMetaString(string column)
    {
        using var cmd = _connection!.CreateCommand();
        cmd.CommandText = $"SELECT {column} FROM meta WHERE id = 1;";
        return Convert.ToString(cmd.ExecuteScalar()) ?? "";
    }

    private List<string> ReadPhaseLog()
    {
        using var cmd = _connection!.CreateCommand();
        cmd.CommandText = "SELECT phase_log_json FROM meta WHERE id = 1;";
        var json = Convert.ToString(cmd.ExecuteScalar()) ?? "[]";
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
        }
        catch (JsonException)
        {
            return new List<string>();
        }
    }

    private bool TryFindRootForPath(string fullPath, out string rootId, out string rootPath)
    {
        rootId = "";
        rootPath = "";
        string normalized;
        try
        {
            normalized = Path.GetFullPath(fullPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception)
        {
            return false;
        }

        using var cmd = _connection!.CreateCommand();
        cmd.CommandText = "SELECT root_id, root_path FROM roots ORDER BY LENGTH(root_path) DESC;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var candidate = reader.GetString(1);
            if (string.Equals(normalized, candidate, StringComparison.OrdinalIgnoreCase)
                || normalized.StartsWith(candidate + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                rootId = reader.GetString(0);
                rootPath = candidate;
                return true;
            }
        }

        return false;
    }

    private static bool TryResolveRoot(
        Dictionary<string, string> rootIds,
        string fullPath,
        out string rootPath,
        out string rootId)
    {
        rootPath = "";
        rootId = "";
        string normalized;
        try
        {
            normalized = Path.GetFullPath(fullPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception)
        {
            return false;
        }

        string? best = null;
        foreach (var root in rootIds.Keys)
        {
            if (string.Equals(normalized, root, StringComparison.OrdinalIgnoreCase)
                || normalized.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                if (best is null || root.Length > best.Length)
                {
                    best = root;
                }
            }
        }

        if (best is null)
        {
            return false;
        }

        rootPath = best;
        rootId = rootIds[best];
        return true;
    }

    private static LocalItemRecord ReadItem(SqliteDataReader reader, string fullPath, int startOrdinal)
    {
        var i = startOrdinal;
        var name = reader.GetString(i++);
        var isDirectory = reader.GetInt32(i++) != 0;
        long? size = reader.IsDBNull(i) ? null : reader.GetInt64(i);
        i++;
        string? hash = reader.IsDBNull(i) ? null : reader.GetString(i);
        i++;
        var stamp = DateTimeOffset.Parse(reader.GetString(i++));
        var kids = reader.GetInt32(i++) != 0;
        var cloud = reader.GetInt32(i++) != 0;
        long? cloudSize = reader.IsDBNull(i) ? null : reader.GetInt64(i);
        i++;
        string? cloudHash = reader.IsDBNull(i) ? null : reader.GetString(i);
        i++;
        var plan = (BytePlanKind)reader.GetInt32(i++);
        var chrome = (SpikeChromeKind)reader.GetInt32(i);

        return new LocalItemRecord
        {
            FullPath = fullPath,
            Name = name,
            IsDirectory = isDirectory,
            SizeBytes = size,
            ContentHash = hash,
            StateUpdatedAt = stamp,
            ChildrenMetaKnown = kids,
            CloudMetaKnown = cloud,
            CloudSizeBytes = cloudSize,
            CloudContentHash = cloudHash,
            BytePlan = plan,
            Chrome = chrome
        };
    }
}
