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
    private CloudInteractiveListing.FolderTreeChromeKind? _chromeRollup;
    private CloudInteractiveListing.FolderContentKind _folderContentKind =
        CloudInteractiveListing.FolderContentKind.Plain;
    private bool _showSyncAttention;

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

    /// <summary>RSC1 content kind (Note / NoteMixed / Plain) — shape channel.</summary>
    public CloudInteractiveListing.FolderContentKind FolderContentKind
    {
        get => _folderContentKind;
        set
        {
            if (_folderContentKind == value) return;
            _folderContentKind = value;
            OnPropertyChanged();
            NotifyFolderContentChanged();
        }
    }

    /// <summary>
    /// SNL1: optional parent-rollup override (Mapped→MappedNotSynced when kids not synced).
    /// Null = resolve from Presence + UnderSyncMap only.
    /// </summary>
    public CloudInteractiveListing.FolderTreeChromeKind? ChromeRollup
    {
        get => _chromeRollup;
        set
        {
            if (_chromeRollup == value) return;
            _chromeRollup = value;
            NotifyFolderTreeChromeChanged();
        }
    }

    /// <summary>FPI1/SNL1 chrome kind — RSC1 status tint; FPI2 Info uses Presence+UnderSyncMap.</summary>
    public CloudInteractiveListing.FolderTreeChromeKind FolderTreeChrome =>
        _chromeRollup
        ?? CloudInteractiveListing.ResolveFolderTreeChrome(Presence, UnderSyncMap);

    /// <summary>FPI1 vocabulary for Info / soft cues / a11y.</summary>
    public string PresenceLabel => CloudInteractiveListing.FolderTreeChromeLabel(FolderTreeChrome);

    public bool ShowPresence =>
        FolderTreeChrome != CloudInteractiveListing.FolderTreeChromeKind.Unknown;

    /// <summary>RSC1 lasting tree chrome: content glyph tinted by status (AT-RSC1-1/2).</summary>
    public string FolderGlyph =>
        CloudInteractiveListing.FolderTreeContentGlyphTintable(FolderContentKind);

    /// <summary>RSC1: whole-glyph status brush (AT-RSC1-1).</summary>
    public Media.Brush FolderGlyphForeground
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

    /// <summary>RSC1 accessible name for content + status (AT-RSC1-6).</summary>
    public string FolderTreeIconAutomationName =>
        CloudInteractiveListing.FolderTreeContentAutomationName(FolderContentKind, FolderTreeChrome);

    /// <summary>Tooltip mirrors a11y (content · status).</summary>
    public string FolderTreeIconToolTip => FolderTreeIconAutomationName;

    /// <summary>
    /// UAM1: trailing bang when self LocalOnly-under-map, file-debt, or rolled descendant debt.
    /// Not an FPI1/RSI1 four-state mark column.
    /// </summary>
    public bool ShowSyncAttention
    {
        get => _showSyncAttention;
        set
        {
            if (_showSyncAttention == value) return;
            _showSyncAttention = value;
            OnPropertyChanged();
        }
    }

    public string SyncAttentionGlyph => CloudInteractiveListing.SyncAttentionGlyph;

    public string SyncAttentionToolTip => CloudInteractiveListing.SyncAttentionToolTip;

    public string SyncAttentionAutomationName =>
        CloudInteractiveListing.SyncAttentionAutomationName;

    private void NotifyFolderTreeChromeChanged()
    {
        OnPropertyChanged(nameof(FolderTreeChrome));
        OnPropertyChanged(nameof(PresenceLabel));
        OnPropertyChanged(nameof(ShowPresence));
        OnPropertyChanged(nameof(FolderGlyphForeground));
        OnPropertyChanged(nameof(FolderTreeIconAutomationName));
        OnPropertyChanged(nameof(FolderTreeIconToolTip));
    }

    private void NotifyFolderContentChanged()
    {
        OnPropertyChanged(nameof(FolderGlyph));
        OnPropertyChanged(nameof(FolderTreeIconAutomationName));
        OnPropertyChanged(nameof(FolderTreeIconToolTip));
    }

    public bool ShowExpandAffordance => CanExpand || IsLoading;

    public string ExpandGlyph =>
        IsLoading ? "…" : IsExpanded ? "▾" : "▸";

    public System.Windows.Thickness IndentMargin => new(4 + Depth * 14, 2, 8, 2);
}
