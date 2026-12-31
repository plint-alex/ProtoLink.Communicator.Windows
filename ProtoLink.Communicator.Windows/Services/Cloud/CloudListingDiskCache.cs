using System.IO;
using System.Text.Json;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.Services.Cloud;

/// <summary>
/// LocalAppData last-good Cloud folder listings for sick-connection paint
/// and LFB1 local-first Folders-tree expand.
/// Writes ASAP on successful listing.
/// </summary>
public sealed class CloudListingDiskCache
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _root;
    private readonly object _io = new();

    public CloudListingDiskCache()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ProtoLinkCommunicator",
            "cloud-listing-cache"))
    {
    }

    /// <summary>Test seam: store under a specific directory.</summary>
    public CloudListingDiskCache(string rootDir)
    {
        _root = rootDir;
        Directory.CreateDirectory(_root);
    }

    /// <summary>
    /// LFB1: true when a listing file parses as this folder (empty listing is known-empty).
    /// Corrupt / NUL / mismatched files are missing, not known-empty.
    /// </summary>
    public bool HasSavedListing(Guid folderId)
    {
        if (folderId == Guid.Empty) return false;
        lock (_io)
            return TryReadUnlocked(folderId, quarantineCorrupt: true, out _);
    }

    public IReadOnlyList<CachedListingItem> TryLoad(Guid folderId)
    {
        if (folderId == Guid.Empty) return Array.Empty<CachedListingItem>();
        lock (_io)
        {
            if (!TryReadUnlocked(folderId, quarantineCorrupt: true, out var items))
                return Array.Empty<CachedListingItem>();
            return items;
        }
    }

    /// <summary>
    /// LFB1 cold start: recover the listing-cache folder that already lists a mapped Cloud id
    /// so Folders tree can pin My Cloud before Api discovery.
    /// </summary>
    public bool TryFindParentFolderIdListingAny(IEnumerable<Guid> childIds, out Guid parentFolderId)
    {
        parentFolderId = Guid.Empty;
        var want = childIds as HashSet<Guid> ?? childIds.Where(id => id != Guid.Empty).ToHashSet();
        if (want.Count == 0) return false;
        lock (_io)
        {
            try
            {
                if (!Directory.Exists(_root)) return false;
                Guid best = Guid.Empty;
                var bestHits = 0;
                foreach (var file in Directory.EnumerateFiles(_root, "listing-*.json"))
                {
                    if (!TryParseFolderIdFromListingFileName(file, out var folderId))
                        continue;
                    if (!TryReadUnlocked(folderId, quarantineCorrupt: false, out var items))
                        continue;
                    var hits = items.Count(i => want.Contains(i.Id));
                    if (hits <= bestHits) continue;
                    bestHits = hits;
                    best = folderId;
                }

                if (bestHits <= 0 || best == Guid.Empty) return false;
                parentFolderId = best;
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public void SaveAsap(
        Guid folderId,
        IEnumerable<CachedListingItem> items,
        FolderChrome? folderChrome = null)
    {
        if (folderId == Guid.Empty) return;
        if (!PreferOnlineUiCache.ShouldWriteCacheAsap(onlineFetchSucceeded: true)) return;
        lock (_io)
        {
            try
            {
                Directory.CreateDirectory(_root);
                TryReadFileUnlocked(folderId, quarantineCorrupt: false, out var prior);
                var priorById = (prior?.Items ?? new List<ItemDto>())
                    .Where(i => i.Id != Guid.Empty)
                    .GroupBy(i => i.Id)
                    .ToDictionary(g => g.Key, g => g.First());
                var dto = new ListingFile
                {
                    FolderId = folderId,
                    SavedUtc = DateTime.UtcNow,
                    Chrome = MergeChrome(prior?.Chrome, folderChrome) ?? new ChromeDto { KidsKnown = true },
                    Items = items
                        .Where(i => i.Id != Guid.Empty)
                        .Select(i => MergeItem(i, priorById.GetValueOrDefault(i.Id)))
                        .ToList()
                };
                File.WriteAllText(PathFor(folderId), JsonSerializer.Serialize(dto, JsonOptions));
            }
            catch
            {
                // Best-effort.
            }
        }
    }

    /// <summary>LDS1: folder-level stored chrome (presence / kids-known / status / hash / content-kind).</summary>
    public bool TryGetFolderChrome(Guid folderId, out FolderChrome chrome)
    {
        chrome = default;
        if (folderId == Guid.Empty) return false;
        lock (_io)
        {
            if (!TryReadFileUnlocked(folderId, quarantineCorrupt: true, out var dto)
                || dto?.Chrome == null)
                return false;
            chrome = ToFolderChrome(dto.Chrome);
            return true;
        }
    }

    /// <summary>LDS1: background fill writes folder chrome without dropping listing items.</summary>
    public void SaveFolderChrome(Guid folderId, FolderChrome chrome)
    {
        if (folderId == Guid.Empty) return;
        lock (_io)
        {
            try
            {
                if (!TryReadFileUnlocked(folderId, quarantineCorrupt: true, out var dto) || dto == null)
                    return;
                dto.SavedUtc = DateTime.UtcNow;
                dto.Chrome = MergeChrome(dto.Chrome, chrome);
                File.WriteAllText(PathFor(folderId), JsonSerializer.Serialize(dto, JsonOptions));
            }
            catch
            {
                // Best-effort NFR-SYNC-1.
            }
        }
    }

    /// <summary>
    /// After E10 Cloud delete: drop deleted ids from every cached parent listing and remove
    /// listing files for deleted folders so Soft Ready / sick paint cannot resurrect them.
    /// </summary>
    public int RemoveRemoteIds(IEnumerable<Guid> remoteIds)
    {
        var set = remoteIds as HashSet<Guid> ?? remoteIds.ToHashSet();
        if (set.Count == 0) return 0;
        lock (_io)
        {
            var touched = 0;
            try
            {
                if (!Directory.Exists(_root)) return 0;
                foreach (var id in set)
                {
                    var folderPath = PathFor(id);
                    if (File.Exists(folderPath))
                    {
                        try { File.Delete(folderPath); touched++; }
                        catch { /* best-effort */ }
                    }
                }

                foreach (var file in Directory.EnumerateFiles(_root, "listing-*.json"))
                {
                    try
                    {
                        var dto = JsonSerializer.Deserialize<ListingFile>(File.ReadAllText(file), JsonOptions);
                        if (dto?.Items == null || dto.Items.Count == 0) continue;
                        var before = dto.Items.Count;
                        dto.Items = dto.Items.Where(i => !set.Contains(i.Id)).ToList();
                        if (dto.Items.Count == before) continue;
                        touched += before - dto.Items.Count;
                        if (dto.Items.Count == 0)
                            File.Delete(file);
                        else
                        {
                            dto.SavedUtc = DateTime.UtcNow;
                            File.WriteAllText(file, JsonSerializer.Serialize(dto, JsonOptions));
                        }
                    }
                    catch
                    {
                        // Best-effort per file.
                    }
                }
            }
            catch
            {
                // Best-effort.
            }
            return touched;
        }
    }

    private bool TryReadUnlocked(
        Guid folderId,
        bool quarantineCorrupt,
        out IReadOnlyList<CachedListingItem> items)
    {
        items = Array.Empty<CachedListingItem>();
        try
        {
            if (!TryReadFileUnlocked(folderId, quarantineCorrupt, out var dto)
                || dto?.Items == null)
                return false;

            items = dto.Items
                .Where(i => i.Id != Guid.Empty)
                .Select(ToCachedItem)
                .ToList();
            return true;
        }
        catch
        {
            if (quarantineCorrupt)
            {
                try { QuarantineCorruptUnlocked(PathFor(folderId)); }
                catch { /* best-effort NFR-SYNC-1 */ }
            }

            return false;
        }
    }

    private static void QuarantineCorruptUnlocked(string path)
    {
        if (!File.Exists(path)) return;
        var dest = path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        try
        {
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(path, dest);
        }
        catch
        {
            // Best-effort: leave the corrupt file; callers treat it as missing.
        }
    }

    private static bool TryParseFolderIdFromListingFileName(string path, out Guid folderId)
    {
        folderId = Guid.Empty;
        var name = Path.GetFileNameWithoutExtension(path);
        const string prefix = "listing-";
        if (name == null
            || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || name.Length != prefix.Length + 32)
            return false;
        return Guid.TryParseExact(name[prefix.Length..], "N", out folderId);
    }

    private bool TryReadFileUnlocked(Guid folderId, bool quarantineCorrupt, out ListingFile? dto)
    {
        dto = null;
        var path = PathFor(folderId);
        if (!File.Exists(path)) return false;
        var text = File.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(text) || text.IndexOf('\0') >= 0)
        {
            if (quarantineCorrupt) QuarantineCorruptUnlocked(path);
            return false;
        }

        dto = JsonSerializer.Deserialize<ListingFile>(text, JsonOptions);
        if (dto?.Items == null || dto.FolderId != folderId)
        {
            if (quarantineCorrupt) QuarantineCorruptUnlocked(path);
            dto = null;
            return false;
        }

        return true;
    }

    private static CachedListingItem ToCachedItem(ItemDto i) =>
        new(
            i.Id,
            string.IsNullOrWhiteSpace(i.Name) ? i.Id.ToString("D") : i.Name,
            i.IsFolder,
            i.MimeType,
            i.UpdateTimeUtc.Kind == DateTimeKind.Utc
                ? i.UpdateTimeUtc
                : i.UpdateTimeUtc.ToUniversalTime(),
            i.Presence,
            i.KidsKnown,
            i.Status,
            i.ContentHash,
            i.ContentKind);

    private static ItemDto MergeItem(CachedListingItem incoming, ItemDto? prior) =>
        new()
        {
            Id = incoming.Id,
            Name = incoming.Name ?? "",
            IsFolder = incoming.IsFolder,
            MimeType = incoming.MimeType,
            UpdateTimeUtc = incoming.UpdateTimeUtc.Kind == DateTimeKind.Utc
                ? incoming.UpdateTimeUtc
                : incoming.UpdateTimeUtc.ToUniversalTime(),
            Presence = FirstNonEmpty(incoming.Presence, prior?.Presence),
            KidsKnown = incoming.KidsKnown ?? prior?.KidsKnown,
            Status = FirstNonEmpty(incoming.Status, prior?.Status),
            ContentHash = FirstNonEmpty(incoming.ContentHash, prior?.ContentHash),
            ContentKind = FirstNonEmpty(incoming.ContentKind, prior?.ContentKind)
        };

    private static ChromeDto? MergeChrome(ChromeDto? prior, FolderChrome? incoming)
    {
        if (incoming is not { } next)
            return prior;
        return new ChromeDto
        {
            Presence = FirstNonEmpty(next.Presence, prior?.Presence),
            KidsKnown = next.KidsKnown ?? prior?.KidsKnown,
            Status = FirstNonEmpty(next.Status, prior?.Status),
            ContentHash = FirstNonEmpty(next.ContentHash, prior?.ContentHash),
            ContentKind = FirstNonEmpty(next.ContentKind, prior?.ContentKind)
        };
    }

    private static FolderChrome ToFolderChrome(ChromeDto dto) =>
        new(dto.Presence, dto.KidsKnown, dto.Status, dto.ContentHash, dto.ContentKind);

    private static string? FirstNonEmpty(string? preferred, string? fallback) =>
        string.IsNullOrWhiteSpace(preferred) ? fallback : preferred;

    private string PathFor(Guid folderId) =>
        Path.Combine(_root, $"listing-{folderId:N}.json");

    public readonly record struct CachedListingItem(
        Guid Id,
        string Name,
        bool IsFolder,
        string? MimeType,
        DateTime UpdateTimeUtc,
        string? Presence = null,
        bool? KidsKnown = null,
        string? Status = null,
        string? ContentHash = null,
        string? ContentKind = null);

    public readonly record struct FolderChrome(
        string? Presence = null,
        bool? KidsKnown = null,
        string? Status = null,
        string? ContentHash = null,
        string? ContentKind = null);

    private sealed class ListingFile
    {
        public Guid FolderId { get; set; }
        public DateTime SavedUtc { get; set; }
        public ChromeDto? Chrome { get; set; }
        public List<ItemDto>? Items { get; set; }
    }

    private sealed class ChromeDto
    {
        public string? Presence { get; set; }
        public bool? KidsKnown { get; set; }
        public string? Status { get; set; }
        public string? ContentHash { get; set; }
        public string? ContentKind { get; set; }
    }

    private sealed class ItemDto
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public bool IsFolder { get; set; }
        public string? MimeType { get; set; }
        public DateTime UpdateTimeUtc { get; set; }
        public string? Presence { get; set; }
        public bool? KidsKnown { get; set; }
        public string? Status { get; set; }
        public string? ContentHash { get; set; }
        public string? ContentKind { get; set; }
    }
}
