using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Views.Controls;

/// <summary>
/// A TabControl that keeps every visited page alive in its own presenter and only toggles
/// visibility. The stock control detaches the old page and rebuilds the new one on every switch
/// (unload, reload, full layout), which froze the window for ~100 ms per navigation. Keeping pages
/// also lets both pages be on screen at once, so a switch is a real slide: the page you leave moves
/// out while the next one moves in, and either can be interrupted from wherever it is.
/// </summary>
public class StackedTabControl : TabControl
{
    /// <summary>Axis pages travel on. Vertical suits a sidebar, horizontal a row of categories.</summary>
    public static readonly DependencyProperty SlideAxisProperty = DependencyProperty.Register(
        nameof(SlideAxis), typeof(Orientation), typeof(StackedTabControl), new PropertyMetadata(Orientation.Vertical));
    public Orientation SlideAxis
    {
        get => (Orientation)GetValue(SlideAxisProperty);
        set => SetValue(SlideAxisProperty, value);
    }

    /// <summary>Position of a page in the order the user reads the navigation; defaults to its index.</summary>
    public Func<int, int>? Rank { get; set; }

    private readonly Dictionary<object, ContentPresenter> _pages = new();
    private Grid? _host;

    public ContentPresenter? SelectedPage => SelectedItem is { } item ? PageOf(item) : null;
    public ContentPresenter? PageOf(object item) => _pages.GetValueOrDefault(item);

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _host = GetTemplateChild("PART_Pages") as Grid;
        _host?.Children.Clear();
        _pages.Clear();
        Sync(null);
    }

    protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(e);
        if (_host == null) return;
        foreach (var item in new List<object>(_pages.Keys))
        {
            if (Items.Contains(item)) continue;
            _host.Children.Remove(_pages[item]);
            _pages.Remove(item);
        }
        Sync(null);
    }

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        // Show the new page before handlers run, so they already see it on screen.
        var previous = e.RemovedItems.Count > 0 ? e.RemovedItems[0] : null;
        Sync(previous);
        base.OnSelectionChanged(e);
    }

    private void Sync(object? previous)
    {
        if (_host == null) return;
        var selected = SelectedItem;
        var leaving = previous != null ? PageOf(previous) : null;
        var animate = leaving is { IsVisible: true } && IsLoaded && IsVisible && previous != selected;

        ContentPresenter? entering = null;
        if (selected != null)
        {
            entering = PageOf(selected);
            if (entering == null)
            {
                var tab = selected as TabItem ?? ItemContainerGenerator.ContainerFromItem(selected) as TabItem;
                entering = new ContentPresenter
                {
                    Content = tab != null ? tab.Content : selected,
                    ContentTemplate = tab?.ContentTemplate ?? ContentTemplate,
                    ContentTemplateSelector = tab?.ContentTemplateSelector ?? ContentTemplateSelector
                };
                _pages[selected] = entering;
                _host.Children.Add(entering);
            }
        }

        foreach (var page in _pages.Values)
        {
            if (page == entering)
            {
                page.Visibility = Visibility.Visible;
                page.IsHitTestVisible = true;
                Panel.SetZIndex(page, 1);
            }
            else if (page == leaving && animate)
            {
                // Stays on screen underneath while it leaves; clicks go to the new page.
                page.IsHitTestVisible = false;
                Panel.SetZIndex(page, 0);
            }
            else if (page.Visibility != Visibility.Collapsed)
            {
                Motion.Reset(page);
                page.Visibility = Visibility.Collapsed;
            }
        }

        if (leaving != null && leaving.IsKeyboardFocusWithin) Focus();
        if (entering == null) return;
        if (!animate)
        {
            Motion.Reset(entering);
            return;
        }

        var rank = Rank ?? (i => i);
        var forward = rank(Items.IndexOf(selected!)) >= rank(Items.IndexOf(previous!));
        var vertical = SlideAxis == Orientation.Vertical;
        Motion.Show(entering, vertical
            ? forward ? MotionVariant.SlideUp : MotionVariant.SlideDown
            : forward ? MotionVariant.PageForward : MotionVariant.PageBackward);
        Leave(leaving!, vertical
            ? forward ? MotionVariant.SlideDown : MotionVariant.SlideUp
            : forward ? MotionVariant.PageBackward : MotionVariant.PageForward);
    }

    // The stock peer reads page content from PART_SelectedContentHost, which this control replaces;
    // without this, screen readers and UI Automation see the tabs but nothing inside the open page.
    protected override AutomationPeer OnCreateAutomationPeer() => new StackedPeer(this);

    private sealed class StackedPeer(StackedTabControl owner) : TabControlAutomationPeer(owner)
    {
        private readonly Dictionary<ContentPresenter, AutomationPeer> _pagePeers = new();

        protected override List<AutomationPeer> GetChildrenCore()
        {
            var children = base.GetChildrenCore() ?? [];
            if (owner.SelectedPage is not { } page) return children;
            if (!_pagePeers.TryGetValue(page, out var peer)) _pagePeers[page] = peer = new FrameworkElementAutomationPeer(page);
            if (peer.GetChildren() is { } inner) children.AddRange(inner);
            return children;
        }
    }

    private async void Leave(ContentPresenter page, MotionVariant toward)
    {
        // Hide reports false when the page was re-selected mid-exit; Show has taken it over then.
        if (!await Motion.Hide(page, toward) || ReferenceEquals(page, SelectedPage)) return;
        Motion.Reset(page);
        page.Visibility = Visibility.Collapsed;
    }
}
