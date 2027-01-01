using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Views.Controls;

/// <summary>
/// One shared highlight that slides to the selected item of a panel instead of each item lighting
/// up on its own, so a selection change reads as movement from the old item to the new one. Place
/// it in the same Grid cell as the panel, behind it. It follows TabItem.IsSelected and buttons whose
/// AutomationProperties.ItemStatus is "Selected".
/// </summary>
public sealed class SelectionIndicator : Decorator
{
    public static readonly DependencyProperty TargetProperty = DependencyProperty.Register(
        nameof(Target), typeof(Panel), typeof(SelectionIndicator), new PropertyMetadata(null, (d, e) => ((SelectionIndicator)d).Attach((Panel?)e.OldValue, (Panel?)e.NewValue)));
    public Panel? Target
    {
        get => (Panel?)GetValue(TargetProperty);
        set => SetValue(TargetProperty, value);
    }

    /// <summary>Space inside each item the highlight leaves out (e.g. an item's own spacing).</summary>
    public Thickness Inset { get; set; }

    private static readonly DependencyPropertyDescriptor SelectedTab =
        DependencyPropertyDescriptor.FromProperty(TabItem.IsSelectedProperty, typeof(TabItem));
    private static readonly DependencyPropertyDescriptor ItemStatus =
        DependencyPropertyDescriptor.FromProperty(AutomationProperties.ItemStatusProperty, typeof(UIElement));

    private readonly TranslateTransform _offset = new();
    private bool _placed, _queued;

    public SelectionIndicator()
    {
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        IsHitTestVisible = false;
        RenderTransform = _offset;
        Opacity = 0;
        Loaded += (_, _) => Queue();
        // A page hidden by its tab control lays out again when it returns; place once it has sizes.
        IsVisibleChanged += (_, _) => Queue();
    }

    private void Attach(Panel? old, Panel? panel)
    {
        if (old != null)
        {
            old.SizeChanged -= OnLayoutChanged;
            old.LayoutUpdated -= OnPanelLayout;
        }
        if (panel == null) return;
        panel.SizeChanged += OnLayoutChanged;
        // Items can be generated after the panel exists (TabControl); watch them as they arrive.
        panel.LayoutUpdated += OnPanelLayout;
        Queue();
    }

    private int _watched;
    private void OnPanelLayout(object? sender, EventArgs e)
    {
        if (Target == null || Target.Children.Count == _watched) return;
        for (var i = _watched; i < Target.Children.Count; i++)
        {
            var child = Target.Children[i];
            if (child is FrameworkElement element) element.SizeChanged += OnLayoutChanged;
            if (child is TabItem) SelectedTab.AddValueChanged(child, OnSelectionChanged);
            else if (child is ButtonBase or ContentControl) ItemStatus.AddValueChanged(child, OnSelectionChanged);
        }
        _watched = Target.Children.Count;
        Queue();
    }

    private void OnLayoutChanged(object sender, SizeChangedEventArgs e) => Queue();
    private void OnSelectionChanged(object? sender, EventArgs e) => Queue();

    // Measure after layout settles, so the item has its final position before the highlight moves.
    private void Queue()
    {
        if (_queued) return;
        _queued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Place);
    }

    private static bool IsSelected(UIElement child) => child switch
    {
        TabItem tab => tab.IsSelected,
        _ => AutomationProperties.GetItemStatus(child) == "Selected"
    };

    private void Place()
    {
        _queued = false;
        if (Target == null || !IsLoaded || VisualParent is not Visual parent) return;
        UIElement? selected = null;
        foreach (UIElement child in Target.Children)
            if (child.IsVisible && child.RenderSize.Height > 0 && IsSelected(child)) { selected = child; break; }

        if (selected == null || !selected.IsDescendantOf(parent))
        {
            Motion.Animate(this, OpacityProperty, 0, Motion.Hover);
            _placed = false;
            return;
        }
        var origin = LayoutOffset(selected, parent, new Point(Inset.Left, Inset.Top));
        var width = Math.Max(0, selected.RenderSize.Width - Inset.Left - Inset.Right);
        var height = Math.Max(0, selected.RenderSize.Height - Inset.Top - Inset.Bottom);
        Width = width;

        var glide = _placed && !Motion.Reduced && Opacity > .01;
        if (glide)
        {
            Motion.Animate(_offset, TranslateTransform.XProperty, origin.X, Motion.Indicator);
            Motion.Animate(_offset, TranslateTransform.YProperty, origin.Y, Motion.Indicator);
            Motion.Animate(this, HeightProperty, height, Motion.Indicator);
        }
        else
        {
            _offset.BeginAnimation(TranslateTransform.XProperty, null);
            _offset.BeginAnimation(TranslateTransform.YProperty, null);
            BeginAnimation(HeightProperty, null);
            _offset.X = origin.X;
            _offset.Y = origin.Y;
            Height = height;
        }
        if (Opacity < 1) Motion.Animate(this, OpacityProperty, 1, Motion.Hover);
        _placed = true;
    }

    // The item's place in layout, leaving out render transforms: an item caught mid-entrance (sliding
    // in) would otherwise leave the highlight parked where it was when measured.
    private static Point LayoutOffset(Visual item, Visual ancestor, Point point)
    {
        for (var visual = item; visual != null && !ReferenceEquals(visual, ancestor); visual = VisualTreeHelper.GetParent(visual) as Visual)
            point += VisualTreeHelper.GetOffset(visual);
        return point;
    }
}
