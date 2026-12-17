using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace LocalFolderTreeSpike;

public sealed class FolderNode : INotifyPropertyChanged
{
    private bool _isExpanded;
    private bool _childrenLoaded;

    public FolderNode(string fullPath, string displayName)
    {
        FullPath = fullPath;
        DisplayName = displayName;
        Children = new ObservableCollection<FolderNode>();
    }

    public string FullPath { get; }

    public string DisplayName { get; }

    public ObservableCollection<FolderNode> Children { get; }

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

    public event PropertyChangedEventHandler? PropertyChanged;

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

            var child = new FolderNode(childPath, name);
            if (LocalFolderEnumerator.HasSubfolders(childPath))
            {
                // Placeholder so the expand glyph appears before first expand.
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
