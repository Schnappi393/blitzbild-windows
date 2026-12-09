using Blitzbild.Core.Persistence;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Blitzbild.App.ViewModels;

public sealed partial class SidebarFolderItem : ObservableObject
{
    public SidebarFolderItem(string fullPath)
    {
        FullPath = AppPreferences.NormalizeFolderPath(fullPath);
        var trimmed = FullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        DisplayName = string.IsNullOrEmpty(name) ? FullPath : name;

        var parent = Path.GetDirectoryName(trimmed);
        var parentName = string.IsNullOrEmpty(parent) ? string.Empty : Path.GetFileName(parent);
        ParentHint = string.IsNullOrEmpty(parentName) ? (parent ?? string.Empty) : parentName;
    }

    public string FullPath { get; }
    public string DisplayName { get; }
    public string ParentHint { get; }

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MetaText))]
    private int? _photoCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MetaText))]
    private int _pickCount;

    public string MetaText
    {
        get
        {
            if (PhotoCount is { } count)
            {
                return PickCount > 0
                    ? $"{count} Bilder · {PickCount} Ausw."
                    : $"{count} Bilder";
            }

            return string.IsNullOrEmpty(ParentHint) ? FullPath : ParentHint;
        }
    }
}
