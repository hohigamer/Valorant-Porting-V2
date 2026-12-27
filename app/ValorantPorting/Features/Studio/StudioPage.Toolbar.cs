using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantPorting.Features.Studio;

/// <summary>The stage toolbar: background, pinned comparison view and PNG capture.</summary>
public partial class StudioPage
{
    private static readonly Brush[] Backgrounds =
    {
        Frozen(Color.FromRgb(0x0B, 0x13, 0x1B)), Frozen(Color.FromRgb(0x3A, 0x3F, 0x45)), Frozen(Color.FromRgb(0xE6, 0xE6, 0xE6)), Frozen(Colors.Black)
    };
    private static Brush Frozen(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }
    private int _background;

    private void BackgroundClick(object s, RoutedEventArgs e) => Backdrop.Background = Backgrounds[++_background % Backgrounds.Length];
    private BitmapSource? Image()
    {
        if (Flat.Source is BitmapSource image) return image;
        if (_mesh == null || View.ActualWidth < 1 || View.ActualHeight < 1) return null;
        var target = new RenderTargetBitmap((int)View.ActualWidth, (int)View.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        target.Render(View); target.Freeze(); return target;
    }
    // the pinned view survives item changes so two skins can be compared side by side
    private void Pin(object s, RoutedEventArgs e)
    {
        Pinned.Source = PinToggle.IsChecked == true ? Image() : null;
        var pinned = Pinned.Source != null;
        PinToggle.IsChecked = pinned;
        PinColumn.Width = pinned ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        PinnedView.Visibility = PinDivider.Visibility = pinned ? Visibility.Visible : Visibility.Collapsed;
    }
    private void Capture(object s, RoutedEventArgs e)
    {
        if (Image() is not { } result) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "PNG|*.png", DefaultExt = ".png", FileName = Heading.Text };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(result));
            using var output = File.Create(dialog.FileName); encoder.Save(output);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message); }
    }
}
