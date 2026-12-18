using System.Windows;
using System.Windows.Media;

namespace ValorantPorting.Views.Controls;

/// <summary>The three slanted accent strokes that close a section heading.</summary>
public sealed class HeadingMark : FrameworkElement
{
    private static readonly DependencyProperty TintProperty = DependencyProperty.Register(
        "Tint", typeof(Color), typeof(HeadingMark),
        new FrameworkPropertyMetadata(Colors.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

    public HeadingMark()
    {
        Width = 24;
        Height = 12;
        Margin = new Thickness(14, 0, 0, 0);
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = Focusable = false;
        SetResourceReference(TintProperty, "AccentRedColor");
    }

    protected override void OnRender(DrawingContext dc)
    {
        var brush = new SolidColorBrush((Color)GetValue(TintProperty));
        var h = ActualHeight;
        const double stroke = 3, lean = 6, step = 7.5;
        for (var i = 0; i < 3; i++)
        {
            var x = i * step;
            var bar = new StreamGeometry();
            using (var path = bar.Open())
            {
                path.BeginFigure(new Point(x, h), true, true);
                path.PolyLineTo(new Point[] { new(x + lean, 0), new(x + lean + stroke, 0), new(x + stroke, h) }, false, false);
            }
            dc.DrawGeometry(brush, null, bar);
        }
    }
}
