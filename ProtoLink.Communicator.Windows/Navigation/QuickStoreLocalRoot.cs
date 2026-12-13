using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// QSL1 / QSR1: provisional UI ids for Quick store local-only roots (NotesRootPaths).
/// Distinct from CML1 mapped provisional ids (0xC1) — no SyncMappings / no presence glyphs.
/// </summary>
public static class QuickStoreLocalRoot
{
    private const byte Marker0 = 0x51; // 'Q'
    private const byte MarkerRoot = 0x01;
    private const byte MarkerChild = 0x02;

    /// <summary>
    /// QSR1: synthetic Folders browse hub when My Cloud is unset (unsigned / cold).
    /// Omitted from paint like My Cloud — children are all configured Notes roots.
    /// </summary>
    public static readonly Guid BrowseHubId =
        Guid.Parse("51510000-0000-4000-8000-00000000c752");

    public static bool IsBrowseHubId(Guid id) => id == BrowseHubId;

    public static bool IsLocalRootId(Guid id) => HasMarker(id, MarkerRoot);

    public static bool IsLocalChildId(Guid id) => HasMarker(id, MarkerChild);

    public static bool IsLocalBrowseId(Guid id) => IsLocalRootId(id) || IsLocalChildId(id);

    /// <summary>
    /// QSL1 browse ids / QSR1 hub are not Api entities — skip GetEntities listing/hydrate.
    /// </summary>
    public static bool ShouldSkipApiListing(Guid id) => IsLocalBrowseId(id) || IsBrowseHubId(id);

    /// <summary>Deterministic id for a NotesRootPaths entry (full normalized path).</summary>
    public static Guid RootId(string fullPath)
    {
        var norm = NormalizePathKey(fullPath);
        return HashGuid("qsl1-root:" + norm, MarkerRoot);
    }

    /// <summary>Deterministic id for a nested folder/file under a local-only root.</summary>
    public static Guid ChildId(string rootFullPath, string relativePath)
    {
        var root = NormalizePathKey(rootFullPath);
        var rel = (relativePath ?? "").Replace('\\', '/').Trim('/').ToLowerInvariant();
        return HashGuid("qsl1-child:" + root + ":" + rel, MarkerChild);
    }

    public static string NormalizePathKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        try
        {
            return Path.GetFullPath(path.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .ToLowerInvariant();
        }
        catch
        {
            return path.Trim().Replace('/', Path.DirectorySeparatorChar).ToLowerInvariant();
        }
    }

    /// <summary>
    /// QSR1: every configured NotesRootPaths entry (deduped, normalized) — paint as siblings
    /// even when LastOpen/LastSelected is one of them. Mapping filter is separate (UnmappedRoots).
    /// </summary>
    public static IReadOnlyList<string> ConfiguredRoots(IEnumerable<string> notesRoots)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in notesRoots ?? Array.Empty<string>())
        {
            if (!NotesRootSettings.TryNormalize(raw, out var full))
                continue;
            var key = NormalizePathKey(full);
            if (key.Length == 0 || !seen.Add(key))
                continue;
            list.Add(full);
        }

        return list;
    }

    /// <summary>
    /// Notes roots that are not covered by any SyncMappings LocalPath (Add ≠ Map).
    /// </summary>
    public static IReadOnlyList<string> UnmappedRoots(
        IEnumerable<string> notesRoots,
        IEnumerable<string?> mappingLocalRoots)
    {
        var list = new List<string>();
        foreach (var full in ConfiguredRoots(notesRoots))
        {
            if (LocalPathCoverage.IsCoveredByAnyMappingRoot(full, mappingLocalRoots))
                continue;
            list.Add(full);
        }

        return list;
    }

    private static bool HasMarker(Guid id, byte marker1)
    {
        if (id == Guid.Empty) return false;
        var bytes = id.ToByteArray();
        return bytes[0] == Marker0 && bytes[1] == marker1;
    }

    private static Guid HashGuid(string material, byte marker1)
    {
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(material));
        var bytes = new byte[16];
        Buffer.BlockCopy(hash, 0, bytes, 0, 16);
        bytes[0] = Marker0;
        bytes[1] = marker1;
        return new Guid(bytes);
    }
}
