using System;
using System.Windows.Media;

namespace ValorantPorting.AppUtils;

/// <summary>Pushes the accent colour of the settings into the application resources.</summary>
public static class Appearance
{
    public static void Apply(string? accentColor)
    {
        var accent = (Color)ColorConverter.ConvertFromString(accentColor ?? "#FF4655");
        var application = System.Windows.Application.Current;
        if (application is null) return;

        var hover = Blend(accent, Colors.White, .18);
        var pressed = Blend(accent, Colors.Black, .16);
        var selectedStart = Blend(accent, Color.FromRgb(27, 39, 51), .73);
        var selectedEnd = Blend(accent, Color.FromRgb(15, 25, 35), .90);
        var edgeEnd = Blend(accent, Colors.Black, .38);
        var gradientEnd = Blend(accent, Colors.White, .08);

        // Choose a readable foreground for light presets and dark custom accents.
        static double Linear(double c) => c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
        var luminance = .2126 * Linear(accent.R / 255d) + .7152 * Linear(accent.G / 255d) + .0722 * Linear(accent.B / 255d);
        application.Resources["OnAccentBrush"] = new SolidColorBrush(luminance > .19 ? Color.FromRgb(8,15,22) : Colors.White);
        application.Resources["AccentRedColor"] = accent;
        application.Resources["AccentRedBrush"] = new SolidColorBrush(accent);
        application.Resources["AccentRedHoverBrush"] = new SolidColorBrush(hover);
        application.Resources["AccentRedPressedBrush"] = new SolidColorBrush(pressed);
        application.Resources["AccentRedSoftBrush"] = new SolidColorBrush(Color.FromArgb(0x33, accent.R, accent.G, accent.B));
        application.Resources["AccentGradient"] = new LinearGradientBrush(accent, gradientEnd, 45);
        application.Resources["SelectedGradient"] = new LinearGradientBrush(selectedStart, selectedEnd, 45);
        application.Resources["SelectedEdge"] = new LinearGradientBrush(accent, edgeEnd, 0);

        application.Resources[AdonisUI.Colors.AccentColor] = accent;
        application.Resources[AdonisUI.Colors.AccentHighlightColor] = hover;
        application.Resources[AdonisUI.Colors.AccentIntenseHighlightColor] = gradientEnd;
        application.Resources[AdonisUI.Colors.AccentIntenseHighlightBorderColor] = gradientEnd;
        application.Resources[AdonisUI.Colors.AccentInteractionColor] = pressed;
        application.Resources[AdonisUI.Colors.AccentInteractionBorderColor] = pressed;
    }

    private static Color Blend(Color color, Color other, double amount) => Color.FromRgb(
        (byte)(color.R * (1 - amount) + other.R * amount),
        (byte)(color.G * (1 - amount) + other.G * amount),
        (byte)(color.B * (1 - amount) + other.B * amount));
}
