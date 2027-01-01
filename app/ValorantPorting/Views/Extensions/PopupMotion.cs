using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace ValorantPorting.Views.Extensions;

/// <summary>How a popup opens: the common sweep, or the slanted cut kept for important moments.</summary>
public enum PopupStyle { Sweep, Slice }

/// <summary>
/// Opening and closing of popups and overlays. Sweep: a red line grows from the centre, the frame
/// opens up and down from it with the line riding both edges, brackets settle on two corners and
/// the content slides in. Slice: a slanted red band (the logo angle) cuts the frame in. With reduced
/// motion both are a plain fade.
/// </summary>
public static class PopupMotion
{
    private static readonly ConditionalWeakTable<FrameworkElement, Stage> Stages = new();

    /// <summary>Plays the opening of <paramref name="frame"/> (already visible); the brackets stay until it closes.</summary>
    public static void Open(FrameworkElement frame, IEnumerable<FrameworkElement>? parts = null, FrameworkElement? scrim = null,
        PopupStyle style = PopupStyle.Sweep)
    {
        StopStage(frame);
        Motion.Reset(frame);
        if (scrim != null) Motion.Reset(scrim);
        if (Motion.Reduced)
        {
            if (scrim != null) Motion.Show(scrim, MotionVariant.Fade);
            Motion.Show(frame, MotionVariant.Fade);
            return;
        }
        frame.UpdateLayout();
        var stage = new Stage();
        if (scrim != null) stage.Fade(scrim, 0, 1, 0, .18);
        var w = frame.ActualWidth;
        var h = frame.ActualHeight;
        double settle;
        if (style == PopupStyle.Slice)
        {
            stage.Slant(frame, true, 0, .5, Stage.InOut, band: 26);
            settle = .3;
        }
        else
        {
            var middle = new Rect(0, h / 2 - 1, w, 2);
            stage.Fade(frame, 0, 1, 0, .001);
            stage.Bar(frame, new Rect(w / 2, h / 2 - 1, 0, 2), middle, 0, .14, Stage.Out, .12, .02);
            stage.Wipe(frame, Edge.CenterY, true, .12, .24, Stage.Out, .01);
            stage.Bar(frame, middle, new Rect(0, -1, w, 2), .12, .24, Stage.Out, .3, .14);
            stage.Bar(frame, middle, new Rect(0, h - 1, w, 2), .12, .24, Stage.Out, .3, .14);
            settle = .26;
        }
        Brackets(stage, frame, settle);
        var list = parts?.Where(p => p.IsVisible).ToList() ?? new List<FrameworkElement>();
        for (var i = 0; i < list.Count; i++)
            stage.Arrive(list[i], -14, 0, .18 + i * .045, .3);
        Stages.AddOrUpdate(frame, stage.Run());
        // at rest once open; a resize would misplace the brackets, so it clears them
        _ = stage.Finished.ContinueWith(t => { if (t.Result) stage.Settle(); }, TaskScheduler.FromCurrentSynchronizationContext());
        void Resized(object? sender, SizeChangedEventArgs e)
        {
            frame.SizeChanged -= Resized;
            if (Stages.TryGetValue(frame, out var current) && current == stage) StopStage(frame);
        }
        frame.SizeChanged += Resized;
    }

    /// <summary>
    /// Plays the closing, then calls <paramref name="collapse"/> and clears the stage. Returns false
    /// when the popup was reopened (or closed again) before the end.
    /// </summary>
    public static async Task<bool> Close(FrameworkElement frame, Action collapse, IEnumerable<FrameworkElement>? parts = null,
        FrameworkElement? scrim = null, PopupStyle style = PopupStyle.Sweep)
    {
        StopStage(frame);
        if (Motion.Reduced || !frame.IsVisible)
        {
            if (scrim != null) _ = Motion.Hide(scrim, MotionVariant.Fade);
            if (!await Motion.Hide(frame, MotionVariant.Fade)) return false;
            collapse();
            return true;
        }
        var stage = new Stage();
        var w = frame.ActualWidth;
        var h = frame.ActualHeight;
        foreach (var part in parts?.Where(p => p.IsVisible) ?? Enumerable.Empty<FrameworkElement>())
            stage.Fade(part, 1, 0, 0, .08, Stage.In);
        if (style == PopupStyle.Slice)
            stage.Slant(frame, false, 0, .22, Stage.In, band: 18);
        else
        {
            var middle = new Rect(0, h / 2 - 1, w, 2);
            stage.Wipe(frame, Edge.CenterY, false, .03, .17, Stage.In, .01);
            stage.Bar(frame, new Rect(0, -1, w, 2), middle, .03, .17, Stage.In);
            stage.Bar(frame, new Rect(0, h - 1, w, 2), middle, .03, .17, Stage.In, .2, .01);
            stage.Bar(frame, middle, new Rect(w / 2, h / 2 - 1, 0, 2), .2, .08, Stage.In, .26, .02);
        }
        if (scrim != null) stage.Fade(scrim, 1, 0, .08, .18, Stage.In);
        Stages.AddOrUpdate(frame, stage.Run());
        if (!await stage.Finished) return false;
        collapse();
        stage.Stop();
        Stages.Remove(frame);
        return true;
    }

    /// <summary>Drops whatever <paramref name="frame"/> is playing; a pending close will not collapse it.</summary>
    public static void Cancel(FrameworkElement frame) => StopStage(frame);

    private static void StopStage(FrameworkElement frame)
    {
        if (!Stages.TryGetValue(frame, out var stage)) return;
        Stages.Remove(frame);
        stage.Stop();
    }

    // Two red corner brackets that settle from 10 px out onto the top-left and bottom-right corners.
    private static void Brackets(Stage stage, FrameworkElement frame, double at)
    {
        const double arm = 16, t = 2, off = 10;
        var w = frame.ActualWidth;
        var h = frame.ActualHeight;
        void Piece(Rect rest, double dx, double dy) =>
            stage.Bar(frame, new Rect(rest.X + dx, rest.Y + dy, rest.Width, rest.Height), rest, at, .16, Stage.Out, opacity: .95);
        Piece(new Rect(0, 0, arm, t), -off, -off);
        Piece(new Rect(0, 0, t, arm), -off, -off);
        Piece(new Rect(w - arm, h - t, arm, t), off, off);
        Piece(new Rect(w - t, h - arm, t, arm), off, off);
    }

    // ===== Drawers =====

    /// <summary>A side drawer slides in from the right behind a red edge that scans across it.</summary>
    public static void Drawer(FrameworkElement drawer)
    {
        StopStage(drawer);
        Motion.Show(drawer, MotionVariant.Drawer);
        if (Motion.Reduced) return;
        drawer.UpdateLayout();
        var stage = new Stage { StopAtEnd = true };
        stage.Wipe(drawer, Edge.Right, true, 0, .34, Stage.Out, .04).Scan(drawer, Edge.Right, true, 0, .34);
        Stages.AddOrUpdate(drawer, stage.Run());
    }

    // ===== Drop-downs and menus =====

    /// <summary>Set on a Popup: its content unfolds downward when it opens.</summary>
    public static readonly DependencyProperty UnfoldProperty = DependencyProperty.RegisterAttached(
        "Unfold", typeof(bool), typeof(PopupMotion), new PropertyMetadata(false, OnUnfoldChanged));
    public static bool GetUnfold(DependencyObject d) => (bool)d.GetValue(UnfoldProperty);
    public static void SetUnfold(DependencyObject d, bool value) => d.SetValue(UnfoldProperty, value);

    private static void OnUnfoldChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Popup popup) return;
        popup.Opened -= OnPopupOpened;
        if ((bool)e.NewValue) popup.Opened += OnPopupOpened;
    }

    private static void OnPopupOpened(object? sender, EventArgs e)
    {
        if (sender is Popup { Child: FrameworkElement child }) Unfold(child);
    }

    /// <summary>Every context menu unfolds the same way; call once at startup.</summary>
    public static void Install() => EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
        new RoutedEventHandler((sender, _) => { if (sender is ContextMenu menu) Unfold(menu); }));

    // Short, so it never delays a choice: the menu wipes open from its top edge as it settles 4 px.
    private static void Unfold(FrameworkElement content)
    {
        if (Motion.Reduced) return;
        StopStage(content);
        void Play()
        {
            var stage = new Stage { StopAtEnd = true };
            stage.Wipe(content, Edge.Top, true, 0, .2, Stage.Out, .2).Move(content, 0, -4, 0, 0, 0, .22);
            Stages.AddOrUpdate(content, stage.Run());
        }
        // starting now keeps the first frame from showing the whole menu; a menu not laid out yet waits for it
        if (content.IsVisible && content.ActualHeight > 0) Play();
        else content.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Play);
    }
}
