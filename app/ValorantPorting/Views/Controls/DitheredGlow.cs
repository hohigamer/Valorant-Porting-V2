using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ValorantPorting.Views.Controls;

/// <summary>A soft radial light over a solid colour, free of visible bands. See <see cref="DitheredLight"/>.</summary>
public sealed class DitheredGlow : FrameworkElement
{
    private static DependencyProperty Register<T>(string name, T fallback) => DependencyProperty.Register(
        name, typeof(T), typeof(DitheredGlow), new FrameworkPropertyMetadata(fallback, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UnderProperty = Register(nameof(Under), Colors.Black);
    public static readonly DependencyProperty InnerProperty = Register(nameof(Inner), Colors.White);
    public static readonly DependencyProperty OuterProperty = Register(nameof(Outer), Colors.Black);
    public static readonly DependencyProperty StrengthProperty = Register(nameof(Strength), 1d);
    public static readonly DependencyProperty CenterProperty = Register(nameof(Center), new Point(.5, .5));
    public static readonly DependencyProperty RadiusXProperty = Register(nameof(RadiusX), .5);
    public static readonly DependencyProperty RadiusYProperty = Register(nameof(RadiusY), .5);

    /// <summary>The opaque colour behind the element.</summary>
    public Color Under { get => (Color)GetValue(UnderProperty); set => SetValue(UnderProperty, value); }
    /// <summary>The light at the center.</summary>
    public Color Inner { get => (Color)GetValue(InnerProperty); set => SetValue(InnerProperty, value); }
    /// <summary>The light at the edge of the ellipse and beyond.</summary>
    public Color Outer { get => (Color)GetValue(OuterProperty); set => SetValue(OuterProperty, value); }
    /// <summary>Opacity of the light over <see cref="Under"/>.</summary>
    public double Strength { get => (double)GetValue(StrengthProperty); set => SetValue(StrengthProperty, value); }
    public Point Center { get => (Point)GetValue(CenterProperty); set => SetValue(CenterProperty, value); }
    public double RadiusX { get => (double)GetValue(RadiusXProperty); set => SetValue(RadiusXProperty, value); }
    public double RadiusY { get => (double)GetValue(RadiusYProperty); set => SetValue(RadiusYProperty, value); }

    private readonly DitheredLight _light = new();

    public DitheredGlow()
    {
        IsHitTestVisible = Focusable = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
    }

    protected override void OnRender(DrawingContext dc) => _light.Draw(dc, this, RenderSize,
        new GlowSpec(Under, Inner, Outer, Strength, Center, RadiusX, RadiusY));
}

/// <param name="Center">Relative to the area, as are the radii.</param>
public readonly record struct GlowSpec(Color Under, Color Inner, Color Outer, double Strength, Point Center, double RadiusX, double RadiusY);

/// <summary>
/// Draws a radial light as a bitmap computed at device pixels with ±1 level of noise. A faint light
/// over a dark colour spans only a few 8-bit levels, and a gradient brush shows each level as a ring
/// tens of pixels wide. Only the light's bounding box is computed, the two most recent looks are
/// kept (a page can switch between a quiet and a normal light), and while the size keeps changing,
/// as in a window resize, the plain brush stands in until it settles.
/// </summary>
public sealed class DitheredLight
{
    private const int NoiseSize = 64;
    private static readonly float[] Noise = CreateNoise();

    // Triangular noise, the sum of two uniform draws: hides the steps without visible grain.
    private static float[] CreateNoise()
    {
        var random = new Random(7);
        var noise = new float[NoiseSize * NoiseSize];
        for (var i = 0; i < noise.Length; i++) noise[i] = (float)(random.NextDouble() - random.NextDouble());
        return noise;
    }

    private sealed record Entry(object Key, BitmapSource Image, Rect Area);
    private Entry? _recent, _previous;
    private long _built;
    private DispatcherTimer? _settle;
    private static readonly long Busy = Stopwatch.Frequency / 4;

    public void Draw(DrawingContext dc, Visual owner, Size size, GlowSpec spec)
    {
        if (size.Width < 1 || size.Height < 1) return;
        var dpi = VisualTreeHelper.GetDpi(owner);
        var key = (spec, size, dpi.DpiScaleX, dpi.DpiScaleY);
        var flat = Mix(spec.Under, spec.Outer, spec.Strength);
        dc.DrawRectangle(new SolidColorBrush(flat), null, new Rect(size));

        if (_recent?.Key.Equals(key) != true && _previous?.Key.Equals(key) == true) (_recent, _previous) = (_previous, _recent);
        if (_recent?.Key.Equals(key) == true) { dc.DrawImage(_recent.Image, _recent.Area); return; }

        if (Stopwatch.GetTimestamp() - _built < Busy)
        {
            // Resizing: the plain brush for now, the clean light once the size holds still.
            var center = Mix(spec.Under, spec.Inner, spec.Strength);
            dc.DrawRectangle(new RadialGradientBrush(center, flat)
            {
                Center = spec.Center, GradientOrigin = spec.Center, RadiusX = spec.RadiusX, RadiusY = spec.RadiusY
            }, null, new Rect(size));
            if (_settle == null)
            {
                _settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                _settle.Tick += (_, _) => { _settle.Stop(); _built = 0; (owner as UIElement)?.InvalidateVisual(); };
            }
            _settle.Stop();
            _settle.Start();
            return;
        }

        if (Build(spec, size, dpi) is not { } built) return;
        _built = Stopwatch.GetTimestamp();
        _previous = _recent;
        _recent = new Entry(key, built.Image, built.Area);
        dc.DrawImage(built.Image, built.Area);
    }

    private static Color Mix(Color under, Color light, double strength) => Color.FromRgb(
        (byte)Math.Round(under.R + (light.R - under.R) * strength),
        (byte)Math.Round(under.G + (light.G - under.G) * strength),
        (byte)Math.Round(under.B + (light.B - under.B) * strength));

    private static byte Level(double value) => value <= 0 ? (byte)0 : value >= 255 ? (byte)255 : (byte)(value + .5);

    private static (BitmapSource Image, Rect Area)? Build(GlowSpec spec, Size size, DpiScale dpi)
    {
        double cx = spec.Center.X * size.Width, cy = spec.Center.Y * size.Height;
        double rx = spec.RadiusX * size.Width, ry = spec.RadiusY * size.Height;
        if (rx <= 0 || ry <= 0) return null;
        var box = Rect.Intersect(new Rect(0, 0, size.Width, size.Height), new Rect(cx - rx, cy - ry, rx * 2, ry * 2));
        if (box.IsEmpty) return null;
        double sx = dpi.DpiScaleX, sy = dpi.DpiScaleY;
        int left = (int)Math.Floor(box.Left * sx), top = (int)Math.Floor(box.Top * sy);
        int columns = (int)Math.Ceiling(box.Right * sx) - left, rows = (int)Math.Ceiling(box.Bottom * sy) - top;
        if (columns < 1 || rows < 1) return null;

        // Each channel: the flat colour beyond the light, plus the light's share at full strength.
        double s = spec.Strength;
        double fr = spec.Under.R + (spec.Outer.R - spec.Under.R) * s, dr = (spec.Inner.R - spec.Outer.R) * s;
        double fg = spec.Under.G + (spec.Outer.G - spec.Under.G) * s, dg = (spec.Inner.G - spec.Outer.G) * s;
        double fb = spec.Under.B + (spec.Outer.B - spec.Under.B) * s, db = (spec.Inner.B - spec.Outer.B) * s;
        byte flatR = (byte)Math.Round(fr), flatG = (byte)Math.Round(fg), flatB = (byte)Math.Round(fb);

        // About 7 ms for a full page panel at 125%, once per size and look.
        var pixels = new byte[columns * rows * 4];
        var across = new double[columns];
        for (var x = 0; x < columns; x++) { var dx = ((left + x + .5) / sx - cx) / rx; across[x] = dx * dx; }
        for (var y = 0; y < rows; y++)
        {
            var dy = ((top + y + .5) / sy - cy) / ry;
            var dy2 = dy * dy;
            var row = (y & (NoiseSize - 1)) * NoiseSize;
            for (int x = 0, i = y * columns * 4; x < columns; x++, i += 4)
            {
                var d2 = across[x] + dy2;
                pixels[i + 3] = 255;
                // Outside the light: exactly the flat colour drawn around the bitmap, so no seam.
                if (d2 >= 1) { pixels[i] = flatB; pixels[i + 1] = flatG; pixels[i + 2] = flatR; continue; }
                // Smoothstep falloff: no visible rim where the light ends, unlike a linear fade.
                var w = 1 - d2 * (3 - 2 * Math.Sqrt(d2));
                var n = Noise[row + (x & (NoiseSize - 1))];
                pixels[i] = Level(fb + db * w + n);
                pixels[i + 1] = Level(fg + dg * w + n);
                pixels[i + 2] = Level(fr + dr * w + n);
            }
        }
        var image = BitmapSource.Create(columns, rows, 96 * sx, 96 * sy, PixelFormats.Bgra32, null, pixels, columns * 4);
        image.Freeze();
        return (image, new Rect(left / sx, top / sy, columns / sx, rows / sy));
    }
}
