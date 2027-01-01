using System;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ValorantPorting.Views.Controls;

/// <summary>
/// The card grid: uniform cells in rows, centered as a group, with room for card focus and hover
/// effects. Only the cards on screen and a little around it exist. A category holds thousands of cards:
/// laying them all out froze the window for most of a second the first time it opened, and drawing
/// them slowed every animation over the page.
/// </summary>
public sealed class VirtualizingCardPanel : VirtualizingPanel, IScrollInfo
{
    // Cards kept ready around the view, in screens: scrolling a little never waits for new cards,
    // and their art is already loading when they come into view.
    private const double CacheBefore = 1, CacheAfter = 1.5;
    private const double WheelStep = 48;

    private Size _cell = Size.Empty;
    private Size _extent, _viewport;
    private Point _offset;
    private int _columns = 1;

    public static readonly DependencyProperty LeftAlignRowsProperty = DependencyProperty.Register(
        nameof(LeftAlignRows), typeof(bool), typeof(VirtualizingCardPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsArrange));

    /// <summary>Centers the grid as if its rows were full, so a short filtered list starts where a full one would.</summary>
    public bool LeftAlignRows
    {
        get => (bool)GetValue(LeftAlignRowsProperty);
        set => SetValue(LeftAlignRowsProperty, value);
    }

    private int ItemCount => ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;

    protected override Size MeasureOverride(Size availableSize)
    {
        // Touching the children first makes sure the generator exists.
        _ = InternalChildren;
        var generator = ItemContainerGenerator;
        var count = ItemCount;
        if (count == 0)
        {
            if (InternalChildren.Count > 0) RemoveInternalChildRange(0, InternalChildren.Count);
            UpdateScrollInfo(availableSize, new Size(0, 0));
            return new Size(0, 0);
        }

        if (_cell.IsEmpty) _cell = MeasureCell(generator);
        var width = double.IsInfinity(availableSize.Width) ? _cell.Width * Math.Min(count, 8) : availableSize.Width;
        _columns = Math.Max(1, Math.Min(count, (int)Math.Floor(width / _cell.Width)));
        var rows = (int)Math.Ceiling(count / (double)_columns);
        var viewHeight = double.IsInfinity(availableSize.Height) ? rows * _cell.Height : availableSize.Height;
        UpdateScrollInfo(new Size(width, viewHeight), new Size(width, rows * _cell.Height));

        // the rows in view, plus the cache around them
        var firstRow = Math.Max(0, (int)Math.Floor((_offset.Y - viewHeight * CacheBefore) / _cell.Height));
        var lastRow = Math.Min(rows - 1, (int)Math.Ceiling((_offset.Y + viewHeight * (1 + CacheAfter)) / _cell.Height));
        var first = firstRow * _columns;
        var last = Math.Min(count - 1, (lastRow + 1) * _columns - 1);

        Realize(generator, first, last);
        Release(generator, first, last);

        var size = new Size(_cell.Width, _cell.Height);
        foreach (UIElement child in InternalChildren) child.Measure(size);
        return new Size(width, Math.Min(viewHeight, rows * _cell.Height));
    }

    // Every card has the same size: the first one tells it.
    private Size MeasureCell(IItemContainerGenerator generator)
    {
        var position = generator.GeneratorPositionFromIndex(0);
        using (generator.StartAt(position, GeneratorDirection.Forward, true))
        {
            if (generator.GenerateNext(out var fresh) is UIElement child)
            {
                if (fresh)
                {
                    InsertInternalChild(position.Offset == 0 ? position.Index : position.Index + 1, child);
                    generator.PrepareItemContainer(child);
                }
                child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (child.DesiredSize.Width > 0 && child.DesiredSize.Height > 0) return child.DesiredSize;
            }
        }
        return Size.Empty;
    }

    private void Realize(IItemContainerGenerator generator, int first, int last)
    {
        var position = generator.GeneratorPositionFromIndex(first);
        var childIndex = position.Offset == 0 ? position.Index : position.Index + 1;
        using (generator.StartAt(position, GeneratorDirection.Forward, true))
        {
            for (var index = first; index <= last; index++, childIndex++)
            {
                if (generator.GenerateNext(out var fresh) is not UIElement child) break;
                if (fresh)
                {
                    if (childIndex >= InternalChildren.Count) AddInternalChild(child);
                    else InsertInternalChild(childIndex, child);
                    generator.PrepareItemContainer(child);
                }
            }
        }
    }

    // Drops the cards outside [first, last], except one holding the keyboard: removing it would lose
    // the focus, and the arrows with it.
    private void Release(IItemContainerGenerator generator, int first, int last)
    {
        for (var i = InternalChildren.Count - 1; i >= 0; i--)
        {
            var index = generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (index >= first && index <= last) continue;
            if (InternalChildren[i].IsKeyboardFocusWithin) continue;
            generator.Remove(new GeneratorPosition(i, 0), 1);
            RemoveInternalChildRange(i, 1);
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_cell.IsEmpty) return finalSize;
        var generator = ItemContainerGenerator;
        var span = LeftAlignRows ? Math.Max(1, (int)Math.Floor(finalSize.Width / _cell.Width)) : _columns;
        var left = Math.Max(0, (finalSize.Width - span * _cell.Width) / 2);
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var index = generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (index < 0) continue;
            InternalChildren[i].Arrange(new Rect(
                left + index % _columns * _cell.Width - _offset.X,
                index / _columns * _cell.Height - _offset.Y, _cell.Width, _cell.Height));
        }
        return finalSize;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        switch (args.Action)
        {
            case NotifyCollectionChangedAction.Remove:
            case NotifyCollectionChangedAction.Replace:
                RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
                break;
            case NotifyCollectionChangedAction.Move:
                RemoveInternalChildRange(args.OldPosition.Index, args.ItemUICount);
                break;
            case NotifyCollectionChangedAction.Reset:
                _cell = Size.Empty;
                break;
        }
        base.OnItemsChanged(sender, args);
    }

    protected override void OnClearChildren()
    {
        base.OnClearChildren();
        _cell = Size.Empty;
    }

    /// <summary>Scrolls a card that may not exist yet into view (keyboard, search, random pick).</summary>
    protected override void BringIndexIntoView(int index)
    {
        if (index < 0 || _cell.IsEmpty) return;
        var top = index / _columns * _cell.Height;
        if (top < _offset.Y) SetVerticalOffset(top);
        else if (top + _cell.Height > _offset.Y + _viewport.Height) SetVerticalOffset(top + _cell.Height - _viewport.Height);
        UpdateLayout();
    }

    // ===== IScrollInfo =====

    public ScrollViewer? ScrollOwner { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset.X;
    public double VerticalOffset => _offset.Y;

    private void UpdateScrollInfo(Size viewport, Size extent)
    {
        var changed = viewport != _viewport || extent != _extent;
        _viewport = viewport;
        _extent = extent;
        var clamped = Math.Max(0, Math.Min(_offset.Y, _extent.Height - _viewport.Height));
        if (clamped != _offset.Y) { _offset.Y = clamped; changed = true; }
        if (changed) ScrollOwner?.InvalidateScrollInfo();
    }

    public void SetVerticalOffset(double offset)
    {
        offset = Math.Max(0, Math.Min(offset, _extent.Height - _viewport.Height));
        if (offset == _offset.Y) return;
        _offset.Y = offset;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    public void SetHorizontalOffset(double offset) { }
    public void LineUp() => SetVerticalOffset(_offset.Y - WheelStep);
    public void LineDown() => SetVerticalOffset(_offset.Y + WheelStep);
    public void PageUp() => SetVerticalOffset(_offset.Y - _viewport.Height);
    public void PageDown() => SetVerticalOffset(_offset.Y + _viewport.Height);
    public void MouseWheelUp() => SetVerticalOffset(_offset.Y - WheelStep * SystemParameters.WheelScrollLines / 3);
    public void MouseWheelDown() => SetVerticalOffset(_offset.Y + WheelStep * SystemParameters.WheelScrollLines / 3);
    public void LineLeft() { }
    public void LineRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (rectangle.IsEmpty || !IsAncestorOf(visual)) return Rect.Empty;
        // where the rectangle sits on screen, then scroll just enough to show it whole
        var box = visual.TransformToAncestor(this).TransformBounds(rectangle);
        var top = box.Top + _offset.Y;
        if (box.Top < 0) SetVerticalOffset(top);
        else if (box.Bottom > _viewport.Height) SetVerticalOffset(top + Math.Min(box.Height, _viewport.Height) - _viewport.Height);
        return rectangle;
    }
}
