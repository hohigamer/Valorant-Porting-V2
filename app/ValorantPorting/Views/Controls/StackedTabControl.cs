using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ValorantPorting.AppUtils;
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

    // Choreographies are written at their natural pace; a switch plays them tighter. The entrance
    // waits at most MaxWait for the exit, so the new page is moving within a few frames of the click.
    private const double LeavePace = .5, EnterPace = .62, MaxWait = .035;

    private readonly Dictionary<object, ContentPresenter> _pages = new();
    // The choreography each page is running (IPageMotion pages only).
    private readonly Dictionary<ContentPresenter, Stage> _stages = new();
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
        using (FrameTrace.Time($"switch {Name}"))
            Sync(previous);
        base.OnSelectionChanged(e);
    }

    private void Sync(object? previous)
    {
        if (_host == null) return;
        var selected = SelectedItem;
        var leaving = previous != null ? PageOf(previous) : null;
        var animate = !Motion.Off && leaving is { IsVisible: true } && IsLoaded && IsVisible && previous != selected;

        ContentPresenter? entering = null;
        if (selected != null)
        {
            entering = PageOf(selected) ?? Create(selected);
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
                StopStage(page);
                Motion.Reset(page);
                page.Visibility = Visibility.Collapsed;
            }
        }

        if (leaving != null && leaving.IsKeyboardFocusWithin) Focus();
        if (entering == null) return;
        StopStage(entering);
        if (!animate)
        {
            Motion.Reset(entering);
            return;
        }

        // Pages with their own choreography: the one leaving plays a quick exit, and the next one
        // starts its entrance almost at once, over that exit, so the click answers right away.
        var enterMotion = Motion.Reduced ? null : entering.Content as IPageMotion;
        var leaveMotion = Motion.Reduced ? null : leaving!.Content as IPageMotion;
        if (enterMotion != null || leaveMotion != null)
        {
            var overlap = 0d;
            if (leaveMotion != null) overlap = Math.Min(LeaveStaged(leaving!, leaveMotion) * .3, MaxWait);
            else Leave(leaving!, MotionVariant.Fade);
            Motion.Reset(entering);
            if (enterMotion != null)
            {
                entering.UpdateLayout();
                var stage = new Stage { Delay = overlap, Pace = EnterPace, StopAtEnd = true, Name = $"enter {entering.Content.GetType().Name}" };
                // nothing of the new page shows before its choreography starts
                stage.Fade(entering, 0, 1, 0, .001);
                enterMotion.Enter(stage);
                _stages[entering] = stage.Run();
            }
            else Motion.Show(entering, MotionVariant.Fade);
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

    private ContentPresenter Create(object item)
    {
        var tab = item as TabItem ?? ItemContainerGenerator.ContainerFromItem(item) as TabItem;
        var page = new ContentPresenter
        {
            Content = tab != null ? tab.Content : item,
            ContentTemplate = tab?.ContentTemplate ?? ContentTemplate,
            ContentTemplateSelector = tab?.ContentTemplateSelector ?? ContentTemplateSelector
        };
        _pages[item] = page;
        _host!.Children.Add(page);
        return page;
    }

    /// <summary>
    /// Builds the pages not visited yet while the app is idle, one per pass: each is laid out hidden
    /// (templates, bindings, Loaded) and collapsed again, so its first visit costs a few ms instead of
    /// the ~40 ms that made that click late.
    /// </summary>
    public async void Prepare()
    {
        var items = new List<object>();
        foreach (var item in Items) items.Add(item);
        foreach (var item in items)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (_host == null || !IsLoaded || PageOf(item) != null) continue;
            using (FrameTrace.Time("prepare page"))
            {
                var page = Create(item);
                page.Visibility = Visibility.Hidden;
                page.IsHitTestVisible = false;
                page.UpdateLayout();
            }
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            // selected meanwhile: Sync already showed it
            if (!ReferenceEquals(PageOf(item), SelectedPage) && PageOf(item) is { Visibility: Visibility.Hidden } built)
                built.Visibility = Visibility.Collapsed;
        }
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

    private void StopStage(ContentPresenter page)
    {
        if (!_stages.Remove(page, out var stage)) return;
        stage.Stop();
    }

    /// <summary>Starts a page's exit and returns its length; the page collapses when it ends.</summary>
    private double LeaveStaged(ContentPresenter page, IPageMotion motion)
    {
        StopStage(page);
        Motion.Reset(page);
        var stage = new Stage { Pace = LeavePace, Name = $"leave {page.Content.GetType().Name}" };
        motion.Leave(stage);
        _stages[page] = stage.Run();
        Collapse(page, stage);
        return stage.Length;
    }

    private async void Collapse(ContentPresenter page, Stage stage)
    {
        // False when the page was re-selected (or reset) mid-exit: its entrance owns it now.
        if (!await stage.Finished || ReferenceEquals(page, SelectedPage)) return;
        page.Visibility = Visibility.Collapsed;
        StopStage(page);
    }

    /// <summary>Plays the selected page's entrance from scratch, e.g. when the workspace first appears.</summary>
    public void PlayEntrance(double delay = 0)
    {
        if (Motion.Reduced || SelectedPage is not { Content: IPageMotion motion } page) return;
        StopStage(page);
        page.UpdateLayout();
        var stage = new Stage { Delay = delay, StopAtEnd = true };
        stage.Fade(page, 0, 1, 0, .001);
        motion.Enter(stage);
        _stages[page] = stage.Run();
    }

    private async void Leave(ContentPresenter page, MotionVariant toward)
    {
        // Hide reports false when the page was re-selected mid-exit; Show has taken it over then.
        if (!await Motion.Hide(page, toward) || ReferenceEquals(page, SelectedPage)) return;
        Motion.Reset(page);
        page.Visibility = Visibility.Collapsed;
    }
}
