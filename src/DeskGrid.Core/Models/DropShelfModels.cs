using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DeskGrid.Core.Models;

public enum ShelfItemKind
{
    File,
    Folder,
    Image,
    Text
}

public enum ShelfEdge
{
    Left,
    Right
}

public enum DropShelfVisualState
{
    Hidden,
    Expanded,
    CollapsedPill
}

public sealed class ShelfItem : INotifyPropertyChanged
{
    private bool _isPinned;

    public Guid Id { get; init; } = Guid.NewGuid();
    public ShelfItemKind Kind { get; init; } = ShelfItemKind.File;
    public string DisplayName { get; init; } = string.Empty;
    public string SourcePath { get; init; } = string.Empty;
    public bool IsTempFile { get; init; }
    public long FileSize { get; init; }
    public DateTimeOffset AddedAt { get; init; } = DateTimeOffset.Now;

    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (_isPinned == value)
                return;
            _isPinned = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
