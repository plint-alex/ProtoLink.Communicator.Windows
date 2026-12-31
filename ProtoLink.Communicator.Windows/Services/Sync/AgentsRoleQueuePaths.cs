using System.IO;

namespace ProtoLink.Communicator.Windows.Services.Sync;

/// <summary>
/// MSC3 (2026-12-18): mapped Sync / AutoPush / Force Upload upload every local path
/// including Agents <c>roles/**</c> and inbox/outbox. Upload skip is not a lasting rule.
/// Force-prune wipe protect stays: empty/stub inventory must not delete local Agents.
/// Force Download may still skip mkdir of task/ask shells (throughput).
/// Incident 2026-12-04: empty Soft Ready / stub inventory wiped AgentsRoot — Force prune and
/// Sync ApplyRemote.Removed protect the <strong>entire</strong> Agents tree (docs/output too),
/// not only role/mailbox queues (Android <c>isUnderAgentsTree</c> parity).
/// </summary>
internal static class AgentsRoleQueuePaths
{
    /// <summary>Open queues AgentTeam mutates live + done (Force throughput).</summary>
    private static readonly string[] ForceExcludedQueues = { "todo", "progress", "hold", "done" };

    /// <summary>Structural human mailboxes under Agents (ADR inbox-outbox-todo-done-only).</summary>
    private static readonly string[] MailboxRoots = { "inbox", "outbox" };

    /// <summary>Only todo+done under inbox/outbox — no progress/hold.</summary>
    private static readonly string[] MailboxExcludedQueues = { "todo", "done" };

    /// <summary>
    /// Skip destructive Force prune for the whole Agents tree, excluded-queue paths,
    /// and any directory that contains such a queue on disk (e.g. <c>Protolink.ru</c>).
    /// </summary>
    public static bool IsForcePruneProtected(string relativePath, string? localRootFullPath = null)
    {
        if (IsUnderAgentsTree(relativePath))
            return true;
        if (MatchesOpenQueueOrAgentsRolesAncestor(relativePath))
            return true;

        if (string.IsNullOrEmpty(localRootFullPath))
            return false;

        var full = ToFull(localRootFullPath, relativePath);
        if (!Directory.Exists(full))
            return false;

        return DirectoryContainsAgentsExcludedQueue(full);
    }

    /// <summary>
    /// True when <paramref name="relativePath"/> is under any <c>Agents</c> segment
    /// (including <c>Agents/docs</c>, <c>Agents/output</c> — not only queues).
    /// Android <c>isUnderAgentsTree</c> parity; Soft Ready empty-inventory wipe class 2026-12-04.
    /// </summary>
    public static bool IsUnderAgentsTree(string relativePath)
    {
        var parts = SyncPathUtil.Normalize(relativePath)
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Any(p => p.Equals("Agents", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Skip mkdir-only Force materialize for task/ask shells under role or mailbox queues
    /// (<c>…/Agents/roles/&lt;role&gt;/todo|…/&lt;task&gt;</c>,
    /// <c>…/Agents/inbox|outbox/todo|done/&lt;ask&gt;</c>).
    /// </summary>
    public static bool ShouldSkipFolderMaterialize(string relativePath)
    {
        var parts = SyncPathUtil.Normalize(relativePath)
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            if (!parts[i].Equals("Agents", StringComparison.OrdinalIgnoreCase))
                continue;

            if (i + 1 >= parts.Length)
                continue;

            if (parts[i + 1].Equals("roles", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 3 >= parts.Length)
                    return false;
                if (!IsForceExcludedQueue(parts[i + 3]))
                    return false;
                // Under the queue folder (task shell or deeper) — not the queue folder itself.
                return parts.Length >= i + 5;
            }

            if (IsMailboxRoot(parts[i + 1]))
            {
                if (i + 2 >= parts.Length)
                    return false;
                if (!IsMailboxExcludedQueue(parts[i + 2]))
                    return false;
                // Under the mailbox queue (ask shell or deeper).
                return parts.Length >= i + 4;
            }
        }

        return false;
    }

    /// <summary>
    /// Task/ask shell under a role queue or mailbox queue
    /// (<c>…/roles/&lt;role&gt;/todo|progress|hold|done/&lt;leaf&gt;</c>,
    /// <c>…/inbox|outbox/todo|done/&lt;leaf&gt;</c>). Descendants return false.
    /// </summary>
    public static bool TryParseQueueTaskFolder(
        string relativePath,
        out string scopeKey,
        out string queue,
        out string leaf)
    {
        scopeKey = "";
        queue = "";
        leaf = "";
        var parts = SyncPathUtil.Normalize(relativePath)
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            if (!parts[i].Equals("Agents", StringComparison.OrdinalIgnoreCase))
                continue;

            if (i + 4 < parts.Length
                && parts[i + 1].Equals("roles", StringComparison.OrdinalIgnoreCase)
                && IsForceExcludedQueue(parts[i + 3])
                && parts.Length == i + 5)
            {
                scopeKey = "roles/" + parts[i + 2];
                queue = parts[i + 3];
                leaf = parts[i + 4];
                return true;
            }

            if (i + 3 < parts.Length
                && IsMailboxRoot(parts[i + 1])
                && IsMailboxExcludedQueue(parts[i + 2])
                && parts.Length == i + 4)
            {
                scopeKey = parts[i + 1];
                queue = parts[i + 2];
                leaf = parts[i + 3];
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True for paths inside a queue task/ask folder (evidence, live-api, extra files),
    /// not the task folder itself. AutoPush must upload these before planting new queue children.
    /// </summary>
    public static bool IsNestedUnderQueueTask(string relativePath)
    {
        if (!TryGetQueueTaskPrefix(relativePath, out var prefix, out _, out _))
            return false;
        var path = SyncPathUtil.Normalize(relativePath);
        return path.Length > prefix.Length;
    }

    /// <summary>
    /// Queue-task shell or a path inside it. Large-map leftover bind before the Cloud walk
    /// covers these trees only, not leftover <c>bin/**</c> / <c>obj/**</c> native uploads.
    /// </summary>
    public static bool IsQueueTaskWork(string relativePath)
    {
        return TryParseQueueTaskFolder(relativePath, out _, out _, out _)
               || IsNestedUnderQueueTask(relativePath);
    }

    /// <summary>
    /// Build output under a leftover task. Large-map leftover bind defers these file
    /// uploads to FileBytes so native AddFile cannot stall the CloudMeta walk.
    /// </summary>
    public static bool IsDeferredLeftoverBuildOutput(string relativePath)
    {
        var path = "/" + SyncPathUtil.Normalize(relativePath) + "/";
        return path.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
               || path.Contains("/obj/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Same role/mailbox + leaf under a (possibly different) queue.</summary>
    public static bool SameQueueTaskLeaf(string leftPath, string rightPath)
    {
        if (!TryParseQueueTaskFolder(leftPath, out var leftScope, out _, out var leftLeaf))
            return false;
        if (!TryParseQueueTaskFolder(rightPath, out var rightScope, out _, out var rightLeaf))
            return false;
        return leftScope.Equals(rightScope, StringComparison.Ordinal)
               && leftLeaf.Equals(rightLeaf, StringComparison.Ordinal);
    }

    /// <summary>
    /// Local queue move: the same task/ask leaf already exists under a sibling queue.
    /// Ordinary Sync must not rematerialize the old Cloud queue path.
    /// </summary>
    public static bool LocalSiblingQueueLeafExists(string localRootFullPath, string relativePath)
    {
        if (string.IsNullOrEmpty(localRootFullPath))
            return false;
        if (!TryGetQueueTaskPrefix(relativePath, out var prefix, out var scopeKey, out var leaf))
            return false;

        var queues = scopeKey.StartsWith("roles/", StringComparison.Ordinal)
            ? ForceExcludedQueues
            : MailboxExcludedQueues;
        foreach (var queue in queues)
        {
            var sibling = ReplaceQueueInPrefix(prefix, queue);
            if (sibling.Equals(prefix, StringComparison.Ordinal))
                continue;
            var full = ToFull(localRootFullPath, sibling);
            if (Directory.Exists(full))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Local queue-task / ask folders under map-root <c>Agents</c> and one-level
    /// disposable nests (<c>*/Agents</c>). Heal uses this so leftover dest rows
    /// rebind without a full mapped-tree snapshot.
    /// </summary>
    public static IReadOnlyList<string> EnumerateLocalQueueTaskFolders(string localRootFullPath)
    {
        var found = new List<string>();
        if (string.IsNullOrEmpty(localRootFullPath) || !Directory.Exists(localRootFullPath))
            return found;

        try
        {
            CollectQueueTaskFolders(localRootFullPath, "", found);
            foreach (var child in Directory.EnumerateDirectories(localRootFullPath))
            {
                var name = Path.GetFileName(child);
                if (string.IsNullOrEmpty(name)
                    || name.Equals("Agents", StringComparison.OrdinalIgnoreCase))
                    continue;
                CollectQueueTaskFolders(child, name, found);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Soft-fail: keep whatever was listed (NFR-SYNC-1).
        }

        return found;
    }

    /// <summary>
    /// Unique on-disk sibling queue path for a moved task/ask leaf, or null when
    /// none or more than one sibling exists.
    /// </summary>
    public static string? TryFindLocalSiblingQueueLeafPath(string localRootFullPath, string relativePath)
    {
        if (string.IsNullOrEmpty(localRootFullPath))
            return null;
        if (!TryGetQueueTaskPrefix(relativePath, out var prefix, out var scopeKey, out _))
            return null;

        var queues = scopeKey.StartsWith("roles/", StringComparison.Ordinal)
            ? ForceExcludedQueues
            : MailboxExcludedQueues;
        string? found = null;
        foreach (var queue in queues)
        {
            var sibling = ReplaceQueueInPrefix(prefix, queue);
            if (sibling.Equals(prefix, StringComparison.Ordinal))
                continue;
            var full = ToFull(localRootFullPath, sibling);
            if (!Directory.Exists(full))
                continue;
            if (found != null)
                return null;
            found = sibling;
        }

        return found;
    }

    /// <summary>
    /// MSC3: ordinary Sync / AutoPush / Force Upload do not skip mapped paths.
    /// Matcher kept so tests and leftover callers can assert upload-skip is off.
    /// </summary>
    public static bool ShouldSkipLocalPush(string relativePath)
    {
        _ = relativePath;
        return false;
    }

    /// <summary>
    /// True for Agents ancestors, the entire <c>…/Agents/roles/**</c> tree (queues +
    /// instructions/_shared — not only open queues), or mailbox queues
    /// (<c>…/Agents/inbox|outbox/{todo,done}</c>) and their descendants.
    /// </summary>
    internal static bool MatchesOpenQueueOrAgentsRolesAncestor(string relativePath)
    {
        var parts = SyncPathUtil.Normalize(relativePath)
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            if (!parts[i].Equals("Agents", StringComparison.OrdinalIgnoreCase))
                continue;
            if (i + 1 >= parts.Length)
                return true;

            if (parts[i + 1].Equals("roles", StringComparison.OrdinalIgnoreCase))
            {
                // Agents/roles and ALL descendants (queues, instructions, _shared, …).
                // Role parents were already excluded while same-named leaves like
                // …/roles/<role>/instructions leaked into ApplyLocal, hoisted under the map
                // root, and SameNamedCloudSibling collapsed RemoteIds (tip 1.1.26 Soft Ready).
                return true;
            }

            if (IsMailboxRoot(parts[i + 1]))
            {
                if (i + 2 >= parts.Length)
                    return true;
                return IsMailboxExcludedQueue(parts[i + 2]);
            }
        }

        return false;
    }

    private static bool IsForceExcludedQueue(string name) =>
        ForceExcludedQueues.Any(q => q.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static bool IsMailboxRoot(string name) =>
        MailboxRoots.Any(m => m.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static bool IsMailboxExcludedQueue(string name) =>
        MailboxExcludedQueues.Any(q => q.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static bool DirectoryContainsAgentsExcludedQueue(string fullDir)
    {
        try
        {
            foreach (var agentsDir in Directory.EnumerateDirectories(
                         fullDir, "Agents", SearchOption.AllDirectories))
            {
                var rolesDir = Path.Combine(agentsDir, "roles");
                if (Directory.Exists(rolesDir))
                {
                    foreach (var roleDir in Directory.EnumerateDirectories(rolesDir))
                    {
                        foreach (var queue in ForceExcludedQueues)
                        {
                            if (Directory.Exists(Path.Combine(roleDir, queue)))
                                return true;
                        }
                    }
                }

                foreach (var mailbox in MailboxRoots)
                {
                    var mailboxDir = Path.Combine(agentsDir, mailbox);
                    if (!Directory.Exists(mailboxDir))
                        continue;
                    // Structural mailbox root itself is prune-protected (incident 2026-11-21).
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Soft-fail: prefer keep over wipe when we cannot inspect (NFR-SYNC-1).
            return true;
        }

        return false;
    }

    private static bool TryGetQueueTaskPrefix(
        string relativePath,
        out string prefix,
        out string scopeKey,
        out string leaf)
    {
        prefix = "";
        scopeKey = "";
        leaf = "";
        var parts = SyncPathUtil.Normalize(relativePath)
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            if (!parts[i].Equals("Agents", StringComparison.OrdinalIgnoreCase))
                continue;

            if (i + 4 < parts.Length
                && parts[i + 1].Equals("roles", StringComparison.OrdinalIgnoreCase)
                && IsForceExcludedQueue(parts[i + 3]))
            {
                prefix = string.Join('/', parts.Take(i + 5));
                scopeKey = "roles/" + parts[i + 2];
                leaf = parts[i + 4];
                return true;
            }

            if (i + 3 < parts.Length
                && IsMailboxRoot(parts[i + 1])
                && IsMailboxExcludedQueue(parts[i + 2]))
            {
                prefix = string.Join('/', parts.Take(i + 4));
                scopeKey = parts[i + 1];
                leaf = parts[i + 3];
                return true;
            }
        }

        return false;
    }

    private static string ReplaceQueueInPrefix(string prefix, string newQueue)
    {
        var parts = prefix.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            return prefix;
        parts[^2] = newQueue;
        return string.Join('/', parts);
    }

    private static void CollectQueueTaskFolders(
        string scanRootFullPath,
        string scanRootRelative,
        List<string> found)
    {
        var agentsFull = Path.Combine(scanRootFullPath, "Agents");
        if (!Directory.Exists(agentsFull))
            return;

        var agentsRel = string.IsNullOrEmpty(scanRootRelative)
            ? "Agents"
            : scanRootRelative + "/Agents";
        CollectRoleQueueLeaves(Path.Combine(agentsFull, "roles"), agentsRel + "/roles", found);
        foreach (var mailbox in MailboxRoots)
            CollectMailboxQueueLeaves(Path.Combine(agentsFull, mailbox), agentsRel + "/" + mailbox, found);
    }

    private static void CollectRoleQueueLeaves(string rolesFull, string rolesRel, List<string> found)
    {
        if (!Directory.Exists(rolesFull))
            return;
        foreach (var roleDir in Directory.EnumerateDirectories(rolesFull))
        {
            var role = Path.GetFileName(roleDir);
            if (string.IsNullOrEmpty(role))
                continue;
            foreach (var queue in ForceExcludedQueues)
                CollectLeafFolders(Path.Combine(roleDir, queue), rolesRel + "/" + role + "/" + queue, found);
        }
    }

    private static void CollectMailboxQueueLeaves(string mailboxFull, string mailboxRel, List<string> found)
    {
        if (!Directory.Exists(mailboxFull))
            return;
        foreach (var queue in MailboxExcludedQueues)
            CollectLeafFolders(Path.Combine(mailboxFull, queue), mailboxRel + "/" + queue, found);
    }

    private static void CollectLeafFolders(string queueFull, string queueRel, List<string> found)
    {
        if (!Directory.Exists(queueFull))
            return;
        foreach (var leafDir in Directory.EnumerateDirectories(queueFull))
        {
            var leaf = Path.GetFileName(leafDir);
            if (string.IsNullOrEmpty(leaf)
                || leaf.Equals("index.html", StringComparison.OrdinalIgnoreCase))
                continue;
            found.Add(SyncPathUtil.Normalize(queueRel + "/" + leaf));
        }
    }

    private static string ToFull(string localRoot, string relativePath)
    {
        var norm = SyncPathUtil.Normalize(relativePath);
        if (string.IsNullOrEmpty(norm))
            return localRoot;
        return Path.Combine(
            localRoot,
            norm.Replace('/', Path.DirectorySeparatorChar));
    }
}
