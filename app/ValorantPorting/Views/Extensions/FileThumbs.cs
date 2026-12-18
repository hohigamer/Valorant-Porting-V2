using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ValorantPorting.Views.Extensions;

/// <summary>
/// Lazily decodes exported PNGs into an Image at the size it is displayed. Decoding happens off the UI
/// thread, recycled rows that scrolled away before their turn are skipped, and a small byte-budgeted
/// memory keeps recent thumbnails so scrolling back never decodes twice.
/// </summary>
public static class FileThumbs
{
    public static readonly DependencyProperty PathProperty = DependencyProperty.RegisterAttached(
        "Path", typeof(string), typeof(FileThumbs), new PropertyMetadata(null, OnPathChanged));
    public static readonly DependencyProperty DecodeWidthProperty = DependencyProperty.RegisterAttached(
        "DecodeWidth", typeof(int), typeof(FileThumbs), new PropertyMetadata(96));

    public static string? GetPath(DependencyObject target) => (string?)target.GetValue(PathProperty);
    public static void SetPath(DependencyObject target, string? value) => target.SetValue(PathProperty, value);
    public static int GetDecodeWidth(DependencyObject target) => (int)target.GetValue(DecodeWidthProperty);
    public static void SetDecodeWidth(DependencyObject target, int value) => target.SetValue(DecodeWidthProperty, value);

    private static readonly SemaphoreSlim Gate = new(Math.Clamp(Environment.ProcessorCount / 2, 2, 4));
    private static readonly Dictionary<string, LinkedListNode<(string Key, BitmapSource Image, long Bytes)>> Items = new();
    private static readonly LinkedList<(string Key, BitmapSource Image, long Bytes)> Order = new();
    private static long _bytes;
    private const long Budget = 48L << 20;

    public static bool IsImage(string? path) =>
        path is not null && path.EndsWith(".png", StringComparison.OrdinalIgnoreCase);

    private static void OnPathChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is not Image image) return;
        image.Source = null;
        if (e.NewValue is not string path || !IsImage(path)) return;
        var width = GetDecodeWidth(image);
        var key = $"{width}|{path}";
        if (Take(key) is { } cached)
        {
            image.Source = cached;
            image.Opacity = 1;
            return;
        }
        image.Opacity = 0;
        _ = Load(image, path, width, key);
    }

    private static async Task Load(Image image, string path, int width, string key)
    {
        BitmapSource? bitmap = null;
        await Gate.WaitAsync();
        try
        {
            // The row may have been recycled for another file while this one waited for a slot.
            if (!await image.Dispatcher.InvokeAsync(() => GetPath(image) == path, DispatcherPriority.Background)) return;
            bitmap = await Task.Run(() =>
            {
                try
                {
                    var bytes = File.ReadAllBytes(path);
                    var result = new BitmapImage();
                    result.BeginInit();
                    result.CacheOption = BitmapCacheOption.OnLoad;
                    result.DecodePixelWidth = width;
                    result.StreamSource = new MemoryStream(bytes);
                    result.EndInit();
                    result.Freeze();
                    return (BitmapSource)result;
                }
                catch { return null; }
            });
        }
        finally { Gate.Release(); }
        if (bitmap is null) return;
        await image.Dispatcher.InvokeAsync(() =>
        {
            Put(key, bitmap);
            if (GetPath(image) != path) return;
            image.Source = bitmap;
            Motion.Show(image, MotionVariant.Fade);
        }, DispatcherPriority.Background);
    }

    private static BitmapSource? Take(string key)
    {
        if (!Items.TryGetValue(key, out var node)) return null;
        Order.Remove(node);
        Order.AddFirst(node);
        return node.Value.Image;
    }

    private static void Put(string key, BitmapSource image)
    {
        if (Items.ContainsKey(key)) return;
        var bytes = (long)image.PixelWidth * image.PixelHeight * 4;
        Items[key] = Order.AddFirst((key, image, bytes));
        _bytes += bytes;
        while (_bytes > Budget && Order.Last is { } last)
        {
            Items.Remove(last.Value.Key);
            _bytes -= last.Value.Bytes;
            Order.RemoveLast();
        }
    }

    /// <summary>Reads only the PNG header, so the size of a 4K texture costs nothing to show.</summary>
    public static (int Width, int Height)? Dimensions(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[24];
            if (stream.Read(header) < 24 || header[12] != 'I' || header[13] != 'H') return null;
            return ((header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19],
                    (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23]);
        }
        catch { return null; }
    }
}
