using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ValorantPorting.Views.Extensions;

/// <summary>
/// Wheel scrolling that glides instead of jumping a notch at a time, and the scroll bar's quiet
/// states. Each notch moves a target; every frame the content closes a share of the distance that
/// depends on elapsed time, so fast wheeling accumulates into one continuous move at any refresh
/// rate. With reduced motion the wheel keeps its native, instant steps.
/// </summary>
public static class SmoothScroll
{
    /// <summary>Distance of one notch at the default three wheel lines.</summary>
    private const double Step = 110;
    /// <summary>Time constant of the glide: 95% of the way after about three of these.</summary>
    private const double Tau = .085;

    private sealed class Glide { public double Target, Last; }
    private static readonly ConditionalWeakTable<ScrollViewer, Glide> Glides = new();
    private static readonly HashSet<ScrollViewer> Moving = [];
    private static TimeSpan _frame;

    public static void Install() => EventManager.RegisterClassHandler(typeof(ScrollViewer),
        UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnWheel));

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || Motion.Reduced || Keyboard.Modifiers != ModifierKeys.None || sender is not ScrollViewer viewer) return;
        if (!CanGlide(viewer) || HasInnerScroller(e.OriginalSource as DependencyObject, viewer)) return;
        var glide = Glides.GetOrCreateValue(viewer);
        if (!Moving.Contains(viewer)) glide.Target = glide.Last = viewer.VerticalOffset;
        var step = Math.Min(viewer.ViewportHeight * .8, Step * SystemParameters.WheelScrollLines / 3.0);
        glide.Target = Math.Clamp(glide.Target - e.Delta / 120.0 * step, 0, viewer.ScrollableHeight);
        e.Handled = true;
        if (Moving.Add(viewer) && Moving.Count == 1)
        {
            _frame = TimeSpan.Zero;
            CompositionTarget.Rendering += Tick;
        }
    }

    private static bool CanGlide(ScrollViewer viewer) =>
        viewer.ScrollableHeight > 0 && viewer.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled && PixelBased(viewer);

    // Lists that scroll by item report offsets in items: gliding those would crawl.
    private static bool PixelBased(ScrollViewer viewer) => !viewer.CanContentScroll || ItemsHost(viewer) switch
    {
        VirtualizingStackPanel panel => VirtualizingPanel.GetScrollUnit(ItemsControl.GetItemsOwner(panel) ?? (DependencyObject)panel) == ScrollUnit.Pixel,
        StackPanel => false,
        _ => true
    };

    private static Panel? ItemsHost(DependencyObject node)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is Panel { IsItemsHost: true } host) return host;
            if (child is ScrollBar) continue;
            if (ItemsHost(child) is { } found) return found;
        }
        return null;
    }

    // The wheel tunnels from the window down, so the outer viewer hears it first: leave it to the
    // innermost one that can scroll, which receives it next.
    private static bool HasInnerScroller(DependencyObject? source, ScrollViewer viewer)
    {
        for (var node = source; node != null && node != viewer; node = node is Visual or System.Windows.Media.Media3D.Visual3D
                 ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is ScrollViewer inner && inner.ScrollableHeight > 0 && inner.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled)
                return true;
        return false;
    }

    private static void Tick(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _frame) return; // raised more than once for the same frame
        var elapsed = _frame == TimeSpan.Zero ? 1 / 60.0 : Math.Min((now - _frame).TotalSeconds, .05);
        _frame = now;
        var share = 1 - Math.Exp(-elapsed / Tau);
        foreach (var viewer in Moving.ToArray())
        {
            var glide = Glides.GetOrCreateValue(viewer);
            // Moved by something else (thumb, keyboard, bringing an item into view): hand over.
            if (!viewer.IsLoaded || Math.Abs(viewer.VerticalOffset - glide.Last) > 1.5) { Moving.Remove(viewer); continue; }
            var target = Math.Min(glide.Target, viewer.ScrollableHeight);
            // From where the glide left it, not the offset read back: lists round it to whole pixels,
            // and the last small steps would round away and never arrive.
            var next = glide.Last + (target - glide.Last) * share;
            if (Math.Abs(target - next) < .5) { next = target; Moving.Remove(viewer); }
            viewer.ScrollToVerticalOffset(next);
            glide.Last = next;
        }
        if (Moving.Count == 0) CompositionTarget.Rendering -= Tick;
    }

    // ===== Scroll bar =====

    /// <summary>
    /// Set by the ScrollBar style. The thumb rests as a thin, faint line; it brightens while the
    /// content moves, widens with a rail behind it under the pointer, and turns red while dragged.
    /// </summary>
    public static readonly DependencyProperty QuietBarProperty = DependencyProperty.RegisterAttached(
        "QuietBar", typeof(bool), typeof(SmoothScroll), new PropertyMetadata(false, OnQuietBarChanged));
    public static bool GetQuietBar(DependencyObject target) => (bool)target.GetValue(QuietBarProperty);
    public static void SetQuietBar(DependencyObject target, bool value) => target.SetValue(QuietBarProperty, value);

    private sealed class Bar
    {
        public required ScrollBar Owner;
        public Thumb? Thumb;
        public Border? Fill;
        public FrameworkElement? Rail;
        public ScaleTransform Scale = new(1, 1);
        public DispatcherTimer? Settle;
        public bool Active;
    }
    private static readonly ConditionalWeakTable<ScrollBar, Bar> Bars = new();

    private static void OnQuietBarChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is not ScrollBar owner || e.NewValue is not true) return;
        var bar = new Bar { Owner = owner };
        Bars.AddOrUpdate(owner, bar);
        owner.Loaded += (_, _) => Attach(bar);
        owner.MouseEnter += (_, _) => Update(bar);
        owner.MouseLeave += (_, _) => Update(bar);
        owner.ValueChanged += (_, _) => Stir(bar);
    }

    private static void Attach(Bar bar)
    {
        if (bar.Fill != null) return;
        bar.Owner.ApplyTemplate();
        bar.Rail = bar.Owner.Template.FindName("Rail", bar.Owner) as FrameworkElement;
        bar.Thumb = bar.Owner.Track?.Thumb;
        if (bar.Thumb == null) return;
        bar.Thumb.ApplyTemplate();
        bar.Fill = bar.Thumb.Template.FindName("Fill", bar.Thumb) as Border;
        if (bar.Fill == null) return;
        if (bar.Owner.Orientation == Orientation.Horizontal && bar.Fill.Parent is Border lane)
        {
            lane.Padding = new Thickness(4, 0, 4, 0);
            (bar.Fill.Width, bar.Fill.Height) = (double.NaN, 6);
            (bar.Fill.HorizontalAlignment, bar.Fill.VerticalAlignment) = (HorizontalAlignment.Stretch, VerticalAlignment.Center);
        }
        bar.Fill.RenderTransformOrigin = new Point(.5, .5);
        bar.Fill.RenderTransform = bar.Scale;
        bar.Thumb.DragStarted += (_, _) => Update(bar);
        bar.Thumb.DragCompleted += (_, _) => Update(bar);
        Update(bar, instant: true);
    }

    // The content moved: light the thumb for a moment so the position reads without staring at it.
    private static void Stir(Bar bar)
    {
        if (bar.Fill == null || !bar.Owner.IsLoaded) return;
        bar.Settle ??= CreateSettle(bar);
        bar.Settle.Stop();
        bar.Settle.Start();
        if (bar.Active) return;
        bar.Active = true;
        Update(bar);
    }

    private static DispatcherTimer CreateSettle(Bar bar)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(.9) };
        timer.Tick += (_, _) => { timer.Stop(); bar.Active = false; Update(bar); };
        return timer;
    }

    private static void Update(Bar bar, bool instant = false)
    {
        if (bar.Fill == null) return;
        var dragging = bar.Thumb?.IsDragging == true;
        var near = dragging || bar.Owner.IsMouseOver;
        bar.Fill.SetResourceReference(Border.BackgroundProperty, dragging ? "AccentRedBrush" : "MainTextBrush");
        var seconds = instant ? 0 : Motion.Hover;
        Motion.Animate(bar.Fill, UIElement.OpacityProperty, dragging ? 1 : near ? .5 : bar.Active ? .4 : .18, seconds);
        var vertical = bar.Owner.Orientation == Orientation.Vertical;
        Motion.Animate(bar.Scale, vertical ? ScaleTransform.ScaleXProperty : ScaleTransform.ScaleYProperty, near ? 1 : .5, seconds);
        if (bar.Rail != null) Motion.Animate(bar.Rail, UIElement.OpacityProperty, near ? 1 : 0, seconds);
    }
}
