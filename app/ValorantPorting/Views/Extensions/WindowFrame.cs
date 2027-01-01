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
    private const int GetMinMaxInfo = 0x24, SettingChange = 0x1A, DisplayChange = 0x7E;

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);

    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Bounds Monitor, Work; public int Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct Point32 { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MinMaxInfo { public Point32 Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }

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

    /// <summary>
    /// Keeps the window inside the work area of its screen. Without a caption Windows maximizes it over the whole
    /// screen, under the taskbar, and at large display scales (150% on a 1080p screen) the design minimum is
    /// taller than the work area, which Windows lets win over maximizing.
    /// </summary>
    public static void KeepInWorkArea(Window window, Size minimum)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        void Fit()
        {
            if (!TryGetMonitor(handle, out var info)) return;
            var scale = (GetDpiForWindow(handle) is var dpi and > 0 ? dpi : 96) / 96d;
            window.MinWidth = Math.Min(minimum.Width, (info.Work.Right - info.Work.Left) / scale);
            window.MinHeight = Math.Min(minimum.Height, (info.Work.Bottom - info.Work.Top) / scale);
        }
        // The display scale or the taskbar can change while the app runs, without moving the window.
        HwndSource.FromHwnd(handle)?.AddHook((IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if (message is SettingChange or DisplayChange) Fit();
            else if (message == GetMinMaxInfo && TryGetMonitor(hwnd, out var info))
            {
                // Keep the frame overhang Windows gives a maximized window (see MaximizedInset).
                var limits = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                int frameX = -limits.MaxPosition.X, frameY = -limits.MaxPosition.Y;
                limits.MaxPosition = new Point32 { X = info.Work.Left - info.Monitor.Left - frameX, Y = info.Work.Top - info.Monitor.Top - frameY };
                limits.MaxSize = new Point32 { X = info.Work.Right - info.Work.Left + 2 * frameX, Y = info.Work.Bottom - info.Work.Top + 2 * frameY };
                Marshal.StructureToPtr(limits, lParam, false);
            }
            return IntPtr.Zero;
        });
        window.DpiChanged += (_, _) => Fit();
        window.LocationChanged += (_, _) => Fit();
        Fit();
    }

    private static bool TryGetMonitor(IntPtr handle, out MonitorInfo info)
    {
        info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(MonitorFromWindow(handle, 2), ref info);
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
