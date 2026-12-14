using ProtoLink.Communicator.Windows.Services;
using Media = System.Windows.Media;

namespace ProtoLink.Communicator.Windows.ViewModels;

public sealed class CloudFolderTreeRowViewModel : ViewModelBase
{
    private Guid _id;
    private string _name = string.Empty;
    private int _depth;
    private bool _isSelected;
    private bool _isExpanded;
    private bool _canExpand;
    private bool _isLoading;
    private CloudInteractiveListing.CloudPresenceKind _presence =
        CloudInteractiveListing.CloudPresenceKind.Unknown;
    private bool _underSyncMap;

    public Guid Id
    {
        get => _id;
        set { if (_id == value) return; _id = value; OnPropertyChanged(); }
    }

    public string Name
    {
        get => _name;
        set { if (_name == value) return; _name = value; OnPropertyChanged(); }
    }

    public int Depth
    {
        get => _depth;
        set
        {
            if (_depth == value) return;
            _depth = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IndentMargin));
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected == value) return; _isSelected = value; OnPropertyChanged(); }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ExpandGlyph));
        }
    }

    public bool CanExpand
    {
        get => _canExpand;
        set
        {
            if (_canExpand == value) return;
            _canExpand = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ExpandGlyph));
            OnPropertyChanged(nameof(ShowExpandAffordance));
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        set
        {
            if (_isLoading == value) return;
            _isLoading = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ExpandGlyph));
            OnPropertyChanged(nameof(ShowExpandAffordance));
        }
    }

    /// <summary>CML1/CTV1 raw presence (QSL1 LocalOnly / unmapped CloudOnly / mapped union).</summary>
    public CloudInteractiveListing.CloudPresenceKind Presence
    {
        get => _presence;
        set
        {
            if (_presence == value) return;
            _presence = value;
            OnPropertyChanged();
            NotifyFolderTreeChromeChanged();
        }
    }

    /// <summary>FPI1: true when this row is a SyncMapping root or under a mapped union.</summary>
    public bool UnderSyncMap
    {
        get => _underSyncMap;
        set
        {
            if (_underSyncMap == value) return;
            _underSyncMap = value;
            OnPropertyChanged();
            NotifyFolderTreeChromeChanged();
        }
    }

    public CloudInteractiveListing.FolderTreeChromeKind FolderTreeChrome =>
        CloudInteractiveListing.ResolveFolderTreeChrome(Presence, UnderSyncMap);

    /// <summary>FPI1 Folders-tree tooltip (Local / Cloud / Mapped / Mapped · not synced).</summary>
    public string PresenceLabel => CloudInteractiveListing.FolderTreeChromeLabel(FolderTreeChrome);

    public string PresenceGlyph => CloudInteractiveListing.FolderTreeChromeGlyph(FolderTreeChrome);

    public bool ShowPresence =>
        FolderTreeChrome != CloudInteractiveListing.FolderTreeChromeKind.Unknown;

    /// <summary>FCI1 one leading face: folder + FPI1 chrome fused (AT-FCI1-1/2).</summary>
    public string CompositeGlyph =>
        CloudInteractiveListing.FolderTreeCompositeGlyph(FolderTreeChrome);

    /// <summary>FTC1: tintable composite text for the leading slot (text-style emoji).</summary>
    public string CompositeGlyphTintable =>
        CloudInteractiveListing.FolderTreeCompositeGlyphTintable(FolderTreeChrome);

    /// <summary>FTC1: whole-composite status brush (AT-FTC1-1/4).</summary>
    public Media.Brush CompositeGlyphForeground
    {
        get
        {
            var argb = CloudInteractiveListing.FolderTreeStatusArgb(FolderTreeChrome, ThemeManager.IsDark);
            return new Media.SolidColorBrush(Media.Color.FromArgb(
                (byte)((argb >> 24) & 0xFF),
                (byte)((argb >> 16) & 0xFF),
                (byte)((argb >> 8) & 0xFF),
                (byte)(argb & 0xFF)));
        }
    }

    /// <summary>FCI1 accessible name / tooltip for the composite slot (AT-FCI1-3).</summary>
    public string FolderTreeIconAutomationName =>
        CloudInteractiveListing.FolderTreeCompositeAutomationName(FolderTreeChrome);

    private void NotifyFolderTreeChromeChanged()
    {
        OnPropertyChanged(nameof(FolderTreeChrome));
        OnPropertyChanged(nameof(PresenceLabel));
        OnPropertyChanged(nameof(PresenceGlyph));
        OnPropertyChanged(nameof(ShowPresence));
        OnPropertyChanged(nameof(CompositeGlyph));
        OnPropertyChanged(nameof(CompositeGlyphTintable));
        OnPropertyChanged(nameof(CompositeGlyphForeground));
        OnPropertyChanged(nameof(FolderTreeIconAutomationName));
    }

    /// <summary>Generic folder glyph (legacy dual-column; FCI1 uses <see cref="CompositeGlyph"/>).</summary>
    public string FolderGlyph => "📁";

    public bool ShowExpandAffordance => CanExpand || IsLoading;

    public string ExpandGlyph =>
        IsLoading ? "…" : IsExpanded ? "▾" : "▸";

    public System.Windows.Thickness IndentMargin => new(4 + Depth * 14, 2, 8, 2);
}
