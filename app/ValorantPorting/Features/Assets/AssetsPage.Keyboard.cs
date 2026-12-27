using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.Features.Assets;

/// <summary>Keyboard browsing of the cards; the window routes its shortcuts here.</summary>
public partial class AssetsPage
{
    /// <summary>True when the keyboard is on a card of an asset list (not the props, animations or audio browsers).</summary>
    internal bool KeyboardOnCards => VM.ActivePage == 0 && Keyboard.FocusedElement is DependencyObject focused
        && (focused is ListBox l ? l : ItemsControl.ItemsControlFromItemContainer(focused) as ListBox) is { } list
        && ReferenceEquals(list, Active);

    /// <summary>Moves the selection by <paramref name="delta"/> cards; returns the new card, or null when it did not move.</summary>
    internal AssetSelectorItem? StepSelection(int delta)
    {
        if (Active is not { Items.Count: > 0 } list) return null;
        var index = Math.Clamp(list.SelectedIndex + delta, 0, list.Items.Count - 1);
        if (index == list.SelectedIndex) return null;
        list.SelectedIndex = index;
        list.ScrollIntoView(list.SelectedItem);
        FocusSelected();
        return list.SelectedItem as AssetSelectorItem;
    }

    /// <summary>Puts the keyboard on the selected card, or the first one, so the arrows keep browsing.</summary>
    internal void FocusSelected()
    {
        if (Active is not { } list) return;
        Dispatcher.InvokeAsync(() =>
        {
            var item = list.SelectedItem ?? (list.Items.Count > 0 ? list.Items[0] : null);
            if (item == null) { list.Focus(); return; }
            if (list.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem container) container.Focus();
            else list.Focus();
        }, DispatcherPriority.Loaded);
    }
}
