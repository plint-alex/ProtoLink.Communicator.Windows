using ProtoLink.Communicator.Windows.Services.Messenger;
using ProtoLink.Communicator.Windows.Utilities;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public class MessengerNdcGhostDropTests : IDisposable
{
    private sealed record Row(Guid Id, bool IsGroup, string Name = "");

    private readonly string _dir;
    private readonly MessengerDiskCache _cache;

    public MessengerNdcGhostDropTests()
    {
        _dir = Path.Combine(
            Path.GetTempPath(),
            "ProtoLinkTests",
            "disposable",
            "ndc-ghost-disk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _cache = new MessengerDiskCache(_dir);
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
            // NFR-TEST-1 best-effort.
        }
    }

    [Fact]
    public void DropOmittedGroups_KeepsApiGroup_DropsGhostSeed()
    {
        var canonical = Guid.Parse("dcd7703a-1111-2222-3333-444444444444");
        var ghost = Guid.Parse("0506d4b3-3a74-4a84-9c8b-4687b6ca7ba9");
        var peer = Guid.Parse("a52b6095-7952-4535-90a1-ce8bdaf7f9c7");
        var contacts = new[]
        {
            new Row(peer, false),
            new Row(ghost, true),
            new Row(canonical, true)
        };

        var next = MessengerNdcGhostDrop.DropOmittedGroups(
            contacts,
            new[] { canonical },
            c => c.IsGroup,
            c => c.Id);

        Assert.Equal(2, next.Count);
        Assert.Contains(next, c => c.Id == peer && !c.IsGroup);
        Assert.Contains(next, c => c.Id == canonical && c.IsGroup);
        Assert.DoesNotContain(next, c => c.Id == ghost);
    }

    [Fact]
    public void DropOmittedGroups_EmptyApi_DropsAllLocalGroups()
    {
        var ghost = Guid.Parse("0506d4b3-3a74-4a84-9c8b-4687b6ca7ba9");
        var peer = Guid.Parse("a52b6095-7952-4535-90a1-ce8bdaf7f9c7");
        var next = MessengerNdcGhostDrop.DropOmittedGroups(
            new[] { new Row(peer, false), new Row(ghost, true) },
            Array.Empty<Guid>(),
            c => c.IsGroup,
            c => c.Id);
        Assert.Single(next);
        Assert.Equal(peer, next[0].Id);
    }

    [Fact]
    public void OmittedGroupIds_ListsGhostOnly()
    {
        var canonical = Guid.Parse("dcd7703a-1111-2222-3333-444444444444");
        var ghost = Guid.Parse("0506d4b3-3a74-4a84-9c8b-4687b6ca7ba9");
        var omitted = MessengerNdcGhostDrop.OmittedGroupIds(
            new[] { new Row(ghost, true), new Row(canonical, true) },
            new[] { canonical },
            c => c.IsGroup,
            c => c.Id);
        Assert.Equal(new[] { ghost }, omitted);
    }

    [Fact]
    public void IsSelectedGroupDropped_TrueWhenOmitted()
    {
        Assert.True(MessengerNdcGhostDrop.IsSelectedGroupDropped(
            Guid.Parse("0506d4b3-3a74-4a84-9c8b-4687b6ca7ba9"),
            selectedIsGroup: true,
            new[] { Guid.Parse("dcd7703a-1111-2222-3333-444444444444") }));
        Assert.False(MessengerNdcGhostDrop.IsSelectedGroupDropped(
            Guid.Parse("dcd7703a-1111-2222-3333-444444444444"),
            selectedIsGroup: true,
            new[] { Guid.Parse("dcd7703a-1111-2222-3333-444444444444") }));
        Assert.False(MessengerNdcGhostDrop.IsSelectedGroupDropped(
            Guid.Parse("a52b6095-7952-4535-90a1-ce8bdaf7f9c7"),
            selectedIsGroup: false,
            Array.Empty<Guid>()));
    }

    /// <summary>
    /// AT-NDC-1-DISK: plant ghost on disk → Prefer Api omit → shrunk contacts persist (CACHE1).
    /// </summary>
    [Fact]
    public void DiskContacts_AfterPreferApiOmit_DropsGhostGroupKey()
    {
        var owner = Guid.NewGuid();
        var peer = Guid.Parse("a52b6095-7952-4535-90a1-ce8bdaf7f9c7");
        var self = Guid.Parse("b62b6095-7952-4535-90a1-ce8bdaf7f9c8");
        var canonical = Guid.Parse("dcd7703a-1111-2222-3333-444444444444");
        var ghost = Guid.Parse("0506d4b3-3a74-4a84-9c8b-4687b6ca7ba9");

        _cache.SaveContactsAsap(owner, new[]
        {
            new MessengerDiskCache.CachedContact(self, "me", IsGroup: false),
            new MessengerDiskCache.CachedContact(peer, "Tina", IsGroup: false),
            new MessengerDiskCache.CachedContact(canonical, "live", IsGroup: true),
            new MessengerDiskCache.CachedContact(ghost, "ghost", IsGroup: true)
        });

        var planted = _cache.TryLoadContacts(owner);
        Assert.Contains(planted, c => c.Id == ghost && c.IsGroup);

        var afterOmit = MessengerNdcGhostDrop.DropOmittedGroups(
            planted,
            new[] { canonical },
            c => c.IsGroup,
            c => c.Id);

        Assert.DoesNotContain(afterOmit, c => c.Id == ghost);
        Assert.True(PreferOnlineUiCache.ShouldReplaceContactsCache(
            PreferOnlineUiCache.CountPeerContacts(afterOmit, c => c.IsGroup),
            PreferOnlineUiCache.CountPeerContacts(planted, c => c.IsGroup)));

        _cache.SaveContactsAsap(
            owner,
            afterOmit.Select(c => new MessengerDiskCache.CachedContact(c.Id, c.Name, c.IsGroup)));

        var disk = _cache.TryLoadContacts(owner);
        Assert.DoesNotContain(disk, c => c.Id == ghost);
        Assert.Contains(disk, c => c.Id == canonical && c.IsGroup);
        Assert.Contains(disk, c => c.Id == peer && !c.IsGroup);
        Assert.Equal(2, PreferOnlineUiCache.CountPeerContacts(disk, c => c.IsGroup));
    }

    /// <summary>AT-NDC-1-DISK leave path: Prefer Api leave drops group key from disk contacts.</summary>
    [Fact]
    public void DiskContacts_AfterLeave_DropsLeftGroupKey()
    {
        var owner = Guid.NewGuid();
        var peer = Guid.Parse("a52b6095-7952-4535-90a1-ce8bdaf7f9c7");
        var left = Guid.Parse("2fa629e7-aaaa-bbbb-cccc-dddddddddddd");

        _cache.SaveContactsAsap(owner, new[]
        {
            new MessengerDiskCache.CachedContact(peer, "Tina", IsGroup: false),
            new MessengerDiskCache.CachedContact(left, "left-group", IsGroup: true)
        });

        var existing = _cache.TryLoadContacts(owner);
        var afterLeave = existing.Where(c => !(c.IsGroup && c.Id == left)).ToList();
        Assert.True(PreferOnlineUiCache.ShouldReplaceContactsCache(
            PreferOnlineUiCache.CountPeerContacts(afterLeave, c => c.IsGroup),
            PreferOnlineUiCache.CountPeerContacts(existing, c => c.IsGroup)));

        _cache.SaveContactsAsap(
            owner,
            afterLeave.Select(c => new MessengerDiskCache.CachedContact(c.Id, c.Name, c.IsGroup)));

        var disk = _cache.TryLoadContacts(owner);
        Assert.DoesNotContain(disk, c => c.Id == left);
        Assert.Contains(disk, c => c.Id == peer && !c.IsGroup);
    }

    /// <summary>Tina thin-bag: fewer peers must not overwrite richer disk (peer guard stays).</summary>
    [Fact]
    public void DiskContacts_ThinPeerBag_DoesNotWipeTina()
    {
        var owner = Guid.NewGuid();
        var self = Guid.NewGuid();
        var tina = Guid.NewGuid();
        var ghost = Guid.Parse("0506d4b3-3a74-4a84-9c8b-4687b6ca7ba9");

        _cache.SaveContactsAsap(owner, new[]
        {
            new MessengerDiskCache.CachedContact(self, "me", IsGroup: false),
            new MessengerDiskCache.CachedContact(tina, "Tina", IsGroup: false),
            new MessengerDiskCache.CachedContact(ghost, "ghost", IsGroup: true)
        });

        var existing = _cache.TryLoadContacts(owner);
        var thinSelfOnly = new[] { new MessengerDiskCache.CachedContact(self, "me", IsGroup: false) };
        Assert.False(PreferOnlineUiCache.ShouldReplaceContactsCache(
            PreferOnlineUiCache.CountPeerContacts(thinSelfOnly, c => c.IsGroup),
            PreferOnlineUiCache.CountPeerContacts(existing, c => c.IsGroup)));
    }
}
