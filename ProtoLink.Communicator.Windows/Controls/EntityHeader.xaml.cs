using System.Windows;
using System.Windows.Input;
using ContextMenu = System.Windows.Controls.ContextMenu;

namespace ProtoLink.Communicator.Windows.Controls;

/// <summary>
/// Shared entity chrome for Cloud, Notes, and later Messenger.
/// Bindings only — no Cloud/Notes view-model types in the API.
/// </summary>
public partial class EntityHeader : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(EntityHeader), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SubtitleProperty =
        DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(EntityHeader),
            new PropertyMetadata(string.Empty, OnSubtitleChromeChanged));

    public static readonly DependencyProperty TypeGlyphProperty =
        DependencyProperty.Register(nameof(TypeGlyph), typeof(string), typeof(EntityHeader), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ShowBackProperty =
        DependencyProperty.Register(nameof(ShowBack), typeof(bool), typeof(EntityHeader), new PropertyMetadata(false));

    public static readonly DependencyProperty ShowCopyLinkProperty =
        DependencyProperty.Register(nameof(ShowCopyLink), typeof(bool), typeof(EntityHeader), new PropertyMetadata(true));

    public static readonly DependencyProperty CopyLinkToolTipProperty =
        DependencyProperty.Register(nameof(CopyLinkToolTip), typeof(string), typeof(EntityHeader),
            new PropertyMetadata("Copy link (Ctrl+Shift+C)"));

    public static readonly DependencyProperty ShowShareProperty =
        DependencyProperty.Register(nameof(ShowShare), typeof(bool), typeof(EntityHeader), new PropertyMetadata(false));

    public static readonly DependencyProperty ShareButtonLabelProperty =
        DependencyProperty.Register(nameof(ShareButtonLabel), typeof(string), typeof(EntityHeader),
            new PropertyMetadata("Share"));

    public static readonly DependencyProperty ShareToolTipProperty =
        DependencyProperty.Register(nameof(ShareToolTip), typeof(string), typeof(EntityHeader),
            new PropertyMetadata("Share"));

    public static readonly DependencyProperty ShareCommandProperty =
        DependencyProperty.Register(nameof(ShareCommand), typeof(ICommand), typeof(EntityHeader));

    public static readonly DependencyProperty ShowMoreMenuProperty =
        DependencyProperty.Register(nameof(ShowMoreMenu), typeof(bool), typeof(EntityHeader), new PropertyMetadata(true));

    public static readonly DependencyProperty BackCommandProperty =
        DependencyProperty.Register(nameof(BackCommand), typeof(ICommand), typeof(EntityHeader));

    public static readonly DependencyProperty CopyLinkCommandProperty =
        DependencyProperty.Register(nameof(CopyLinkCommand), typeof(ICommand), typeof(EntityHeader));

    public static readonly DependencyProperty NavigateParentCommandProperty =
        DependencyProperty.Register(nameof(NavigateParentCommand), typeof(ICommand), typeof(EntityHeader),
            new PropertyMetadata(null, OnSubtitleChromeChanged));

    public static readonly DependencyProperty MoreMenuProperty =
        DependencyProperty.Register(nameof(MoreMenu), typeof(ContextMenu), typeof(EntityHeader));

    public EntityHeader()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplySubtitleChrome();
    }

    private static void OnSubtitleChromeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EntityHeader header)
            header.ApplySubtitleChrome();
    }

    /// <summary>
    /// When <see cref="NavigateParentCommand"/> is set, subtitle is a parent-nav button (Notes).
    /// When null, subtitle is a non-interactive fact (CIP2 Cloud info pane).
    /// </summary>
    private void ApplySubtitleChrome()
    {
        var hasSubtitle = !string.IsNullOrWhiteSpace(Subtitle);
        var navigable = NavigateParentCommand != null;
        SubtitleButton.Visibility = hasSubtitle && navigable
            ? Visibility.Visible
            : Visibility.Collapsed;
        SubtitleFact.Visibility = hasSubtitle && !navigable
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>Optional text under the title (Cloud CIP3: share captions only; Notes may still show parent). Click runs <see cref="NavigateParentCommand"/> when wired.</summary>
    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public string TypeGlyph
    {
        get => (string)GetValue(TypeGlyphProperty);
        set => SetValue(TypeGlyphProperty, value);
    }

    public bool ShowBack
    {
        get => (bool)GetValue(ShowBackProperty);
        set => SetValue(ShowBackProperty, value);
    }

    public bool ShowCopyLink
    {
        get => (bool)GetValue(ShowCopyLinkProperty);
        set => SetValue(ShowCopyLinkProperty, value);
    }

    /// <summary>Notes uses "Not in Cloud yet" when Copy link is disabled (E2).</summary>
    public string CopyLinkToolTip
    {
        get => (string)GetValue(CopyLinkToolTipProperty);
        set => SetValue(CopyLinkToolTipProperty, value);
    }

    public bool ShowShare
    {
        get => (bool)GetValue(ShowShareProperty);
        set => SetValue(ShowShareProperty, value);
    }

    public string ShareButtonLabel
    {
        get => (string)GetValue(ShareButtonLabelProperty);
        set => SetValue(ShareButtonLabelProperty, value);
    }

    public string ShareToolTip
    {
        get => (string)GetValue(ShareToolTipProperty);
        set => SetValue(ShareToolTipProperty, value);
    }

    public ICommand? ShareCommand
    {
        get => (ICommand?)GetValue(ShareCommandProperty);
        set => SetValue(ShareCommandProperty, value);
    }

    public bool ShowMoreMenu
    {
        get => (bool)GetValue(ShowMoreMenuProperty);
        set => SetValue(ShowMoreMenuProperty, value);
    }

    public ICommand? BackCommand
    {
        get => (ICommand?)GetValue(BackCommandProperty);
        set => SetValue(BackCommandProperty, value);
    }

    public ICommand? CopyLinkCommand
    {
        get => (ICommand?)GetValue(CopyLinkCommandProperty);
        set => SetValue(CopyLinkCommandProperty, value);
    }

    public ICommand? NavigateParentCommand
    {
        get => (ICommand?)GetValue(NavigateParentCommandProperty);
        set => SetValue(NavigateParentCommandProperty, value);
    }

    public ContextMenu? MoreMenu
    {
        get => (ContextMenu?)GetValue(MoreMenuProperty);
        set => SetValue(MoreMenuProperty, value);
    }

    /// <summary>AT-SFD-9: raised before the ⋮ menu opens so the host can rebuild Delete/Map from current state.</summary>
    public event Action? MoreMenuOpening;

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        MoreMenuOpening?.Invoke();
        if (MoreMenu == null) return;
        MoreMenu.PlacementTarget = MoreButton;
        MoreMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        MoreMenu.IsOpen = true;
    }
}
