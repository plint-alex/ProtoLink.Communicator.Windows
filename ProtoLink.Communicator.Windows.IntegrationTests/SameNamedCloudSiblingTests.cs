using ProtoLink.Communicator.Windows.Services.Sync;
using Xunit;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

[Trait("Category", "Offline")]
public sealed class SameNamedCloudSiblingTests
{
    [Fact]
    public void PreferExisting_SameNameFile_ReusesNewest()
    {
        var parent = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
        var older = new RemoteEntryInfo
        {
            Id = Guid.Parse("11111111-1111-4111-8111-111111111111"),
            ParentId = parent,
            Name = "index.html",
            IsFolder = false,
            UpdateTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var newer = new RemoteEntryInfo
        {
            Id = Guid.Parse("22222222-2222-4222-8222-222222222222"),
            ParentId = parent,
            Name = "index.html",
            IsFolder = false,
            UpdateTime = new DateTime(2026, 11, 17, 0, 0, 0, DateTimeKind.Utc)
        };
        var other = new RemoteEntryInfo
        {
            Id = Guid.Parse("33333333-3333-4333-8333-333333333333"),
            ParentId = parent,
            Name = "readme.md",
            IsFolder = false,
            UpdateTime = DateTime.UtcNow
        };

        var pick = SameNamedCloudSibling.PreferExisting(
            parent, "index.html", isFolder: false, new[] { older, newer, other });

        Assert.NotNull(pick);
        Assert.Equal(newer.Id, pick!.Id);
    }

    [Fact]
    public void PreferExisting_SameNameFolder_Reuses()
    {
        var parent = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
        var folder = new RemoteEntryInfo
        {
            Id = Guid.Parse("44444444-4444-4444-8444-444444444444"),
            ParentId = parent,
            Name = "Agents",
            IsFolder = true,
            UpdateTime = DateTime.UtcNow
        };
        var fileTwin = new RemoteEntryInfo
        {
            Id = Guid.Parse("55555555-5555-4555-8555-555555555555"),
            ParentId = parent,
            Name = "Agents",
            IsFolder = false,
            UpdateTime = DateTime.UtcNow
        };

        var pick = SameNamedCloudSibling.PreferExisting(
            parent, "agents", isFolder: true, new[] { folder, fileTwin });

        Assert.NotNull(pick);
        Assert.Equal(folder.Id, pick!.Id);
        Assert.True(pick.IsFolder);
    }

    [Fact]
    public void PreferExisting_SkipsSyntheticFileName()
    {
        var parent = Guid.NewGuid();
        var id = Guid.Parse("66666666-6666-4666-8666-666666666666");
        var synthetic = new RemoteEntryInfo
        {
            Id = id,
            ParentId = parent,
            Name = $"file-{id:N}",
            IsFolder = false,
            UpdateTime = DateTime.UtcNow
        };

        var pick = SameNamedCloudSibling.PreferExisting(
            parent, $"file-{id:N}", isFolder: false, new[] { synthetic });

        Assert.Null(pick);
    }

    [Fact]
    public void PreferExisting_NoMatch_ReturnsNull()
    {
        var parent = Guid.NewGuid();
        var other = new RemoteEntryInfo
        {
            Id = Guid.NewGuid(),
            ParentId = parent,
            Name = "other.txt",
            IsFolder = false
        };

        Assert.Null(SameNamedCloudSibling.PreferExisting(
            parent, "index.html", isFolder: false, new[] { other }));
    }

    /// <summary>
    /// Same display name under a different parent must not match (flatten / wrong-parent class).
    /// </summary>
    [Fact]
    public void PreferExisting_IgnoresSameNameUnderDifferentParent()
    {
        var wantedParent = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var otherParent = Guid.Parse("22222222-2222-4222-8222-222222222222");
        var atRoot = new RemoteEntryInfo
        {
            Id = Guid.Parse("33333333-3333-4333-8333-333333333333"),
            ParentId = otherParent,
            Name = "docs",
            IsFolder = true,
            UpdateTime = DateTime.UtcNow
        };

        Assert.Null(SameNamedCloudSibling.PreferExisting(
            wantedParent, "docs", isFolder: true, new[] { atRoot }));
    }

    [Fact]
    public void DecideMatchBeforeCreate_PreferExisting_AdoptsWhenSafe()
    {
        var sibling = new RemoteEntryInfo
        {
            Id = Guid.Parse("77777777-7777-4777-8777-777777777777"),
            ParentId = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"),
            Name = "docs",
            IsFolder = true,
            UpdateTime = DateTime.UtcNow
        };

        Assert.Equal(
            SameNamedCloudSibling.MatchBeforeCreateDecision.Adopt,
            SameNamedCloudSibling.DecideMatchBeforeCreate(
                sibling, listingOk: true, wouldCollapseIfAdopted: false));
    }

    [Fact]
    public void DecideMatchBeforeCreate_PreferExisting_Collapse_RefusesBlindCreate()
    {
        var sibling = new RemoteEntryInfo
        {
            Id = Guid.Parse("88888888-8888-4888-8888-888888888888"),
            ParentId = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"),
            Name = "docs",
            IsFolder = true,
            UpdateTime = DateTime.UtcNow
        };

        // Regression: WouldCollapse used to null PreferExisting then AddEntity same name.
        Assert.Equal(
            SameNamedCloudSibling.MatchBeforeCreateDecision.Skip,
            SameNamedCloudSibling.DecideMatchBeforeCreate(
                sibling, listingOk: true, wouldCollapseIfAdopted: true));
    }

    [Fact]
    public void DecideMatchBeforeCreate_ListingFailed_RefusesBlindCreate()
    {
        Assert.Equal(
            SameNamedCloudSibling.MatchBeforeCreateDecision.Skip,
            SameNamedCloudSibling.DecideMatchBeforeCreate(
                preferExisting: null, listingOk: false, wouldCollapseIfAdopted: false));
    }

    [Fact]
    public void DecideMatchBeforeCreate_AbsentAndListingOk_AllowsCreate()
    {
        Assert.Equal(
            SameNamedCloudSibling.MatchBeforeCreateDecision.Create,
            SameNamedCloudSibling.DecideMatchBeforeCreate(
                preferExisting: null, listingOk: true, wouldCollapseIfAdopted: false));
    }
}
