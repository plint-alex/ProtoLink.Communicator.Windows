using System.Collections.Generic;
using System.IO;
using System.Linq;
using ProtoLink.Communicator.Windows.Core;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

public class CloudInteractiveListingTests
{
    [Fact]
    public void ResolveRowName_PrefersNameTypeValue_OverSyncMeta()
    {
        var id = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var entity = new GetEntitiesResult
        {
            Id = id,
            Code = CloudEntityCodes.CloudFolder,
            Values =
            [
                new EntityValue
                {
                    Value = "FromValues",
                    Parents = [CloudEntityCodes.NameTypeId]
                }
            ]
        };

        var name = CloudInteractiveListing.ResolveRowName(entity, _ => "FromMeta");
        Assert.Equal("FromValues", name);
    }

    [Fact]
    public void ResolveRowName_UsesSyncMeta_WhenValuesMissing()
    {
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var entity = new GetEntitiesResult
        {
            Id = id,
            Code = CloudEntityCodes.CloudFolder
        };

        var name = CloudInteractiveListing.ResolveRowName(
            entity,
            rid => rid == id ? "agentteamverify" : null);
        Assert.Equal("agentteamverify", name);
    }

    [Fact]
    public void ResolveAlternateFolderName_PrefersMeta_ThenMapping_ThenUi()
    {
        var id = Guid.Parse("321e6beb-1c55-48ca-9a02-5b4405212959");
        Assert.Equal(
            "FromMeta",
            CloudInteractiveListing.ResolveAlternateFolderName(id, "FromMeta", "User_Test_1", "UiName"));
        Assert.Equal(
            "User_Test_1",
            CloudInteractiveListing.ResolveAlternateFolderName(id, null, "User_Test_1", "UiName"));
        Assert.Equal(
            "UiName",
            CloudInteractiveListing.ResolveAlternateFolderName(id, "  ", null, "UiName"));
        Assert.Null(
            CloudInteractiveListing.ResolveAlternateFolderName(
                id, null, null, $"folder-{id:N}"));
    }

    [Fact]
    public void ResolveRowName_UsesMappingName_ViaAlternateResolver()
    {
        var id = Guid.Parse("321e6beb-1c55-48ca-9a02-5b4405212959");
        var entity = new GetEntitiesResult
        {
            Id = id,
            Code = CloudEntityCodes.CloudFolder
        };

        var name = CloudInteractiveListing.ResolveRowName(
            entity,
            rid => CloudInteractiveListing.ResolveAlternateFolderName(
                rid, syncMetaLeafName: null, mappingCloudFolderName: "User_Test_1"));
        Assert.Equal("User_Test_1", name);
        Assert.False(CloudInteractiveListing.IsSyntheticCloudDisplayName(entity, name));
    }

    [Fact]
    public void ResolveRowName_FallsBackToShortPlaceholder_WhenNoValuesOrMeta_Csf1()
    {
        var id = Guid.Parse("99999999-8888-7777-6666-555555555555");
        var entity = new GetEntitiesResult
        {
            Id = id,
            Code = CloudEntityCodes.CloudFolder
        };

        var name = CloudInteractiveListing.ResolveRowName(entity, _ => null);
        Assert.Equal(CloudInteractiveListing.UnresolvedFolderUiPlaceholder(id), name);
        Assert.False(CloudInteractiveListing.IsSyntheticCloudDisplayName(entity, name));
        Assert.False(CloudInteractiveListing.IsSyntheticFolderUiLabel(id, name));
        Assert.DoesNotContain("folder-", name, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SanitizeFolderUiName_RejectsSyntheticAndBareGuid_Csf1()
    {
        var id = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var placeholder = CloudInteractiveListing.UnresolvedFolderUiPlaceholder(id);

        Assert.Equal("Docs", CloudInteractiveListing.SanitizeFolderUiName(id, "Docs"));
        Assert.Equal(placeholder, CloudInteractiveListing.SanitizeFolderUiName(id, $"folder-{id:N}"));
        Assert.Equal(placeholder, CloudInteractiveListing.SanitizeFolderUiName(id, id.ToString("D")));
        Assert.Equal(placeholder, CloudInteractiveListing.SanitizeFolderUiName(id, id.ToString("N")));
        Assert.True(CloudInteractiveListing.IsSyntheticFolderUiLabel(id, $"folder-{id:N}"));
        Assert.True(CloudInteractiveListing.IsSyntheticFolderUiLabel(id, id.ToString("D")));
    }

    [Fact]
    public void ResolveRowName_FileStillUsesSynthetic_WhenNoValuesOrMeta()
    {
        var id = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var entity = new GetEntitiesResult
        {
            Id = id,
            Code = CloudEntityCodes.CloudFile
        };

        var name = CloudInteractiveListing.ResolveRowName(entity, _ => null);
        Assert.Equal($"file-{id:N}", name);
        Assert.True(CloudInteractiveListing.IsSyntheticCloudDisplayName(entity, name));
    }

    [Fact]
    public void ShouldReassertDisplayName_RealFolderName_NotSynthetic()
    {
        var id = Guid.Parse("12984c41-556d-46ed-84e3-0a524d58c899");
        Assert.True(CloudApiService.ShouldReassertDisplayName(id, "User_Test_1", isFolder: true));
        Assert.False(CloudApiService.ShouldReassertDisplayName(id, $"folder-{id:N}", isFolder: true));
        Assert.False(CloudApiService.ShouldReassertDisplayName(id, "  ", isFolder: true));
        Assert.False(CloudApiService.ShouldReassertDisplayName(id, null, isFolder: true));
    }

    [Fact]
    public void LeafName_KeepsCase_AndTakesLastSegment()
    {
        Assert.Equal("AgentTeamVerify", CloudInteractiveListing.LeafName(@"Notes\AgentTeamVerify"));
        Assert.Equal("file.txt", CloudInteractiveListing.LeafName("a/b/file.txt"));
        Assert.Equal("", CloudInteractiveListing.LeafName(""));
    }

    [Fact]
    public void FolderChildCount_IgnoresCloudFiles()
    {
        var kids = new[]
        {
            new GetEntitiesResult { Id = Guid.NewGuid(), Code = CloudEntityCodes.CloudFolder },
            new GetEntitiesResult { Id = Guid.NewGuid(), Code = CloudEntityCodes.CloudFolder },
            new GetEntitiesResult { Id = Guid.NewGuid(), Code = CloudEntityCodes.CloudFile },
            new GetEntitiesResult { Id = Guid.NewGuid(), Code = CloudEntityCodes.CloudFile }
        };
        Assert.Equal(2, CloudInteractiveListing.FolderChildCount(kids));
    }

    [Fact]
    public void FolderChildCount_PrefersFolderRichCanonicalOverJunkTwin()
    {
        // Live FAIL: twin 0bc549dd ~132 files vs 898c1453 ~24 folders — raw Count wrongly picks twin.
        var twinKids = Enumerable.Range(0, 132)
            .Select(_ => new GetEntitiesResult { Id = Guid.NewGuid(), Code = CloudEntityCodes.CloudFile })
            .ToArray();
        var canonicalKids = Enumerable.Range(0, 24)
            .Select(_ => new GetEntitiesResult { Id = Guid.NewGuid(), Code = CloudEntityCodes.CloudFolder })
            .Concat(Enumerable.Range(0, 21)
                .Select(_ => new GetEntitiesResult { Id = Guid.NewGuid(), Code = CloudEntityCodes.CloudFile }))
            .ToArray();
        Assert.Equal(0, CloudInteractiveListing.FolderChildCount(twinKids));
        Assert.Equal(24, CloudInteractiveListing.FolderChildCount(canonicalKids));
        Assert.True(
            CloudInteractiveListing.FolderChildCount(canonicalKids)
            > CloudInteractiveListing.FolderChildCount(twinKids));
    }

    [Fact]
    public void InteractiveListing_PagesCoverMyNotesFolderScale_ValuesLightPairing()
    {
        // FAIL CLOUD_LISTING_DIVERGE_FOLDER_SET: MaxPages=1 dropped structural folders past 80.
        Assert.Equal(5, CloudApiService.InteractiveListingMaxPages);
        Assert.Equal(200, CloudApiService.GetEntitiesPageSize);
        Assert.Equal(80, CloudApiService.InteractiveListingPageSize);
        Assert.Equal(400, CloudApiService.InteractiveListingMaxRows);
        Assert.True(CloudApiService.InteractiveListingMaxRows >= 115);
        Assert.True(CloudApiService.InteractiveListingPageSize < CloudApiService.GetEntitiesPageSize);
    }

    [Fact]
    public void HealRichnessScore_NearCloneJunkTwinLosesToCanonical()
    {
        var twin = CloudInteractiveListing.HealRichnessScore(29, 86);
        var canonical = CloudInteractiveListing.HealRichnessScore(28, 25);
        Assert.True(canonical > twin);
        Assert.True(
            CloudInteractiveListing.HealRichnessScore(24, 0)
            > CloudInteractiveListing.HealRichnessScore(0, 132));
    }

    [Fact]
    public void MultiPageFetch_ThenFoldersFirst_KeepsStructuralFoldersPastFirst80()
    {
        var files = Enumerable.Range(1, 86)
            .Select(i => new GetEntitiesResult
            {
                Id = Guid.NewGuid(),
                Code = CloudEntityCodes.CloudFile,
                UpdateTime = DateTime.UtcNow.AddMinutes(-i),
                Values =
                [
                    new EntityValue { Value = $"junk-{i}.txt", Parents = [CloudEntityCodes.NameTypeId] }
                ]
            })
            .ToList();
        var folderNames = new[] { "dev ops", "docusign", "ef commands", "films" };
        var folders = folderNames.Select((n, i) => new GetEntitiesResult
            {
                Id = Guid.NewGuid(),
                Code = CloudEntityCodes.CloudFolder,
                UpdateTime = DateTime.UtcNow.AddDays(-2).AddMinutes(i),
                Values =
                [
                    new EntityValue { Value = n, Parents = [CloudEntityCodes.NameTypeId] }
                ]
            })
            .ToList();
        var apiOrder = files.Concat(folders).ToList();
        var page1 = apiOrder.Take(CloudApiService.InteractiveListingPageSize).ToList();
        var page2 = apiOrder.Skip(CloudApiService.InteractiveListingPageSize)
            .Take(CloudApiService.InteractiveListingPageSize).ToList();
        Assert.DoesNotContain(page1, e => e.Code == CloudEntityCodes.CloudFolder);
        var fetched = page1.Concat(page2).ToList();
        var painted = fetched
            .Select(e => (
                Name: CloudInteractiveListing.ResolveRowName(e),
                IsFolder: e.Code == CloudEntityCodes.CloudFolder,
                Update: e.UpdateTime))
            .OrderByDescending(x => x.IsFolder)
            .ThenByDescending(x => x.Update)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.Contains(painted, x => x.Name == "dev ops");
        Assert.Contains(painted, x => x.Name == "docusign");
        Assert.Contains(painted, x => x.Name == "ef commands");
        Assert.Equal(4, painted.Count(x => x.IsFolder));
        Assert.DoesNotContain(
            page1.Select(e => CloudInteractiveListing.ResolveRowName(e)),
            n => n == "dev ops");
    }

    [Fact]
    public void BuildSoftReadyRows_TakesDirectChildren_OrderedFoldersFirst()
    {
        var parent = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var folderId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var fileId = Guid.Parse("99999999-8888-7777-6666-555555555555");
        var rows = CloudInteractiveListing.BuildSoftReadyRows(
            parent,
            new[]
            {
                new SyncItemMeta
                {
                    RemoteId = fileId,
                    ParentRemoteId = parent,
                    RelativePath = "Notes/zzz.txt",
                    IsFolder = false,
                    RemoteUpdateTime = DateTime.UtcNow.AddMinutes(-1)
                },
                new SyncItemMeta
                {
                    RemoteId = folderId,
                    ParentRemoteId = parent,
                    RelativePath = "Notes/agentteamverify",
                    IsFolder = true,
                    RemoteUpdateTime = DateTime.UtcNow
                },
                new SyncItemMeta
                {
                    RemoteId = Guid.NewGuid(),
                    ParentRemoteId = Guid.NewGuid(),
                    RelativePath = "Notes/other/skip",
                    IsFolder = true
                }
            },
            maxRows: 10);

        Assert.Equal(2, rows.Count);
        Assert.Equal(folderId, rows[0].Id);
        Assert.Equal("agentteamverify", rows[0].Name);
        Assert.True(rows[0].IsFolder);
        Assert.Equal(fileId, rows[1].Id);
        Assert.Equal("zzz.txt", rows[1].Name);
    }

    [Fact]
    public void BuildSoftReadyRows_DuplicateRemoteId_RefusesPaint()
    {
        var parent = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var dup = Guid.Parse("45103757-b713-4304-a6d7-b81339f96869");
        var rows = CloudInteractiveListing.BuildSoftReadyRows(
            parent,
            new[]
            {
                new SyncItemMeta
                {
                    RemoteId = dup,
                    ParentRemoteId = parent,
                    RelativePath = "a/instructions",
                    IsFolder = true
                },
                new SyncItemMeta
                {
                    RemoteId = dup,
                    ParentRemoteId = parent,
                    RelativePath = "b/instructions",
                    IsFolder = true
                }
            },
            maxRows: 10);
        Assert.Empty(rows);
    }

    [Fact]
    public void DedupeByIdKeepOrder_DropsLaterDuplicates()
    {
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var items = new[] { (id, "a"), (id, "b"), (Guid.NewGuid(), "c") };
        var deduped = CloudInteractiveListing.DedupeByIdKeepOrder(items, x => x.Item1);
        Assert.Equal(2, deduped.Count);
        Assert.Equal("a", deduped[0].Item2);
    }

    [Fact]
    public void BuildSoftReadyRowsFromMappings_CloudRootPaintsMappedFolders()
    {
        var cloudRoot = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var mapId = Guid.Parse("c01a45a2-d82c-4376-a6f1-35e798dba95f");
        var known = new HashSet<Guid> { cloudRoot };
        var rows = CloudInteractiveListing.BuildSoftReadyRowsFromMappings(
            cloudRoot,
            new[] { (mapId, "MyNotesFolder") },
            known,
            maxRows: 10);
        Assert.Single(rows);
        Assert.Equal(mapId, rows[0].Id);
        Assert.Equal("MyNotesFolder", rows[0].Name);
        Assert.True(rows[0].IsFolder);

        Assert.Empty(CloudInteractiveListing.BuildSoftReadyRowsFromMappings(
            mapId,
            new[] { (mapId, "MyNotesFolder") },
            known,
            maxRows: 10));
    }

    [Fact]
    public void BuildSoftReadyRowsFromMappings_MyCloudRootId_WhenKnownSetEmpty()
    {
        // 1.0.117: known set empty after kind-parent discover timeout → mapping Soft Ready no-op.
        var cloudRoot = Guid.Parse("8aec679c-a389-46b9-8105-8a5b238ee979");
        var mapId = Guid.Parse("c01a45a2-d82c-4376-a6f1-35e798dba95f");
        var rows = CloudInteractiveListing.BuildSoftReadyRowsFromMappings(
            cloudRoot,
            new[] { (mapId, "MyNotesFolder") },
            knownCloudRootIds: new HashSet<Guid>(),
            maxRows: 10,
            myCloudRootId: cloudRoot);
        Assert.Single(rows);
        Assert.Equal(mapId, rows[0].Id);

        Assert.Empty(CloudInteractiveListing.BuildSoftReadyRowsFromMappings(
            cloudRoot,
            new[] { (mapId, "MyNotesFolder") },
            knownCloudRootIds: new HashSet<Guid>(),
            maxRows: 10,
            myCloudRootId: Guid.Empty));
    }

    [Fact]
    public void PreferApiOrSoftReady_EmptyApiUsesSoftReady()
    {
        var soft = new[] { "MyNotesFolder" };
        Assert.Equal(soft, CloudInteractiveListing.PreferApiOrSoftReady(Array.Empty<string>(), soft));
        Assert.Equal(new[] { "ApiKid" }, CloudInteractiveListing.PreferApiOrSoftReady(new[] { "ApiKid" }, soft));
        Assert.Empty(CloudInteractiveListing.PreferApiOrSoftReady(Array.Empty<string>(), Array.Empty<string>()));
    }

    [Fact]
    public void ShouldSoftReadyAfterApiListing_RawEmptyOnly_NotTombstoneFiltered()
    {
        // True empty Api → Soft Ready OK (1.0.117 WIN_CLOUD_SOFTREADY_EMPTY_LISTING).
        Assert.True(CloudInteractiveListing.ShouldSoftReadyAfterApiListing(rawApiCount: 0));
        // Api echoed deleted ids; tombstones emptied the painted list — do not Soft Ready
        // (1.0.118+ Win Cloud folder delete silent no-op).
        Assert.False(CloudInteractiveListing.ShouldSoftReadyAfterApiListing(rawApiCount: 1));
        Assert.False(CloudInteractiveListing.ShouldSoftReadyAfterApiListing(rawApiCount: 3));
    }

    [Fact]
    public void ShouldKeepListingOverEmptyHydrate_SoftReadyNotBlanked()
    {
        Assert.True(CloudInteractiveListing.ShouldKeepListingOverEmptyHydrate(paintedCount: 1, hydrateCount: 0));
        Assert.False(CloudInteractiveListing.ShouldKeepListingOverEmptyHydrate(paintedCount: 0, hydrateCount: 0));
        Assert.False(CloudInteractiveListing.ShouldKeepListingOverEmptyHydrate(paintedCount: 1, hydrateCount: 2));
    }

    private sealed record TestCloudRow(string Name, bool IsFolder);

    [Fact]
    public void MergeMappedLocalUnion_LocalOnly_CloudOnly_Both()
    {
        var cloud = new[]
        {
            new TestCloudRow("both.txt", false),
            new TestCloudRow("cloud-only.md", false),
            new TestCloudRow("SharedFolder", true)
        };
        var local = new[]
        {
            new CloudInteractiveListing.LocalDiskChild("both.txt", false, DateTime.UtcNow),
            new CloudInteractiveListing.LocalDiskChild("local-only.bin", false, DateTime.UtcNow),
            new CloudInteractiveListing.LocalDiskChild("LocalFolder", true, DateTime.UtcNow)
        };

        var merged = CloudInteractiveListing.MergeMappedLocalUnion(
            cloud,
            nameOf: r => r.Name,
            isFolderOf: r => r.IsFolder,
            local);

        Assert.Equal(5, merged.Count);
        Assert.Contains(merged, m =>
            m.LeafName == "both.txt"
            && m.Presence == CloudInteractiveListing.CloudPresenceKind.Both
            && m.CloudRow is not null
            && m.Local is not null);
        Assert.Contains(merged, m =>
            m.LeafName == "cloud-only.md"
            && m.Presence == CloudInteractiveListing.CloudPresenceKind.CloudOnly
            && m.Local is null);
        Assert.Contains(merged, m =>
            m.LeafName == "local-only.bin"
            && m.Presence == CloudInteractiveListing.CloudPresenceKind.LocalOnly
            && m.CloudRow is null);
        Assert.Contains(merged, m =>
            m.LeafName == "LocalFolder"
            && m.IsFolder
            && m.Presence == CloudInteractiveListing.CloudPresenceKind.LocalOnly);
        Assert.Contains(merged, m =>
            m.LeafName == "SharedFolder"
            && m.IsFolder
            && m.Presence == CloudInteractiveListing.CloudPresenceKind.CloudOnly);
    }

    [Fact]
    public void MergeMappedLocalUnion_EmptyLocal_LeavesCloudOnlyPresence()
    {
        var cloud = new[] { new TestCloudRow("a.txt", false) };
        var merged = CloudInteractiveListing.MergeMappedLocalUnion(
            cloud,
            nameOf: r => r.Name,
            isFolderOf: r => r.IsFolder,
            Array.Empty<CloudInteractiveListing.LocalDiskChild>());
        Assert.Single(merged);
        Assert.Equal(CloudInteractiveListing.CloudPresenceKind.CloudOnly, merged[0].Presence);
    }

    [Fact]
    public void MergeMappedLocalUnion_UnmappedEmptyLocal_EmptyCloud_Empty()
    {
        Assert.Empty(CloudInteractiveListing.MergeMappedLocalUnion(
            Array.Empty<TestCloudRow>(),
            nameOf: r => r.Name,
            isFolderOf: r => r.IsFolder,
            Array.Empty<CloudInteractiveListing.LocalDiskChild>()));
    }

    [Fact]
    public void ProvisionalLocalId_StableAndDetectable()
    {
        var a = CloudInteractiveListing.ProvisionalLocalId("Protolink.ru/docs");
        var b = CloudInteractiveListing.ProvisionalLocalId("Protolink.ru\\docs");
        Assert.Equal(a, b);
        Assert.True(CloudInteractiveListing.IsProvisionalLocalId(a));
        Assert.False(CloudInteractiveListing.IsProvisionalLocalId(Guid.NewGuid()));
        Assert.False(CloudInteractiveListing.IsProvisionalLocalId(Guid.Empty));
    }

    [Fact]
    public void MergeMappedLocalFolderTreeKids_LocalOnly_CloudOnly_Both_IgnoresFiles()
    {
        var cloudId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var bothId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var cloud = new[]
        {
            (bothId, "SharedFolder"),
            (cloudId, "CloudOnlyFolder")
        };
        var local = new[]
        {
            new CloudInteractiveListing.LocalDiskChild("SharedFolder", true, DateTime.UtcNow),
            new CloudInteractiveListing.LocalDiskChild("LocalOnlyFolder", true, DateTime.UtcNow),
            new CloudInteractiveListing.LocalDiskChild("local-only.bin", false, DateTime.UtcNow)
        };

        var merged = CloudInteractiveListing.MergeMappedLocalFolderTreeKids(
            cloud, local, mapRelPrefix: "map-root");

        Assert.Equal(3, merged.Count);
        Assert.Contains(merged, m =>
            m.Id == bothId
            && m.Name == "SharedFolder"
            && m.Presence == CloudInteractiveListing.CloudPresenceKind.Both);
        Assert.Contains(merged, m =>
            m.Id == cloudId
            && m.Name == "CloudOnlyFolder"
            && m.Presence == CloudInteractiveListing.CloudPresenceKind.CloudOnly);
        var localOnly = Assert.Single(merged, m => m.Name == "LocalOnlyFolder");
        Assert.Equal(CloudInteractiveListing.CloudPresenceKind.LocalOnly, localOnly.Presence);
        Assert.True(CloudInteractiveListing.IsProvisionalLocalId(localOnly.Id));
        Assert.Equal("map-root/LocalOnlyFolder", localOnly.LocalRelativePath);
        Assert.DoesNotContain(merged, m => m.Name == "local-only.bin");
    }

    [Fact]
    public void DedupeCloudFolderKidsByLeafName_Ftd1_PrefersApiOverProvisional()
    {
        var provisional = CloudInteractiveListing.ProvisionalLocalId("map/Agents");
        var apiId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var deduped = CloudInteractiveListing.DedupeCloudFolderKidsByLeafName(new[]
        {
            (provisional, "Agents"),
            (apiId, "agents"),
            (Guid.Parse("11111111-2222-3333-4444-555555555555"), "Other")
        });

        Assert.Equal(2, deduped.Count);
        Assert.Equal(apiId, Assert.Single(deduped, k =>
            string.Equals(k.Name, "Agents", StringComparison.OrdinalIgnoreCase)).Id);
        Assert.DoesNotContain(deduped, k => k.Id == provisional);
    }

    [Fact]
    public void MergeMappedLocalFolderTreeKids_Ftd1_ProvisionalPlusApiSameLeaf_OneRow()
    {
        var provisional = CloudInteractiveListing.ProvisionalLocalId("map/Agents");
        var apiId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var cloud = new[]
        {
            (provisional, "Agents"),
            (apiId, "Agents")
        };
        var local = new[]
        {
            new CloudInteractiveListing.LocalDiskChild("Agents", true, DateTime.UtcNow)
        };

        var merged = CloudInteractiveListing.MergeMappedLocalFolderTreeKids(
            cloud, local, mapRelPrefix: "map");

        Assert.Single(merged);
        Assert.Equal(apiId, merged[0].Id);
        Assert.Equal("Agents", merged[0].Name);
        Assert.Equal(CloudInteractiveListing.CloudPresenceKind.Both, merged[0].Presence);
    }

    [Fact]
    public void MergeMappedLocalFolderTreeKids_Ftd1_LocalOnlyStillOnce()
    {
        var cloud = Array.Empty<(Guid, string)>();
        var local = new[]
        {
            new CloudInteractiveListing.LocalDiskChild("UnsyncedNest", true, DateTime.UtcNow)
        };

        var merged = CloudInteractiveListing.MergeMappedLocalFolderTreeKids(
            cloud, local, mapRelPrefix: "User_Test_1");

        var row = Assert.Single(merged);
        Assert.Equal("UnsyncedNest", row.Name);
        Assert.Equal(CloudInteractiveListing.CloudPresenceKind.LocalOnly, row.Presence);
        Assert.True(CloudInteractiveListing.IsProvisionalLocalId(row.Id));
    }

    [Fact]
    public void TryListLocalChildren_MissingPath_SoftFailsEmpty()
    {
        var kids = CloudInteractiveListing.TryListLocalChildren(
            Path.Combine(Path.GetTempPath(), "cml1-missing-" + Guid.NewGuid().ToString("N")));
        Assert.Empty(kids);
    }

    [Fact]
    public void TryListLocalChildren_EnumeratesImmediateKids()
    {
        var root = Path.Combine(Path.GetTempPath(), "cml1-list-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Nested"));
            File.WriteAllText(Path.Combine(root, "file.txt"), "x");
            var kids = CloudInteractiveListing.TryListLocalChildren(root);
            Assert.Contains(kids, k => k.IsFolder && k.LeafName == "Nested");
            Assert.Contains(kids, k => !k.IsFolder && k.LeafName == "file.txt");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best-effort */ }
        }
    }

    [Fact]
    public void PresenceGlyph_DistinctFromCms1()
    {
        Assert.Equal("⌂", CloudInteractiveListing.PresenceGlyph(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly));
        Assert.Equal("☁", CloudInteractiveListing.PresenceGlyph(
            CloudInteractiveListing.CloudPresenceKind.CloudOnly));
        Assert.Equal("⇄", CloudInteractiveListing.PresenceGlyph(
            CloudInteractiveListing.CloudPresenceKind.Both));
        Assert.Equal("Local only", CloudInteractiveListing.PresenceLabel(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly));
    }

    [Fact]
    public void FolderTreeChrome_Ftm1_UnderMapUnknownIsGrayNotMapped()
    {
        // AT-FTM1-2/6: Incomplete under Sync map must not invent Mapped green.
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.Unknown,
            CloudInteractiveListing.ResolveFolderTreeChrome(
                CloudInteractiveListing.CloudPresenceKind.Unknown, underSyncMap: true));
        Assert.Equal(
            CloudInteractiveListing.FolderTreeStatusUnknownArgb,
            CloudInteractiveListing.FolderTreeStatusArgb(
                CloudInteractiveListing.FolderTreeChromeKind.Unknown, darkChrome: false));
        // AT-FTM1-4 Soft Ready Soft Only complete = Mapped (Both); Incomplete→complete without Expand.
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.Mapped,
            CloudInteractiveListing.ResolveFolderTreeChrome(
                CloudInteractiveListing.CloudPresenceKind.Both, underSyncMap: true));
        Assert.Equal(
            CloudInteractiveListing.FolderTreeStatusMappedArgb,
            CloudInteractiveListing.FolderTreeStatusArgb(
                CloudInteractiveListing.FolderTreeChromeKind.Mapped, darkChrome: false));
        // Soft Ready Soft Only SyncMapping chrome name must paint (Win UIA Folder · Mapped).
        Assert.Equal(
            "Folder · Mapped",
            CloudInteractiveListing.FolderTreeContentAutomationName(
                CloudInteractiveListing.FolderContentKind.Plain,
                CloudInteractiveListing.FolderTreeChromeKind.Mapped));
        Assert.Equal(
            "Folder · Local",
            CloudInteractiveListing.FolderTreeContentAutomationName(
                CloudInteractiveListing.FolderContentKind.Plain,
                CloudInteractiveListing.FolderTreeChromeKind.Local));
        // Soft Only remint2: pin My Cloud Soft Ready when nested LastOpen; empty Soft Ready
        // cloud must not invent LocalOnly debt over Mapped green.
        var my = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var nested = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        Assert.True(CloudInteractiveListing.ShouldPinMyCloudForSoftReadyTreeSeed(nested, my, 1));
        Assert.False(CloudInteractiveListing.ShouldPinMyCloudForSoftReadyTreeSeed(my, my, 1));
        Assert.False(CloudInteractiveListing.ShouldPinMyCloudForSoftReadyTreeSeed(nested, my, 0));
        Assert.False(CloudInteractiveListing.ShouldSoftReadyUnionLocalUnderMapKids(0));
        Assert.True(CloudInteractiveListing.ShouldSoftReadyUnionLocalUnderMapKids(1));
    }

    [Fact]
    public void SoftReadyLocalExpandKidsWithoutPresenceDebt_Fic1_SoftOnlyExpandHonesty()
    {
        // Soft Ready Soft Only: empty Soft Ready cloud still exposes local folders for ▸
        // without LocalOnly presence rows (MergeMappedLocalFolderTreeKids would stamp LocalOnly).
        var locals = new[]
        {
            new CloudInteractiveListing.LocalDiskChild("at_fic1_kid", IsFolder: true, DateTime.UtcNow),
            new CloudInteractiveListing.LocalDiskChild("note.md", IsFolder: false, DateTime.UtcNow),
            new CloudInteractiveListing.LocalDiskChild("at_fic1_kid", IsFolder: true, DateTime.UtcNow) // dup
        };
        var expand = CloudInteractiveListing.SoftReadyLocalExpandKidsWithoutPresenceDebt(
            locals, mapRelPrefix: "parent");
        Assert.Single(expand);
        Assert.Equal("at_fic1_kid", expand[0].Name);
        Assert.Equal("parent/at_fic1_kid", expand[0].RelPath);
        Assert.True(CloudInteractiveListing.IsProvisionalLocalId(expand[0].Id));

        Assert.Empty(CloudInteractiveListing.SoftReadyLocalExpandKidsWithoutPresenceDebt(
            Array.Empty<CloudInteractiveListing.LocalDiskChild>(), "x"));
        Assert.Empty(CloudInteractiveListing.SoftReadyLocalExpandKidsWithoutPresenceDebt(
            new[] { new CloudInteractiveListing.LocalDiskChild("f.txt", false, DateTime.UtcNow) },
            ""));

        // Nested parent_with_kid: provisional expand kid must be Soft Ready BFS-visited
        // (synced∥under-map-only gate left map-root Expand=1 and fixture parent Expand=0).
        Assert.True(CloudInteractiveListing.ShouldSoftReadyBfsVisitForExpandHonesty(
            isFolderSynced: false, markedUnderMap: false, isProvisionalLocalId: true));
        Assert.True(CloudInteractiveListing.ShouldSoftReadyBfsVisitForExpandHonesty(
            isFolderSynced: true, markedUnderMap: false, isProvisionalLocalId: false));
        Assert.True(CloudInteractiveListing.ShouldSoftReadyBfsVisitForExpandHonesty(
            isFolderSynced: false, markedUnderMap: true, isProvisionalLocalId: false));
        Assert.False(CloudInteractiveListing.ShouldSoftReadyBfsVisitForExpandHonesty(
            isFolderSynced: false, markedUnderMap: false, isProvisionalLocalId: false));
        // Soft Ready Soft Only Mapped cloud Guid may have local mirror before under-map stamp.
        Assert.True(CloudInteractiveListing.ShouldSoftReadyBfsVisitForExpandHonesty(
            isFolderSynced: false,
            markedUnderMap: false,
            isProvisionalLocalId: false,
            hasCachedLocalDirectory: true));
        Assert.False(CloudInteractiveListing.ShouldSoftReadyBfsVisitForExpandHonesty(
            isFolderSynced: false,
            markedUnderMap: false,
            isProvisionalLocalId: false,
            hasCachedLocalDirectory: false));
    }

    [Fact]
    public void FolderTreeChrome_Fpi1_FourDistinctStates()
    {
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.Local,
            CloudInteractiveListing.ResolveFolderTreeChrome(
                CloudInteractiveListing.CloudPresenceKind.LocalOnly, underSyncMap: false));
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.Cloud,
            CloudInteractiveListing.ResolveFolderTreeChrome(
                CloudInteractiveListing.CloudPresenceKind.CloudOnly, underSyncMap: false));
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.Mapped,
            CloudInteractiveListing.ResolveFolderTreeChrome(
                CloudInteractiveListing.CloudPresenceKind.Both, underSyncMap: true));
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced,
            CloudInteractiveListing.ResolveFolderTreeChrome(
                CloudInteractiveListing.CloudPresenceKind.LocalOnly, underSyncMap: true));
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced,
            CloudInteractiveListing.ResolveFolderTreeChrome(
                CloudInteractiveListing.CloudPresenceKind.CloudOnly, underSyncMap: true));
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.Unknown,
            CloudInteractiveListing.ResolveFolderTreeChrome(
                CloudInteractiveListing.CloudPresenceKind.Unknown, underSyncMap: true));

        Assert.Equal("Local", CloudInteractiveListing.FolderTreeChromeLabel(
            CloudInteractiveListing.FolderTreeChromeKind.Local));
        Assert.Equal("Cloud", CloudInteractiveListing.FolderTreeChromeLabel(
            CloudInteractiveListing.FolderTreeChromeKind.Cloud));
        Assert.Equal("Mapped", CloudInteractiveListing.FolderTreeChromeLabel(
            CloudInteractiveListing.FolderTreeChromeKind.Mapped));
        Assert.Equal("Mapped · not synced", CloudInteractiveListing.FolderTreeChromeLabel(
            CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced));

        Assert.Equal("⌂", CloudInteractiveListing.FolderTreeChromeGlyph(
            CloudInteractiveListing.FolderTreeChromeKind.Local));
        Assert.Equal("☁", CloudInteractiveListing.FolderTreeChromeGlyph(
            CloudInteractiveListing.FolderTreeChromeKind.Cloud));
        Assert.Equal("⇄", CloudInteractiveListing.FolderTreeChromeGlyph(
            CloudInteractiveListing.FolderTreeChromeKind.Mapped));
        Assert.Equal("⇅", CloudInteractiveListing.FolderTreeChromeGlyph(
            CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced));

        // Mapped LocalOnly must not read as plain Local.
        Assert.NotEqual(
            CloudInteractiveListing.FolderTreeChromeLabel(
                CloudInteractiveListing.FolderTreeChromeKind.Local),
            CloudInteractiveListing.FolderTreeChromeLabel(
                CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced));
    }

    [Fact]
    public void FolderTreeChrome_Snl1_PropagateUnderMapAndParentRollup()
    {
        // Soft Ready leak: LocalOnly kid under Mapped parent without stamped underMap.
        var depths = new[] { 0, 1, 1 };
        var stamped = new[] { true, false, false };
        var under = CloudInteractiveListing.PropagateUnderSyncMapByDepth(depths, stamped);
        Assert.True(under[0]);
        Assert.True(under[1]);
        Assert.True(under[2]);

        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced,
            CloudInteractiveListing.ResolveFolderTreeChrome(
                CloudInteractiveListing.CloudPresenceKind.LocalOnly, under[1]));

        var baseChrome = new[]
        {
            CloudInteractiveListing.FolderTreeChromeKind.Mapped,
            CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced,
            CloudInteractiveListing.FolderTreeChromeKind.Mapped
        };
        var rolled = CloudInteractiveListing.ApplyFolderTreeChromeRollup(depths, baseChrome);
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced, rolled[0]);
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced, rolled[1]);
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.Mapped, rolled[2]);

        // AT-SNL1-4: unmapped Local parent with Local kids stays Local (no forced rollup).
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.Local,
            CloudInteractiveListing.RollupFolderTreeChrome(
                CloudInteractiveListing.FolderTreeChromeKind.Local,
                new[]
                {
                    CloudInteractiveListing.FolderTreeChromeKind.Local,
                    CloudInteractiveListing.FolderTreeChromeKind.Local
                }));

        // Synced parent with only Mapped kids stays Mapped.
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.Mapped,
            CloudInteractiveListing.RollupFolderTreeChrome(
                CloudInteractiveListing.FolderTreeChromeKind.Mapped,
                new[]
                {
                    CloudInteractiveListing.FolderTreeChromeKind.Mapped,
                    CloudInteractiveListing.FolderTreeChromeKind.Mapped
                }));

        // AT-FTM1-8 / MQI1: Mapped + Unknown kid → Unknown (not green).
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.Unknown,
            CloudInteractiveListing.RollupFolderTreeChrome(
                CloudInteractiveListing.FolderTreeChromeKind.Mapped,
                new[]
                {
                    CloudInteractiveListing.FolderTreeChromeKind.Mapped,
                    CloudInteractiveListing.FolderTreeChromeKind.Unknown
                }));

        // MQI1: Unknown wins over debt when both present.
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.Unknown,
            CloudInteractiveListing.RollupFolderTreeChrome(
                CloudInteractiveListing.FolderTreeChromeKind.Mapped,
                new[]
                {
                    CloudInteractiveListing.FolderTreeChromeKind.Unknown,
                    CloudInteractiveListing.FolderTreeChromeKind.Local
                }));

        // CLOSED SNL1: Mapped + MappedNotSynced kid → MappedNotSynced.
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced,
            CloudInteractiveListing.RollupFolderTreeChrome(
                CloudInteractiveListing.FolderTreeChromeKind.Mapped,
                new[]
                {
                    CloudInteractiveListing.FolderTreeChromeKind.Mapped,
                    CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced
                }));
    }

    [Fact]
    public void FolderTreeContentGlyph_Rsc1_NoStatusMarksDistinctShapes()
    {
        var note = CloudInteractiveListing.FolderTreeContentGlyph(
            CloudInteractiveListing.FolderContentKind.Note);
        var mixed = CloudInteractiveListing.FolderTreeContentGlyph(
            CloudInteractiveListing.FolderContentKind.NoteMixed);
        var plain = CloudInteractiveListing.FolderTreeContentGlyph(
            CloudInteractiveListing.FolderContentKind.Plain);

        Assert.Equal("📄", note);
        Assert.Equal("📑", mixed);
        Assert.Equal("📁", plain);
        Assert.Equal(3, new HashSet<string> { note, mixed, plain }.Count);

        foreach (var g in new[] { note, mixed, plain })
        {
            Assert.DoesNotContain("⌂", g);
            Assert.DoesNotContain("☁", g);
            Assert.DoesNotContain("⇄", g);
            Assert.DoesNotContain("⇅", g);
        }

        // RSI1 residual: chrome kind never fuses status marks into lasting glyph API.
        foreach (var kind in new[]
                 {
                     CloudInteractiveListing.FolderTreeChromeKind.Local,
                     CloudInteractiveListing.FolderTreeChromeKind.Cloud,
                     CloudInteractiveListing.FolderTreeChromeKind.Mapped,
                     CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced,
                     CloudInteractiveListing.FolderTreeChromeKind.Unknown
                 })
        {
            var plainFor = CloudInteractiveListing.FolderTreePlainGlyphFor(kind);
            Assert.Equal(CloudInteractiveListing.FolderTreePlainGlyph, plainFor);
            Assert.DoesNotContain("⌂", plainFor);
            Assert.DoesNotContain("☁", plainFor);
            Assert.DoesNotContain("⇄", plainFor);
            Assert.DoesNotContain("⇅", plainFor);
        }
    }

    [Fact]
    public void FolderTreeStatusArgb_Rsc1_ColorMapDistinct()
    {
        // CCB1: Cloud locked blue #1E88E5 (light + dark aliases).
        Assert.Equal(0xFF1E88E5u, CloudInteractiveListing.FolderTreeStatusCloudArgb);
        Assert.Equal(
            CloudInteractiveListing.FolderTreeStatusCloudArgb,
            CloudInteractiveListing.FolderTreeStatusCloudLightArgb);
        Assert.Equal(
            CloudInteractiveListing.FolderTreeStatusCloudArgb,
            CloudInteractiveListing.FolderTreeStatusCloudDarkArgb);
        Assert.Equal(
            CloudInteractiveListing.FolderTreeStatusLocalArgb,
            CloudInteractiveListing.FolderTreeStatusArgb(
                CloudInteractiveListing.FolderTreeChromeKind.Local, darkChrome: false));
        Assert.Equal(
            CloudInteractiveListing.FolderTreeStatusCloudLightArgb,
            CloudInteractiveListing.FolderTreeStatusArgb(
                CloudInteractiveListing.FolderTreeChromeKind.Cloud, darkChrome: false));
        Assert.Equal(
            CloudInteractiveListing.FolderTreeStatusCloudDarkArgb,
            CloudInteractiveListing.FolderTreeStatusArgb(
                CloudInteractiveListing.FolderTreeChromeKind.Cloud, darkChrome: true));
        Assert.Equal(
            CloudInteractiveListing.FolderTreeStatusMappedArgb,
            CloudInteractiveListing.FolderTreeStatusArgb(
                CloudInteractiveListing.FolderTreeChromeKind.Mapped, darkChrome: false));
        Assert.Equal(
            CloudInteractiveListing.FolderTreeStatusMappedNotSyncedArgb,
            CloudInteractiveListing.FolderTreeStatusArgb(
                CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced, darkChrome: false));

        var light = new HashSet<uint>
        {
            CloudInteractiveListing.FolderTreeStatusArgb(
                CloudInteractiveListing.FolderTreeChromeKind.Local, false),
            CloudInteractiveListing.FolderTreeStatusArgb(
                CloudInteractiveListing.FolderTreeChromeKind.Cloud, false),
            CloudInteractiveListing.FolderTreeStatusArgb(
                CloudInteractiveListing.FolderTreeChromeKind.Mapped, false),
            CloudInteractiveListing.FolderTreeStatusArgb(
                CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced, false)
        };
        Assert.Equal(4, light.Count);

        var tintable = CloudInteractiveListing.FolderTreeContentGlyphTintable(
            CloudInteractiveListing.FolderContentKind.Note);
        Assert.Contains("\uFE0E", tintable, StringComparison.Ordinal);
    }

    [Fact]
    public void FolderContentKind_Rsc1_MapsQuickStoreDecide()
    {
        Assert.Equal(
            CloudInteractiveListing.FolderContentKind.Note,
            CloudInteractiveListing.FolderContentKindFromQuickStoreMode(
                QuickStoreNotesPaneMode.NotesOnly));
        Assert.Equal(
            CloudInteractiveListing.FolderContentKind.NoteMixed,
            CloudInteractiveListing.FolderContentKindFromQuickStoreMode(
                QuickStoreNotesPaneMode.Both));
        Assert.Equal(
            CloudInteractiveListing.FolderContentKind.Plain,
            CloudInteractiveListing.FolderContentKindFromQuickStoreMode(
                QuickStoreNotesPaneMode.HideNotes));

        Assert.Equal(
            "Note · Local",
            CloudInteractiveListing.FolderTreeContentAutomationName(
                CloudInteractiveListing.FolderContentKind.Note,
                CloudInteractiveListing.FolderTreeChromeKind.Local));
        Assert.Equal(
            "Folder",
            CloudInteractiveListing.FolderTreeContentAutomationName(
                CloudInteractiveListing.FolderContentKind.Plain,
                CloudInteractiveListing.FolderTreeChromeKind.Unknown));
    }

    [Fact]
    public void CoalesceFolderTreePresence_Fpi2_LocalNeverCloud()
    {
        Assert.Equal(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly,
            CloudInteractiveListing.CoalesceFolderTreePresence(
                CloudInteractiveListing.CloudPresenceKind.Unknown,
                CloudInteractiveListing.CloudPresenceKind.CloudOnly,
                isLocalBrowseId: true));

        Assert.Equal(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly,
            CloudInteractiveListing.CoalesceFolderTreePresence(
                CloudInteractiveListing.CloudPresenceKind.LocalOnly,
                CloudInteractiveListing.CloudPresenceKind.CloudOnly,
                isLocalBrowseId: false));

        Assert.Equal(
            CloudInteractiveListing.CloudPresenceKind.CloudOnly,
            CloudInteractiveListing.CoalesceFolderTreePresence(
                CloudInteractiveListing.CloudPresenceKind.Unknown,
                CloudInteractiveListing.CloudPresenceKind.CloudOnly,
                isLocalBrowseId: false));

        Assert.Equal(
            "Local",
            CloudInteractiveListing.InfoPresenceLabel(
                CloudInteractiveListing.CloudPresenceKind.LocalOnly, underSyncMap: false));
        Assert.Equal(
            "Cloud",
            CloudInteractiveListing.InfoPresenceLabel(
                CloudInteractiveListing.CloudPresenceKind.CloudOnly, underSyncMap: false));
        Assert.Equal(
            "Mapped",
            CloudInteractiveListing.InfoPresenceLabel(
                CloudInteractiveListing.CloudPresenceKind.Both, underSyncMap: true));
    }

    [Fact]
    public void NeedsSyncAttention_Uam1_LocalOnlyUnderMapOnly()
    {
        Assert.True(CloudInteractiveListing.NeedsSyncAttention(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly, underSyncMap: true));
        Assert.False(CloudInteractiveListing.NeedsSyncAttention(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly, underSyncMap: false));
        Assert.False(CloudInteractiveListing.NeedsSyncAttention(
            CloudInteractiveListing.CloudPresenceKind.CloudOnly, underSyncMap: true));
        Assert.False(CloudInteractiveListing.NeedsSyncAttention(
            CloudInteractiveListing.CloudPresenceKind.Both, underSyncMap: true));
        Assert.False(CloudInteractiveListing.NeedsSyncAttention(
            CloudInteractiveListing.CloudPresenceKind.Unknown, underSyncMap: true));

        Assert.Equal("!", CloudInteractiveListing.SyncAttentionGlyph);
        Assert.Equal("Needs sync", CloudInteractiveListing.SyncAttentionAutomationName);
        Assert.Contains("missing from cloud", CloudInteractiveListing.SyncAttentionToolTip,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ShowSyncAttentionForResolvedChrome_Lna1_LocalNeverBangs()
    {
        // Local chrome + any debt/rollup flag ⇒ no bang (AT-UAM1-8).
        Assert.False(CloudInteractiveListing.ShowSyncAttentionForResolvedChrome(
            CloudInteractiveListing.FolderTreeChromeKind.Local, attentionAfterRollup: true));
        Assert.False(CloudInteractiveListing.ShowSyncAttentionForResolvedChrome(
            CloudInteractiveListing.FolderTreeChromeKind.Local, attentionAfterRollup: false));

        // LocalOnly-under-map paints MappedNotSynced — bang still allowed (CLOSED UAM1).
        Assert.True(CloudInteractiveListing.ShowSyncAttentionForResolvedChrome(
            CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced, attentionAfterRollup: true));
        Assert.False(CloudInteractiveListing.ShowSyncAttentionForResolvedChrome(
            CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced, attentionAfterRollup: false));

        Assert.True(CloudInteractiveListing.ShowSyncAttentionForResolvedChrome(
            CloudInteractiveListing.FolderTreeChromeKind.Mapped, attentionAfterRollup: true));
        Assert.False(CloudInteractiveListing.ShowSyncAttentionForResolvedChrome(
            CloudInteractiveListing.FolderTreeChromeKind.Cloud, attentionAfterRollup: false));

        // Chrome Local + NeedsSyncAttention debt still gates off.
        var localChrome = CloudInteractiveListing.ResolveFolderTreeChrome(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly, underSyncMap: false);
        Assert.Equal(CloudInteractiveListing.FolderTreeChromeKind.Local, localChrome);
        var debtFlag = CloudInteractiveListing.NeedsSyncAttention(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly, underSyncMap: true);
        Assert.True(debtFlag);
        Assert.False(CloudInteractiveListing.ShowSyncAttentionForResolvedChrome(localChrome, debtFlag));

        // Under-map LocalOnly chrome is MappedNotSynced + bang.
        var underMapChrome = CloudInteractiveListing.ResolveFolderTreeChrome(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly, underSyncMap: true);
        Assert.Equal(CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced, underMapChrome);
        Assert.True(CloudInteractiveListing.ShowSyncAttentionForResolvedChrome(underMapChrome, debtFlag));
    }

    [Fact]
    public void HasLocalOnlyFileDebt_Uam1_IgnoresFoldersAndMatchedFiles()
    {
        var locals = new[]
        {
            new CloudInteractiveListing.LocalDiskChild("notes", IsFolder: true, DateTime.UtcNow),
            new CloudInteractiveListing.LocalDiskChild("a.txt", IsFolder: false, DateTime.UtcNow),
            new CloudInteractiveListing.LocalDiskChild("b.txt", IsFolder: false, DateTime.UtcNow)
        };
        Assert.False(CloudInteractiveListing.HasLocalOnlyFileDebt(
            locals, new[] { "a.txt", "b.txt", "notes" }));
        Assert.True(CloudInteractiveListing.HasLocalOnlyFileDebt(
            locals, new[] { "a.txt", "notes" }));
        Assert.False(CloudInteractiveListing.HasLocalOnlyFileDebt(
            Array.Empty<CloudInteractiveListing.LocalDiskChild>(), new[] { "a.txt" }));
        // Folder-only local kids are not file-debt.
        Assert.False(CloudInteractiveListing.HasLocalOnlyFileDebt(
            new[] { new CloudInteractiveListing.LocalDiskChild("kid", true, DateTime.UtcNow) },
            cloudLeafNames: null));
    }

    [Fact]
    public void ApplySyncAttentionRollup_Uam1_FileDebtAndAncestorOr()
    {
        // Parent Mapped (no self LocalOnly) + kid LocalOnly → parent bang via rollup.
        var depths = new[] { 0, 1, 1 };
        var self = new[] { false, true, false };
        var rolled = CloudInteractiveListing.ApplySyncAttentionRollup(depths, self);
        Assert.True(rolled[0]);
        Assert.True(rolled[1]);
        Assert.False(rolled[2]);

        // File-debt on parent only (no LocalOnly folder kids) → parent bang, kids clear.
        var fileDebtOnly = CloudInteractiveListing.ApplySyncAttentionRollup(
            depths, new[] { true, false, false });
        Assert.True(fileDebtOnly[0]);
        Assert.False(fileDebtOnly[1]);
        Assert.False(fileDebtOnly[2]);

        // AT-UAM1-3: LocalOnly folder kid self-debt/NeedsSyncAttention must bang the kid row
        // (ancestor-only debt left visible kids clear on 1.2.35).
        var treeSelf = CloudInteractiveListing.ApplySyncAttentionRollup(
            depths, new[] { true, true, false });
        Assert.True(treeSelf[0]);
        Assert.True(treeSelf[1]);
        Assert.False(treeSelf[2]);

        // Unmapped Local root with Local kids — no attention when self all false.
        var none = CloudInteractiveListing.ApplySyncAttentionRollup(
            depths, new[] { false, false, false });
        Assert.False(none[0]);
        Assert.False(none[1]);
        Assert.False(none[2]);
    }

    [Fact]
    public void NeedsSyncAttention_Uam1_ProvisionalLocalOnlyUnderMap_NotCloudOnly()
    {
        // AT-UAM1-3: MappedNotSynced chrome covers CloudOnly too — bang is LocalOnly-only.
        Assert.True(CloudInteractiveListing.NeedsSyncAttention(
            CloudInteractiveListing.CloudPresenceKind.LocalOnly, underSyncMap: true));
        Assert.False(CloudInteractiveListing.NeedsSyncAttention(
            CloudInteractiveListing.CloudPresenceKind.CloudOnly, underSyncMap: true));
        var provisional = CloudInteractiveListing.ProvisionalLocalId(
            "AT_UAM1_localonly_folder_test");
        Assert.True(CloudInteractiveListing.IsProvisionalLocalId(provisional));
    }

    [Fact]
    public void HasCachedDescendantSyncAttention_Uam1_CollapsedKids()
    {
        var parent = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var kidDebt = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var kidClear = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var children = new Dictionary<Guid, Guid[]>
        {
            [parent] = new[] { kidDebt, kidClear }
        };

        Assert.True(CloudInteractiveListing.HasCachedDescendantSyncAttention(
            parent,
            id => children.TryGetValue(id, out var kids) ? kids : null,
            id => id == kidDebt));
        Assert.False(CloudInteractiveListing.HasCachedDescendantSyncAttention(
            parent,
            id => children.TryGetValue(id, out var kids) ? kids : null,
            _ => false));
        Assert.False(CloudInteractiveListing.HasCachedDescendantSyncAttention(
            Guid.Empty,
            _ => Array.Empty<Guid>(),
            _ => true));
    }

    [Fact]
    public void ApplyCachedChromeRollupIfMapped_Fsc1_CollapsedEqualsExpanded()
    {
        // AT-FSC1-1/3: Mapped parent with LocalOnly-under-map kid in cache but not in visible
        // DFS (collapsed) must still paint MappedNotSynced — same as expanded visible rollup.
        var parent = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var localDebt = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var syncedKid = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var children = new Dictionary<Guid, Guid[]>
        {
            [parent] = new[] { localDebt, syncedKid }
        };
        var presence = new Dictionary<Guid, CloudInteractiveListing.CloudPresenceKind>
        {
            [parent] = CloudInteractiveListing.CloudPresenceKind.Both,
            [localDebt] = CloudInteractiveListing.CloudPresenceKind.LocalOnly,
            [syncedKid] = CloudInteractiveListing.CloudPresenceKind.Both
        };

        CloudInteractiveListing.FolderTreeChromeKind BaseChrome(Guid id)
        {
            presence.TryGetValue(id, out var p);
            var under = id == parent || id == localDebt || id == syncedKid;
            return CloudInteractiveListing.ResolveFolderTreeChrome(p, under);
        }

        // Collapsed: only parent visible → visible rollup stays Mapped; cache folds to red.
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced,
            CloudInteractiveListing.ApplyCachedChromeRollupIfMapped(
                CloudInteractiveListing.FolderTreeChromeKind.Mapped,
                parent,
                id => children.TryGetValue(id, out var kids) ? kids : null,
                BaseChrome));

        // Expanded visible DFS already rolls parent red — cache helper is idempotent.
        var depths = new[] { 0, 1, 1 };
        var baseChrome = new[]
        {
            CloudInteractiveListing.FolderTreeChromeKind.Mapped,
            CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced,
            CloudInteractiveListing.FolderTreeChromeKind.Mapped
        };
        var visibleRolled = CloudInteractiveListing.ApplyFolderTreeChromeRollup(depths, baseChrome);
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced, visibleRolled[0]);
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.MappedNotSynced,
            CloudInteractiveListing.ApplyCachedChromeRollupIfMapped(
                visibleRolled[0],
                parent,
                id => children.TryGetValue(id, out var kids) ? kids : null,
                BaseChrome));

        // No debt kids → Mapped stays Mapped (AT-FSC1 Soft Ready honesty, not invent red).
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.Mapped,
            CloudInteractiveListing.ApplyCachedChromeRollupIfMapped(
                CloudInteractiveListing.FolderTreeChromeKind.Mapped,
                parent,
                id => new[] { syncedKid },
                BaseChrome));

        // SyncMapping Soft Ready CloudOnly → Mapped green without Ensure* (AT-FSC1-2).
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.Mapped,
            CloudInteractiveListing.ResolveFolderTreeChrome(
                CloudInteractiveListing.CloudPresenceKind.Both, underSyncMap: true));
        Assert.Equal(
            CloudInteractiveListing.FolderTreeChromeKind.Local,
            CloudInteractiveListing.ResolveFolderTreeChrome(
                CloudInteractiveListing.CloudPresenceKind.LocalOnly, underSyncMap: false));
    }

    [Fact]
    public void FillMissingCloudInventoryRows_Ftd2_EmptyLiveListingKeepsCacheCloudGuids()
    {
        var cache = new[]
        {
            (Id: Guid.Parse("ba38ca2c-47e4-477a-9b94-21a6edf5e768"), Name: "at_fic1_leaf_files_only_test", IsFolder: true),
            (Id: Guid.Parse("f2ec9b84-a044-4e31-86e8-f0d7141ba9cd"), Name: "child_user_test_1", IsFolder: true)
        };

        var filled = CloudInteractiveListing.FillMissingCloudInventoryRows(
            Array.Empty<(Guid Id, string Name, bool IsFolder)>(),
            cache,
            r => r.Name,
            r => r.IsFolder);

        Assert.Equal(2, filled.Count);
        Assert.Contains(filled, r => r.Name == "at_fic1_leaf_files_only_test");
        Assert.DoesNotContain(filled, r => CloudInteractiveListing.IsProvisionalLocalId(r.Id));
    }

    [Fact]
    public void FillMissingCloudInventoryRows_Ftd2_DoesNotDuplicateLiveLeaf()
    {
        var liveId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var live = new[] { (Id: liveId, Name: "roles", IsFolder: true) };
        var cache = new[]
        {
            (Id: Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff"), Name: "roles", IsFolder: true),
            (Id: Guid.Parse("cccccccc-dddd-eeee-ffff-000000000000"), Name: "docs", IsFolder: true)
        };

        var filled = CloudInteractiveListing.FillMissingCloudInventoryRows(
            live,
            cache,
            r => r.Name,
            r => r.IsFolder);

        Assert.Equal(2, filled.Count);
        Assert.Equal(liveId, filled.Single(r => r.Name == "roles").Id);
        Assert.Contains(filled, r => r.Name == "docs");
    }
}
