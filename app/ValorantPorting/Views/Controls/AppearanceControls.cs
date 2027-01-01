using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using ValorantPorting.Services;
using ValorantPorting.Views.Extensions;
using ValorantPorting.ViewModels;

namespace ValorantPorting.Views.Controls;

public sealed class HexColorRule : ValidationRule
{
    public override ValidationResult Validate(object value, CultureInfo cultureInfo) =>
        value is string hex && Regex.IsMatch(hex, @"\A#[0-9A-Fa-f]{6}\z")
            ? ValidationResult.ValidResult : new(false, "Use #RRGGBB");
}

public sealed class AccentPicker : WrapPanel
{
    public AccentPicker()
    {
        var input = new TextBox
        {
            Width = 104, MaxLength = 7, CharacterCasing = CharacterCasing.Upper,
            FontFamily = new FontFamily("Consolas")
        };
        input.SetResourceReference(ToolTipProperty, "AccentCustom");
        input.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, "AccentCustom");
        input.SetResourceReference(StyleProperty, "FormInput");
        input.SetBinding(TextBox.TextProperty, new Binding("Settings.AccentColor")
        {
            Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
            ValidationRules = { new HexColorRule() }
        });
        input.LostKeyboardFocus += (_, _) =>
        {
            if (Validation.GetHasError(input)) input.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        };
        Children.Add(input);
        var presets = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4,4,0,4) };
        Children.Add(presets);
        foreach (var (name, hex) in new[] { ("Valorant Red","#FF4655"), ("Radiant Gold","#E5C158"),
            ("Neon Cyan","#00E5FF"), ("Viper Toxic","#1CE882"), ("Astra Cosmic","#9D4EDD"),
            ("Orange","#FF9F43"), ("Blue","#4C8DFF") })
        {
            var swatch = new Button
            {
                Width = 26, Height = 32, ToolTip = name + "   " + hex, Padding = new Thickness(3),
                Content = new TacticalFrame { Width = 19, Height = 23, Cut = 5,
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)) }
            };
            System.Windows.Automation.AutomationProperties.SetName(swatch, name);
            swatch.SetResourceReference(StyleProperty, "GhostButton");
            swatch.Click += (_, _) => input.SetCurrentValue(TextBox.TextProperty, hex);
            presets.Children.Add(swatch);
        }
    }
}

public sealed class BlenderBadge : StackPanel
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly Ellipse dot = new() { Width = 7, Height = 7 };
    private bool polling;

    public BlenderBadge()
    {
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        Margin = new Thickness(10,1,0,0);
        Visibility = Visibility.Hidden;
        Children.Add(dot);
        timer.Tick += Refresh;
        Loaded += (_, _) => { timer.IsEnabled = true; Refresh(this, EventArgs.Empty); };
        Unloaded += (_, _) => timer.IsEnabled = false;
    }

    private async void Refresh(object? sender, EventArgs args)
    {
        if (polling || !IsLoaded) return;
        polling = true;
        try
        {
            if (DataContext is not MainViewModel vm) return;
            var live = await vm.Blender.RefreshConnections();
            var online = live.Length > 0;
            if (!IsLoaded) return;
            Visibility = Visibility.Visible;
            SetResourceReference(ToolTipProperty, online ? "BlenderOnlineTip" : "BlenderOfflineTip");
            SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, online ? "BlenderOnlineTip" : "BlenderOfflineTip");
            dot.SetResourceReference(Shape.FillProperty, online ? "SuccessBrush" : "MutedTextBrush");
            dot.BeginAnimation(OpacityProperty, online && Motion.Animated
                ? new DoubleAnimation(.4,1,TimeSpan.FromSeconds(1.3)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }
                : null);
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "Checking Blender connections"); }
        finally { polling = false; }
    }
}
