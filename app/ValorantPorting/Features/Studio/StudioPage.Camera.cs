using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Media3D;

namespace ValorantPorting.Features.Studio;

/// <summary>The orbit camera: drag to turn, right drag to pan, wheel to zoom, and the reset.</summary>
public partial class StudioPage
{
    private readonly AxisAngleRotation3D _yaw = new(new Vector3D(0, 1, 0), 0), _pitch = new(new Vector3D(1, 0, 0), 0);
    private readonly Transform3DGroup _orbit = new();
    private Point _pointer;
    private double _front;

    private void Down(object s, MouseButtonEventArgs e) { _pointer = e.GetPosition(View); Mouse.Capture((UIElement)s); }
    private void Up(object s, MouseButtonEventArgs e) => Mouse.Capture(null);
    private void MoveCamera(object s, MouseEventArgs e)
    {
        if (Mouse.Captured != s) return;
        var point = e.GetPosition(View); var delta = point - _pointer; _pointer = point;
        if (e.RightButton == MouseButtonState.Pressed) Camera.Position += new Vector3D(-delta.X, delta.Y, 0) * (Camera.Width / Math.Max(1, View.ActualWidth));
        else { _yaw.Angle += delta.X * .55; _pitch.Angle += delta.Y * .55; }
    }
    private void Zoom(object s, MouseWheelEventArgs e) => Camera.Width = Math.Clamp(Camera.Width * Math.Pow(.88, e.Delta / 120d), .05, 30);
    private void Reset(object s, RoutedEventArgs e)
    {
        _yaw.Angle = _front; _pitch.Angle = 0;
        Camera.Position = new Point3D(0, 0, 10);
        Camera.Width = 2.5 * Math.Max(1, View.ActualWidth / Math.Max(View.ActualHeight, 1));
    }
}
