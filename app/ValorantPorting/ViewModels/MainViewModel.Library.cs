using System;
using System.Linq;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.ViewModels;

/// <summary>The saved workspace: starred and recent assets, presets and the window placement.</summary>
public partial class MainViewModel
{
    public Library Library { get; } = global::ValorantPorting.ViewModels.Library.Read();
    public event Action? LibraryChanged;
    public void NotifyLibraryChanged() => LibraryChanged?.Invoke();
    public static string Key(AssetSelectorItem a) => $"{a.aType}:{a.AssetPath}";
    public static Bookmark Mark(AssetSelectorItem a) => new(Key(a), a.DisplayName);

    /// <summary>Puts an asset first in the recent list, which keeps the last 50.</summary>
    private void Remember(AssetSelectorItem asset)
    {
        var mark = Mark(asset);
        Library.Recent.RemoveAll(x => x.Key == mark.Key);
        Library.Recent.Insert(0, mark);
        Library.Recent = Library.Recent.Take(50).ToList();
        Library.Save();
        LibraryChanged?.Invoke();
    }
}
