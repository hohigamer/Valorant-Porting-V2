using System;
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
}
