namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>Account / share chrome strings shared with the web client (share-sheet-ux).</summary>
public static class ShareAccountStrings
{
    public static bool IsRussian(string? uiLanguage) =>
        !string.IsNullOrWhiteSpace(uiLanguage)
        && uiLanguage.Trim().StartsWith("ru", StringComparison.OrdinalIgnoreCase);

    public static string CopyMyIdLabel(string? uiLanguage) =>
        IsRussian(uiLanguage) ? "Скопировать мой ID" : "Copy my ID";

    public static string CopyMyIdHint(string? uiLanguage) =>
        IsRussian(uiLanguage)
            ? "Отправьте это тем, кто хочет дать вам доступ"
            : "Share this with people who want to give you access";

    public static string CopiedLabel(string? uiLanguage) =>
        IsRussian(uiLanguage) ? "Скопировано" : "Copied";

    /// <summary>Messenger: copy another contact’s user Guid (not own Copy my ID).</summary>
    public static string CopyContactIdLabel(string? uiLanguage) =>
        IsRussian(uiLanguage) ? "Скопировать ID контакта" : "Copy contact id";

    /// <summary>Messenger: open contact’s public user home in the browser.</summary>
    public static string ContactInformationLabel(string? uiLanguage) =>
        IsRussian(uiLanguage) ? "Информация о контакте" : "Contact information";

    /// <summary>Cloud / Notes: copy entity Guid (raw D), not the canonical URL.</summary>
    public static string CopyIdLabel(string? uiLanguage) =>
        IsRussian(uiLanguage) ? "Копировать id" : "Copy id";

    /// <summary>Messenger: copy lasting-message bubble body text (not Guid / Copy id).</summary>
    public static string CopyTextLabel(string? uiLanguage) =>
        IsRussian(uiLanguage) ? "Копировать текст" : "Copy text";

    /// <summary>M15 lasting-message menu — Edit (sender).</summary>
    public static string EditMessageLabel(string? uiLanguage) =>
        IsRussian(uiLanguage) ? "Редактировать" : "Edit";

    /// <summary>M15 lasting-message menu — Delete (sender).</summary>
    public static string DeleteMessageLabel(string? uiLanguage) =>
        IsRussian(uiLanguage) ? "Удалить" : "Delete";

    /// <summary>M15 muted bubble marker near time/ticks.</summary>
    public static string EditedMarkerLabel(string? uiLanguage) =>
        IsRussian(uiLanguage) ? "изменено" : "edited";

    /// <summary>M15 soft tombstone (≠ File removed).</summary>
    public static string MessageDeletedTombstone(string? uiLanguage) =>
        IsRussian(uiLanguage) ? "Сообщение удалено" : "Message deleted";

    /// <summary>M15 confirm before Prefer Api soft delete.</summary>
    public static string DeleteMessageConfirm(string? uiLanguage) =>
        IsRussian(uiLanguage) ? "Удалить это сообщение у всех?" : "Delete this message for everyone?";

    /// <summary>MRA1 on-demand readers detail menu (my group messages).</summary>
    public static string WhoReadLabel(string? uiLanguage) =>
        IsRussian(uiLanguage) ? "Кто прочитал" : "Who read";

    /// <summary>MRA1 readers detail title.</summary>
    public static string WhoReadTitle(string? uiLanguage) =>
        IsRussian(uiLanguage) ? "Прочитали" : "Read by";

    /// <summary>MRA1 empty readers detail.</summary>
    public static string NoOneHasReadYet(string? uiLanguage) =>
        IsRussian(uiLanguage) ? "Пока никто не прочитал" : "No one has read yet";

    /// <summary>D-format Guid for Add contact / Share paste / Cloud Copy id; null when unresolved.</summary>
    public static string? FormatUserIdForClipboard(Guid userId) =>
        userId == Guid.Empty ? null : userId.ToString("D");

    /// <summary>Entity Guid D for Cloud Copy id; same gate as <see cref="FormatUserIdForClipboard(Guid)"/>.</summary>
    public static string? FormatEntityIdForClipboard(Guid entityId) =>
        FormatUserIdForClipboard(entityId);

    /// <summary>Normalize a contact user id string to D-format; null when empty/invalid.</summary>
    public static string? FormatUserIdForClipboard(string? userId)
    {
        if (string.IsNullOrWhiteSpace(userId)) return null;
        return Guid.TryParse(userId.Trim(), out var id) ? FormatUserIdForClipboard(id) : null;
    }
}
