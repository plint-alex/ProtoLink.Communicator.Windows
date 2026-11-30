namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// NNT1 — Notes right/note-panel top navigation (EntityHeader) visibility.
/// Wide (≥700, tree + note): hide. Narrow (&lt;700, note-only): show.
/// Distinct from NNB1 Back semantics inside the header when it is shown.
/// </summary>
public static class NotesNotePanelTopNav
{
    /// <summary>
    /// Whether the note-panel EntityHeader chrome should paint.
    /// Compact layout means shell width &lt; <see cref="Views.NotesView.CompactBreakpoint"/>.
    /// </summary>
    public static bool ShouldShow(bool isCompactLayout) => isCompactLayout;
}
