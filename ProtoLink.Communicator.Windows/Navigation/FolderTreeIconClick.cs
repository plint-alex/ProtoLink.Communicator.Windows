namespace ProtoLink.Communicator.Windows.Navigation;

/// <summary>
/// FIC1: Folders-tree hit → ToggleExpand vs Open.
/// Composite folder/status icon toggles when the row can expand; otherwise opens (leaves).
/// Chevron always toggles; name/body always opens.
/// </summary>
public static class FolderTreeIconClick
{
    public enum Target
    {
        ExpandChevron,
        CompositeIcon,
        NameOrBody
    }

    public enum Intent
    {
        ToggleExpand,
        Open
    }

    /// <param name="showExpandAffordance">
    /// True when the row shows ▸/▾ (CanExpand or IsLoading) or is already expanded.
    /// </param>
    public static Intent Resolve(Target target, bool showExpandAffordance) =>
        target switch
        {
            Target.ExpandChevron => Intent.ToggleExpand,
            Target.CompositeIcon => showExpandAffordance ? Intent.ToggleExpand : Intent.Open,
            _ => Intent.Open
        };
}
