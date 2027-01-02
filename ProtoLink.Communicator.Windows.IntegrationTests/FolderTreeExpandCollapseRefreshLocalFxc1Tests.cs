using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Cloud;
using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class FolderTreeExpandCollapseRefreshLocalFxc1Tests
{
    [Fact]
    public void Policy_ExpandAndRefresh_StayLocalOnly()
    {
        Assert.False(FolderTreeExpandCollapseRefreshLocalFxc1.ExpandLoadsChildren);
        Assert.False(FolderTreeExpandCollapseRefreshLocalFxc1.ExpandRereadsLocalDb);
        Assert.False(FolderTreeExpandCollapseRefreshLocalFxc1.ExpandStartsSync);
        Assert.False(FolderTreeExpandCollapseRefreshLocalFxc1.RefreshStartsLiveFill);
        Assert.False(FolderTreeExpandCollapseRefreshLocalFxc1.RefreshScansDisk);
        Assert.False(FolderTreeExpandCollapseRefreshLocalFxc1.RefreshStartsSync);
        Assert.True(FolderTreeExpandCollapseRefreshLocalFxc1.ListingPersistKeepsProvisionalLocalOnly);
        Assert.True(FolderTreeExpandCollapseRefreshLocalFxc1.NameOpenKeepsExistingNav);
    }

    [Fact]
    public void ToggleFolderTreeExpandAsync_DoesNotEnsureOrReload()
    {
        var src = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "ViewModels",
            "CloudViewModel.FolderTree.cs");
        var toggle = ExtractMethod(src, "ToggleFolderTreeExpandAsync");
        Assert.DoesNotContain("TryEnsureFolderTreeChildrenLoadedAsync", toggle, StringComparison.Ordinal);
        Assert.DoesNotContain("EnsureFolderTreeChildrenLoadedAsync", toggle, StringComparison.Ordinal);
        Assert.DoesNotContain("GetEntitiesAsync", toggle, StringComparison.Ordinal);
        Assert.DoesNotContain("LoadCurrentAsync", toggle, StringComparison.Ordinal);
        Assert.DoesNotContain("HydrateFolderTreeChromeFromStore", toggle, StringComparison.Ordinal);
        Assert.DoesNotContain("ScheduleLocalFolder", toggle, StringComparison.Ordinal);
        Assert.DoesNotContain("TryApplyFolderTreeChildrenFromLocalStore", toggle, StringComparison.Ordinal);
        Assert.Contains("CollapseBranch", toggle, StringComparison.Ordinal);
        Assert.Contains("_folderTreeExpanded.Add", toggle, StringComparison.Ordinal);
    }

    [Fact]
    public void RefreshCommand_PaintsLocalDb_DoesNotLoadCurrent()
    {
        var vm = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "ViewModels",
            "CloudViewModel.cs");
        Assert.Contains(
            "RefreshCommand = new RelayCommand(async _ => await PaintCurrentFolderFromLocalDbAsync())",
            vm,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "RefreshCommand = new RelayCommand(async _ => await LoadCurrentAsync())",
            vm,
            StringComparison.Ordinal);

        var fxc1 = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "ViewModels",
            "CloudViewModel.Fxc1.cs");
        var paint = ExtractMethod(fxc1, "PaintCurrentFolderFromLocalDbAsync");
        Assert.DoesNotContain("GetEntitiesAsync", paint, StringComparison.Ordinal);
        Assert.DoesNotContain("FillListingFromLiveInBackgroundAsync", paint, StringComparison.Ordinal);
        Assert.DoesNotContain("ScheduleLocalFolderScanBackground", paint, StringComparison.Ordinal);
        Assert.DoesNotContain("ScheduleLocalFolderTreeScanBackground", paint, StringComparison.Ordinal);
        Assert.DoesNotContain("LoadCurrentAsync", paint, StringComparison.Ordinal);
        Assert.DoesNotContain("ContinueAfterListingReadyAsync", paint, StringComparison.Ordinal);
        Assert.DoesNotContain("RefreshFolderTreeAsync", paint, StringComparison.Ordinal);
        Assert.DoesNotContain("RequestFullSync", paint, StringComparison.Ordinal);
        Assert.DoesNotContain("ApplyMappedLocalUnion", paint, StringComparison.Ordinal);
        Assert.DoesNotContain("TryListLocalChildren", paint, StringComparison.Ordinal);
        Assert.Contains("UnionStoredListing", fxc1, StringComparison.Ordinal);
        Assert.Contains("FindStoredChildrenByParentRemoteId", fxc1, StringComparison.Ordinal);
    }

    [Fact]
    public void PersistListingDiskAsap_KeepsProvisionalLocalOnly()
    {
        var vm = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "ViewModels",
            "CloudViewModel.cs");
        var persist = ExtractMethod(vm, "PersistListingDiskAsap");
        Assert.DoesNotContain("!i.IsLocalProvisional", persist, StringComparison.Ordinal);
        Assert.DoesNotContain("IsProvisionalLocalId", persist, StringComparison.Ordinal);
        Assert.Contains("ShouldPersistListingItem", persist, StringComparison.Ordinal);
    }

    [Fact]
    public void FoldersPane_HasVisibleRefresh_ChromeRefreshStays()
    {
        var xaml = ReadRepoFile("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
        Assert.Contains("AutomationProperties.Name=\"Refresh Folders from local DB\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Command=\"{Binding RefreshCommand}\"", xaml, StringComparison.Ordinal);

        var chrome = ReadRepoFile("ProtoLink.Communicator.Windows", "MainWindow.xaml.cs");
        Assert.Contains("Refresh Cloud listing", chrome, StringComparison.Ordinal);
        Assert.Contains("_cloudViewModel.RefreshCommand", chrome, StringComparison.Ordinal);

        var codeBehind = ReadRepoFile("ProtoLink.Communicator.Windows", "Views", "CloudView.xaml.cs");
        Assert.Contains("Key.F5", codeBehind, StringComparison.Ordinal);
        Assert.Contains("RefreshCommand", codeBehind, StringComparison.Ordinal);
        Assert.Contains("Header = \"Refresh\"", codeBehind, StringComparison.Ordinal);
    }

    [Fact]
    public void UnionStoredListing_KeepsMappedAndCombinedLocalOnlyIncludingFiles()
    {
        var cloudFolder = Guid.NewGuid();
        var leftoverFolder = CloudInteractiveListing.ProvisionalLocalId("Agents");
        var leftoverFile = CloudInteractiveListing.ProvisionalLocalId("Agents/readme.txt");
        var utc = new DateTime(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);

        var union = FolderTreeExpandCollapseRefreshLocalFxc1.UnionStoredListing(
            listingCache: new[]
            {
                new FolderTreeExpandCollapseRefreshLocalFxc1.StoredListingRow(
                    cloudFolder, "CloudKid", true, "CloudOnly", false, null, utc)
            },
            boundMeta: Array.Empty<FolderTreeExpandCollapseRefreshLocalFxc1.StoredListingRow>(),
            storedLocalOnly: new[]
            {
                new FolderTreeExpandCollapseRefreshLocalFxc1.StoredListingRow(
                    leftoverFolder, "Agents", true, "LocalOnly", true, "Agents", utc),
                new FolderTreeExpandCollapseRefreshLocalFxc1.StoredListingRow(
                    leftoverFile, "readme.txt", false, "LocalOnly", true, "Agents/readme.txt", utc)
            });

        Assert.Contains(union, r => r.Id == cloudFolder);
        Assert.Contains(union, r => r.Id == leftoverFolder && r.IsFolder);
        Assert.Contains(union, r => r.Id == leftoverFile && !r.IsFolder);
    }

    [Fact]
    public void ListingCache_RoundTripsProvisionalLocalOnly()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pl-fxc1-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var cache = new CloudListingDiskCache(dir);
            var folder = Guid.NewGuid();
            var localId = CloudInteractiveListing.ProvisionalLocalId("leftover.txt");
            cache.SaveAsap(folder, new[]
            {
                new CloudListingDiskCache.CachedListingItem(
                    localId,
                    "leftover.txt",
                    IsFolder: false,
                    MimeType: null,
                    UpdateTimeUtc: DateTime.UtcNow,
                    Presence: "LocalOnly")
            });
            var loaded = cache.TryLoad(folder);
            Assert.Single(loaded);
            Assert.Equal(localId, loaded[0].Id);
            Assert.Equal("LocalOnly", loaded[0].Presence);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best-effort */ }
        }
    }

    [Fact]
    public void MetaStore_FindStoredChildren_IncludesUnboundLocalOnly()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pl-fxc1-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var parent = Guid.NewGuid();
            var store = new JsonSyncMetadataStore(dir);
            store.Upsert(new SyncItemMeta
            {
                MappingId = "map",
                RemoteId = parent,
                ParentRemoteId = Guid.NewGuid(),
                RelativePath = "User_Test_1",
                IsFolder = true
            });
            store.Upsert(new SyncItemMeta
            {
                MappingId = "map",
                RemoteId = Guid.Empty,
                ParentRemoteId = parent,
                RelativePath = "User_Test_1/leftover.txt",
                IsFolder = false
            });

            Assert.Empty(store.FindChildrenByParentRemoteId(parent));
            var stored = store.FindStoredChildrenByParentRemoteId(parent);
            Assert.Single(stored);
            Assert.Equal(Guid.Empty, stored[0].RemoteId);
            Assert.Equal("user_test_1/leftover.txt", stored[0].RelativePath);

            var byPath = store.FindStoredChildrenByParentRelativePath("map", "User_Test_1");
            Assert.Single(byPath);
            Assert.Equal("user_test_1/leftover.txt", byPath[0].RelativePath);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best-effort */ }
        }
    }

    [Fact]
    public void MissingMappedPath_SoftFailEmpty_Continues()
    {
        var missing = Path.Combine(Path.GetTempPath(), "pl-fxc1-missing-" + Guid.NewGuid().ToString("N"));
        Assert.Empty(CloudInteractiveListing.TryListLocalChildren(missing));
    }

    [Fact]
    public void LoadCurrentAsync_NavPath_Stays()
    {
        var vm = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "ViewModels",
            "CloudViewModel.cs");
        Assert.Contains("public async Task LoadCurrentAsync", vm, StringComparison.Ordinal);
        var nav = ReadRepoFile(
            "ProtoLink.Communicator.Windows",
            "ViewModels",
            "CloudViewModel.Navigation.cs");
        Assert.Contains("LoadCurrentAsync", nav, StringComparison.Ordinal);
    }

    private static string ExtractMethod(string src, string name)
    {
        var start = src.IndexOf("void " + name, StringComparison.Ordinal);
        if (start < 0)
            start = src.IndexOf("Task " + name, StringComparison.Ordinal);
        if (start < 0)
            start = src.IndexOf(name + "(", StringComparison.Ordinal);
        Assert.True(start >= 0, "missing " + name);
        var brace = src.IndexOf('{', start);
        Assert.True(brace > start);
        var depth = 0;
        for (var i = brace; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}')
            {
                depth--;
                if (depth == 0)
                    return src.Substring(start, i - start + 1);
            }
        }

        throw new InvalidOperationException("unclosed " + name);
    }

    private static string ReadRepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var probe = Path.Combine(dir.FullName, "ProtoLink.Communicator.Windows", "Views", "CloudView.xaml");
            if (File.Exists(probe))
                return File.ReadAllText(Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray()));
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate Communicator.Windows repo root from " + AppContext.BaseDirectory);
    }
}
