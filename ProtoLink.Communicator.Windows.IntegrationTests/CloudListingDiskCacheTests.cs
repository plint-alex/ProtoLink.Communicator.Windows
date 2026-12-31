using ProtoLink.Communicator.Windows.Services.Cloud;
using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class CloudListingDiskCacheTests : IDisposable
{
    private readonly string _dir;
    private readonly CloudListingDiskCache _cache;

    public CloudListingDiskCacheTests()
    {
        _dir = Path.Combine(
            Path.GetTempPath(),
            "ProtoLinkTests",
            "disposable",
            "cloud-listing-disk-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _cache = new CloudListingDiskCache(_dir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // Best-effort NFR-TEST-1 cleanup.
        }
    }

    [Fact]
    public void Listing_SaveAsap_ThenLoad_RoundTrips()
    {
        var folder = Guid.NewGuid();
        var child = Guid.NewGuid();
        _cache.SaveAsap(folder, new[]
        {
            new CloudListingDiskCache.CachedListingItem(
                child,
                "Notes",
                IsFolder: true,
                MimeType: null,
                UpdateTimeUtc: new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc))
        });

        var loaded = _cache.TryLoad(folder);
        Assert.Single(loaded);
        Assert.Equal(child, loaded[0].Id);
        Assert.Equal("Notes", loaded[0].Name);
        Assert.True(loaded[0].IsFolder);
        Assert.Empty(_cache.TryLoad(Guid.NewGuid()));
    }

    [Fact]
    public void Listing_NulFile_IsMissingNotKnownEmpty()
    {
        var folder = Guid.Parse("901a0251-aca6-aad4-f250-682d55c4a771");
        var path = Path.Combine(_dir, $"listing-{folder:N}.json");
        File.WriteAllBytes(path, new byte[104]);

        Assert.False(_cache.HasSavedListing(folder));
        Assert.Empty(_cache.TryLoad(folder));
        Assert.False(File.Exists(path));
        Assert.False(PreferOnlineUiCache.ShouldOpenLastOpenFromListingDisk(hasListingDiskPayload: false));
    }

    [Fact]
    public void TryFindParentFolderIdListingAny_FindsHubThatListsMappedRoot()
    {
        var myCloud = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var ut1 = Guid.Parse("61d332d2-8bbb-4ee0-a2da-e5ddb667e153");
        var plru = Guid.Parse("ae7c01a2-f94d-4c49-a146-5ae355534c08");
        _cache.SaveAsap(myCloud, new[]
        {
            new CloudListingDiskCache.CachedListingItem(
                ut1, "User_Test_1", IsFolder: true, MimeType: null, UpdateTimeUtc: DateTime.UtcNow),
            new CloudListingDiskCache.CachedListingItem(
                plru, "Protolink.ru", IsFolder: true, MimeType: null, UpdateTimeUtc: DateTime.UtcNow)
        });

        Assert.True(_cache.TryFindParentFolderIdListingAny(new[] { ut1, plru }, out var parent));
        Assert.Equal(myCloud, parent);
        Assert.False(_cache.TryFindParentFolderIdListingAny(new[] { Guid.NewGuid() }, out _));
    }

    [Fact]
    public void SickPaint_Policy_OpensLastOpenWhenListingDiskPresent()
    {
        var myCloud = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var child = Guid.Parse("ad27dde0-f6e0-42b8-be6a-95aa5716ed58");
        _cache.SaveAsap(myCloud, new[]
        {
            new CloudListingDiskCache.CachedListingItem(
                child,
                "folder-ad27dde0",
                IsFolder: true,
                MimeType: null,
                UpdateTimeUtc: DateTime.UtcNow)
        });

        var loaded = _cache.TryLoad(myCloud);
        Assert.True(PreferOnlineUiCache.ShouldOpenLastOpenFromListingDisk(loaded.Count > 0));
        Assert.False(
            PreferOnlineUiCache.ShouldFallbackToHubAfterListingSoftFail(
                isKnownCloudRoot: true,
                hasPaintedListingRows: loaded.Count > 0));
        Assert.Equal(child, loaded[0].Id);
    }

    [Fact]
    public void RemoveRemoteIds_DropsDeletedFromParentAndDeletesFolderCache()
    {
        var parent = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var keep = Guid.Parse("22222222-2222-4222-8222-222222222222");
        var gone = Guid.Parse("33333333-3333-4333-8333-333333333333");
        var goneChild = Guid.Parse("44444444-4444-4444-8444-444444444444");
        _cache.SaveAsap(parent, new[]
        {
            new CloudListingDiskCache.CachedListingItem(
                keep, "Keep", IsFolder: true, MimeType: null, UpdateTimeUtc: DateTime.UtcNow),
            new CloudListingDiskCache.CachedListingItem(
                gone, "Gone", IsFolder: true, MimeType: null, UpdateTimeUtc: DateTime.UtcNow)
        });
        _cache.SaveAsap(gone, new[]
        {
            new CloudListingDiskCache.CachedListingItem(
                goneChild, "Nested", IsFolder: false, MimeType: "text/plain", UpdateTimeUtc: DateTime.UtcNow)
        });

        var touched = _cache.RemoveRemoteIds(new[] { gone, goneChild });
        Assert.True(touched >= 2);
        var kids = _cache.TryLoad(parent);
        Assert.Single(kids);
        Assert.Equal(keep, kids[0].Id);
        Assert.Empty(_cache.TryLoad(gone));
    }

    [Fact]
    public void Listing_StoredChrome_RoundTripsAndSurvivesPlainSave()
    {
        var folder = Guid.NewGuid();
        var child = Guid.NewGuid();
        _cache.SaveAsap(folder, new[]
        {
            new CloudListingDiskCache.CachedListingItem(
                child,
                "Notes",
                IsFolder: true,
                MimeType: null,
                UpdateTimeUtc: DateTime.UtcNow,
                Presence: "Both",
                KidsKnown: true,
                Status: "Synced",
                ContentHash: "abc123",
                ContentKind: "Note")
        }, new CloudListingDiskCache.FolderChrome(
            Presence: "Both",
            KidsKnown: true,
            Status: "Synced",
            ContentHash: "",
            ContentKind: "NoteMixed"));

        var loaded = _cache.TryLoad(folder);
        Assert.Single(loaded);
        Assert.Equal("Both", loaded[0].Presence);
        Assert.True(loaded[0].KidsKnown);
        Assert.Equal("Synced", loaded[0].Status);
        Assert.Equal("abc123", loaded[0].ContentHash);
        Assert.Equal("Note", loaded[0].ContentKind);
        Assert.True(_cache.TryGetFolderChrome(folder, out var chrome));
        Assert.True(chrome.KidsKnown);
        Assert.Equal("NoteMixed", chrome.ContentKind);

        _cache.SaveAsap(folder, new[]
        {
            new CloudListingDiskCache.CachedListingItem(
                child, "Notes", IsFolder: true, MimeType: null, UpdateTimeUtc: DateTime.UtcNow)
        });
        var merged = _cache.TryLoad(folder);
        Assert.Equal("Both", merged[0].Presence);
        Assert.Equal("abc123", merged[0].ContentHash);
        Assert.True(_cache.TryGetFolderChrome(folder, out var kept));
        Assert.Equal("NoteMixed", kept.ContentKind);
    }
}
