using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ValorantPorting.AppUtils;

namespace ValorantPorting.Features.Studio;

/// <summary>Decoding textures (Radiance included), chroma recoloring and the texture detail with its channel view.</summary>
public partial class StudioPage
{
    private int _channel;

    private BitmapSource Cached(string file, int width) => _bitmaps.GetOrAdd(width + "|" + file, _ => Bitmap(file, width));

    // Chroma shaders tint a neutral albedo, as the Blender add-on does: an RGB mask takes one color per
    // channel over a base color, a grayscale albedo one row of a gradient texture read as data.
    private BitmapSource Recolor(BitmapSource albedo, ExportMaterial material)
    {
        static double Linear(double v) => Math.Pow(v, 2.2);
        static byte Display(double v) => (byte)Math.Round(255 * Math.Pow(Math.Clamp(v, 0, 1), 1 / 2.2));
        var colors = material.Vectors.GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);
        var variant = material.Scalars.FirstOrDefault(p => p.Name.Equals("Chroma_Variant", StringComparison.OrdinalIgnoreCase));
        var gradient = material.Textures.FirstOrDefault(t => t.Name is "Chroma Gradiant" or "Chroma Gradient") is { } lut ? Find(lut.Value, ".png") : null;
        var masked = new[] { "Base Color", "Red Color", "Green Color", "Blue Color" }.All(colors.ContainsKey);
        if ((variant == null || gradient == null || !File.Exists(gradient)) && !masked) return albedo;

        var width = albedo.PixelWidth; var height = albedo.PixelHeight;
        var pixels = new byte[width * height * 4];
        new FormatConvertedBitmap(albedo, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, width * 4, 0);
        if (!masked)
        {
            var table = new FormatConvertedBitmap(Cached(gradient!, 1024), PixelFormats.Bgra32, null, 0);
            var rows = table.PixelHeight;
            var row = new byte[table.PixelWidth * 4];
            table.CopyPixels(new Int32Rect(0, Math.Clamp((int)variant!.Value, 0, rows - 1), table.PixelWidth, 1), row, row.Length, 0);
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var gray = .2126 * Linear(pixels[i + 2] / 255d) + .7152 * Linear(pixels[i + 1] / 255d) + .0722 * Linear(pixels[i] / 255d);
                var at = Math.Clamp((int)(gray * (table.PixelWidth - 1) + .5), 0, table.PixelWidth - 1) * 4;
                for (var c = 0; c < 3; c++) pixels[i + c] = Display(row[at + c] / 255d);
            }
        }
        else
        {
            var tints = new[] { "Base Color", "Red Color", "Green Color", "Blue Color" }.Select(name => colors[name]).ToArray();
            for (var i = 0; i < pixels.Length; i += 4)
            {
                // a lerp per channel over the base color, in the albedo's channel order R, G, B
                var mask = new[] { Linear(pixels[i + 2] / 255d), Linear(pixels[i + 1] / 255d), Linear(pixels[i] / 255d) };
                double r = tints[0].R, g = tints[0].G, b = tints[0].B;
                for (var c = 0; c < 3; c++)
                {
                    r += (tints[c + 1].R - r) * mask[c]; g += (tints[c + 1].G - g) * mask[c]; b += (tints[c + 1].B - b) * mask[c];
                }
                pixels[i] = Display(b); pixels[i + 1] = Display(g); pixels[i + 2] = Display(r);
            }
        }
        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        result.Freeze();
        return result;
    }

    private static BitmapSource Bitmap(string file, int width)
    {
        if (IsRadiance(file))
        {
            BitmapSource hdr = Radiance(file);
            if (hdr.PixelWidth > width) hdr = new TransformedBitmap(hdr, new ScaleTransform((double)width / hdr.PixelWidth, (double)width / hdr.PixelWidth));
            hdr.Freeze(); return hdr;
        }
        using var source = File.OpenRead(file);
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = width; image.StreamSource = source;
        image.EndInit(); image.Freeze(); return image;
    }
    private static bool IsRadiance(string file) => file.EndsWith(".hdr", StringComparison.OrdinalIgnoreCase);
    private static (int Width, int Height) PixelSize(string file)
    {
        if (IsRadiance(file)) { var hdr = Radiance(file, headerOnly: true); return (hdr.PixelWidth, hdr.PixelHeight); }
        using var stream = File.OpenRead(file);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        return (frame.PixelWidth, frame.PixelHeight);
    }
    // Float textures, such as color lookup tables, are exported as run-length Radiance RGBE, which WPF cannot decode;
    // they are shown clamped to the display range
    private static BitmapSource Radiance(string file, bool headerOnly = false)
    {
        var data = File.ReadAllBytes(file);
        var at = 0;
        string Line()
        {
            var start = at;
            while (at < data.Length && data[at] != '\n') at++;
            return Encoding.ASCII.GetString(data, start, at++ - start);
        }
        if (!Line().StartsWith("#?")) throw new InvalidDataException("Not a Radiance file");
        while (Line().Length > 0) { }
        var axes = Line().Split(' '); // -Y height +X width
        if (axes.Length != 4 || !int.TryParse(axes[1], out var height) || !int.TryParse(axes[3], out var width) || width <= 0 || height <= 0)
            throw new InvalidDataException("Unsupported Radiance layout");
        if (headerOnly) return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
        var line = new byte[width * 4];
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            if (data[at] == 2 && data[at + 1] == 2 && (data[at + 2] << 8 | data[at + 3]) == width)
            {
                at += 4;
                for (var channel = 0; channel < 4; channel++)
                    for (var x = 0; x < width;)
                    {
                        int count = data[at++];
                        if (count > 128) { var value = data[at++]; for (count -= 128; count > 0; count--) line[x++ * 4 + channel] = value; }
                        else for (; count > 0; count--) line[x++ * 4 + channel] = data[at++];
                    }
            }
            else { Array.Copy(data, at, line, 0, line.Length); at += line.Length; }
            for (var x = 0; x < width; x++)
            {
                var exponent = line[x * 4 + 3];
                var scale = exponent == 0 ? 0 : MathF.ScaleB(1, exponent - 136);
                var pixel = (y * width + x) * 4;
                for (var c = 0; c < 3; c++)
                    pixels[pixel + 2 - c] = (byte)(255 * MathF.Pow(Math.Clamp(line[x * 4 + c] * scale, 0, 1), 1 / 2.2f));
                pixels[pixel + 3] = 255;
            }
        }
        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
    }
    private void ChannelChecked(object s, RoutedEventArgs e)
    {
        _channel = int.Parse((string)((FrameworkElement)s).Tag);
        ChannelChanged(s, e);
    }
    private void ChannelChanged(object s, RoutedEventArgs e)
    {
        if (Swatch == null || Textures == null) return;
        Swatch.Source = null;
        TextureName.Text = TextureInfo.Text = "";
        if (Textures.SelectedItem is not Map map) return;
        var m = map.Material;
        TextureName.Text = map.Name; TextureName.ToolTip = map.Label;
        MaterialSection.Visibility = m == null ? Visibility.Collapsed : Visibility.Visible;
        ParentName.Text = m?.ParentName ?? ""; ParentName.ToolTip = m?.ParentName;
        Params.ItemsSource = m?.Scalars.Select(p => new Param(p.Name, p.Value.ToString("G3"))).ToList();
        try
        {
            var (width, height) = PixelSize(map.File);
            var size = $"{width} × {height}";
            TextureInfo.Text = string.IsNullOrEmpty(m?.BlendMode) ? size : $"{size}   ·   {m.BlendMode}";
            var src = Bitmap(map.File, Math.Min(width, m == null ? 2048 : 1024));
            if (_channel > 0)
            {
                var converted = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                var bytes = new byte[src.PixelWidth * src.PixelHeight * 4];
                converted.CopyPixels(bytes, src.PixelWidth * 4, 0);
                int offset = new[] { 0, 2, 1, 0, 3 }[_channel];
                for (int i = 0; i < bytes.Length; i += 4)
                {
                    bytes[i] = bytes[i + 1] = bytes[i + 2] = bytes[i + offset]; bytes[i + 3] = 255;
                }
                src = BitmapSource.Create(src.PixelWidth, src.PixelHeight, 96, 96, PixelFormats.Bgra32, null, bytes, src.PixelWidth * 4);
            }
            Swatch.Source = src;
            if (m == null)
            {
                var first = Flat.Source == null;
                Flat.Source = src;
                if (first) Reveal(Flat);
                StatusStats.Text = $"{size}   ·   {new FileInfo(map.File).Length / 1024d:N0} KB";
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Cannot preview texture");
            TextureInfo.Text = ex.Message;
            if (m == null) StageMessage.Text = ex.Message;
        }
    }
}
