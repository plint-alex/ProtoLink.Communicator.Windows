namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// NFR-API-MGC-LEAVE1 / NDC1 — Prefer Api self-leave path only.
/// SoftHide / DeleteEntity / Permission-as-leave / invent ParentIds are rejected for leave.
/// </summary>
public static class MessengerGroupLeavePreferApi
{
    public const string LeavePathFormat = "api/Messenger/groups/{0}/leave";

    public static string BuildLeavePath(Guid conversationGroupId)
    {
        if (conversationGroupId == Guid.Empty)
            throw new ArgumentException("conversationGroupId required", nameof(conversationGroupId));
        return string.Format(LeavePathFormat, conversationGroupId.ToString("D"));
    }

    /// <summary>Lasting leave must call Prefer Api; SoftHide-as-leave is forbidden (AT-NDC-5).</summary>
    public static bool IsSoftHideLeaveAllowed() => false;

    /// <summary>Lasting leave must not DeleteEntity GroupConversation / MessagesToGroup bag.</summary>
    public static bool IsDeleteEntityLeaveAllowed() => false;

    /// <summary>Clients must not invent ParentIds detach as lasting leave.</summary>
    public static bool IsClientParentIdsLeaveAllowed() => false;

    public static bool ShouldDropChatsRowAfterLeaveHttp(bool success) => success;
}
