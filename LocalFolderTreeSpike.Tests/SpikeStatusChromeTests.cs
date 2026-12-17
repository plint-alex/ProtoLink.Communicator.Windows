using Xunit;

namespace LocalFolderTreeSpike.Tests;

public class SpikeStatusChromeTests
{
    [Fact]
    public void ResolveBase_unknown_children_is_Incomplete_gray_not_Mapped()
    {
        var chrome = SpikeStatusChrome.ResolveBase(
            isDirectory: true,
            childrenMetaKnown: false,
            cloudMetaKnown: false,
            bytePlan: BytePlanKind.None);

        Assert.Equal(SpikeChromeKind.Incomplete, chrome);
        Assert.Equal(SpikeStatusChrome.IncompleteArgb, SpikeStatusChrome.Argb(chrome));
        Assert.NotEqual(SpikeChromeKind.Mapped, chrome);
    }

    [Fact]
    public void ResolveBase_local_known_but_cloud_unknown_stays_Incomplete_never_green()
    {
        var chrome = SpikeStatusChrome.ResolveBase(
            isDirectory: true,
            childrenMetaKnown: true,
            cloudMetaKnown: false,
            bytePlan: BytePlanKind.None);

        Assert.Equal(SpikeChromeKind.Incomplete, chrome);
    }

    [Fact]
    public void ResolveBase_complete_match_is_Mapped_green()
    {
        var chrome = SpikeStatusChrome.ResolveBase(
            isDirectory: false,
            childrenMetaKnown: true,
            cloudMetaKnown: true,
            bytePlan: BytePlanKind.None);

        Assert.Equal(SpikeChromeKind.Mapped, chrome);
        Assert.Equal(SpikeStatusChrome.MappedArgb, SpikeStatusChrome.Argb(chrome));
    }

    [Fact]
    public void Rollup_Mapped_parent_with_Incomplete_kid_demotes_to_Incomplete()
    {
        var rolled = SpikeStatusChrome.Rollup(
            SpikeChromeKind.Mapped,
            new[] { SpikeChromeKind.Mapped, SpikeChromeKind.Incomplete });

        Assert.Equal(SpikeChromeKind.Incomplete, rolled);
    }

    [Fact]
    public void Rollup_Mapped_parent_with_debt_kid_demotes_to_MappedNotSynced()
    {
        var rolled = SpikeStatusChrome.Rollup(
            SpikeChromeKind.Mapped,
            new[] { SpikeChromeKind.Mapped, SpikeChromeKind.Local });

        Assert.Equal(SpikeChromeKind.MappedNotSynced, rolled);
    }

    [Fact]
    public void ApplyAll_does_not_invent_Mapped_green_when_Incomplete_descendant()
    {
        var root = @"D:\lfs1\root";
        var child = @"D:\lfs1\root\sub";
        var doc = new LocalSpikeStateDocument
        {
            RootPaths = { root },
            Items =
            {
                [root] = new LocalItemRecord
                {
                    FullPath = root,
                    Name = "root",
                    IsDirectory = true,
                    ChildrenMetaKnown = true,
                    CloudMetaKnown = true,
                    BytePlan = BytePlanKind.None,
                    Chrome = SpikeChromeKind.Mapped
                },
                [child] = new LocalItemRecord
                {
                    FullPath = child,
                    Name = "sub",
                    IsDirectory = true,
                    ChildrenMetaKnown = false,
                    CloudMetaKnown = false,
                    BytePlan = BytePlanKind.None,
                    Chrome = SpikeChromeKind.Incomplete
                }
            }
        };

        SpikeStatusChrome.ApplyAll(doc);

        Assert.Equal(SpikeChromeKind.Incomplete, doc.Items[child].Chrome);
        Assert.Equal(SpikeChromeKind.Incomplete, doc.Items[root].Chrome);
    }
}
