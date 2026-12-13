namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// NER1 — never paint quiet Notes-ready chrome. Notes are always local-ready offline
/// (same spirit as MLS4/CSB3 hide-Ready for Messenger/Cloud).
/// </summary>
public static class NotesQuietReadyStatus
{
    public const string LegacyNotesEditorReady = "Notes editor ready";

    public static bool IsQuiet(string? statusText)
    {
        if (string.IsNullOrWhiteSpace(statusText))
            return true;
        var t = statusText.Trim();
        if (string.Equals(t, "Ready", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(t, LegacyNotesEditorReady, StringComparison.OrdinalIgnoreCase))
            return true;
        // Human phrasing variants ("Notes either ready", "Notes ready", …).
        if (t.Contains("Notes", StringComparison.OrdinalIgnoreCase)
            && t.Contains("ready", StringComparison.OrdinalIgnoreCase)
            && t.Length <= 40)
            return true;
        return false;
    }
}
