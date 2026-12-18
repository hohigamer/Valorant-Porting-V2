using System;
using System.Windows;
using System.Windows.Controls;

namespace ValorantPorting.Views.Controls;

/// <summary>Uniform rows, centered as a group, with room for card focus and hover effects.</summary>
public sealed class CenteredWrapPanel : Panel
{
    private Size _cell;

    public static readonly DependencyProperty LeftAlignRowsProperty = DependencyProperty.Register(
        nameof(LeftAlignRows), typeof(bool), typeof(CenteredWrapPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsArrange));

    public bool LeftAlignRows
    {
        get => (bool)GetValue(LeftAlignRowsProperty);
        set => SetValue(LeftAlignRowsProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0, height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            width = Math.Max(width, child.DesiredSize.Width);
            height = Math.Max(height, child.DesiredSize.Height);
        }
        _cell = new Size(Math.Max(1, width), Math.Max(1, height));
        if (InternalChildren.Count == 0) return new Size();
        var columns = Columns(availableSize.Width);
        var rows = (int)Math.Ceiling(InternalChildren.Count / (double)columns);
        return new Size(columns * _cell.Width, rows * _cell.Height);
    }

    private int Columns(double width) => double.IsInfinity(width)
        ? Math.Max(1, InternalChildren.Count)
        : Math.Max(1, Math.Min(InternalChildren.Count, (int)Math.Floor(width / _cell.Width)));

    protected override Size ArrangeOverride(Size finalSize)
    {
        var columns = Columns(finalSize.Width);
        var left = LeftAlignRows ? 0 : Math.Max(0, (finalSize.Width - columns * _cell.Width) / 2);
        for (var index = 0; index < InternalChildren.Count; index++)
            InternalChildren[index].Arrange(new Rect(
                left + index % columns * _cell.Width,
                index / columns * _cell.Height, _cell.Width, _cell.Height));
        return finalSize;
    }
}
