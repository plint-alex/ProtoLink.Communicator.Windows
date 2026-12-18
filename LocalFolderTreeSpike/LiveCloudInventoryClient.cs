using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LocalFolderTreeSpike;

/// <summary>
/// Live Cloud metadata walk: GetEntities children + getFile size/hash.
/// Soft-fails per folder/file and continues (NFR-SYNC-1 spirit). No SyncEngine.
/// </summary>
public sealed class LiveCloudInventoryClient : IDisposable
{
    public static readonly Guid TypeCloudFolderId = new("b0000005-0000-4000-8000-000000000001");
    public static readonly Guid TypeCloudFileId = new("b0000005-0000-4000-8000-000000000002");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public LiveCloudInventoryClient(CommunicatorCloudSession session)
        : this(CreateHttp(session), ownsHttp: true)
    {
        ArgumentNullException.ThrowIfNull(session);
    }

    internal LiveCloudInventoryClient(HttpClient http, bool ownsHttp)
    {
        _http = http;
        _ownsHttp = ownsHttp;
    }

    public IReadOnlyList<string> SoftFailures => _softFailures;

    private readonly List<string> _softFailures = new();

    public async Task<IReadOnlyList<CloudFileSnapshot>> ListFilesAsync(
        Guid mappedFolderId,
        string relativePrefix,
        CancellationToken cancellationToken = default)
    {
        _softFailures.Clear();
        var folderId = mappedFolderId;
        if (!string.IsNullOrWhiteSpace(relativePrefix))
        {
            foreach (var segment in relativePrefix.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var children = await ListChildrenAsync(folderId, cancellationToken).ConfigureAwait(false);
                var next = children.FirstOrDefault(c =>
                    IsFolder(c) && string.Equals(c.Code, segment, StringComparison.OrdinalIgnoreCase));
                if (next is null)
                {
                    _softFailures.Add($"Live Cloud missing folder segment '{segment}'");
                    return Array.Empty<CloudFileSnapshot>();
                }

                folderId = next.Id;
            }
        }

        var files = new List<CloudFileSnapshot>();
        await WalkAsync(folderId, relativePath: "", files, hashBytes: true, cancellationToken).ConfigureAwait(false);
        return files;
    }

    /// <summary>Names-only live walk (no getFile). Used for large leftover-class compares.</summary>
    public async Task<IReadOnlyList<string>> ListRelativeFilePathsAsync(
        Guid mappedFolderId,
        string relativePrefix,
        CancellationToken cancellationToken = default)
    {
        _softFailures.Clear();
        var folderId = mappedFolderId;
        if (!string.IsNullOrWhiteSpace(relativePrefix))
        {
            foreach (var segment in relativePrefix.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var children = await ListChildrenAsync(folderId, cancellationToken).ConfigureAwait(false);
                var next = children.FirstOrDefault(c =>
                    IsFolder(c) && string.Equals(c.Code, segment, StringComparison.OrdinalIgnoreCase));
                if (next is null)
                {
                    _softFailures.Add($"Live Cloud missing folder segment '{segment}'");
                    return Array.Empty<string>();
                }

                folderId = next.Id;
            }
        }

        var files = new List<CloudFileSnapshot>();
        await WalkAsync(folderId, relativePath: "", files, hashBytes: false, cancellationToken).ConfigureAwait(false);
        return files.Select(f => f.RelativePath).ToList();
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    private async Task WalkAsync(
        Guid folderId,
        string relativePath,
        List<CloudFileSnapshot> files,
        bool hashBytes,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<LiveCloudEntity> children;
        try
        {
            children = await ListChildrenAsync(folderId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            _softFailures.Add($"List {relativePath}: {ex.GetType().Name}");
            return;
        }

        foreach (var child in children)
        {
            var name = string.IsNullOrWhiteSpace(child.Code) ? child.Id.ToString("D") : child.Code;
            var childRel = string.IsNullOrEmpty(relativePath) ? name : relativePath + "/" + name;
            if (IsFolder(child))
            {
                await WalkAsync(child.Id, childRel, files, hashBytes, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (!IsFile(child))
            {
                continue;
            }

            if (!hashBytes)
            {
                files.Add(new CloudFileSnapshot { RelativePath = childRel });
                continue;
            }

            try
            {
                var bytes = await _http.GetByteArrayAsync($"Files/getFile/{child.Id:D}", cancellationToken)
                    .ConfigureAwait(false);
                files.Add(new CloudFileSnapshot
                {
                    RelativePath = childRel,
                    SizeBytes = bytes.LongLength,
                    ContentHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
                });
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                _softFailures.Add($"File {childRel}: {ex.GetType().Name}");
                files.Add(new CloudFileSnapshot
                {
                    RelativePath = childRel,
                    SizeBytes = 0,
                    ContentHash = ""
                });
            }
        }
    }

    private async Task<IReadOnlyList<LiveCloudEntity>> ListChildrenAsync(
        Guid parentId,
        CancellationToken cancellationToken)
    {
        var all = new List<LiveCloudEntity>();
        var skip = 0;
        const int take = 200;
        while (true)
        {
            using var response = await _http.PostAsJsonAsync(
                    "Entities/GetEntities",
                    new
                    {
                        parentIds = new[] { parentId },
                        includeValues = false,
                        parentIdsMatchAny = false,
                        skip,
                        take
                    },
                    cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var page = await response.Content.ReadFromJsonAsync<List<LiveCloudEntity>>(JsonOptions, cancellationToken)
                       .ConfigureAwait(false)
                       ?? new List<LiveCloudEntity>();
            all.AddRange(page.Where(e => !e.Hidden));
            if (page.Count < take)
            {
                break;
            }

            skip += take;
        }

        return all;
    }

    private static bool IsFolder(LiveCloudEntity entity)
    {
        if (entity.TypeEntityId == TypeCloudFolderId)
        {
            return true;
        }

        if (entity.TypeEntityId == TypeCloudFileId)
        {
            return false;
        }

        return string.Equals(entity.Code, "CloudFolder", StringComparison.Ordinal)
               || string.Equals(entity.Code, "CloudRoot", StringComparison.Ordinal);
    }

    private static bool IsFile(LiveCloudEntity entity)
    {
        if (entity.TypeEntityId == TypeCloudFileId)
        {
            return true;
        }

        if (entity.TypeEntityId == TypeCloudFolderId)
        {
            return false;
        }

        return string.Equals(entity.Code, "CloudFile", StringComparison.Ordinal);
    }

    private static HttpClient CreateHttp(CommunicatorCloudSession session)
    {
        var http = new HttpClient
        {
            BaseAddress = ApiRoot(session.ApiBaseAddress),
            Timeout = TimeSpan.FromSeconds(90)
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return http;
    }

    internal static Uri ApiRoot(string apiBaseAddress)
    {
        var trimmed = apiBaseAddress.Trim().TrimEnd('/');
        if (trimmed.EndsWith("/api", StringComparison.OrdinalIgnoreCase))
        {
            return new Uri(trimmed + "/");
        }

        return new Uri(trimmed + "/api/");
    }

    private sealed class LiveCloudEntity
    {
        public Guid Id { get; set; }

        public string? Code { get; set; }

        public Guid? TypeEntityId { get; set; }

        public bool Hidden { get; set; }
    }
}
