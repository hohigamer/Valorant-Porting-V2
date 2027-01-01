using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ValorantPorting.AppUtils;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.Views.Extensions;

/// <summary>Where a wiped element appears from (or disappears toward, when it is concealed).</summary>
public enum Edge { Left, Right, Top, Bottom, CenterX, CenterY }

/// <summary>A page that has its own entrance and exit instead of the default slide.</summary>
public interface IPageMotion
{
    void Enter(Stage stage);
    void Leave(Stage stage);
}

/// <summary>
/// One choreography: every animation is placed on a shared timeline (seconds from the start) and
/// begins at once. Nothing here writes a base value, so <see cref="Stop"/> only has to remove the
/// clocks, masks and accents to put every element back exactly at rest. An entrance stops itself
/// when it ends; an exit holds its last frame until its owner collapses the page and stops it.
/// </summary>
public sealed class Stage
{
    internal static readonly IEasingFunction Out = Motion.Out, In = Motion.In;
    internal static readonly IEasingFunction InOut = Motion.InOutCurve;
    /// <summary>
    /// For exits: nearly linear, so the page answers on the very first frame (an ease-in holds
    /// still for most of a short exit and reads as lag), slowing a touch as it goes.
    /// </summary>
    internal static readonly IEasingFunction Away = Motion.Curve(.3, .3, .7, .9);
    /// <summary>A small overshoot, for icons that pop into place.</summary>
    internal static readonly IEasingFunction Back = Motion.Curve(.34, 1.4, .64, 1);

    private readonly List<(DependencyObject Target, DependencyProperty Property)> _clocks = new();
    private readonly List<(UIElement Element, Brush? Mask)> _masks = new();
    private readonly List<(ScaleTransform Scale, double X, double Y)> _centers = new();
    private readonly List<Adorner> _accents = new();
    private readonly TaskCompletionSource<bool> _finished = new();
    private DispatcherTimer? _timer;
    private bool _stopped, _tracking;

    /// <summary>Added to every start: lets an entrance wait for the page leaving underneath it.</summary>
    public double Delay { get; init; }
    /// <summary>
    /// Plays the whole timeline faster (below 1) or slower, delays in it included; <see cref="Delay"/>
    /// is not scaled. Lets a page switch tighten choreographies written at their natural pace.
    /// </summary>
    public double Pace { get; init; } = 1;
    /// <summary>Names the stage in the frame trace.</summary>
    public string? Name { get; init; }
    /// <summary>When the last animation ends, delay included.</summary>
    public double Length { get; private set; }
    /// <summary>Clears the stage by itself when it ends (entrances).</summary>
    public bool StopAtEnd { get; init; }
    /// <summary>True when the stage ran to its end, false when it was stopped first.</summary>
    public Task<bool> Finished => _finished.Task;

    private void Reach(double at, double seconds) => Length = Math.Max(Length, Delay + (at + seconds) * Pace);

    // ===== Primitives =====

    /// <summary>Holds <paramref name="from"/> until <paramref name="at"/>, then eases to <paramref name="to"/>.</summary>
    public Stage Tween(DependencyObject target, DependencyProperty property, double from, double to, double at, double seconds, IEasingFunction? ease = null)
    {
        at = at * Pace + Delay;
        seconds *= Pace;
        var keys = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.HoldEnd };
        keys.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (at > 0) keys.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at))));
        keys.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at + Math.Max(seconds, .001))), ease ?? Out));
        Begin(target, property, keys);
        Length = Math.Max(Length, at + seconds);
        return this;
    }

    /// <summary>Steps through values (value, time) with linear blends, e.g. a flicker.</summary>
    public Stage Keys(DependencyObject target, DependencyProperty property, params (double Value, double At)[] frames)
    {
        var keys = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.HoldEnd };
        keys.KeyFrames.Add(new DiscreteDoubleKeyFrame(frames[0].Value, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        foreach (var (value, at) in frames)
            keys.KeyFrames.Add(new LinearDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(Delay + at * Pace))));
        Begin(target, property, keys);
        Reach(frames[^1].At, 0);
        return this;
    }

    private void Begin(DependencyObject target, DependencyProperty property, AnimationTimeline animation)
    {
        animation.BeginTime = Motion.Lead;
        if (target is UIElement ui) ui.BeginAnimation(property, animation);
        else if (target is Animatable animatable) animatable.BeginAnimation(property, animation);
        else return;
        _clocks.Add((target, property));
    }

    public Stage Fade(UIElement element, double from, double to, double at, double seconds, IEasingFunction? ease = null)
    {
        return Tween(element, UIElement.OpacityProperty, from, to, at, seconds, ease);
    }

    /// <summary>Translates from one offset to another (0,0 is the element's place).</summary>
    public Stage Move(FrameworkElement element, double x0, double y0, double x1, double y1, double at, double seconds, IEasingFunction? ease = null)
    {
        var translate = (TranslateTransform)Motion.Transforms(element).Children[1];
        if (x0 != 0 || x1 != 0) Tween(translate, TranslateTransform.XProperty, x0, x1, at, seconds, ease);
        if (y0 != 0 || y1 != 0) Tween(translate, TranslateTransform.YProperty, y0, y1, at, seconds, ease);
        return this;
    }

    /// <summary>Scales around a point given in fractions of the element's size (0.5, 0.5 is the centre).</summary>
    public Stage Scale(FrameworkElement element, double s0, double s1, double at, double seconds, IEasingFunction? ease = null,
        double originX = .5, double originY = .5, bool x = true, bool y = true)
    {
        var scale = (ScaleTransform)Motion.Transforms(element).Children[0];
        if (originX != .5 || originY != .5)
        {
            _centers.Add((scale, scale.CenterX, scale.CenterY));
            scale.CenterX = (originX - .5) * element.ActualWidth;
            scale.CenterY = (originY - .5) * element.ActualHeight;
        }
        if (x) Tween(scale, ScaleTransform.ScaleXProperty, s0, s1, at, seconds, ease);
        if (y) Tween(scale, ScaleTransform.ScaleYProperty, s0, s1, at, seconds, ease);
        return this;
    }

    /// <summary>Fades in while travelling from an offset to rest: the common arrival.</summary>
    public Stage Arrive(FrameworkElement element, double x, double y, double at, double seconds, IEasingFunction? ease = null)
    {
        Fade(element, 0, 1, at, seconds * .6);
        return Move(element, x, y, 0, 0, at, seconds, ease);
    }

    /// <summary>Fades out while travelling from rest to an offset: the common departure.</summary>
    public Stage Depart(FrameworkElement element, double x, double y, double at, double seconds, IEasingFunction? ease = null)
    {
        Fade(element, 1, 0, at, seconds, Away);
        return Move(element, 0, 0, x, y, at, seconds, ease ?? Away);
    }

    // ===== Wipes =====

    /// <summary>
    /// Reveals (or conceals) an element behind a moving edge, through an opacity mask so clips,
    /// rounded corners and hit testing stay untouched. <paramref name="soft"/> feathers the edge,
    /// as a fraction of the element.
    /// </summary>
    public Stage Wipe(FrameworkElement element, Edge from, bool reveal, double at, double seconds, IEasingFunction? ease = null, double soft = 0)
    {
        if (!Sized(element)) return this;
        var w = element.ActualWidth;
        var h = element.ActualHeight;
        var (start, end) = from switch
        {
            Edge.Right => (new Point(w, 0), new Point(0, 0)),
            Edge.Top or Edge.CenterY => (new Point(0, 0), new Point(0, h)),
            Edge.Bottom => (new Point(0, h), new Point(0, 0)),
            _ => (new Point(0, 0), new Point(w, 0))
        };
        var brush = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = start, EndPoint = end };
        var opaque = Colors.Black;
        var clear = Colors.Transparent;
        ease ??= Out;
        if (from is Edge.CenterX or Edge.CenterY)
        {
            // clear | opaque | opaque | clear, the opaque band growing from the middle
            var a = new GradientStop(clear, 0); var b = new GradientStop(opaque, .5);
            var c = new GradientStop(opaque, .5); var d = new GradientStop(clear, 1);
            brush.GradientStops = new GradientStopCollection { a, b, c, d };
            var (h0, h1) = reveal ? (0d, .5 + soft) : (.5 + soft, 0d);
            Tween(b, GradientStop.OffsetProperty, .5 - h0, .5 - h1, at, seconds, ease);
            Tween(a, GradientStop.OffsetProperty, .5 - h0 - soft, .5 - h1 - soft, at, seconds, ease);
            Tween(c, GradientStop.OffsetProperty, .5 + h0, .5 + h1, at, seconds, ease);
            Tween(d, GradientStop.OffsetProperty, .5 + h0 + soft, .5 + h1 + soft, at, seconds, ease);
        }
        else
        {
            // opaque up to the edge, clear after it
            var a = new GradientStop(opaque, 0); var b = new GradientStop(clear, 0);
            brush.GradientStops = new GradientStopCollection { a, b };
            var (p0, p1) = reveal ? (-soft, 1d) : (1d, -soft);
            Tween(a, GradientStop.OffsetProperty, p0, p1, at, seconds, ease);
            Tween(b, GradientStop.OffsetProperty, p0 + soft, p1 + soft, at, seconds, ease);
        }
        Mask(element, brush);
        return this;
    }

    /// <summary>
    /// A diagonal wipe leaning like the logo strokes (<paramref name="lean"/> px right per px down),
    /// its edge feathered over <paramref name="soft"/> px. A red band of <paramref name="band"/> px
    /// rides just ahead of the edge.
    /// </summary>
    public Stage Slant(FrameworkElement element, bool reveal, double at, double seconds, IEasingFunction? ease = null,
        double lean = .36, double soft = 40, double band = 0)
    {
        if (!Sized(element)) return this;
        var w = element.ActualWidth;
        var h = element.ActualHeight;
        // The gradient runs along the line's normal, so x - lean * y is constant along its stops;
        // translating the brush by s puts the edge where x - lean * y = s.
        var length = Math.Sqrt(1 + lean * lean);
        var softX = soft * length;
        var shift = new TranslateTransform();
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, 0), EndPoint = new Point(soft / length, -soft * lean / length),
            GradientStops = { new GradientStop(Colors.Black, 0), new GradientStop(Colors.Transparent, 1) },
            Transform = shift
        };
        var hidden = -lean * h - softX - band;
        var shown = w;
        var (x0, x1) = reveal ? (hidden, shown) : (shown, hidden);
        ease ??= Out;
        Tween(shift, TranslateTransform.XProperty, x0, x1, at, seconds, ease);
        Mask(element, brush);
        if (band > 0)
        {
            var shape = new StreamGeometry();
            using (var path = shape.Open())
            {
                path.BeginFigure(new Point(softX, 0), true, true);
                path.LineTo(new Point(softX + band, 0), false, false);
                path.LineTo(new Point(softX + band + lean * h, h), false, false);
                path.LineTo(new Point(softX + lean * h, h), false, false);
            }
            Band(element, shape, x0, x1, at, seconds, ease);
        }
        return this;
    }

    private void Mask(UIElement element, Brush brush)
    {
        if (!_masks.Any(m => m.Element == element)) _masks.Add((element, element.OpacityMask));
        element.OpacityMask = brush;
    }

    // ===== Accents =====

    /// <summary>A red bar drawn over an element, moving between two rectangles in its coordinates.</summary>
    public Stage Bar(FrameworkElement element, Rect from, Rect to, double at, double seconds, IEasingFunction? ease = null,
        double fadeAt = -1, double fadeSeconds = .12, double opacity = 1)
    {
        if (!Sized(element) || Accent(element) is not { } accent) return this;
        at = at * Pace + Delay;
        seconds *= Pace;
        fadeSeconds *= Pace;
        var keys = new RectAnimationUsingKeyFrames { FillBehavior = FillBehavior.HoldEnd };
        keys.KeyFrames.Add(new DiscreteRectKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (at > 0) keys.KeyFrames.Add(new DiscreteRectKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at))));
        keys.KeyFrames.Add(new EasingRectKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at + seconds)), ease ?? Out));
        accent.BeginAnimation(AccentAdorner.BoxProperty, keys);
        Length = Math.Max(Length, at + seconds);
        var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.HoldEnd };
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(opacity, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at))));
        if (fadeAt >= 0)
        {
            fadeAt = fadeAt * Pace + Delay;
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(opacity, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(fadeAt))));
            fade.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(fadeAt + fadeSeconds)), In));
            Length = Math.Max(Length, fadeAt + fadeSeconds);
        }
        accent.BeginAnimation(UIElement.OpacityProperty, fade);
        return this;
    }

    /// <summary>A red edge riding along a wipe of the same timing, so the reveal reads as a scan.</summary>
    public Stage Scan(FrameworkElement element, Edge from, bool reveal, double at, double seconds, IEasingFunction? ease = null,
        double thickness = 2, double opacity = .9)
    {
        if (!Sized(element)) return this;
        var w = element.ActualWidth;
        var h = element.ActualHeight;
        var t = thickness;
        Rect Line(double p) => from switch
        {
            Edge.Left => new Rect(p * w - t / 2, 0, t, h),
            Edge.Right => new Rect((1 - p) * w - t / 2, 0, t, h),
            Edge.Top => new Rect(0, p * h - t / 2, w, t),
            _ => new Rect(0, (1 - p) * h - t / 2, w, t)
        };
        var (a, b) = reveal ? (0d, 1d) : (1d, 0d);
        // the edge dims as it lands so it never sits on the finished element
        return Bar(element, Line(a), Line(b), at, seconds, ease, at + seconds * .7, seconds * .3, opacity);
    }

    /// <summary>A shape (in element coordinates) sliding horizontally across an element, clipped to it.</summary>
    public Stage Band(FrameworkElement element, Geometry shape, double x0, double x1, double at, double seconds, IEasingFunction? ease = null)
    {
        if (!Sized(element) || Accent(element) is not { } accent) return this;
        var shift = new TranslateTransform();
        var moved = shape.Clone();
        moved.Transform = shift;
        // the adorner layer replaces any Clip set on an adorner: keep the band inside the element itself
        accent.Shape = new CombinedGeometry(GeometryCombineMode.Intersect,
            new RectangleGeometry(new Rect(0, 0, element.ActualWidth, element.ActualHeight)), moved);
        Tween(shift, TranslateTransform.XProperty, x0, x1, at, seconds, ease);
        accent.Opacity = 1;
        return this;
    }

    private AccentAdorner? Accent(FrameworkElement element)
    {
        if (AdornerLayer.GetAdornerLayer(element) is not { } layer) return null;
        var accent = new AccentAdorner(element) { Opacity = 0 };
        layer.Add(accent);
        _accents.Add(accent);
        return accent;
    }

    // The adorner layer places an accent only after a layout pass, and a render transform (an element
    // sliding in, or its page) does not cause one: accents would stay behind what they outline. While
    // the stage plays they are placed again on every frame, after the clocks have moved.
    private void Track(bool on)
    {
        if (on == _tracking) return;
        _tracking = on;
        if (on) CompositionTarget.Rendering += Place;
        else CompositionTarget.Rendering -= Place;
    }

    private void Place(object? sender, EventArgs e)
    {
        foreach (var element in _accents.Select(a => a.AdornedElement).Distinct())
        {
            try { AdornerLayer.GetAdornerLayer(element)?.Update(element); }
            catch (InvalidOperationException) { }
        }
    }

    private static bool Sized(FrameworkElement element) => element.IsVisible && element.ActualWidth > 0 && element.ActualHeight > 0;

    // ===== Lifetime =====

    /// <summary>Call once every animation has been placed.</summary>
    public Stage Run()
    {
        if (Name != null) FrameTrace.Mark($"stage {Name} delay={Delay * 1000:F0} length={Length * 1000:F0}");
        if (Length <= 0) { Finish(true); return this; }
        Track(_accents.Count > 0);
        // A frame after the last key, so the clocks have drawn their end values when they are removed.
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromSeconds(Length + .03) };
        _timer.Tick += (_, _) => Finish(true);
        _timer.Start();
        return this;
    }

    private void Finish(bool reached)
    {
        _timer?.Stop();
        Track(false);
        _finished.TrySetResult(reached && !_stopped);
        if (reached && StopAtEnd) Stop();
    }

    /// <summary>
    /// Puts every element at rest but keeps the accents drawn where they ended (popup brackets that
    /// stay while it is open). <see cref="Stop"/> still removes them.
    /// </summary>
    public void Settle()
    {
        if (_stopped) return;
        _timer?.Stop();
        Track(false);
        // accents animate their own clocks, which are not listed here
        foreach (var (target, property) in _clocks)
        {
            if (target is UIElement ui) ui.BeginAnimation(property, null);
            else if (target is Animatable animatable && !animatable.IsFrozen) animatable.BeginAnimation(property, null);
        }
        foreach (var (element, mask) in _masks) element.OpacityMask = mask;
        foreach (var (scale, x, y) in _centers) { scale.CenterX = x; scale.CenterY = y; }
        // only lit bars stay: a band lost its slide with the clocks and would sit frozen at its start
        foreach (var accent in _accents.Where(a => a is AccentAdorner { Shape: not null } || a.Opacity <= 0).ToList())
        {
            AdornerLayer.GetAdornerLayer(accent.AdornedElement)?.Remove(accent);
            _accents.Remove(accent);
        }
        _clocks.Clear(); _masks.Clear(); _centers.Clear();
    }

    /// <summary>Removes every clock, mask and accent: each element is back at rest.</summary>
    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        _timer?.Stop();
        Track(false);
        foreach (var (target, property) in _clocks)
        {
            if (target is UIElement ui) ui.BeginAnimation(property, null);
            else if (target is Animatable animatable && !animatable.IsFrozen) animatable.BeginAnimation(property, null);
        }
        foreach (var (element, mask) in _masks) element.OpacityMask = mask;
        foreach (var (scale, x, y) in _centers) { scale.CenterX = x; scale.CenterY = y; }
        foreach (var accent in _accents) AdornerLayer.GetAdornerLayer(accent.AdornedElement)?.Remove(accent);
        _clocks.Clear(); _masks.Clear(); _centers.Clear(); _accents.Clear();
        _finished.TrySetResult(false);
    }

    // ===== Shared moves =====

    /// <summary>The page title writes itself in from the left, its mark following.</summary>
    public Stage TitleIn(DependencyObject root, double at = .06)
    {
        if (TitleRow(root) is not { } row) return this;
        Wipe(row, Edge.Left, true, at, .36, soft: .3);
        return Move(row, -14, 0, 0, 0, at, .42);
    }

    public Stage TitleOut(DependencyObject root, double at = 0) =>
        TitleRow(root) is { } row ? Depart(row, -10, 0, at, .18) : this;

    /// <summary>
    /// Children of <paramref name="body"/> arrive as a wipe over <paramref name="frame"/> (from
    /// <paramref name="at"/>, lasting <paramref name="seconds"/>) reaches them, top to bottom.
    /// </summary>
    public Stage Follow(FrameworkElement frame, Panel body, double at, double seconds, double rise = 10)
    {
        if (!Sized(frame)) return this;
        foreach (var child in Shown(body, 40))
        {
            double y;
            try { y = child.TransformToAncestor(frame).Transform(new Point(0, 0)).Y; }
            catch (InvalidOperationException) { continue; }
            // the Out curve covers most of the distance early: reach the row a little sooner than linear
            var share = Math.Clamp(y / frame.ActualHeight, 0, 1);
            Arrive(child, 0, rise, at + seconds * Math.Pow(share, 1.6) * .8, .3);
        }
        return this;
    }

    // ===== Finding parts =====

    /// <summary>The title row of a page: the panel holding its HeadingMark.</summary>
    public static FrameworkElement? TitleRow(DependencyObject root) => Find<HeadingMark>(root)?.Parent as FrameworkElement;

    public static T? Find<T>(DependencyObject root, Func<T, bool>? match = null) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit && (match == null || match(hit))) return hit;
            if (Find(child, match) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>The realised children or item containers that are on screen, in order.</summary>
    public static List<FrameworkElement> Shown(DependencyObject host, int limit = 24)
    {
        var list = new List<FrameworkElement>();
        if (host is ItemsControl items)
        {
            for (var i = 0; i < items.Items.Count && list.Count < limit; i++)
                if (items.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement { IsVisible: true } c && OnScreen(c)) list.Add(c);
            return list;
        }
        if (host is Panel panel)
            foreach (UIElement child in panel.Children)
                if (child is FrameworkElement { IsVisible: true } c && list.Count < limit && OnScreen(c)) list.Add(c);
        return list;
    }

    private static bool OnScreen(FrameworkElement element)
    {
        if (Window.GetWindow(element) is not { } window) return false;
        try
        {
            var box = element.TransformToAncestor(window).TransformBounds(new Rect(element.RenderSize));
            return box.Bottom > 0 && box.Top < window.ActualHeight && box.Right > 0 && box.Left < window.ActualWidth;
        }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>Draws one accent rectangle or shape over an element; never takes input.</summary>
    private sealed class AccentAdorner : Adorner
    {
        public static readonly DependencyProperty BoxProperty = DependencyProperty.Register(
            nameof(Box), typeof(Rect), typeof(AccentAdorner), new FrameworkPropertyMetadata(Rect.Empty, FrameworkPropertyMetadataOptions.AffectsRender));
        public Rect Box { get => (Rect)GetValue(BoxProperty); set => SetValue(BoxProperty, value); }
        public Geometry? Shape { get; set; }
        private readonly Brush _brush;

        public AccentAdorner(UIElement adorned) : base(adorned)
        {
            IsHitTestVisible = false;
            _brush = adorned is FrameworkElement fe && fe.TryFindResource("AccentRedBrush") is Brush b ? b : new SolidColorBrush(Color.FromRgb(255, 70, 85));
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (Shape != null) dc.DrawGeometry(_brush, null, Shape);
            else if (!Box.IsEmpty) dc.DrawRectangle(_brush, null, Box);
        }
    }
}
