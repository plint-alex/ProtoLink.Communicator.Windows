namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>RU/EN labels for E6 Map wizard / QSL1 Add-local / hub CTAs / Notes nudge.</summary>
public static class MapLocalFolderStrings
{
    public static bool IsRussian(string? uiLanguage) => ShareAccountStrings.IsRussian(uiLanguage);

    /// <summary>QSL1: primary Quick store Add — local-only root (no Cloud / Sync).</summary>
    public static string AddLocalOnlyCta(string? lang) =>
        IsRussian(lang) ? "Добавить локальную папку…" : "Add local folder…";

    public static string AddLocalOnlyAutomationName(string? lang) =>
        IsRussian(lang) ? "Добавить локальную папку" : "Add local folder";

    public static string PickLocalOnlyTitle(string? lang) =>
        IsRussian(lang) ? "Выберите локальную папку" : "Select local folder";

    public static string AddLocalOnlyStatus(string? lang, string path) =>
        IsRussian(lang) ? $"Добавлена локальная папка: {path}" : $"Added local folder: {path}";

    /// <summary>E6 Map hub CTA — explicit Map to Cloud (not QSL1 Add).</summary>
    public static string HubCta(string? lang) =>
        IsRussian(lang) ? "Добавить локальную папку в облако…" : "Add local folder to Cloud…";

    public static string HubCtaAutomationName(string? lang) =>
        IsRussian(lang) ? "Добавить локальную папку в облако" : "Add local folder to Cloud";

    public static string MapThisFolder(string? lang) =>
        IsRussian(lang)
            ? "Сопоставить эту папку облака с локальной…"
            : "Map this Cloud folder to a local folder…";

    public static string NotesNudgeText(string? lang) =>
        IsRussian(lang)
            ? "Ещё не в облаке — добавить эту папку в Cloud…"
            : "Not in Cloud yet — Add this folder to Cloud…";

    public static string WizardTitle(string? lang) =>
        IsRussian(lang) ? "Локальная папка → Cloud" : "Local folder → Cloud";

    public static string LocalFolderLabel(string? lang) =>
        IsRussian(lang) ? "Локальная папка" : "Local folder";

    public static string ChangeFolder(string? lang) =>
        IsRussian(lang) ? "Изменить…" : "Change…";

    public static string DestinationLabel(string? lang) =>
        IsRussian(lang) ? "Папка в Cloud" : "Cloud destination";

    public static string CreateNewOption(string? lang) =>
        IsRussian(lang) ? "Создать новую папку" : "Create new Cloud folder";

    public static string PickExistingOption(string? lang) =>
        IsRussian(lang) ? "Выбрать существующую" : "Pick existing unmapped folder";

    public static string FolderNameLabel(string? lang) =>
        IsRussian(lang) ? "Имя папки" : "Folder name";

    public static string ConfirmWarn(string? lang) =>
        IsRussian(lang)
            ? "Первая синхронизация сверит обе стороны. Конфликты решаются через «Загрузить всё» / «Скачать всё»."
            : "First sync reconciles both sides. Conflicts may need Upload all / Download all.";

    public static string Confirm(string? lang) =>
        IsRussian(lang) ? "Сопоставить и синхронизировать" : "Map and sync";

    public static string Cancel(string? lang) =>
        IsRussian(lang) ? "Отмена" : "Cancel";

    public static string PickLocalTitle(string? lang) =>
        IsRussian(lang) ? "Выберите локальную папку" : "Select local folder to add";

    public static string LocalMissing(string? lang) =>
        IsRussian(lang)
            ? "Папка не найдена или недоступна."
            : "Folder does not exist or is not accessible.";

    public static string NoUnmappedFolders(string? lang) =>
        IsRussian(lang)
            ? "Нет незамапленных папок здесь. Создайте новую."
            : "No unmapped folders here. Create a new one.";

    public static string RefuseMapTitle(string? lang) =>
        IsRussian(lang) ? "Нельзя сопоставить с CloudRoot" : "Cannot map onto Cloud root";

    public static string RefuseMapOntoCloudRoot(string? lang) =>
        IsRussian(lang)
            ? "Сопоставляйте локальную папку с обычной папкой Cloud (под «Моё облако»), а не с самим CloudRoot. Создайте папку или выберите существующую."
            : "Map a local folder to a normal Cloud folder under My Cloud — not onto CloudRoot itself. Create a folder or pick an existing one.";

    public static string RefuseNotesRootOntoCloudRoot(string? lang) =>
        IsRussian(lang)
            ? "Корень Notes нельзя сопоставить со вторым/корневым CloudRoot (это перегружает список Cloud). Используйте «Добавить локальную папку в облако…» и создайте папку под «Моё облако»."
            : "Do not map Notes root onto a CloudRoot (including a second Drive-style root) — that starves Cloud listings. Use “Add local folder to Cloud…” and create a folder under My Cloud.";

    public static string WizardParentMissing(string? lang) =>
        IsRussian(lang)
            ? "Не удалось определить «Моё облако». Обновите Cloud и попробуйте снова."
            : "Could not resolve My Cloud. Refresh Cloud and try again.";

    public static string WizardOpening(string? lang) =>
        IsRussian(lang) ? "Открытие мастера сопоставления…" : "Opening map wizard…";

    public static string WizardOpenFailed(string? lang) =>
        IsRussian(lang)
            ? "Не удалось открыть мастер «Локальная папка → Cloud». См. подробности в Cloud."
            : "Could not open the Local folder → Cloud wizard. See Cloud details.";

    public static string WizardMapPersistFailed(string? lang) =>
        IsRussian(lang)
            ? "Папка в Cloud создана, но сопоставление не сохранилось. Повторите «Добавить локальную папку в облако…» или Map на этой папке."
            : "Cloud folder was created, but the mapping was not saved. Retry Add local folder to Cloud… or Map on this folder.";
}
