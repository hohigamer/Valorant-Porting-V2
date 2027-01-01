using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ValorantPorting.Views.Extensions;

/// <summary>Where content comes from. Every variant names an origin and a direction; see docs/UI-MOTION-POLISH.md.</summary>
public enum MotionVariant
{
    PageForward, PageBackward, Drawer, SwapForward, SwapBackward, Refresh,
    Rise, Drop, Pop, Fade, Zoom, Expand, Slide, SlideUp, SlideDown
}
public enum HoverVariant { Control, Navigation, Card, Swatch }

/// <summary>
/// The app's motion system. One set of durations and curves, transform and opacity only, every
/// transition interruptible from wherever it currently is, and a reduced path that keeps state
/// changes legible (opacity) while removing movement.
/// </summary>
public static class Motion
{
    // ===== Tokens (seconds) =====
    internal const double Press = .08, Hover = .12, State = .16, Indicator = .2, Panel = .24, Page = .26, Complex = .34;
    /// <summary>Exits run at this share of the matching entrance: leaving should never hold the user up.</summary>
    internal const double ExitShare = .65;
    // Kept for older call sites.
    internal const double Micro = Hover, Standard = Panel, Large = Complex;
    /// <summary>Opacity settles in the first part of a move, so content is readable while it still glides.</summary>
    private const double FadeShare = .6;

    /// <summary>No movement: Windows "Show animations" is off, VP_REDUCED_MOTION is set, or animations are turned off.</summary>
    public static bool Reduced => Off || SystemReduced;
    private static bool SystemReduced => ForceReduced || !SystemParameters.ClientAreaAnimation;

    /// <summary>
    /// Settings › Appearance "Turn off interface animations": every change is instant, fades included.
    /// Loading indicators (startup screen, progress bars, skeletons) keep running.
    /// </summary>
    public static bool Off
    {
        get => _off;
        set
        {
            if (_off == value) return;
            _off = value;
            StaticPropertyChanged?.Invoke(null, new PropertyChangedEventArgs(nameof(Animated)));
        }
    }
    private static bool _off;
    /// <summary>Decorative motion may run. Bindable from XAML as (motion:Motion.Animated).</summary>
    public static bool Animated => !Reduced;
    public static event EventHandler<PropertyChangedEventArgs>? StaticPropertyChanged;
    private static readonly bool ForceReduced = Environment.GetEnvironmentVariable("VP_REDUCED_MOTION") == "1";

    // Curves: a confident deceleration for arrivals, a short acceleration for exits, a symmetric
    // curve only for things that loop.
    internal static readonly IEasingFunction Out = new Bezier(.16, 1, .3, 1);
    internal static readonly IEasingFunction In = new Bezier(.4, 0, 1, 1);
    private static readonly IEasingFunction InOut = new Bezier(.65, 0, .35, 1);
    internal static IEasingFunction InOutCurve => InOut;
    internal static IEasingFunction Curve(double x1, double y1, double x2, double y2) => new Bezier(x1, y1, x2, y2);

    // ===== Press feedback =====
    public static readonly DependencyProperty HoverProperty = DependencyProperty.RegisterAttached(
        "Hover", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnHoverChanged));
    public static readonly DependencyProperty HoverVariantProperty = DependencyProperty.RegisterAttached(
        "HoverVariant", typeof(HoverVariant), typeof(Motion), new PropertyMetadata(HoverVariant.Control));
    public static readonly DependencyProperty EntranceProperty = DependencyProperty.RegisterAttached(
        "Entrance", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnEntranceChanged));
    public static HoverVariant GetHoverVariant(DependencyObject target) => (HoverVariant)target.GetValue(HoverVariantProperty);
    public static void SetHoverVariant(DependencyObject target, HoverVariant value) => target.SetValue(HoverVariantProperty, value);
    public static bool GetHover(DependencyObject target) => (bool)target.GetValue(HoverProperty);
    public static void SetHover(DependencyObject target, bool value) => target.SetValue(HoverProperty, value);
    public static bool GetEntrance(DependencyObject target) => (bool)target.GetValue(EntranceProperty);
    public static void SetEntrance(DependencyObject target, bool value) => target.SetValue(EntranceProperty, value);

    /// <summary>Binds a progress bar's value through <see cref="Progress"/>, so it glides instead of stepping.</summary>
    public static readonly DependencyProperty SmoothValueProperty = DependencyProperty.RegisterAttached(
        "SmoothValue", typeof(double), typeof(Motion), new PropertyMetadata(0d, (target, e) =>
        {
            if (target is RangeBase bar) Progress(bar, (double)e.NewValue);
        }));
    public static double GetSmoothValue(DependencyObject target) => (double)target.GetValue(SmoothValueProperty);
    public static void SetSmoothValue(DependencyObject target, double value) => target.SetValue(SmoothValueProperty, value);

    /// <summary>
    /// A rotation that turns to its new angle instead of snapping (disclosure chevrons, dropdown
    /// arrows). Set it from a trigger; the element's RenderTransformOrigin is its pivot.
    /// </summary>
    public static readonly DependencyProperty AngleProperty = DependencyProperty.RegisterAttached(
        "Angle", typeof(double), typeof(Motion), new PropertyMetadata(0d, (target, e) =>
        {
            if (target is not UIElement element) return;
            if (element.RenderTransform is not RotateTransform { IsFrozen: false } rotate)
                element.RenderTransform = rotate = new RotateTransform((double)e.OldValue);
            if (Reduced || element is FrameworkElement { IsLoaded: false })
            {
                rotate.BeginAnimation(RotateTransform.AngleProperty, null);
                rotate.Angle = (double)e.NewValue;
                return;
            }
            Animate(rotate, RotateTransform.AngleProperty, (double)e.NewValue, State);
        }));
    public static double GetAngle(DependencyObject target) => (double)target.GetValue(AngleProperty);
    public static void SetAngle(DependencyObject target, double value) => target.SetValue(AngleProperty, value);

    // Hover never moves an element: that slides it out from under the pointer and clips it in
    // scrolling lists. Hover is colour and border (TacticalFrame fades them); motion is reserved
    // for the press, which is the user's own action, and it always returns to exactly 1 so text
    // is crisp at rest.
    private static void OnHoverChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement element) return;
        element.PreviewMouseLeftButtonDown -= OnPress;
        element.PreviewMouseLeftButtonUp -= OnRelease;
        element.MouseLeave -= OnLeave;
        element.PreviewKeyDown -= OnKeyDown;
        element.PreviewKeyUp -= OnKeyUp;
        element.IsEnabledChanged -= OnEnabledChanged;
        element.Unloaded -= OnUnloaded;
        if (!(bool)args.NewValue) return;
        element.PreviewMouseLeftButtonDown += OnPress;
        element.PreviewMouseLeftButtonUp += OnRelease;
        element.MouseLeave += OnLeave;
        element.PreviewKeyDown += OnKeyDown;
        element.PreviewKeyUp += OnKeyUp;
        element.IsEnabledChanged += OnEnabledChanged;
        element.Unloaded += OnUnloaded;
    }

    private static double PressScale(FrameworkElement element) => GetHoverVariant(element) switch
    {
        HoverVariant.Navigation => 1,
        HoverVariant.Card => .985,
        HoverVariant.Swatch => .94,
        // Small controls need a larger dip to read; wide ones a smaller one to stay calm.
        _ => element.ActualWidth > 160 ? .985 : .96
    };

    private static void OnPress(object sender, MouseButtonEventArgs args) => Squeeze((FrameworkElement)sender, true);
    private static void OnRelease(object sender, MouseButtonEventArgs args) => Squeeze((FrameworkElement)sender, false);
    private static void OnLeave(object sender, MouseEventArgs args)
    {
        if (args.LeftButton == MouseButtonState.Released) Squeeze((FrameworkElement)sender, false);
    }
    private static void OnKeyDown(object sender, KeyEventArgs args)
    {
        if (sender is ButtonBase && args.Key is Key.Space or Key.Enter && !args.IsRepeat) Squeeze((FrameworkElement)sender, true);
    }
    private static void OnKeyUp(object sender, KeyEventArgs args)
    {
        if (sender is ButtonBase && args.Key is Key.Space or Key.Enter) Squeeze((FrameworkElement)sender, false);
    }
    private static void OnEnabledChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (!(bool)args.NewValue) Reset((FrameworkElement)sender);
    }
    private static void OnUnloaded(object sender, RoutedEventArgs args) => Reset((FrameworkElement)sender);

    private static void Squeeze(FrameworkElement element, bool down)
    {
        var target = down && element.IsEnabled ? PressScale(element) : 1;
        if (Reduced || target == 1 && !HasTransforms(element)) return;
        var scale = (ScaleTransform)Transforms(element).Children[0];
        if (Math.Abs(scale.ScaleX - target) < .001) return;
        // Down is quick so it feels attached to the finger; up eases out slightly slower.
        Animate(scale, ScaleTransform.ScaleXProperty, target, down ? Press : Hover);
        Animate(scale, ScaleTransform.ScaleYProperty, target, down ? Press : Hover);
    }

    private static void OnEntranceChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement element) return;
        element.Loaded -= OnLoaded;
        if ((bool)args.NewValue) element.Loaded += OnLoaded;
    }
    private static void OnLoaded(object sender, RoutedEventArgs args) => Show((FrameworkElement)sender, MotionVariant.Rise);
    public static void Reveal(FrameworkElement element, bool fromRight = false) =>
        Show(element, fromRight ? MotionVariant.Drawer : MotionVariant.PageForward);

    // ===== Transforms =====
    private static bool HasTransforms(FrameworkElement element) => element.RenderTransform is TransformGroup { IsFrozen: false } group &&
        group.Children.Count == 2 && group.Children[0] is ScaleTransform && group.Children[1] is TranslateTransform;

    internal static TransformGroup Transforms(FrameworkElement element)
    {
        if (HasTransforms(element)) return (TransformGroup)element.RenderTransform;
        element.RenderTransformOrigin = new Point(.5, .5);
        var group = new TransformGroup();
        group.Children.Add(new ScaleTransform());
        group.Children.Add(new TranslateTransform());
        element.RenderTransform = group;
        return group;
    }

    /// <summary>Stops every transition on an element and puts it at rest.</summary>
    public static void Reset(FrameworkElement element)
    {
        Generation(element);
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = 1;
        if (!HasTransforms(element)) return;
        var group = (TransformGroup)element.RenderTransform;
        var scale = (ScaleTransform)group.Children[0];
        var translate = (TranslateTransform)group.Children[1];
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        translate.BeginAnimation(TranslateTransform.XProperty, null);
        translate.BeginAnimation(TranslateTransform.YProperty, null);
        scale.ScaleX = scale.ScaleY = 1;
        translate.X = translate.Y = 0;
    }

    /// <summary>The start pose of each variant: offset, scale, duration and the opacity a fresh entrance starts from.</summary>
    private static (double X, double Y, double Scale, double Seconds, double Opacity) Pose(MotionVariant variant) => variant switch
    {
        MotionVariant.PageForward => (24, 0, 1, Page, 0),
        MotionVariant.PageBackward => (-24, 0, 1, Page, 0),
        MotionVariant.SlideUp => (0, 24, 1, Page, 0),
        MotionVariant.SlideDown => (0, -24, 1, Page, 0),
        MotionVariant.Drawer => (32, 0, 1, Panel, 0),
        // Swaps replace content in place: they only travel a little and never start invisible.
        MotionVariant.SwapForward => (12, 0, 1, State, .35),
        MotionVariant.SwapBackward => (-12, 0, 1, State, .35),
        MotionVariant.Slide => (16, 0, 1, State, 0),
        MotionVariant.Rise => (0, 12, 1, Panel, 0),
        MotionVariant.Drop => (0, -8, 1, State, 0),
        MotionVariant.Expand => (0, -6, 1, State, 0),
        MotionVariant.Pop => (0, 0, .96, State, 0),
        MotionVariant.Zoom => (0, 0, .97, Panel, 0),
        // Same content, new order: acknowledge the change without moving anything.
        MotionVariant.Refresh => (0, 0, 1, State, .5),
        _ => (0, 0, 1, State, 0)
    };

    /// <summary>
    /// Brings an element to rest from the variant's start pose. If it is mid-transition it continues
    /// from its current pose instead, so repeated clicks never jump or stack. A delay holds the start
    /// pose (used only by capped list cascades).
    /// </summary>
    public static void Show(FrameworkElement element, MotionVariant variant, double delay = 0)
    {
        Generation(element);
        var (x, y, s, seconds, opacity) = Pose(variant);
        var fromOpacity = element.Opacity < .99 ? element.Opacity : opacity;
        if (Reduced)
        {
            if (HasTransforms(element)) { var o = element.Opacity; Reset(element); element.Opacity = o; }
            Animate(element, UIElement.OpacityProperty, 1, Hover, Math.Max(fromOpacity, .2));
            return;
        }
        var group = Transforms(element);
        var scale = (ScaleTransform)group.Children[0];
        var translate = (TranslateTransform)group.Children[1];
        var moving = Math.Abs(translate.X) > .1 || Math.Abs(translate.Y) > .1 || Math.Abs(scale.ScaleX - 1) > .002;
        Animate(element, UIElement.OpacityProperty, 1, seconds * FadeShare, fromOpacity, delay);
        Animate(translate, TranslateTransform.XProperty, 0, seconds, moving ? translate.X : x, delay);
        Animate(translate, TranslateTransform.YProperty, 0, seconds, moving ? translate.Y : y, delay);
        Animate(scale, ScaleTransform.ScaleXProperty, 1, seconds, moving ? scale.ScaleX : s, delay);
        Animate(scale, ScaleTransform.ScaleYProperty, 1, seconds, moving ? scale.ScaleY : s, delay);
    }

    /// <summary>
    /// Moves an element out toward the variant's origin and reports whether it finished, i.e. was
    /// not interrupted by another transition or cancelled. Completion comes from the animation itself.
    /// </summary>
    public static Task<bool> Hide(FrameworkElement element, MotionVariant variant, CancellationToken token = default)
    {
        var generation = Generation(element);
        var (x, y, s, seconds, _) = Pose(variant);
        seconds *= ExitShare;
        if (Reduced) { x = y = 0; s = 1; seconds = Hover * ExitShare; }
        var done = new TaskCompletionSource<bool>();
        if (!element.IsVisible || Off)
        {
            Reset(element);
            if (element.IsVisible) element.Opacity = 0;
            done.SetResult(!token.IsCancellationRequested);
            return done.Task;
        }
        var registration = token.Register(() => done.TrySetResult(false));
        // Opacity clears in the first part of the exit, so the leaving content never reads through
        // what replaces it; the movement carries on to the end and completes the gesture.
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(element.Opacity, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds * .6)), Out));
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds))));
        fade.Completed += (_, _) =>
        {
            registration.Dispose();
            done.TrySetResult(Generation(element, peek: true) == generation && !token.IsCancellationRequested);
        };
        // Hold the end pose until the caller collapses or re-shows the element.
        element.BeginAnimation(UIElement.OpacityProperty, fade);
        if (!Reduced)
        {
            var group = Transforms(element);
            var scale = (ScaleTransform)group.Children[0];
            var translate = (TranslateTransform)group.Children[1];
            Animate(translate, TranslateTransform.XProperty, x * .6, seconds, ease: In);
            Animate(translate, TranslateTransform.YProperty, y * .6, seconds, ease: In);
            Animate(scale, ScaleTransform.ScaleXProperty, s, seconds, ease: In);
            Animate(scale, ScaleTransform.ScaleYProperty, s, seconds, ease: In);
        }
        return done.Task;
    }

    /// <summary>Kept for call sites that close drawers; same as <see cref="Hide"/>.</summary>
    public static Task<bool> Dismiss(FrameworkElement element, CancellationToken token, MotionVariant variant = MotionVariant.Drawer) =>
        Hide(element, variant, token);

    // Each Show/Hide/Reset bumps a per-element counter, so a finished exit can tell whether
    // something newer has taken over the element since it started.
    private static readonly DependencyProperty GenerationProperty = DependencyProperty.RegisterAttached(
        "Generation", typeof(int), typeof(Motion), new PropertyMetadata(0));
    private static int Generation(FrameworkElement element, bool peek = false)
    {
        var value = (int)element.GetValue(GenerationProperty);
        if (peek) return value;
        element.SetValue(GenerationProperty, ++value);
        return value;
    }

    /// <summary>
    /// Cascades the first few elements of a list that appears as a list. The cascade is capped so
    /// the last delayed item starts within 160 ms; the rest appear with the last step, never later.
    /// </summary>
    public static void Stagger(IEnumerable<FrameworkElement> elements, MotionVariant variant = MotionVariant.Rise,
        double step = .03, int limit = 6)
    {
        var i = 0;
        foreach (var element in elements)
        {
            Show(element, variant, Math.Min(i, limit) * step);
            i++;
        }
    }

    /// <summary>A brief swell that confirms something finished.</summary>
    public static void Pulse(FrameworkElement element, double amount = 1.03)
    {
        if (Reduced) { Flash(element); return; }
        var scale = (ScaleTransform)Transforms(element).Children[0];
        foreach (var property in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
            scale.BeginAnimation(property, Keys(1, (amount, Press, Out), (1, Press + Panel, Out)));
    }

    /// <summary>A short horizontal shake for something that failed. Reduced motion dims instead.</summary>
    public static void Shake(FrameworkElement element)
    {
        if (Reduced) { Flash(element); return; }
        var translate = (TranslateTransform)Transforms(element).Children[1];
        translate.BeginAnimation(TranslateTransform.XProperty,
            Keys(0, (-5, .05, Out), (4, .11, InOut), (-2, .17, InOut), (0, .24, Out)));
    }

    /// <summary>Dims and restores an element to acknowledge that its values changed.</summary>
    public static void Flash(FrameworkElement element)
    {
        if (!Off) element.BeginAnimation(UIElement.OpacityProperty, Keys(1, (.6, Press, Out), (1, Press + Panel, Out)));
    }

    /// <summary>Fades a text out, swaps it, and fades it back in. Unchanged text is left alone.</summary>
    public static void SwapText(TextBlock block, string text)
    {
        if (block.Text == text) return;
        if (!block.IsVisible || block.Text.Length == 0 || Off)
        {
            block.BeginAnimation(UIElement.OpacityProperty, null);
            block.Text = text;
            return;
        }
        var fade = new DoubleAnimation(block.Opacity, .2, TimeSpan.FromSeconds(Press)) { EasingFunction = In };
        fade.Completed += (_, _) =>
        {
            block.Text = text;
            block.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(.2, 1, TimeSpan.FromSeconds(Hover)) { EasingFunction = Out, FillBehavior = FillBehavior.Stop });
        };
        block.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>Moves a progress bar smoothly to its new value instead of stepping.</summary>
    public static void Progress(RangeBase bar, double value)
    {
        if (Reduced || value < bar.Value)
        {
            bar.BeginAnimation(RangeBase.ValueProperty, null);
            bar.Value = value;
            return;
        }
        Animate(bar, RangeBase.ValueProperty, value, Complex);
    }

    /// <summary>Cross-fades from one element to another occupying the same place.</summary>
    public static void CrossFade(FrameworkElement from, FrameworkElement to, double seconds = State)
    {
        to.Visibility = Visibility.Visible;
        if (!from.IsVisible || Off)
        {
            from.BeginAnimation(UIElement.OpacityProperty, null);
            to.BeginAnimation(UIElement.OpacityProperty, null);
            from.Visibility = Visibility.Collapsed;
            from.Opacity = to.Opacity = 1;
            return;
        }
        Animate(to, UIElement.OpacityProperty, 1, seconds, to.Opacity < .99 ? to.Opacity : 0);
        var fade = new DoubleAnimation(from.Opacity, 0, TimeSpan.FromSeconds(seconds * ExitShare)) { EasingFunction = In };
        fade.Completed += (_, _) =>
        {
            if (to.Visibility != Visibility.Visible) return;
            from.BeginAnimation(UIElement.OpacityProperty, null);
            from.Visibility = Visibility.Collapsed;
            from.Opacity = 1;
        };
        from.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    // Animations start one frame in, so the frame drawn for a click already shows movement.
    internal static readonly TimeSpan Lead = TimeSpan.FromSeconds(-1 / 60.0);

    private static DoubleAnimationUsingKeyFrames Keys(double start, params (double Value, double At, IEasingFunction Ease)[] frames)
    {
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(start, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        foreach (var (value, at, ease) in frames)
            animation.KeyFrames.Add(new EasingDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at)), ease));
        return animation;
    }

    /// <summary>Animates to a value that is also written as the base value, so the end state survives the clock.</summary>
    internal static void Animate(DependencyObject target, DependencyProperty property, double value,
        double seconds = State, double? from = null, double delay = 0, IEasingFunction? ease = null)
    {
        if (Off)
        {
            if (target is UIElement element) element.BeginAnimation(property, null);
            else if (target is Animatable stopped) stopped.BeginAnimation(property, null);
            target.SetValue(property, value);
            return;
        }
        var start = from ?? (double)target.GetValue(property);
        AnimationTimeline animation = delay <= 0
            ? new DoubleAnimation(start, value, TimeSpan.FromSeconds(seconds)) { EasingFunction = ease ?? Out, FillBehavior = FillBehavior.Stop }
            : Keys(start, (start, delay, Out), (value, delay + seconds, ease ?? Out));
        target.SetValue(property, value);
        animation.BeginTime = Lead;
        if (target is UIElement ui) ui.BeginAnimation(property, animation);
        else if (target is Animatable animatable) animatable.BeginAnimation(property, animation);
    }

    // One shared, animated brush draws every loading placeholder, so a screen of skeletons costs a
    // single clock. It only runs while at least one placeholder is loading; idle placeholders use
    // the frozen SkeletonRest, which looks the same between sweeps.
    private static LinearGradientBrush? _skeleton;
    private static int _skeletonUsers;
    public static Brush Skeleton => _skeleton ??= new LinearGradientBrush
    {
        StartPoint = new Point(0, .5), EndPoint = new Point(1, .5),
        RelativeTransform = new TranslateTransform(),
        GradientStops =
        {
            new GradientStop(Color.FromArgb(0x0E, 0xEC, 0xE8, 0xE1), .25),
            new GradientStop(Color.FromArgb(0x20, 0xEC, 0xE8, 0xE1), .5),
            new GradientStop(Color.FromArgb(0x0E, 0xEC, 0xE8, 0xE1), .75)
        }
    };
    public static Brush SkeletonRest { get; } = (Brush)new SolidColorBrush(Color.FromArgb(0x0E, 0xEC, 0xE8, 0xE1)).GetAsFrozen();
    public static void AcquireSkeleton()
    {
        // A loading indicator: it keeps running when interface animations are turned off.
        if (_skeletonUsers++ > 0 || SystemReduced || Skeleton.IsFrozen) return;
        var sweep = new DoubleAnimation(-1, 1, TimeSpan.FromSeconds(1.4))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = InOut
        };
        ((TranslateTransform)((LinearGradientBrush)Skeleton).RelativeTransform).BeginAnimation(TranslateTransform.XProperty, sweep);
    }
    public static void ReleaseSkeleton()
    {
        if (_skeletonUsers == 0 || --_skeletonUsers > 0 || _skeleton == null || _skeleton.IsFrozen) return;
        ((TranslateTransform)_skeleton.RelativeTransform).BeginAnimation(TranslateTransform.XProperty, null);
    }

    /// <summary>CSS-style cubic-bezier timing, so curves can be specified exactly.</summary>
    private sealed class Bezier(double x1, double y1, double x2, double y2) : IEasingFunction
    {
        public double Ease(double t)
        {
            if (t <= 0) return 0;
            if (t >= 1) return 1;
            // Solve x(u) = t with Newton steps, falling back to bisection.
            var u = t;
            for (var i = 0; i < 6; i++)
            {
                var error = Sample(x1, x2, u) - t;
                if (Math.Abs(error) < 1e-5) return Sample(y1, y2, u);
                var slope = Slope(x1, x2, u);
                if (Math.Abs(slope) < 1e-6) break;
                u -= error / slope;
            }
            double lo = 0, hi = 1;
            u = t;
            for (var i = 0; i < 24; i++)
            {
                var x = Sample(x1, x2, u);
                if (Math.Abs(x - t) < 1e-5) break;
                if (x < t) lo = u; else hi = u;
                u = (lo + hi) / 2;
            }
            return Sample(y1, y2, u);
        }
        private static double Sample(double a, double b, double u) => ((1 - 3 * b + 3 * a) * u + (3 * b - 6 * a)) * u * u + 3 * a * u;
        private static double Slope(double a, double b, double u) => 3 * (1 - 3 * b + 3 * a) * u * u + 2 * (3 * b - 6 * a) * u + 3 * a;
    }
}
