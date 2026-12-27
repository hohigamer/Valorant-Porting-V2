using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.Features.Assets;

/// <summary>The selection and what acts on it: the preview, stars, the queue, the Studio and the actions menu.</summary>
public partial class AssetsPage
{
    private static string L(string key) => LocalizationManager.Get("VP" + key);

    private void InitSelection()
    {
        foreach (var list in Browsers)
        {
            list.PreviewMouseRightButtonDown += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject obj && ItemsControl.ContainerFromElement(list, obj) is ListBoxItem card)
                {
                    if (!card.IsSelected) list.SelectedItem = card.Content;
                    ActionsMenu(card, e);
                    e.Handled = true;
                }
            };
        }
    }

    private async void OnAssetSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox listBox) return;
        if (!ReferenceEquals(e.OriginalSource, listBox)) return;
        if (!ReferenceEquals(listBox, AssetControls.SelectedContent)) return;
        VM.Selection = listBox.SelectedItems.Cast<AssetSelectorItem>().ToArray();
        if ((e.AddedItems.OfType<AssetSelectorItem>().LastOrDefault() ?? listBox.SelectedItem) is not AssetSelectorItem selected)
        {
            await ClosePreview();
            return;
        }
        var previousIndex = e.RemovedItems.Count > 0 ? listBox.Items.IndexOf(e.RemovedItems[0]) : -1;
        await ShowPreview(selected, listBox.SelectedIndex >= previousIndex);
    }

    private IEnumerable<Bookmark> Chosen() => Selected.Select(MainViewModel.Mark);

    private void ToggleStars(object sender, RoutedEventArgs e) => ToggleStars();

    /// <summary>Stars the selected cards, or removes the star of those already starred.</summary>
    internal void ToggleStars()
    {
        foreach (var mark in Chosen().ToArray())
            if (Shelf.Stars.RemoveAll(b => b.Key == mark.Key) == 0) Shelf.Stars.Add(mark);
        Shelf.Save(); ScheduleIcons();
    }

    private void ActionsMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender };
        void Add(string title, RoutedEventHandler click) { var item = new MenuItem { Header = title }; item.Click += click; menu.Items.Add(item); }
        Add(L("Star"), ToggleStars);
        Add(L("Inspect"), Inspect); Add(L("Queue"), SendSelection);
        Add(LocalizationManager.Get("RandomAsset"), OnRandomClick);
        menu.IsOpen = true;
    }

    private void SendSelection(object sender, RoutedEventArgs e) => SendSelection();

    /// <summary>Adds the selection to the queue; nothing is exported until the queue is started.</summary>
    internal void SendSelection()
    {
        var added = VM.QueueSelection();
        if (added > 0) VM.ExportStatus = string.Format(LocalizationManager.Get("QueueAddedStatus"), added, VM.Queue.WaitingCount);
    }

    private void Inspect(object sender, RoutedEventArgs e) => Inspect();

    /// <summary>Opens the previewed asset in the Studio.</summary>
    internal async void Inspect()
    {
        if (VM.CurrentAsset is not AssetSelectorItem asset) return;
        await VM.InspectAsset(asset);
    }

    private void OnRandomClick(object sender, RoutedEventArgs e)
    {
        ApplySearch(null, EventArgs.Empty);
        if (AssetControls.SelectedContent is not ListBox list || list.Items.Count == 0) return;
        var next = Random.Shared.Next(list.Items.Count > 1 && list.SelectedIndex >= 0
            ? list.Items.Count - 1 : list.Items.Count);
        if (list.Items.Count > 1 && list.SelectedIndex >= 0 && next >= list.SelectedIndex) next++;
        list.SelectedIndex = next;
        list.ScrollIntoView(list.SelectedItem);
    }
}
