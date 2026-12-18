using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ValorantPorting.Views.Extensions;

/// <summary>Native Windows 11 frame: rounded corners and a hairline border instead of a hard rectangle.</summary>
internal static class WindowFrame
{
    private const int CornerPreference = 33, BorderColor = 34, Round = 2, PaddedBorder = 92;

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

    public static void Apply(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || Environment.OSVersion.Version.Build < 22000) return;
        var round = Round;
        DwmSetWindowAttribute(handle, CornerPreference, ref round, sizeof(int));
        // COLORREF is 0x00BBGGRR: #2A323C, one step above the title bar.
        var border = 0x003C322A;
        DwmSetWindowAttribute(handle, BorderColor, ref border, sizeof(int));
    }

    /// <summary>A maximized chromeless window extends past the screen by its resize frame; inset by that much.</summary>
    public static Thickness MaximizedInset(Window window)
    {
        var frame = SystemParameters.WindowResizeBorderThickness;
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        var padded = GetSystemMetrics(PaddedBorder) / scale;
        return new Thickness(frame.Left + padded, frame.Top + padded, frame.Right + padded, frame.Bottom + padded);
    }
}
