using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ValorantPorting.AppUtils;
using ValorantPorting.Services;
using ValorantPorting.ViewModels;

namespace ValorantPorting.Views.Controls;

public partial class StartupSplash
{
    // The splash has its own motion, independent of Windows menu animations.
    private bool _animate = !SystemParameters.HighContrast && (RenderCapability.Tier >> 16) > 0;
    private int _percent;
    private StartupStage _stage;

    public StartupSplash()
    {
        InitializeComponent();
        Report(StartupStage.Installation);
        Loaded += (_, _) =>
        {
            Focus();
            if (!_animate) return;
            Loop(OuterRing, RotateTransform.AngleProperty, 0, 360, 24);
            Loop(InnerRing, RotateTransform.AngleProperty, 0, -360, 16);
            Loop(Sweep, TranslateTransform.XProperty, -90, 520, 1.7);
            Loop(LeftShard, TranslateTransform.YProperty, -22, 18, 10, true);
            Loop(RightShard, TranslateTransform.YProperty, 20, -22, 12, true);
            Mark.BeginAnimation(OpacityProperty, Ease(0, 1, 300));
            Zoom(MarkScale, .78, 1, 360);
        };
        Unloaded += (_, _) => StopMotion();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Hud.IsVisible)
        {
            StopMotion();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    private void StopMotion()
    {
        _animate = false;
        OuterRing.BeginAnimation(RotateTransform.AngleProperty, null);
        InnerRing.BeginAnimation(RotateTransform.AngleProperty, null);
        Sweep.BeginAnimation(TranslateTransform.XProperty, null);
        LeftShard.BeginAnimation(TranslateTransform.YProperty, null);
        RightShard.BeginAnimation(TranslateTransform.YProperty, null);
        Mark.BeginAnimation(OpacityProperty, null);
        MarkScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        MarkScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        ProgressClip.BeginAnimation(RectangleGeometry.RectProperty, null);
        ProgressClip.Rect = new Rect(0, 0, Hud.Width * _percent / 100d, 10);
    }

    private static void Loop(Animatable target, DependencyProperty property, double from, double to,
        double seconds, bool reverse = false) =>
        target.BeginAnimation(property, new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
        {
            RepeatBehavior = RepeatBehavior.Forever, AutoReverse = reverse,
            EasingFunction = reverse ? new SineEase { EasingMode = EasingMode.EaseInOut } : null
        });

    private static DoubleAnimation Ease(double from, double to, int ms) => new(from, to, TimeSpan.FromMilliseconds(ms))
    {
        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
    };

    private static void Zoom(ScaleTransform scale, double from, double to, int ms)
    {
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Ease(from, to, ms));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Ease(from, to, ms));
    }

    public void Report(StartupProgress progress)
    {
        var stage = progress.Stage;
        var percent = progress.Percent;
        if (percent < _percent || (percent == _percent && stage == _stage && _percent > 0)) return;
        _percent = percent;
        if (stage != _stage) FrameTrace.Mark(stage.ToString());
        _stage = stage;
        Phase.Text = LocalizationManager.Get("Stage" + stage);
        Percent.Text = $"{_percent}%";
        var next = new Rect(0, 0, Hud.Width * _percent / 100d, 10);
        if (_animate)
            ProgressClip.BeginAnimation(RectangleGeometry.RectProperty, new RectAnimation(ProgressClip.Rect, next,
                TimeSpan.FromMilliseconds(125)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        else ProgressClip.Rect = next;
    }

    public async Task SetupAsync(AppSettings settings)
    {
        var setup = new StartupView(new StartupViewModel(settings));
        await setup.DetectInstallationAsync();
        if (_animate)
        {
            Hud.BeginAnimation(OpacityProperty, Ease(1, 0, 180));
            await Task.Delay(180);
        }
        Hud.Visibility = Visibility.Collapsed;
        SetupHost.Children.Add(setup);
        SetupHost.Visibility = Visibility.Visible;
        if (_animate) SetupHost.BeginAnimation(OpacityProperty, Ease(0, 1, 190));
        setup.FocusFirstAction();
        await setup.Completion;
        if (_animate)
        {
            SetupHost.BeginAnimation(OpacityProperty, Ease(1, 0, 140));
            await Task.Delay(140);
        }
        SetupHost.Children.Clear();
        SetupHost.Visibility = Visibility.Collapsed;
        Hud.Visibility = Visibility.Visible;
        Hud.BeginAnimation(OpacityProperty, _animate ? Ease(0, 1, 180) : null);
        Focus();
    }

    public async Task RevealAsync(bool ready)
    {
        if (ready)
        {
            Report(StartupStage.Ready);
            Phase.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "AccentRedBrush");
            if (_animate)
            {
                Phase.BeginAnimation(OpacityProperty, Ease(.2, 1, 160));
                await Task.Delay(330);
            }
        }
        if (!_animate) return;
        Zoom(HudScale, 1, 1.08, 220);
        var wipe = new TranslateTransform();
        OpacityMask = new LinearGradientBrush(Colors.Transparent, Colors.White,
            new Point(0, 0), new Point(.42, .08)) { RelativeTransform = wipe };
        wipe.BeginAnimation(TranslateTransform.XProperty, Ease(-.5, 1.25, 280));
        BeginAnimation(OpacityProperty, Ease(1, 0, 280));
        await Task.Delay(280);
    }
}
