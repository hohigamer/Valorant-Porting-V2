using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace ValorantPorting.Views.Controls;

/// <summary>Resolution-independent workspace grid and drifting watermark.</summary>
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
    private readonly TranslateTransform drift = new();
    // The watermark drifts 32 px over 13 s and back. It moves in whole pixels, a few times a second:
    // animated smoothly it moved 0.04 px per frame, invisible, yet redrew it and every card over it
    // at 60 fps, which took 2-4 ms of each frame from every other animation.
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _drifting;

    public BrandBackdrop()
    {
        IsHitTestVisible = Focusable = false;
        SetResourceReference(TintProperty, "AccentRedColor");
        _drifting = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        _drifting.Tick += (_, _) => Drift();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && !Quiet && SystemParameters.ClientAreaAnimation && (RenderCapability.Tier >> 16) > 0)
            {
                Drift();
                _drifting.Start();
            }
            else _drifting.Stop();
        };
    }

    private void Drift()
    {
        var pixel = 1 / VisualTreeHelper.GetDpi(this).DpiScaleY;
        var y = 2 - 16 * Math.Cos(Math.PI * Clock.Elapsed.TotalSeconds / 13);
        y = Math.Round(y / pixel) * pixel;
        if (y != drift.Y) drift.Y = y;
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
        dc.DrawRectangle(new SolidColorBrush(Sidebar ? Color.FromRgb(12,21,30) : Color.FromRgb(20,31,43)), null, bounds);
        var center = Sidebar ? new Point(.4,1) : new Point(.92,0);
        var glow = new RadialGradientBrush(Alpha(Quiet ? (byte)8 : (byte)25), Alpha(0))
            { Center = center, GradientOrigin = center, RadiusX = .55, RadiusY = .75 };
        dc.DrawRectangle(glow, null, bounds);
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
            // Keep both wings inside the panel throughout the full drift cycle.
            var markBounds = Watermark.Bounds;
            // On compact windows leave room above the mark for the Home release cards.
            var height = Sidebar ? w * .4 : Math.Clamp(h - 530, h * .16, h * .29);
            var scale = Math.Min(Math.Min(height, h - 80) / markBounds.Height, (w - 80) / markBounds.Width);
            dc.PushTransform(drift);
            dc.PushTransform(new TranslateTransform(w - 40 - markBounds.Right * scale,
                h - 40 - markBounds.Bottom * scale));
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.DrawGeometry(new SolidColorBrush(Alpha(15)), null, Watermark);
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
        dc.Pop();
    }
}
