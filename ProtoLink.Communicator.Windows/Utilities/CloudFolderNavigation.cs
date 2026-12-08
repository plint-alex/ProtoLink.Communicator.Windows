using System.IO;
using System.Windows.Threading;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Services;

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// Cloud folder change-then-wait helpers (#cloud-folder-responsiveness / #ui-change-then-wait).
/// Chrome/selection must update before GetEntities, sync-meta, or local-tree size walks.
/// </summary>
public static class CloudFolderNavigation
{
    /// <summary>Same priority as <see cref="ShellTabActivation.AfterChromePaint"/>.</summary>
    public static DispatcherPriority AfterChromePaint { get; } = ShellTabActivation.AfterChromePaint;

    /// <summary>
    /// Walk flat tree rows (depth order) back from <paramref name="selectedId"/> to the tree root.
    /// Empty when the id is not in the rows.
    /// </summary>
    public static IReadOnlyList<(Guid Id, string Name)> BuildAncestorTrail(
        IReadOnlyList<(Guid Id, string Name, int Depth)> rows,
        Guid selectedId)
    {
        if (rows == null || rows.Count == 0) return Array.Empty<(Guid, string)>();

        var idx = -1;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Id == selectedId)
            {
                idx = i;
                break;
            }
        }

        if (idx < 0) return Array.Empty<(Guid, string)>();

        var trail = new List<(Guid Id, string Name)>();
        var depth = rows[idx].Depth;
        trail.Add((rows[idx].Id, rows[idx].Name));
        for (var i = idx - 1; i >= 0 && depth > 0; i--)
        {
            if (rows[i].Depth != depth - 1) continue;
            trail.Insert(0, (rows[i].Id, rows[i].Name));
            depth--;
        }

        return trail;
    }

    /// <summary>
    /// CNT1 / AT-CE4: Up is parent navigation (not Back/history). Folders need ≥2 crumbs;
    /// files need ≥1 (Up opens the containing folder).
    /// </summary>
    public static bool CanNavigateParent(bool isFile, int breadcrumbCount)
        => isFile ? breadcrumbCount >= 1 : breadcrumbCount >= 2;

    /// <summary>
    /// CBR1: omit canonical My Cloud from the path-strip display. Internal trail stays intact;
    /// returned entries keep absolute <see cref="CloudBreadcrumbEntry.Index"/> for navigation.
    /// SWM / SBM / Recent virtual heads are not My Cloud and stay painted.
    /// </summary>
    public static IReadOnlyList<CloudBreadcrumbEntry> ForPathStrip(
        IReadOnlyList<CloudBreadcrumbEntry> fullTrail,
        Guid myCloudRootId)
    {
        if (fullTrail == null || fullTrail.Count == 0)
            return Array.Empty<CloudBreadcrumbEntry>();

        var start = IsMyCloudPathStripHead(fullTrail[0], myCloudRootId) ? 1 : 0;
        if (start >= fullTrail.Count)
            return Array.Empty<CloudBreadcrumbEntry>();

        var strip = new List<CloudBreadcrumbEntry>(fullTrail.Count - start);
        for (var i = start; i < fullTrail.Count; i++)
        {
            var src = fullTrail[i];
            // CSF1: never lasting folder-{guid} / bare Guid crumb text (keep crumb for nav Index).
            strip.Add(new CloudBreadcrumbEntry
            {
                Index = src.Index >= 0 ? src.Index : i,
                Id = src.Id,
                Name = CloudInteractiveListing.SanitizeFolderUiName(src.Id, src.Name),
                IsLeading = strip.Count == 0
            });
        }

        return strip;
    }

    /// <summary>
    /// CIT1: Entity/info header title — empty when the open entity is canonical My Cloud root.
    /// Nested folders/files and SWM/SBM/Recent keep their names. Display omit only.
    /// CSF1: never lasting <c>folder-{guid}</c> / bare Guid title — short non-guid placeholder.
    /// </summary>
    public static string ForEntityHeaderTitle(
        Guid entityId,
        string? name,
        Guid myCloudRootId)
    {
        if (IsCanonicalMyCloudEntity(entityId, name, myCloudRootId))
            return string.Empty;
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;
        return CloudInteractiveListing.SanitizeFolderUiName(entityId, name);
    }

    /// <summary>
    /// True when the head crumb is canonical My Cloud (by id, or EN/RU label when id unknown).
    /// </summary>
    public static bool IsMyCloudPathStripHead(
        CloudBreadcrumbEntry head,
        Guid myCloudRootId)
    {
        if (head == null) return false;
        return IsCanonicalMyCloudEntity(head.Id, head.Name, myCloudRootId);
    }

    /// <summary>
    /// Canonical private Cloud root by known id, else EN/RU My Cloud label when id unresolved.
    /// Shared by CBR1 path-strip and CIT1 Entity/info title omit.
    /// </summary>
    public static bool IsCanonicalMyCloudEntity(
        Guid entityId,
        string? name,
        Guid myCloudRootId)
    {
        if (myCloudRootId != Guid.Empty)
            return entityId == myCloudRootId;
        return IsCanonicalMyCloudLabel(name);
    }

    /// <summary>Canonical My Cloud display labels (EN / RU) used when root id is unresolved.</summary>
    public static bool IsCanonicalMyCloudLabel(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return name.Equals("My Cloud", StringComparison.OrdinalIgnoreCase)
               || name.Equals("Моё облако", StringComparison.Ordinal);
    }

    /// <summary>
    /// Prefix existing breadcrumb crumbs that sit above the tree root, then append the tree trail
    /// (which starts at the tree root).
    /// </summary>
    public static IReadOnlyList<(Guid Id, string Name)> ComposeBreadcrumb(
        IReadOnlyList<(Guid Id, string Name)> existingCrumbs,
        IReadOnlyList<(Guid Id, string Name)> treeAncestorsToSelected)
    {
        if (treeAncestorsToSelected == null || treeAncestorsToSelected.Count == 0)
            return existingCrumbs?.ToList() ?? new List<(Guid, string)>();

        var treeRoot = treeAncestorsToSelected[0].Id;
        var prefix = new List<(Guid Id, string Name)>();
        if (existingCrumbs != null)
        {
            foreach (var c in existingCrumbs)
            {
                if (c.Id == treeRoot) break;
                prefix.Add(c);
            }
        }

        prefix.AddRange(treeAncestorsToSelected);
        return prefix;
    }

    /// <summary>
    /// Sum bytes under a mapped local folder. Must not run on the UI thread for large trees.
    /// </summary>
    public static long SumLocalBytes(string localPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        return Directory.EnumerateFiles(localPath, "*", SearchOption.AllDirectories)
            .Sum(f => new FileInfo(f).Length);
    }
}
