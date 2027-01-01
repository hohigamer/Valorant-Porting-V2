using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Views.Controls;

public sealed class TacticalFrame : Border
{
    public double Cut { get; set; } = 10;
    public bool Action { get; set; }
    public bool Card { get; set; }
    /// <summary>A permanent accent bracket on the bottom-right corner.</summary>
    public bool Marker { get; set; }
    private readonly TranslateTransform wipe = new();
    private readonly SolidColorBrush brackets = new() { Opacity = 0 };
    private static readonly DependencyProperty AccentProperty = DependencyProperty.Register(
        "Accent", typeof(Color), typeof(TacticalFrame),
        new FrameworkPropertyMetadata(Colors.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

    public TacticalFrame()
    {
        SetResourceReference(AccentProperty, "AccentRedColor");
        MouseEnter += OnHover;
        MouseLeave += OnHover;
    }

    // Fill and border changes (hover, selection) fade over the hover duration instead of snapping:
    // the previous brush is kept and drawn underneath while the new one comes in.
    private static readonly DependencyProperty BlendProperty = DependencyProperty.Register(
        "Blend", typeof(double), typeof(TacticalFrame),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private Brush? _fromFill, _fromStroke;
    private Pen? _pen, _fromPen;
    private Geometry? _shape;
    private Size _shapeSize;

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == BackgroundProperty || e.Property == BorderBrushProperty)
        {
            _pen = null;
            if (!IsLoaded || !IsVisible) return;
            if (Motion.Off)
            {
                BeginAnimation(BlendProperty, null);
                SetValue(BlendProperty, 1d);
                _fromFill = _fromStroke = null;
                _fromPen = null;
                return;
            }
            // Start from what is on screen now, including a fade still in progress.
            var blend = (double)GetValue(BlendProperty);
            if (e.Property == BackgroundProperty) _fromFill = blend < 1 && _fromFill != null ? Mix(_fromFill, e.OldValue as Brush, blend) : e.OldValue as Brush;
            else { _fromStroke = blend < 1 && _fromStroke != null ? Mix(_fromStroke, e.OldValue as Brush, blend) : e.OldValue as Brush; _fromPen = null; }
            if (e.Property == BackgroundProperty && blend >= 1) { _fromStroke = BorderBrush; _fromPen = null; }
            if (e.Property == BorderBrushProperty && blend >= 1) _fromFill = Background;
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(Motion.Hover)) { EasingFunction = Motion.Out };
            fade.Completed += (_, _) => { if ((double)GetValue(BlendProperty) >= 1) { _fromFill = _fromStroke = null; _fromPen = null; } };
            BeginAnimation(BlendProperty, fade);
        }
        else if (e.Property == BorderThicknessProperty) { _pen = _fromPen = null; _shape = null; }
    }

    // Mid-fade interruptions keep the closer of the two brushes; a hard cut between two
    // in-between states is not visible at these durations.
    private static Brush? Mix(Brush? from, Brush? to, double blend) => blend < .5 ? from : to;

    private void OnHover(object sender, System.Windows.Input.MouseEventArgs args)
    {
        var duration = TimeSpan.FromSeconds(Motion.Reduced ? 0 : Motion.State);
        DoubleAnimation Slide(double to) => new(to, duration) { EasingFunction = Motion.Out };
        if (Action) wipe.BeginAnimation(TranslateTransform.XProperty, Slide(IsMouseOver ? 0 : -ActualWidth - ActualHeight * .45));
        if (Card) brackets.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(IsMouseOver ? 1 : 0, TimeSpan.FromSeconds(Motion.Off ? 0 : Motion.Hover)) { EasingFunction = Motion.Out });
    }

    public static Geometry Outline(double w, double h, double cut, double inset = 0)
    {
        var c = Math.Min(cut, Math.Min(w, h) / 3);
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(new Point(inset, inset), true, true);
            path.PolyLineTo(new Point[] { new(w-c,inset), new(w-inset,c), new(w-inset,h-inset),
                new(c,h-inset), new(inset,h-c) }, true, false);
        }
        shape.Freeze();
        return shape;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo changes)
    {
        base.OnRenderSizeChanged(changes);
        Clip = Outline(ActualWidth, ActualHeight, Cut);
        _shape = null;
        wipe.BeginAnimation(TranslateTransform.XProperty, null);
        wipe.X = IsMouseOver ? 0 : -ActualWidth - ActualHeight * .45;
    }

    private static readonly Brush Sheen = Freeze(new SolidColorBrush(Color.FromArgb(52, 255, 255, 255)));
    private static readonly Transform Skew = Freeze(new SkewTransform(-22, 0));
    private static T Freeze<T>(T value) where T : Freezable { if (value.CanFreeze) value.Freeze(); return value; }

    private static bool Opaque(Brush? brush) => brush switch
    {
        SolidColorBrush solid => solid.Color.A == 255 && solid.Opacity >= 1,
        GradientBrush gradient => gradient.Opacity >= 1 && gradient.GradientStops.All(stop => stop.Color.A == 255),
        _ => false
    };

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 2 || h < 2) return;
        var stroke = BorderThickness.Left;
        // OnRender runs before OnRenderSizeChanged, so the cached outline is keyed on the size it was built for.
        if (_shape == null || _shapeSize != RenderSize) { _shape = Outline(w, h, Cut, stroke / 2); _shapeSize = RenderSize; }
        if (stroke > 0 && BorderBrush != null) _pen ??= Freeze(new Pen(BorderBrush, stroke));
        var blend = (double)GetValue(BlendProperty);
        if (blend < 1)
        {
            // The old look sits underneath; it only fades itself when the new one would not cover it.
            if (stroke > 0 && _fromStroke != null) _fromPen ??= Freeze(new Pen(_fromStroke, stroke));
            var under = Opaque(Background) && (stroke == 0 || Opaque(BorderBrush)) ? 1 : 1 - blend;
            dc.PushOpacity(under);
            dc.DrawGeometry(_fromFill, _fromPen, _shape);
            dc.Pop();
            dc.PushOpacity(blend);
            dc.DrawGeometry(Background, stroke > 0 ? _pen : null, _shape);
            dc.Pop();
        }
        else dc.DrawGeometry(Background, stroke > 0 ? _pen : null, _shape);
        if (Action)
        {
            dc.PushTransform(wipe);
            dc.PushTransform(Skew);
            dc.DrawRectangle(Sheen, null, new Rect(0,0,w+h*.45,h));
            dc.Pop();
            dc.Pop();
        }
        if (Marker)
        {
            var pen = new Pen(new SolidColorBrush((Color)GetValue(AccentProperty)), 2);
            dc.DrawLine(pen, new Point(w - 22, h - 1), new Point(w, h - 1));
            dc.DrawLine(pen, new Point(w - 1, h - 22), new Point(w - 1, h));
        }
        if (Card)
        {
            brackets.Color = (Color)GetValue(AccentProperty);
            var pen = new Pen(brackets, 2);
            dc.DrawLine(pen, new Point(1,1), new Point(16,1));
            dc.DrawLine(pen, new Point(1,1), new Point(1,16));
            dc.DrawLine(pen, new Point(w-1,h-1), new Point(w-16,h-1));
            dc.DrawLine(pen, new Point(w-1,h-1), new Point(w-1,h-16));
        }
    }
}

// Keep localized strings and accessibility names intact while styling their visible labels.
public sealed class DisplayCase : IValueConverter
{
    public object Convert(object value, Type type, object parameter, CultureInfo culture)
    {
        if (value is not string text) return false;
        if (parameter is not null) return true;
        var letters = StringInfo.GetTextElementEnumerator(text.ToUpper(culture));
        var result = new System.Text.StringBuilder();
        while (letters.MoveNext())
        {
            if (result.Length > 0) result.Append('\u200a');
            result.Append(letters.GetTextElement());
        }
        return result.ToString();
    }
    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => Binding.DoNothing;
}
