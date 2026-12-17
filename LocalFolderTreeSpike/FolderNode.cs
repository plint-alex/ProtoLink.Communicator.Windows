using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace LocalFolderTreeSpike;

public sealed class FolderNode : INotifyPropertyChanged
{
    private bool _isExpanded;
    private bool _isSelected;
    private bool _childrenLoaded;
    private SpikeChromeKind _chrome = SpikeChromeKind.Incomplete;
    private System.Windows.Media.Brush _statusBrush = System.Windows.Media.Brushes.Gray;
    private Func<string, SpikeChromeKind>? _chromeLookup;

    public FolderNode(string fullPath, string displayName, SpikeChromeKind chrome = SpikeChromeKind.Incomplete)
    {
        FullPath = fullPath;
        DisplayName = displayName;
        Children = new ObservableCollection<FolderNode>();
        SetChrome(chrome);
    }

    public void SetChromeLookup(Func<string, SpikeChromeKind>? lookup) => _chromeLookup = lookup;

    public string FullPath { get; }

    public string DisplayName { get; }

    public ObservableCollection<FolderNode> Children { get; }

    public SpikeChromeKind Chrome => _chrome;

    public string StatusLabel => SpikeStatusChrome.Label(_chrome);

    public System.Windows.Media.Brush StatusBrush => _statusBrush;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
            {
                return;
            }

            _isExpanded = value;
            OnPropertyChanged();
            if (_isExpanded)
            {
                EnsureChildrenLoaded();
            }
        }
    }

    /// <summary>Bound to TreeViewItem.IsSelected so refresh rebuild can restore highlight.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetChrome(SpikeChromeKind chrome)
    {
        _chrome = chrome;
        var argb = SpikeStatusChrome.Argb(chrome);
        _statusBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(
            (byte)((argb >> 24) & 0xFF),
            (byte)((argb >> 16) & 0xFF),
            (byte)((argb >> 8) & 0xFF),
            (byte)(argb & 0xFF)));
        OnPropertyChanged(nameof(Chrome));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(StatusBrush));
    }

    public void EnsureChildrenLoaded()
    {
        if (_childrenLoaded)
        {
            return;
        }

        _childrenLoaded = true;
        Children.Clear();

        foreach (var childPath in LocalFolderEnumerator.ListSubfolderPaths(FullPath))
        {
            var name = Path.GetFileName(childPath);
            if (string.IsNullOrEmpty(name))
            {
                name = childPath;
            }

            var childChrome = _chromeLookup?.Invoke(childPath) ?? SpikeChromeKind.Incomplete;
            var child = new FolderNode(childPath, name, childChrome);
            child.SetChromeLookup(_chromeLookup);
            if (LocalFolderEnumerator.HasSubfolders(childPath))
            {
                child.Children.Add(new FolderNode(childPath, "…"));
            }

            Children.Add(child);
        }
    }

    public void PrepareAsRoot()
    {
        _childrenLoaded = false;
        Children.Clear();
        if (LocalFolderEnumerator.HasSubfolders(FullPath))
        {
            Children.Add(new FolderNode(FullPath, "…"));
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
