using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Models.Share;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.Services;

public class CloudApiService
{
    /// <summary>Same page size the Cloud tab uses for GetEntities (M3 picker must not exceed this).</summary>
    public const int GetEntitiesPageSize = 200;

    /// <summary>
    /// Interactive Cloud folder listing pages (values-light). Live FAIL
    /// CLOUD_LISTING_DIVERGE_FOLDER_SET: MaxPages=1 Take=80 truncated twin MyNotesFolder
    /// (115 kids) on API CreationTime order — folders-first client sort never saw structural
    /// CloudFolders past page 1. 5×80 covers MyNotesFolder-scale (≤~380) without unbounded Drive walk.
    /// Pair with values-light — IncludeValues Take=200 alone can exceed UI timeout under contention.
    /// </summary>
    public const int InteractiveListingMaxPages = 5;

    /// <summary>
    /// Per-page Take for interactive Cloud browse / soft values hydrate. Smaller than
    /// <see cref="GetEntitiesPageSize"/> so each request stays under the UI timeout
    /// when cold-start + tree + Refresh would otherwise stack contended GetEntities.
    /// </summary>
    public const int InteractiveListingPageSize = 80;

    /// <summary>Soft-ready / paint budget for one interactive folder load.</summary>
    public const int InteractiveListingMaxRows = InteractiveListingPageSize * InteractiveListingMaxPages;

    private readonly HttpClient _http;

    public CloudApiService(HttpClient http)
    {
        _http = http;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var body = response.Content != null ? await response.Content.ReadAsStringAsync() : null;
        if (string.IsNullOrWhiteSpace(body)) body = "(no response body from server)";

        if (response.StatusCode == HttpStatusCode.Unauthorized
            || (response.StatusCode == HttpStatusCode.Forbidden
                && body.Contains("User ID not found", StringComparison.OrdinalIgnoreCase)))
        {
            throw new CloudAuthRequiredException();
        }

        var requestUri = response.RequestMessage?.RequestUri?.ToString() ?? "(unknown)";
        // Never embed openresty/gateway HTML in HttpRequestException — Cloud status used to
        // paint "Error: HTTP 504… Response: <html>…" (WIN_CLOUD_STATUS_GATEWAY_HTML).
        var detail = CloudStatusFormatting.FormatHttpFailureDetail(response.StatusCode, body);
        throw new HttpRequestException(
            $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}. Request: {requestUri}. Response: {detail}",
            inner: null,
            statusCode: response.StatusCode);
    }

    public async Task<List<GetEntitiesResult>> GetEntitiesAsync(
        Guid[]? parentIds,
        bool includeValues = true,
        int maxPages = int.MaxValue,
        int? pageSize = null,
        CancellationToken cancellationToken = default)
    {
        return await GetEntitiesPagedAsync(new GetEntitiesContract
        {
            ParentIds = parentIds,
            IncludeValues = includeValues
        }, maxPages, pageSize, cancellationToken);
    }

    /// <summary>
    /// My CloudRoots after Code=name: AND(root kind, folder kind, owning user).
    /// Legacy Code=CloudRoot under-user rows are merged by callers.
    /// </summary>
    public async Task<List<GetEntitiesResult>> GetMyCloudRootsAsync(
        Guid userId,
        bool includeValues = false,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty) return new List<GetEntitiesResult>();
        return await GetEntitiesPagedAsync(new GetEntitiesContract
        {
            ParentIds = new[]
            {
                CloudEntityCodes.RootKindEntityId,
                CloudEntityCodes.FolderKindEntityId,
                userId
            },
            ParentIdsMatchAny = false,
            IncludeValues = includeValues
        }, cancellationToken: cancellationToken);
    }

    /// <summary>S6 Shared with me: caller's direct share roots (AT-S17).</summary>
    public async Task<List<GetEntitiesResult>> GetSharedWithMeAsync(bool includeValues = true)
    {
        return await GetEntitiesPagedAsync(new GetEntitiesContract
        {
            SharedWithMe = true,
            IncludeValues = includeValues
        });
    }

    /// <summary>Fetch entities by id (empty list when none are visible / gone).</summary>
    public async Task<List<GetEntitiesResult>> GetEntitiesByIdsAsync(
        Guid[] ids,
        bool includeValues = true,
        CancellationToken cancellationToken = default)
    {
        if (ids.Length == 0) return new List<GetEntitiesResult>();
        return await GetEntitiesPagedAsync(new GetEntitiesContract
        {
            Ids = ids,
            IncludeValues = includeValues
        }, cancellationToken: cancellationToken);
    }

    /// <summary>Immediate parents of <paramref name="entityId"/> (API <c>IdsToFindParents</c>).</summary>
    public async Task<List<GetEntitiesResult>> GetParentEntitiesAsync(
        Guid entityId,
        bool includeValues = true,
        CancellationToken cancellationToken = default)
    {
        return await GetEntitiesPagedAsync(new GetEntitiesContract
        {
            IdsToFindParents = new[] { entityId },
            IncludeValues = includeValues
        }, cancellationToken: cancellationToken);
    }

    private async Task<List<GetEntitiesResult>> GetEntitiesPagedAsync(
        GetEntitiesContract template,
        int maxPages = int.MaxValue,
        int? pageSize = null,
        CancellationToken cancellationToken = default)
    {
        var take = pageSize is > 0 and <= GetEntitiesPageSize ? pageSize.Value : GetEntitiesPageSize;
        var all = new List<GetEntitiesResult>();
        var skip = 0;
        var pages = 0;
        var limit = maxPages < 1 ? 1 : maxPages;
        while (pages < limit)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = await _http.PostAsJsonAsync("api/Entities/GetEntities", new GetEntitiesContract
            {
                Ids = template.Ids,
                ParentIds = template.ParentIds,
                IdsToFindParents = template.IdsToFindParents,
                IncludeValues = template.IncludeValues,
                ParentIdsMatchAny = template.ParentIdsMatchAny,
                SharedWithMe = template.SharedWithMe,
                ConversationUserIds = template.ConversationUserIds,
                ConversationGroupId = template.ConversationGroupId,
                Skip = skip,
                Take = take
            }, cancellationToken);
            await EnsureSuccessAsync(response);
            var list = await response.Content.ReadFromJsonAsync<List<GetEntitiesResult>>(cancellationToken)
                       ?? new List<GetEntitiesResult>();
            all.AddRange(list);
            pages++;
            if (list.Count < take) break;
            skip += take;
        }
        return all;
    }

    /// <summary>M3 — list permission rows for shareability (sender write / recipient read).</summary>
    public async Task<List<EntityPermissionRow>> GetPermissionsAsync(Guid entityId)
    {
        var response = await _http.GetAsync($"api/Entities/GetPermissions?entityId={entityId:D}");
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<List<EntityPermissionRow>>()
               ?? new List<EntityPermissionRow>();
    }

    public async Task AddParentAsync(Guid entityId, Guid parentId)
    {
        var response = await _http.PostAsJsonAsync("api/Entities/AddParent", new
        {
            Id = entityId,
            ParentId = parentId
        });
        await EnsureSuccessAsync(response);
    }

    public async Task RemoveParentAsync(Guid entityId, Guid parentId)
    {
        var response = await _http.PostAsJsonAsync("api/Entities/RemoveParent", new
        {
            Id = entityId,
            ParentId = parentId
        });
        await EnsureSuccessAsync(response);
    }

    /// <param name="permissions">Optional grants written in the same create call (messenger media M4). Do not use AddPermission for a fresh entity.</param>
    /// <param name="mimeType">Optional mime string value (CloudFile); parent slot <see cref="CloudEntityCodes.MimeTypeId"/>.</param>
    public async Task<Guid> AddEntityAsync(
        string code,
        Guid[] parentIds,
        string? displayName = null,
        IReadOnlyList<AddPermissionContract>? permissions = null,
        string? mimeType = null)
    {
        List<AddValueContract>? values = null;
        if (displayName != null || mimeType != null)
        {
            values = new List<AddValueContract>();
            if (displayName != null)
            {
                values.Add(new AddValueContract
                {
                    Type = TypeOfValue.String,
                    Value = displayName,
                    ParentIds = new[] { CloudEntityCodes.NameTypeId }
                });
            }

            if (mimeType != null)
            {
                values.Add(new AddValueContract
                {
                    Type = TypeOfValue.String,
                    Value = mimeType,
                    ParentIds = new[] { CloudEntityCodes.MimeTypeId }
                });
            }
        }

        var contract = new AddEntityContract
        {
            Code = code,
            ParentIds = parentIds,
            Values = values,
            Permissions = permissions is { Count: > 0 } ? permissions.ToList() : null
        };
        var response = await _http.PostAsJsonAsync("api/Entities/AddEntity", contract);
        await EnsureSuccessAsync(response);
        var doc = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var id = doc.GetProperty("id").GetGuid();
        if (id == Guid.Empty)
            throw new InvalidOperationException(
                "AddEntity returned an empty id. Sign in again or check that the API accepted the request.");

        // CloudFolder Name can be missing on the current version after create (live API / values
        // race) → GetDisplayName falls back to folder-{guid} and Sync materializes that path.
        // Same belt as AddFileAsync Name re-assert for CloudFile.
        if (string.Equals(code, CloudEntityCodes.CloudFolder, StringComparison.Ordinal)
            && ShouldReassertDisplayName(id, displayName, isFolder: true))
        {
            await AddValueAsync(id, displayName!);
        }

        return id;
    }

    /// <summary>
    /// Batch create parent+children in one call (<c>POST api/Entities/AddEntities</c>).
    /// Items must be parents-before-children; optional TempId becomes persisted Entity.Id.
    /// Response ids match request order. Prefer for ≥2 creates; one-offs stay on <see cref="AddEntityAsync"/>.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> AddEntitiesAsync(IReadOnlyList<AddEntitiesItemContract> items)
    {
        if (items == null || items.Count == 0)
            return Array.Empty<Guid>();

        var response = await _http.PostAsJsonAsync("api/Entities/AddEntities", new { items });
        await EnsureSuccessAsync(response);
        var json = await response.Content.ReadAsStringAsync();
        var ids = CloudBatchCreate.ParseIdsResponse(json);
        if (ids.Count != items.Count)
        {
            throw new InvalidOperationException(
                $"AddEntities returned {ids.Count} ids for {items.Count} items.");
        }

        // Same NAME_TYPE re-assert belt as AddEntityAsync for CloudFolder rows.
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (!string.Equals(item.Code, CloudEntityCodes.CloudFolder, StringComparison.Ordinal))
                continue;
            string? displayName = null;
            if (item.Values != null)
            {
                foreach (var v in item.Values)
                {
                    if (v.ParentIds != null && v.ParentIds.Contains(CloudEntityCodes.NameTypeId)
                        && v.Value is string s)
                    {
                        displayName = s;
                        break;
                    }
                }
            }

            if (ShouldReassertDisplayName(ids[i], displayName, isFolder: true))
                await AddValueAsync(ids[i], displayName!);
        }

        return ids;
    }

    /// <summary>
    /// True when <paramref name="displayName"/> is a real user name that should be written
    /// (or re-written) as NAME_TYPE — not blank and not the synthetic folder-/file-{id} fallback.
    /// </summary>
    public static bool ShouldReassertDisplayName(Guid entityId, string? displayName, bool isFolder)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return false;
        var synthetic = isFolder ? $"folder-{entityId:N}" : $"file-{entityId:N}";
        return !string.Equals(displayName.Trim(), synthetic, StringComparison.OrdinalIgnoreCase);
    }

    public async Task AddValueAsync(Guid entityId, string value)
    {
        var contract = new AddValueContract
        {
            Type = TypeOfValue.String,
            Value = value,
            ParentIds = new[] { CloudEntityCodes.NameTypeId }
        };
        var response = await _http.PostAsJsonAsync($"api/Entities/AddValue/{entityId}", contract);
        await EnsureSuccessAsync(response);
    }

    public Task DeleteEntityAsync(Guid id) =>
        DeleteEntityAsync(id, CancellationToken.None);

    public async Task DeleteEntityAsync(Guid id, CancellationToken cancellationToken)
    {
        var response = await _http.PostAsJsonAsync(
            "api/Entities/DeleteEntity",
            new DeleteEntityContract { Id = id },
            cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response).ConfigureAwait(false);
    }

    /// <summary>Stream file content by entity id (one entity = one file).</summary>
    public async Task<Stream> GetFileStreamAsync(Guid entityId)
    {
        var response = await _http.GetAsync($"api/Files/getFile/{entityId}");
        await EnsureSuccessAsync(response);
        return await response.Content.ReadAsStreamAsync();
    }

    /// <summary>
    /// Original bytes via getFile with 403/404 discrimination (messenger tombstones).
    /// Does not throw for NotFound / Forbidden.
    /// </summary>
    public async Task<CloudFileBytesResult> TryGetFileBytesAsync(
        Guid entityId,
        CancellationToken cancellationToken = default)
    {
        using var response = await _http.GetAsync(
            $"api/Files/getFile/{entityId:D}",
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        return await ReadBytesResultAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Derived preview via getImage?width=&amp;height= (messenger bubbles / lightbox).
    /// Does not throw for NotFound / Forbidden.
    /// </summary>
    public async Task<CloudFileBytesResult> TryGetImageBytesAsync(
        Guid entityId,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/Files/getImage/{entityId:D}?width={width}&height={height}";
        using var response = await _http.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        return await ReadBytesResultAsync(response, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<CloudFileBytesResult> ReadBytesResultAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
            return CloudFileBytesResult.NotFound();
        if (response.StatusCode == HttpStatusCode.Forbidden)
            return CloudFileBytesResult.NoAccess();
        if (!response.IsSuccessStatusCode)
        {
            var body = response.Content != null
                ? await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)
                : null;
            return CloudFileBytesResult.Failed((int)response.StatusCode, body);
        }

        var contentType = response.Content.Headers.ContentType?.MediaType;
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return CloudFileBytesResult.Ok(bytes, contentType);
    }

    /// <summary>
    /// 404 Not Found returns null; any other failure throws.
    /// Headers-read + dispose so per-item CancelAfter can abort the body read (1.0.77 live
    /// getFile stayed in SendAsync past HttpClient.Timeout under ResponseContentRead).
    /// </summary>
    public async Task<Stream?> GetFileStreamOrNotFoundAsync(Guid entityId, CancellationToken cancellationToken = default)
    {
        using var response = await _http.GetAsync(
            $"api/Files/getFile/{entityId}",
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        await EnsureSuccessAsync(response).ConfigureAwait(false);
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return new MemoryStream(bytes, writable: false);
    }

    /// <summary>
    /// Content-Length from response headers only (no body read).
    /// OpenResty often serves getFile as chunked with no Content-Length — return null then.
    /// Never download the body here: enrich-all-files was stalling mapped sync forever.
    /// Same-size edits use ContentHash / unseeded remote hash probe in SyncEngine instead.
    /// </summary>
    public virtual async Task<long?> GetFileContentLengthOrNullAsync(Guid entityId, CancellationToken cancellationToken = default)
    {
        using var response = await _http.GetAsync(
            $"api/Files/getFile/{entityId}",
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        await EnsureSuccessAsync(response);
        // Treat 0 as unknown — some servers/proxies report Content-Length: 0 incorrectly.
        var len = response.Content.Headers.ContentLength;
        if (len is null or <= 0
            && response.Content.Headers.TryGetValues("Content-Length", out var raw)
            && long.TryParse(raw.FirstOrDefault(), out var parsed)
            && parsed > 0)
            len = parsed;
        return len is > 0 ? len : null;
    }

    /// <param name="progress">Optional byte progress for the multipart body (Cloud / messenger / sync).</param>
    public async Task AddFileAsync(
        Guid entityId,
        string fileName,
        Stream content,
        string mimeType,
        IProgress<CloudUploadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        long? total = null;
        try
        {
            if (content.CanSeek)
                total = content.Length;
        }
        catch
        {
            total = null;
        }

        // Progress wrapper does not dispose <paramref name="content"/>; StreamContent may dispose the wrapper only.
        Stream uploadBody = progress != null
            ? new ProgressReadStream(content, progress, total)
            : content;
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(entityId.ToString()), "EntityId");
        var streamContent = new StreamContent(uploadBody);
        streamContent.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
        if (total is > 0)
            streamContent.Headers.ContentLength = total;
        form.Add(streamContent, "File", fileName);
        var response = await _http.PostAsync("api/Files/addFile", form, cancellationToken);
        await EnsureSuccessAsync(response);

        // Live API may bump entity version with mime-only values and drop NAME_TYPE from the
        // current version (→ UI/sync see file-{guid}). Re-assert display name so sync can match.
        if (!string.IsNullOrWhiteSpace(fileName)
            && !string.Equals(fileName, $"file-{entityId:N}", StringComparison.OrdinalIgnoreCase))
        {
            await AddValueAsync(entityId, fileName);
        }
    }

    /// <summary>
    /// Cycle-2 atomic messenger media send (client-contract §9). Server creates CloudFiles + Message
    /// and emits <c>message_sent</c>; mid-flight failure rolls back so the peer sees nothing.
    /// Exactly one of <paramref name="partnerUserId"/> / <paramref name="conversationGroupId"/> (MGC1 XOR).
    /// </summary>
    public async Task<MessengerSendWithAttachmentsResult> SendWithAttachmentsAsync(
        Guid? partnerUserId,
        Guid? conversationGroupId,
        Guid? chatFolderId,
        string? bodyText,
        IReadOnlyList<Guid> existingAttachmentIds,
        IReadOnlyList<(string FileName, string MimeType, Stream Content, long? Length)> newFiles,
        IProgress<CloudUploadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!MessengerConversationScope.IsValidXorSelection(partnerUserId, conversationGroupId))
            throw new InvalidOperationException("Provide exactly one of PartnerUserId or ConversationGroupId.");

        using var form = new MultipartFormDataContent();
        if (partnerUserId is Guid peer && peer != Guid.Empty)
            form.Add(new StringContent(peer.ToString("D")), "partnerUserId");
        if (conversationGroupId is Guid group && group != Guid.Empty)
            form.Add(new StringContent(group.ToString("D")), "conversationGroupId");
        if (chatFolderId is { } folder && folder != Guid.Empty)
            form.Add(new StringContent(folder.ToString("D")), "chatFolderId");
        if (!string.IsNullOrWhiteSpace(bodyText))
            form.Add(new StringContent(bodyText), "bodyText");
        form.Add(
            new StringContent(MessengerAtomicSend.FormatExistingAttachmentIds(existingAttachmentIds)),
            "existingAttachmentIds");

        long grandTotal = 0;
        var lengths = new long?[newFiles.Count];
        for (var i = 0; i < newFiles.Count; i++)
        {
            var len = newFiles[i].Length;
            if (len is null && newFiles[i].Content.CanSeek)
            {
                try { len = newFiles[i].Content.Length; }
                catch { /* leave null */ }
            }

            lengths[i] = len;
            if (len is > 0)
                grandTotal += len.Value;
        }

        long byteOffset = 0;
        var wrappers = new List<ProgressReadStream>();
        try
        {
            for (var i = 0; i < newFiles.Count; i++)
            {
                var file = newFiles[i];
                var fileLen = lengths[i];
                IProgress<CloudUploadProgress>? fileProgress = null;
                if (progress != null && grandTotal > 0)
                {
                    var offset = byteOffset;
                    fileProgress = new Progress<CloudUploadProgress>(p =>
                        progress.Report(new CloudUploadProgress(offset + p.BytesSent, grandTotal)));
                }

                Stream uploadBody = fileProgress != null
                    ? new ProgressReadStream(file.Content, fileProgress, fileLen)
                    : file.Content;
                if (uploadBody is ProgressReadStream wrapped)
                    wrappers.Add(wrapped);

                var streamContent = new StreamContent(uploadBody);
                streamContent.Headers.ContentType = new MediaTypeHeaderValue(
                    string.IsNullOrWhiteSpace(file.MimeType) ? "application/octet-stream" : file.MimeType);
                if (fileLen is > 0)
                    streamContent.Headers.ContentLength = fileLen;
                form.Add(streamContent, "files", file.FileName);

                if (fileLen is > 0)
                    byteOffset += fileLen.Value;
            }

            var response = await _http.PostAsync(MessengerAtomicSend.EndpointPath, form, cancellationToken)
                .ConfigureAwait(false);
            await EnsureSuccessAsync(response).ConfigureAwait(false);
            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return MessengerAtomicSend.ParseResponse(json);
        }
        finally
        {
            // Progress wrappers only — caller owns source file streams.
            foreach (var w in wrappers)
                w.Dispose();
        }
    }

    public async Task<CreateShareLinkResult> CreateShareLinkAsync(CreateShareLinkContract contract)
    {
        var response = await _http.PostAsJsonAsync("api/Share/Create", contract);
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<CreateShareLinkResult>()
               ?? throw new InvalidOperationException("Empty CreateShareLink response.");
    }

    public async Task<List<ShareLinkListItemResult>> ListShareLinksAsync(Guid entityId)
    {
        var response = await _http.GetAsync($"api/Share/List?entityId={entityId:D}");
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<List<ShareLinkListItemResult>>()
               ?? new List<ShareLinkListItemResult>();
    }

    public async Task UpdateShareLinkAsync(UpdateShareLinkContract contract)
    {
        var response = await _http.PostAsJsonAsync("api/Share/Update", contract);
        await EnsureSuccessAsync(response);
    }

    public async Task RevokeShareLinkAsync(Guid shareLinkId)
    {
        var response = await _http.PostAsJsonAsync("api/Share/Revoke", new RevokeShareLinkContract
        {
            ShareLinkId = shareLinkId
        });
        await EnsureSuccessAsync(response);
    }

    public async Task<List<ShareGrantResult>> ListShareGrantsAsync(Guid entityId)
    {
        var response = await _http.GetAsync($"api/Share/ListGrants?entityId={entityId:D}");
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<List<ShareGrantResult>>()
               ?? new List<ShareGrantResult>();
    }

    /// <summary>UX §7b / AT-S46: remove caller's direct personal grant (Can view OK). Idempotent.</summary>
    public async Task<LeaveSharedWithMeResult> LeaveSharedWithMeAsync(Guid entityId)
    {
        var response = await _http.PostAsJsonAsync("api/Share/LeaveSharedWithMe", new LeaveSharedWithMeContract
        {
            EntityId = entityId
        });
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<LeaveSharedWithMeResult>()
               ?? new LeaveSharedWithMeResult { EntityId = entityId, Left = true };
    }

    /// <summary>E12 owner me-only: remove My Cloud EntityRelations; keep grants/binaries.</summary>
    public async Task<DetachFromMyCloudResult> DetachFromMyCloudAsync(Guid entityId)
    {
        var response = await _http.PostAsJsonAsync("api/Share/DetachFromMyCloud", new DetachFromMyCloudContract
        {
            EntityId = entityId
        });
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<DetachFromMyCloudResult>()
               ?? new DetachFromMyCloudResult { EntityId = entityId, Detached = true };
    }

    /// <summary>E12 CanWrite for-all: revoke external grants + cascade soft-hide + CloudFile blobs.</summary>
    public async Task<DeleteSharedForAllResult> DeleteSharedForAllAsync(Guid entityId)
    {
        var response = await _http.PostAsJsonAsync("api/Share/DeleteSharedForAll", new DeleteSharedForAllContract
        {
            EntityId = entityId
        });
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<DeleteSharedForAllResult>()
               ?? new DeleteSharedForAllResult { EntityId = entityId, Deleted = true };
    }

    /// <summary>AT-S53: outbound share roots the caller can write (people/guest/public summary).</summary>
    public async Task<List<SharedByMeRootResult>> ListSharedByMeAsync(int skip = 0, int? take = null)
    {
        var qs = take is null
            ? $"api/Share/ListSharedByMe?skip={skip}"
            : $"api/Share/ListSharedByMe?skip={skip}&take={take.Value}";
        var response = await _http.GetAsync(qs);
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<List<SharedByMeRootResult>>()
               ?? new List<SharedByMeRootResult>();
    }

    public async Task AddPermissionAsync(Guid entityId, Guid permissionForId, bool canWrite, bool includeSubtree = false)
    {
        var response = await _http.PostAsJsonAsync("api/Entities/AddPermission", new AddPermissionContract
        {
            Id = entityId,
            PermissionForId = permissionForId,
            CanWrite = canWrite,
            IncludeSubtree = includeSubtree
        });
        await EnsureSuccessAsync(response);
    }

    public async Task RemovePermissionAsync(Guid entityId, Guid permissionForId)
    {
        var response = await _http.PostAsJsonAsync("api/Entities/RemovePermission", new
        {
            EntityId = entityId,
            PermissionForId = permissionForId
        });
        await EnsureSuccessAsync(response);
    }

    /// <summary>GetEntity card for paste-ID resolve (share-sheet-ux §4). Null when not found.</summary>
    public async Task<GetEntityCardResult?> GetEntityCardAsync(
        Guid id,
        bool fromCache = true,
        CancellationToken cancellationToken = default)
    {
        var response = await _http.GetAsync(
            $"api/Entities/GetEntity/{id:D}?fromCache={fromCache.ToString().ToLowerInvariant()}",
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        if (response.StatusCode == HttpStatusCode.Forbidden)
            return null;
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<GetEntityCardResult>(cancellationToken);
    }

    /// <summary>
    /// Share Add paste resolve via Auth GetUser / GetUserById (Friends parity; email + GUID).
    /// Returns null when empty / not found / display name would be GUID-shaped.
    /// </summary>
    public async Task<(Guid Id, string DisplayName)?> ResolveSharePasteUserAsync(
        string? raw,
        CancellationToken ct = default)
    {
        var paste = ShareAddPeople.ClassifyPasteLookup(raw);
        if (paste.Kind == ShareAddPeople.PasteLookupKind.Empty)
            return null;

        var lookup = paste.Kind == ShareAddPeople.PasteLookupKind.ById
            ? new ContactUserLookup.Lookup(ContactUserLookup.Kind.ById, paste.Value)
            : new ContactUserLookup.Lookup(ContactUserLookup.Kind.ByLogin, paste.Value);

        var user = await ContactUserLookup.ResolveUserAsync(_http, lookup, ct).ConfigureAwait(false);
        if (user is null)
            return null;

        var name = ShareAddPeople.PickResolvedDisplayName(user.Value.UserName, user.Value.Login);
        if (name is null)
            return null;

        return (user.Value.Id, name);
    }

    /// <summary>Messenger contact user ids under the caller's UserContacts node (no new search API).</summary>
    public async Task<List<(Guid UserId, string ProvisionalName)>> ListMessengerContactUsersAsync(Guid currentUserId)
    {
        // Same pick/stop-spawn as Settings Add + Messenger load (never FirstOrDefault empty bag).
        var bagId = await UserContactsBagClient.PickExistingBagIdAsync(_http, currentUserId);
        if (bagId is not { } userContactsId || userContactsId == Guid.Empty)
            return new List<(Guid, string)>();

        var contacts = await GetEntitiesAsync(new[] { userContactsId }, includeValues: true);
        var result = new List<(Guid, string)>();
        var seen = new HashSet<Guid>();
        foreach (var c in contacts)
        {
            var uid = Utilities.ShareAddPeople.ExtractContactUserId(c);
            if (uid is not { } id || id == Guid.Empty || !seen.Add(id))
                continue;
            var provisional = !string.IsNullOrWhiteSpace(c.Code) && !Utilities.ShareAddPeople.IsGuidText(c.Code)
                ? c.Code!.Trim()
                : id.ToString("D");
            result.Add((id, provisional));
        }
        return result;
    }

    /// <summary>Push a SignalR command so other devices refresh (messenger/cloud/notes).</summary>
    public async Task SendRealtimeCommandAsync(string commandType, string targetUserId, object? parameters = null)
    {
        var response = await _http.PostAsJsonAsync("api/commands/send", new
        {
            commandType,
            targetUserId,
            parameters
        });
        // Non-fatal for callers — ignore failures.
        _ = response;
    }

    /// <summary>Mime string value from CloudFile (parent slot MimeTypeId), or null.</summary>
    public static string? GetMimeType(GetEntitiesResult entity)
    {
        if (entity.Values == null) return null;
        foreach (var v in entity.Values)
        {
            if (v.Parents == null || !v.Parents.Contains(CloudEntityCodes.MimeTypeId))
                continue;
            var s = ValueAsTrimmedString(v.Value);
            if (!string.IsNullOrEmpty(s))
                return s;
        }

        return null;
    }

    /// <summary>
    /// Human-facing name for UI and local sync paths. Never returns the entity type code (e.g. CloudFile) as a filename.
    /// </summary>
    public static string GetDisplayName(GetEntitiesResult entity)
    {
        string? fromNameType = null;
        string? otherNonMimeString = null;
        if (entity.Values != null)
        {
            foreach (var v in entity.Values)
            {
                var s = ValueAsTrimmedString(v.Value);
                if (string.IsNullOrEmpty(s)) continue;
                if (v.Parents != null && v.Parents.Contains(CloudEntityCodes.NameTypeId))
                {
                    fromNameType = s;
                    break;
                }

                if (otherNonMimeString == null && (v.Parents == null || !v.Parents.Contains(CloudEntityCodes.MimeTypeId)))
                    otherNonMimeString = s;
            }
        }

        if (!string.IsNullOrEmpty(fromNameType))
            return fromNameType;
        if (!string.IsNullOrEmpty(otherNonMimeString))
            return otherNonMimeString;

        // Code=display name (Api) — do not replace with folder-{id}/file-{id}.
        if (!string.IsNullOrEmpty(entity.Code)
            && entity.Code is not (
                CloudEntityCodes.CloudFile or CloudEntityCodes.CloudFolder or CloudEntityCodes.CloudRoot))
            return entity.Code;

        if (CloudEntityClassify.IsFile(entity.TypeEntityId, entity.Code))
            return $"file-{entity.Id:N}";
        if (CloudEntityClassify.IsFolder(entity.TypeEntityId, entity.Code)
            && !CloudEntityClassify.IsCloudRootCode(entity.Code))
            return $"folder-{entity.Id:N}";
        return entity.Code ?? entity.Id.ToString();
    }

    /// <summary>
    /// True when <paramref name="displayName"/> is the fallback for a CloudFile with no stored name (<c>file-{id:N}</c>).
    /// Sync must not use that label as a real on-disk filename or it will miss matches and create duplicate cloud files.
    /// </summary>
    public static bool IsSyntheticCloudFileDisplayName(GetEntitiesResult entity, string displayName) =>
        CloudEntityClassify.IsFile(entity.TypeEntityId, entity.Code)
        && string.Equals(displayName, $"file-{entity.Id:N}", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when <paramref name="displayName"/> is the Values-less folder fallback (<c>folder-{id:N}</c>).
    /// Force must not treat stub folders as proven inventory (Soft Ready empty-push wipe class).
    /// </summary>
    public static bool IsSyntheticCloudFolderDisplayName(GetEntitiesResult entity, string displayName) =>
        CloudEntityClassify.IsFolder(entity.TypeEntityId, entity.Code)
        && !CloudEntityClassify.IsCloudRootCode(entity.Code)
        && string.Equals(displayName, $"folder-{entity.Id:N}", StringComparison.OrdinalIgnoreCase);

    /// <summary>File or folder synthetic Values-less display name.</summary>
    public static bool IsSyntheticCloudDisplayName(GetEntitiesResult entity, string displayName) =>
        IsSyntheticCloudFileDisplayName(entity, displayName)
        || IsSyntheticCloudFolderDisplayName(entity, displayName);

    private static string? ValueAsTrimmedString(object? value)
    {
        if (value == null) return null;
        if (value is string str)
            return string.IsNullOrWhiteSpace(str) ? null : str.Trim();
        if (value is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.String)
            {
                var s = je.GetString();
                return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
            }

            if (je.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                return je.ToString();
            return null;
        }

        var t = value.ToString();
        return string.IsNullOrWhiteSpace(t) ? null : t.Trim();
    }
}
