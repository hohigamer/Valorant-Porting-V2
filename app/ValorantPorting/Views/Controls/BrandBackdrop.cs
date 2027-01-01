using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantPorting.Views.Controls;

/// <summary>Resolution-independent workspace grid, light and watermark.</summary>
public sealed class BrandBackdrop : FrameworkElement
{
    private static readonly Geometry Watermark = CreateWatermark();

    // The app's own VP mark (LogoIcon in Theme.xaml) as a single shape.
    private static Geometry CreateWatermark()
    {
        var mark = Geometry.Combine(
            Geometry.Parse("M110,243 H237 L421,575 486,461 H613 L420,795 Z"),
            Geometry.Parse("M365,403 L458,243 H739 L680,345 H512 L423,500 Z " +
                "M703,345 L762,243 H821 L914,403 821,563 H695 L600,727 431,820 639,461 H762 L796,403 763,345 Z"),
            GeometryCombineMode.Union, null);
        mark.Freeze();
        return mark;
    }

    public static readonly DependencyProperty SidebarProperty = DependencyProperty.Register(
        nameof(Sidebar), typeof(bool), typeof(BrandBackdrop),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty QuietProperty = DependencyProperty.Register(
        nameof(Quiet), typeof(bool), typeof(BrandBackdrop), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(BrandBackdrop), new FrameworkPropertyMetadata(24d, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }
    public bool Quiet { get => (bool)GetValue(QuietProperty); set => SetValue(QuietProperty, value); }
    public bool Sidebar { get => (bool)GetValue(SidebarProperty); set => SetValue(SidebarProperty, value); }

    private static readonly DependencyProperty TintProperty = DependencyProperty.Register(
        "Tint", typeof(Color), typeof(BrandBackdrop),
        new FrameworkPropertyMetadata(Colors.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

    public BrandBackdrop()
    {
        IsHitTestVisible = Focusable = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        SetResourceReference(TintProperty, "AccentRedColor");
    }

    private static readonly Color SidebarBase = Color.FromRgb(12, 21, 30);
    private static readonly Color PanelBase = Color.FromRgb(20, 31, 43);
    private readonly DitheredLight _glow = new();
    private ImageSource? _floorLight;
    private (int Height, double Scale, Color Tint) _floorLightKey;

    /// <summary>
    /// The sidebar background lit from the floor: a vertical gradient eased so it has no visible
    /// start, rendered at device pixels with ±1 level of noise. A faint light over a dark colour
    /// spans only a dozen 8-bit levels in some channels, and without the noise each level shows
    /// as a flat band tens of pixels tall. The gradient is vertical, so a narrow strip tiles.
    /// </summary>
    private ImageSource FloorLight(double height, Color tint)
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
        var rows = Math.Max(1, (int)Math.Ceiling(height * scale));
        if (_floorLight != null && _floorLightKey == (rows, scale, tint)) return _floorLight;
        const int columns = 64;
        var pixels = new byte[columns * rows * 4];
        var random = new Random(7);
        for (var y = 0; y < rows; y++)
        {
            // 0 at the floor, 1 where the light ends, a little above the middle of the rail.
            var t = Math.Clamp((rows - 1 - y) / (rows * .58), 0, 1);
            var light = .24 * Math.Pow(1 - t, 2.4);
            double r = SidebarBase.R + (tint.R - SidebarBase.R) * light,
                   g = SidebarBase.G + (tint.G - SidebarBase.G) * light,
                   b = SidebarBase.B + (tint.B - SidebarBase.B) * light;
            for (var x = 0; x < columns; x++)
            {
                // Triangular noise: the sum of two uniform draws hides the banding without adding grain.
                var noise = random.NextDouble() - random.NextDouble();
                var i = (y * columns + x) * 4;
                pixels[i] = (byte)Math.Clamp(Math.Round(b + noise), 0, 255);
                pixels[i + 1] = (byte)Math.Clamp(Math.Round(g + noise), 0, 255);
                pixels[i + 2] = (byte)Math.Clamp(Math.Round(r + noise), 0, 255);
                pixels[i + 3] = 255;
            }
        }
        var bitmap = BitmapSource.Create(columns, rows, 96 * scale, 96 * scale, PixelFormats.Bgra32, null, pixels, columns * 4);
        bitmap.Freeze();
        _floorLightKey = (rows, scale, tint);
        return _floorLight = bitmap;
    }

    private const double Bevel = 16, Corner = 10;

    // Rounded panel with a single bevelled corner at the bottom right.
    private static Geometry Panel(double w, double h, double inset = 0)
    {
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            var r = new Size(Corner - inset, Corner - inset);
            path.BeginFigure(new Point(inset + Corner, inset), true, true);
            path.LineTo(new Point(w - inset - Corner, inset), true, false);
            path.ArcTo(new Point(w - inset, inset + Corner), r, 0, false, SweepDirection.Clockwise, true, false);
            path.LineTo(new Point(w - inset, h - inset - Bevel), true, false);
            path.LineTo(new Point(w - inset - Bevel, h - inset), true, false);
            path.LineTo(new Point(inset + Corner, h - inset), true, false);
            path.ArcTo(new Point(inset, h - inset - Corner), r, 0, false, SweepDirection.Clockwise, true, false);
            path.LineTo(new Point(inset, inset + Corner), true, false);
            path.ArcTo(new Point(inset + Corner, inset), r, 0, false, SweepDirection.Clockwise, true, false);
        }
        shape.Freeze();
        return shape;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 2 || h < 2) return;
        var bounds = new Rect(0, 0, w, h);
        var tint = (Color)GetValue(TintProperty);
        Color Alpha(byte a) => Color.FromArgb(a, tint.R, tint.G, tint.B);
        var panel = Sidebar ? null : Panel(w, h);
        dc.PushClip(panel ?? new RectangleGeometry(bounds));
        if (Sidebar)
        {
            // Lit from below, behind the update panel, with the right edge catching the light.
            var image = FloorLight(h, tint);
            var tile = new ImageBrush(image)
            {
                TileMode = TileMode.Tile, Stretch = Stretch.Fill,
                Viewport = new Rect(0, 0, image.Width, h), ViewportUnits = BrushMappingMode.Absolute
            };
            RenderOptions.SetBitmapScalingMode(tile, BitmapScalingMode.NearestNeighbor);
            dc.DrawRectangle(tile, null, bounds);
            var edge = new LinearGradientBrush(Alpha(0), Alpha(60), new Point(0, 0), new Point(0, 1));
            dc.DrawRectangle(edge, null, new Rect(w - 1, h * .45, 1, h * .55));
        }
        else
        {
            // The light from the top right corner, dithered like the sidebar's.
            _glow.Draw(dc, this, bounds.Size,
                new GlowSpec(PanelBase, tint, PanelBase, (Quiet ? 8 : 25) / 255.0, new Point(.92, 0), .55, .75));
        }
        if (panel != null)
        {
            var grid = new Pen(new SolidColorBrush(Color.FromArgb(6,236,232,225)), 1);
            for (double x = 24.5; x < w; x += 48) dc.DrawLine(grid, new Point(x,0), new Point(x,h));
            for (double y = 24.5; y < h; y += 48) dc.DrawLine(grid, new Point(0,y), new Point(w,y));
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(16,236,232,225)), 1), Panel(w, h, .5));
            // The two brand accents: a short marker on the top edge and the lit bevel at the bottom right.
            dc.DrawRectangle(new SolidColorBrush(tint), null, new Rect(28, 0, 30, 2));
            var bevel = new LinearGradientBrush(Alpha(0), tint, new Point(0, 1), new Point(1, 0));
            var pen = new Pen(new SolidColorBrush(tint), 1.5) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
            dc.DrawLine(pen, new Point(w - Bevel - 1, h - .75), new Point(w - .75, h - Bevel - 1));
            dc.DrawRectangle(bevel, null, new Rect(w - Bevel - 70, h - 1.5, 70, 1.5));
            dc.DrawRectangle(new LinearGradientBrush(Alpha(0), tint, 90), null, new Rect(w - 1.5, h - Bevel - 70, 1.5, 70));
        }
        if (!Quiet && w > 80 && h > 80)
        {
            var markBounds = Watermark.Bounds;
            // On compact windows leave room above the mark for the Home release cards.
            var height = Sidebar ? w * .4 : Math.Clamp(h - 530, h * .16, h * .29);
            var scale = Math.Min(Math.Min(height, h - 80) / markBounds.Height, (w - 80) / markBounds.Width);
            dc.PushTransform(new TranslateTransform(w - 40 - markBounds.Right * scale,
                h - 40 - markBounds.Bottom * scale));
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.DrawGeometry(new SolidColorBrush(Alpha(15)), null, Watermark);
            dc.Pop();
            dc.Pop();
        }
        dc.Pop();
    }
}
