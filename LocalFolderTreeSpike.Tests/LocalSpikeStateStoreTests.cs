using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LocalFolderTreeSpike.Tests;

public class LocalSpikeStateStoreTests
{
    [Fact]
    public void Save_then_Load_round_trips_roots_and_items()
    {
        var path = Path.Combine(Path.GetTempPath(), "ldb1-store-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using var store = new LocalSpikeStateStore(path);
            var stamp = DateTimeOffset.Parse("2026-12-17T07:00:00Z");
            var doc = new LocalSpikeStateDocument
            {
                Version = 3,
                RootPaths = { @"D:\spike\root" },
                Items =
                {
                    [@"D:\spike\root"] = new LocalItemRecord
                    {
                        FullPath = @"D:\spike\root",
                        Name = "root",
                        IsDirectory = true,
                        ChildrenMetaKnown = true,
                        CloudMetaKnown = true,
                        Chrome = SpikeChromeKind.Mapped,
                        StateUpdatedAt = stamp
                    },
                    [@"D:\spike\root\a.txt"] = new LocalItemRecord
                    {
                        FullPath = @"D:\spike\root\a.txt",
                        Name = "a.txt",
                        IsDirectory = false,
                        SizeBytes = 3,
                        ContentHash = "abc",
                        ChildrenMetaKnown = true,
                        CloudMetaKnown = true,
                        BytePlan = BytePlanKind.Update,
                        Chrome = SpikeChromeKind.MappedNotSynced,
                        StateUpdatedAt = stamp
                    }
                },
                LastPaintPhase = LocalFirstUpdatePipeline.PhaseCloudReconcile,
                PhaseLog =
                {
                    LocalFirstUpdatePipeline.PhaseLocalPaint,
                    LocalFirstUpdatePipeline.PhaseLocalScan,
                    LocalFirstUpdatePipeline.PhaseCloudReconcile
                }
            };

            store.Save(doc);
            var loaded = store.LoadOrEmpty();

            Assert.Equal(3, loaded.Version);
            Assert.Single(loaded.RootPaths);
            Assert.Equal(2, loaded.Items.Count);
            Assert.True(loaded.Items.ContainsKey(@"D:\spike\root\a.txt"));
            Assert.Equal(3, loaded.Items[@"D:\spike\root\a.txt"].SizeBytes);
            Assert.Equal("abc", loaded.Items[@"D:\spike\root\a.txt"].ContentHash);
            Assert.Equal(BytePlanKind.Update, loaded.Items[@"D:\spike\root\a.txt"].BytePlan);
            Assert.Equal(SpikeChromeKind.MappedNotSynced, loaded.Items[@"D:\spike\root\a.txt"].Chrome);
            Assert.Equal(LocalFirstUpdatePipeline.PhaseCloudReconcile, loaded.LastPaintPhase);
        }
        finally
        {
            TryDeleteDb(path);
        }
    }

    [Fact]
    public void LoadOrEmpty_missing_file_returns_empty_document()
    {
        var path = Path.Combine(Path.GetTempPath(), "ldb1-missing-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using var store = new LocalSpikeStateStore(path);
            var doc = store.LoadOrEmpty();
            Assert.Empty(doc.RootPaths);
            Assert.Empty(doc.Items);
        }
        finally
        {
            TryDeleteDb(path);
        }
    }

    [Fact]
    public void QueryDirectChildren_uses_indexed_parent_relative_path()
    {
        var path = Path.Combine(Path.GetTempPath(), "ldb1-query-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using var store = new LocalSpikeStateStore(path);
            var stamp = DateTimeOffset.Parse("2026-12-17T10:00:00Z");
            var root = @"D:\spike\ldb1";
            store.Save(new LocalSpikeStateDocument
            {
                RootPaths = { root },
                Items =
                {
                    [root] = new LocalItemRecord
                    {
                        FullPath = root,
                        Name = "ldb1",
                        IsDirectory = true,
                        ChildrenMetaKnown = true,
                        CloudMetaKnown = true,
                        Chrome = SpikeChromeKind.Mapped,
                        StateUpdatedAt = stamp
                    },
                    [root + @"\child"] = new LocalItemRecord
                    {
                        FullPath = root + @"\child",
                        Name = "child",
                        IsDirectory = true,
                        ChildrenMetaKnown = true,
                        CloudMetaKnown = true,
                        Chrome = SpikeChromeKind.Mapped,
                        StateUpdatedAt = stamp
                    },
                    [root + @"\a.txt"] = new LocalItemRecord
                    {
                        FullPath = root + @"\a.txt",
                        Name = "a.txt",
                        IsDirectory = false,
                        SizeBytes = 1,
                        ContentHash = "h1",
                        ChildrenMetaKnown = true,
                        CloudMetaKnown = true,
                        BytePlan = BytePlanKind.Add,
                        Chrome = SpikeChromeKind.Cloud,
                        StateUpdatedAt = stamp
                    },
                    [root + @"\child\nested.txt"] = new LocalItemRecord
                    {
                        FullPath = root + @"\child\nested.txt",
                        Name = "nested.txt",
                        IsDirectory = false,
                        SizeBytes = 2,
                        ContentHash = "h2",
                        ChildrenMetaKnown = true,
                        CloudMetaKnown = true,
                        Chrome = SpikeChromeKind.Mapped,
                        StateUpdatedAt = stamp
                    }
                }
            });

            var kids = store.QueryDirectChildren(root);
            Assert.Equal(2, kids.Count);
            Assert.Contains(kids, i => i.Name == "child" && i.IsDirectory);
            Assert.Contains(kids, i => i.Name == "a.txt" && i.BytePlan == BytePlanKind.Add);
            Assert.DoesNotContain(kids, i => i.Name == "nested.txt");

            var nested = store.QueryDirectChildren(root + @"\child");
            Assert.Single(nested);
            Assert.Equal("nested.txt", nested[0].Name);
        }
        finally
        {
            TryDeleteDb(path);
        }
    }

    [Fact]
    public void Upsert_Save_replaces_rows_without_requiring_state_json()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ldb1-upsert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "store.db");
        try
        {
            using var store = new LocalSpikeStateStore(dbPath);
            var stamp = DateTimeOffset.UtcNow;
            store.Save(new LocalSpikeStateDocument
            {
                RootPaths = { @"D:\a" },
                Items =
                {
                    [@"D:\a"] = new LocalItemRecord
                    {
                        FullPath = @"D:\a",
                        Name = "a",
                        IsDirectory = true,
                        ChildrenMetaKnown = true,
                        CloudMetaKnown = false,
                        Chrome = SpikeChromeKind.Incomplete,
                        StateUpdatedAt = stamp
                    }
                }
            });

            store.Save(new LocalSpikeStateDocument
            {
                RootPaths = { @"D:\a" },
                Items =
                {
                    [@"D:\a"] = new LocalItemRecord
                    {
                        FullPath = @"D:\a",
                        Name = "a",
                        IsDirectory = true,
                        ChildrenMetaKnown = true,
                        CloudMetaKnown = true,
                        Chrome = SpikeChromeKind.Mapped,
                        StateUpdatedAt = stamp
                    },
                    [@"D:\a\b.txt"] = new LocalItemRecord
                    {
                        FullPath = @"D:\a\b.txt",
                        Name = "b.txt",
                        IsDirectory = false,
                        SizeBytes = 9,
                        ContentHash = "bb",
                        ChildrenMetaKnown = true,
                        CloudMetaKnown = true,
                        Chrome = SpikeChromeKind.Mapped,
                        StateUpdatedAt = stamp
                    }
                },
                LastPaintPhase = LocalFirstUpdatePipeline.PhaseCloudReconcile
            });

            var loaded = store.LoadOrEmpty();
            Assert.Equal(2, loaded.Items.Count);
            Assert.Equal(SpikeChromeKind.Mapped, loaded.Items[@"D:\a"].Chrome);
            Assert.Equal(9, loaded.Items[@"D:\a\b.txt"].SizeBytes);
            Assert.False(File.Exists(store.LegacyStateJsonPath));
            Assert.True(File.Exists(dbPath));
        }
        finally
        {
            TryDeleteDb(dbPath);
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void Migrates_legacy_state_json_then_deletes_it()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ldb1-migrate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "store.db");
        var jsonPath = Path.Combine(dir, "state.json");
        try
        {
            var stamp = DateTimeOffset.Parse("2026-12-17T11:00:00Z");
            var legacy = new LocalSpikeStateDocument
            {
                Version = 2,
                RootPaths = { @"D:\legacy" },
                Items =
                {
                    [@"D:\legacy"] = new LocalItemRecord
                    {
                        FullPath = @"D:\legacy",
                        Name = "legacy",
                        IsDirectory = true,
                        ChildrenMetaKnown = true,
                        CloudMetaKnown = true,
                        Chrome = SpikeChromeKind.Mapped,
                        StateUpdatedAt = stamp
                    }
                },
                LastPaintPhase = LocalFirstUpdatePipeline.PhaseLocalPaint,
                PhaseLog = { LocalFirstUpdatePipeline.PhaseLocalPaint }
            };
            var json = JsonSerializer.Serialize(legacy, new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
            });
            File.WriteAllText(jsonPath, json);

            using var store = new LocalSpikeStateStore(dbPath);
            var loaded = store.LoadOrEmpty();

            Assert.Single(loaded.RootPaths);
            Assert.Equal(@"D:\legacy", loaded.RootPaths[0]);
            Assert.True(loaded.Items.ContainsKey(@"D:\legacy"));
            Assert.False(File.Exists(jsonPath));
            Assert.True(File.Exists(dbPath));
        }
        finally
        {
            TryDeleteDb(dbPath);
            try
            {
                if (File.Exists(jsonPath))
                {
                    File.Delete(jsonPath);
                }

                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static void TryDeleteDb(string path)
    {
        try
        {
            SqliteConnection.ClearAllPools();
        }
        catch
        {
            // ignore — ClearAllPools may not be needed if assembly not loaded yet
        }

        foreach (var candidate in new[] { path, path + "-wal", path + "-shm" })
        {
            try
            {
                if (File.Exists(candidate))
                {
                    File.Delete(candidate);
                }
            }
            catch (IOException)
            {
            }
        }
    }
}
