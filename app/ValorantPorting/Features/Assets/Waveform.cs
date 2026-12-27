using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ValorantPorting.Features.Assets;

/// <summary>Peak bars of a sound with its playhead; clicking or dragging asks to seek.</summary>
public class Waveform : FrameworkElement
{
    public static readonly DependencyProperty PeaksProperty = DependencyProperty.Register(nameof(Peaks), typeof(float[]), typeof(Waveform),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(nameof(Progress), typeof(double), typeof(Waveform),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PlayedBrushProperty = DependencyProperty.Register(nameof(PlayedBrush), typeof(Brush), typeof(Waveform),
        new FrameworkPropertyMetadata(Brushes.Red, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RestBrushProperty = DependencyProperty.Register(nameof(RestBrush), typeof(Brush), typeof(Waveform),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public float[]? Peaks { get => (float[]?)GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public Brush PlayedBrush { get => (Brush)GetValue(PlayedBrushProperty); set => SetValue(PlayedBrushProperty, value); }
    public Brush RestBrush { get => (Brush)GetValue(RestBrushProperty); set => SetValue(RestBrushProperty, value); }

    /// <summary>Raised with the requested position, from 0 to 1.</summary>
    public event Action<double>? Seek;

    private const double Bar = 2, Gap = 1.5;

    public Waveform()
    {
        Focusable = false;
        Cursor = Cursors.Hand;
    }

    protected override void OnRender(DrawingContext dc)
    {
        // A transparent fill keeps the whole area clickable between the bars.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var peaks = Peaks;
        var width = ActualWidth; var height = ActualHeight;
        if (width < 4 || height < 4) return;
        var middle = Math.Round(height / 2);
        var bars = (int)((width + Gap) / (Bar + Gap));
        if (peaks is not { Length: > 0 })
        {
            dc.DrawRectangle(RestBrush, null, new Rect(0, middle - .5, width, 1));
            return;
        }
        var played = Progress * width;
        var scale = 0f;
        foreach (var peak in peaks) scale = Math.Max(scale, peak);
        // Quiet sounds are drawn at a readable size; the shape matters more than the absolute level.
        scale = scale > 0 ? 1 / scale : 1;
        for (var i = 0; i < bars; i++)
        {
            var from = i * peaks.Length / bars; var to = Math.Max(from + 1, (i + 1) * peaks.Length / bars);
            var level = 0f;
            for (var p = from; p < to && p < peaks.Length; p++) level = Math.Max(level, peaks[p]);
            var x = i * (Bar + Gap);
            var half = Math.Max(.75, level * scale * (height / 2 - 2));
            dc.DrawRectangle(x + Bar / 2 <= played ? PlayedBrush : RestBrush, null, new Rect(x, middle - half, Bar, half * 2));
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Peaks is not { Length: > 0 }) return;
        CaptureMouse();
        Request(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured) Request(e.GetPosition(this).X);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    private void Request(double x) => Seek?.Invoke(Math.Clamp(x / Math.Max(1, ActualWidth), 0, 1));
}
