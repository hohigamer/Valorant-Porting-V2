using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.Features.Assets;

/// <summary>
/// Card art virtualization: only the cards on screen and about one screen ahead hold their art, and
/// cards far out of view or in hidden categories release it.
/// </summary>
public partial class AssetsPage
{
    private bool _ready;
    private bool _pendingIcons;

    static AssetsPage()
    {
        // A card that enters the tree asks its page to decide which art to load.
        EventManager.RegisterClassHandler(typeof(AssetSelectorItem), LoadedEvent,
            new RoutedEventHandler((sender, _) => PageOf((DependencyObject)sender)?.ScheduleIcons()));
    }

    private static AssetsPage? PageOf(DependencyObject element)
    {
        for (var node = VisualTreeHelper.GetParent(element); node != null; node = VisualTreeHelper.GetParent(node))
            if (node is AssetsPage page) return page;
        return null;
    }

    private void InitVirtualization()
    {
        foreach (var list in Browsers)
            list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => ScheduleIcons()));
        _ready = true;
    }

    /// <summary>Releases the art of every category except the one on screen.</summary>
    private void ReleaseHiddenBrowsers()
    {
        foreach (var other in Browsers.Where(b => b != Active))
            foreach (var card in other.Items.OfType<AssetSelectorItem>()) card.ReleaseIcon();
    }

    /// <summary>Loads and releases card art for the current scroll position, once per dispatcher pass.</summary>
    internal void ScheduleIcons()
    {
        if (_pendingIcons || !_ready) return;
        _pendingIcons = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _pendingIcons = false;
            if (VM.ActivePage != 0 || AssetControls.SelectedContent is not ListBox list) return;
            // Load what is on screen first, then about one screen ahead; release only well past the
            // view so small scroll reversals never reload anything.
            var height = Math.Max(list.ActualHeight, 400);
            var stars = Shelf.Stars.Select(x => x.Key).ToHashSet();
            var wanted = new List<(AssetSelectorItem Card, double Distance)>();
            foreach (var card in list.Items.OfType<AssetSelectorItem>())
            {
                if (!card.IsVisible || !card.IsLoaded) continue;
                var y = card.TranslatePoint(new Point(), list).Y;
                if (y > -height * .6 && y < height * 1.8)
                    wanted.Add((card, y < 0 ? -y * 1.5 : Math.Max(0, y - height)));
                else if ((y < -height * 2 || y > height * 3) && card != VM.CurrentAsset) card.ReleaseIcon();
                card.Starred = stars.Contains(MainViewModel.Key(card));
            }
            foreach (var (card, _) in wanted.OrderBy(w => w.Distance)) card.ShowIcon();
        }));
    }
}
