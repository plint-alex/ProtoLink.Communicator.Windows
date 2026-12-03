namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// Decision NBS1 — never cancel a pending Notes debounce without flushing dirty/pending HTML first.
/// </summary>
public static class NotesBlurLeaveSave
{
    /// <summary>
    /// When the editor buffer is dirty or a debounced save is pending, leave paths must flush
    /// before <c>CancelPendingSave</c>. Cancel-only is forbidden in that case.
    /// </summary>
    public static bool MustFlushBeforeCancel(bool hasUnsavedWork) => hasUnsavedWork;

    /// <summary>
    /// Normalize placeholder-empty editor HTML the same way as in-place typing
    /// (<c>&lt;p&gt;&lt;br&gt;&lt;/p&gt;</c> / blank → empty body).
    /// </summary>
    public static string NormalizeHtmlForFlush(string? html)
    {
        if (string.IsNullOrEmpty(html))
            return string.Empty;
        var t = html.Trim();
        if (t == "<p><br></p>" || t == "<br>")
            return string.Empty;
        return html;
    }

    /// <summary>
    /// Whether a flush write is required for the leaving page path.
    /// </summary>
    public static bool ShouldWriteFlush(
        string? folderPath,
        string htmlNormalized,
        string htmlSyncedToDisk,
        bool hasPendingDebouncedSave)
    {
        if (string.IsNullOrEmpty(folderPath))
            return false;
        if (hasPendingDebouncedSave)
            return true;
        return !string.Equals(htmlNormalized, htmlSyncedToDisk, StringComparison.Ordinal);
    }
}
