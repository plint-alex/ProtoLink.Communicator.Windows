using ProtoLink.Communicator.Windows.Navigation;
using ProtoLink.Communicator.Windows.Services;
using ProtoLink.Communicator.Windows.Services.Sync;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.ViewModels;

public class CloudItemViewModel : ViewModelBase
{
    private Guid _id;
    private string _name = string.Empty;
    private bool _isFolder;
    private bool _isSynced;
    private string _syncPhase = "";
    private DateTime _updateTime;
    private string? _mimeType;
    private long? _sizeBytes;
    private string? _subtitleOverride;
    private string? _typeGlyphOverride;
    private bool _isVirtualEntry;
    private bool _isShareRoot;
    private bool _canWriteShare;
    private CloudInteractiveListing.CloudPresenceKind _presence =
        CloudInteractiveListing.CloudPresenceKind.Unknown;
    private bool _underSyncMap;
    private bool _isLocalProvisional;
    private string? _localRelativePath;

    public Guid Id
    {
        get => _id;
        set { if (_id == value) return; _id = value; OnPropertyChanged(); }
    }

    public string Name
    {
        get => _name;
        set
        {
            if (_name == value) return;
            _name = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SubtitleText));
            OnPropertyChanged(nameof(TypeGlyph));
            OnPropertyChanged(nameof(TypeDisplay));
        }
    }

    public bool IsFolder
    {
        get => _isFolder;
        set
        {
            if (_isFolder == value) return;
            _isFolder = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SubtitleText));
            OnPropertyChanged(nameof(TypeGlyph));
            OnPropertyChanged(nameof(TypeDisplay));
            OnPropertyChanged(nameof(SizeDisplay));
        }
    }

    public bool IsSynced
    {
        get => _isSynced;
        set
        {
            if (_isSynced == value) return;
            _isSynced = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SubtitleText));
            OnPropertyChanged(nameof(SyncBadgeText));
            OnPropertyChanged(nameof(ShowSyncBadge));
        }
    }

    /// <summary>CMS1 durable/session phase token (<see cref="CloudItemSyncStatus"/>).</summary>
    public string SyncPhase
    {
        get => _syncPhase;
        set
        {
            var next = value ?? "";
            if (_syncPhase == next) return;
            _syncPhase = next;
            _isSynced = CloudItemSyncStatus.IsFullySynced(_syncPhase);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsSynced));
            OnPropertyChanged(nameof(SyncStatusLabel));
            OnPropertyChanged(nameof(SubtitleText));
            OnPropertyChanged(nameof(SyncBadgeText));
            OnPropertyChanged(nameof(ShowSyncBadge));
        }
    }

    /// <summary>CIP2 facts: exact EN CMS1 labels.</summary>
    public string SyncStatusLabel => CloudItemSyncStatus.LabelForPhase(SyncPhase);

    /// <summary>CML1 presence under a mapped folder (Unknown when unmapped / E8).</summary>
    public CloudInteractiveListing.CloudPresenceKind Presence
    {
        get => _presence;
        set
        {
            if (_presence == value) return;
            _presence = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PresenceLabel));
            OnPropertyChanged(nameof(PresenceGlyph));
            OnPropertyChanged(nameof(ShowSyncBadge));
            OnPropertyChanged(nameof(SyncBadgeText));
            OnPropertyChanged(nameof(NeedsSyncAttention));
            OnPropertyChanged(nameof(SyncBadgeAutomationName));
            OnPropertyChanged(nameof(RowStatusToolTip));
            OnPropertyChanged(nameof(SubtitleText));
        }
    }

    /// <summary>
    /// UAM1/FPI1: true when this contents row is under a SyncMapping / mapped union.
    /// QSL1 unmapped Local roots stay false so bang does not fire (AT-UAM1-5).
    /// </summary>
    public bool UnderSyncMap
    {
        get => _underSyncMap;
        set
        {
            if (_underSyncMap == value) return;
            _underSyncMap = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowSyncBadge));
            OnPropertyChanged(nameof(SyncBadgeText));
            OnPropertyChanged(nameof(NeedsSyncAttention));
            OnPropertyChanged(nameof(SyncBadgeAutomationName));
            OnPropertyChanged(nameof(RowStatusToolTip));
        }
    }

    public string PresenceLabel => CloudInteractiveListing.PresenceLabel(Presence);

    public string PresenceGlyph => CloudInteractiveListing.PresenceGlyph(Presence);

    /// <summary>True when Id is a CML1 provisional local-only UI key (not an Api entity).</summary>
    public bool IsLocalProvisional
    {
        get => _isLocalProvisional;
        set
        {
            if (_isLocalProvisional == value) return;
            _isLocalProvisional = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Relative path under the map root for provisional / Open on disk nested browse.</summary>
    public string? LocalRelativePath
    {
        get => _localRelativePath;
        set
        {
            if (_localRelativePath == value) return;
            _localRelativePath = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// True when list should show presence and/or CMS1 unsynced affordance.
    /// UAM1 bang for LocalOnly-under-map; CloudOnly/Both under a map keep presence/CMS1 cues.
    /// QSL1 unmapped LocalOnly roots stay quiet (AT-UAM1-5).
    /// </summary>
    public bool ShowSyncBadge =>
        !IsVirtualEntry &&
        (NeedsSyncAttention
         || Presence == CloudInteractiveListing.CloudPresenceKind.CloudOnly
         || Presence == CloudInteractiveListing.CloudPresenceKind.Both
         || (Presence == CloudInteractiveListing.CloudPresenceKind.Unknown
             && CloudItemSyncStatus.ShowsUnsyncedAffordance(SyncPhase)));

    /// <summary>
    /// UAM1: LocalOnly under SyncMapping / mapped subtree → Needs sync a11y.
    /// LNA1: resolved Local (yellow) chrome never bangs even if UnderSyncMap races.
    /// </summary>
    public bool NeedsSyncAttention
    {
        get
        {
            var debt = CloudInteractiveListing.NeedsSyncAttention(Presence, UnderSyncMap);
            var chrome = CloudInteractiveListing.ResolveFolderTreeChrome(Presence, UnderSyncMap);
            return CloudInteractiveListing.ShowSyncAttentionForResolvedChrome(chrome, debt);
        }
    }

    public string SyncBadgeAutomationName =>
        NeedsSyncAttention
            ? CloudInteractiveListing.SyncAttentionAutomationName
            : RowStatusToolTip;

    /// <summary>Tooltip: UAM1 attention, else presence then CMS1 phase when relevant.</summary>
    public string RowStatusToolTip
    {
        get
        {
            if (NeedsSyncAttention)
                return CloudInteractiveListing.SyncAttentionToolTip;
            var presence = PresenceLabel;
            if (string.IsNullOrEmpty(presence))
                return SyncStatusLabel;
            if (CloudItemSyncStatus.ShowsUnsyncedAffordance(SyncPhase)
                || Presence == CloudInteractiveListing.CloudPresenceKind.Both)
                return $"{presence} · {SyncStatusLabel}";
            return presence;
        }
    }

    public DateTime UpdateTime
    {
        get => _updateTime;
        set
        {
            if (_updateTime == value) return;
            _updateTime = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ModifiedDisplay));
        }
    }

    /// <summary>CloudFile mime value (MimeTypeId slot); unused for folders.</summary>
    public string? MimeType
    {
        get => _mimeType;
        set
        {
            if (_mimeType == value) return;
            _mimeType = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SubtitleText));
            OnPropertyChanged(nameof(TypeGlyph));
            OnPropertyChanged(nameof(TypeDisplay));
        }
    }

    /// <summary>
    /// Cheap size for Explorer details (local FileInfo / sync meta). Null → SizeDisplay em-dash.
    /// Never set from N+1 content-length probes.
    /// </summary>
    public long? SizeBytes
    {
        get => _sizeBytes;
        set
        {
            if (_sizeBytes == value) return;
            _sizeBytes = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeDisplay));
        }
    }

    /// <summary>Hub / Shared-with-me synthetic row — not a real CloudFolder for Map/mutations.</summary>
    public bool IsVirtualEntry
    {
        get => _isVirtualEntry;
        set { if (_isVirtualEntry == value) return; _isVirtualEntry = value; OnPropertyChanged(); }
    }

    public bool IsShareRoot
    {
        get => _isShareRoot;
        set
        {
            if (_isShareRoot == value) return;
            _isShareRoot = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SubtitleText));
        }
    }

    public bool CanWriteShare
    {
        get => _canWriteShare;
        set
        {
            if (_canWriteShare == value) return;
            _canWriteShare = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SubtitleText));
        }
    }

    public string? SubtitleOverride
    {
        get => _subtitleOverride;
        set
        {
            if (_subtitleOverride == value) return;
            _subtitleOverride = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SubtitleText));
        }
    }

    public string? TypeGlyphOverride
    {
        get => _typeGlyphOverride;
        set
        {
            if (_typeGlyphOverride == value) return;
            _typeGlyphOverride = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TypeGlyph));
        }
    }

    public string TypeGlyph
    {
        get
        {
            if (!string.IsNullOrEmpty(TypeGlyphOverride))
                return TypeGlyphOverride!;
            if (IsFolder)
                return "📁";
            return CloudFileTypeCue.TypeGlyph(MimeType, Name);
        }
    }

    /// <summary>Muted subtitle: type · CMS1 sync label (when phase known), or Shared-with-me caption.</summary>
    public string SubtitleText
    {
        get
        {
            if (!string.IsNullOrEmpty(SubtitleOverride))
                return SubtitleOverride!;
            var type = TypeDisplay;
            if (IsVirtualEntry)
                return type;
            if (Presence != CloudInteractiveListing.CloudPresenceKind.Unknown)
            {
                var presence = PresenceLabel;
                if (CloudItemSyncStatus.ShowsUnsyncedAffordance(SyncPhase)
                    && Presence == CloudInteractiveListing.CloudPresenceKind.Both)
                    return $"{type} · {presence} · {SyncStatusLabel}";
                return $"{type} · {presence}";
            }
            if (string.IsNullOrEmpty(SyncPhase) && !IsSynced)
                return type;
            return $"{type} · {SyncStatusLabel}";
        }
    }

    /// <summary>Explorer Type column: Folder or mime/ext cue (ignores Shared caption override).</summary>
    public string TypeDisplay =>
        IsFolder ? "Folder" : CloudFileTypeCue.ShortLabel(MimeType, Name);

    /// <summary>Explorer Size column: cheap length or em-dash (AT-CE2).</summary>
    public string SizeDisplay =>
        IsFolder || IsVirtualEntry ? CloudItemSizeCue.Unknown : CloudItemSizeCue.Format(SizeBytes);

    public string ModifiedDisplay =>
        IsVirtualEntry ? string.Empty : ChatTime.FormatListMeta(UpdateTime);

    public string SyncBadgeText
    {
        get
        {
            if (!ShowSyncBadge) return string.Empty;
            // UAM1: LocalOnly-under-map only (gated by UnderSyncMap — AT-UAM1-5).
            if (NeedsSyncAttention)
                return CloudInteractiveListing.SyncAttentionGlyph;
            // CML1 CloudOnly presence; CMS1 phase glyph when Both+unsynced.
            if (Presence == CloudInteractiveListing.CloudPresenceKind.CloudOnly)
                return PresenceGlyph;
            if (Presence == CloudInteractiveListing.CloudPresenceKind.Both)
            {
                if (CloudItemSyncStatus.ShowsUnsyncedAffordance(SyncPhase))
                    return CloudItemSyncStatus.BadgeGlyph(SyncPhase);
                return PresenceGlyph;
            }
            return CloudItemSyncStatus.BadgeGlyph(SyncPhase);
        }
    }
}
