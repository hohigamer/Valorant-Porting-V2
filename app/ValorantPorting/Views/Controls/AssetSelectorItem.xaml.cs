using System;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.i18N;
using SkiaSharp;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text;
using ValorantPorting.AppUtils;
using ValorantPorting.Export;
using ValorantPorting.Services;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Extensions;
using System.Collections.Generic;

namespace ValorantPorting.Views.Controls;

public partial class AssetSelectorItem : IExportableAsset
{
    public AssetSelectorItem(UObject asset, UObject UIasset, UObject MainDataAsset, UTexture2D texture,
        bool isRandomSelector = false, EAssetType assetType = EAssetType.Character)
    {
        InitializeComponent();
        DataContext = this;
        _ui = new(UIasset);
        _asset = new(asset);
        _main = new(MainDataAsset);
        Description = UIasset.GetOrDefault("Description", new FText("")).Text;
        ID = UIasset.Name;
        // A few cosmetics ship without a localized name; show their asset name rather than a blank card.
        DisplayName = UIasset.GetOrDefault("DisplayName", new FText("")).Text is { } name && !string.IsNullOrWhiteSpace(name)
            ? name.Trim()
            : Regex.Replace(ID, "_?(UIData|PrimaryAsset)$", "", RegexOptions.IgnoreCase).Replace('_', ' ').Trim();

        TooltipName = $"{DisplayName} ({ID})";
        IsRandom = isRandomSelector;

        aType = assetType;
        _texture = new(texture);
        Loaded += (_, _) => (Window.GetWindow(this) as MainView)?.PrepareCard(this);
        Unloaded += (_, _) => { ReleaseIcon(); Shimmer(false); };
        Placeholder.Background = Motion.SkeletonRest;
        Star.Click += (_, e) =>
        {
            var shelf = AppVM.MainVM.Library;
            if (shelf.Stars.RemoveAll(b => b.Key == MainViewModel.Key(this)) == 0) shelf.Stars.Add(MainViewModel.Mark(this));
            shelf.Save();
            AppVM.MainVM.NotifyLibraryChanged();
            Starred = shelf.Stars.Exists(b => b.Key == MainViewModel.Key(this));
            e.Handled = true;
        };
        CardBody.MouseEnter += (_, _) => UpdateStar();
        CardBody.MouseLeave += (_, _) => UpdateStar();
        IsKeyboardFocusWithinChanged += (_, _) => UpdateStar();
        if (assetType == EAssetType.Map)
        {
            // Loading screens are 16:9 photos, not cut-out portraits: fill the card with a centered
            // crop and round it like a tile instead of drawing the accent ribbon behind it.

            DisplayImage.Stretch = Stretch.UniformToFill;
            DisplayImage.Clip = new RectangleGeometry(new Rect(0, 0, DisplayImage.Width, DisplayImage.Height), 10, 10);
            AccentRibbon.Visibility = Visibility.Collapsed;
        }
        else
        {

            if (assetType is EAssetType.Spray or EAssetType.Card)
            {
                AccentRibbon.Visibility = Visibility.Collapsed;
                DisplayImage.Width = 116;
                DisplayImage.Height = 116;
                DisplayImage.Margin = new Thickness(4);
            }
        }
        DataContext = null;
        DataContext = this;
    }

    /// <summary>
    /// Decodes an icon texture into a frozen image. Call it off the UI thread: decoding
    /// thousands of icons on the dispatcher made the lists stutter while they loaded.
    /// </summary>
    internal UTexture2D Texture => _texture.Value;
    private readonly GameObjectRef<UTexture2D> _texture;
    // Cached thumbnails are cheap to read, decoding textures is not: separate gates keep cached
    // icons flowing while new ones decode, and decoding scales with the machine.
    private static readonly SemaphoreSlim CacheGate = new(8);
    private static readonly SemaphoreSlim DecodeGate = new(Math.Clamp(Environment.ProcessorCount - 2, 2, 6));
    private static readonly IconMemory Recent = new(64);
    private Task<BitmapImage?>? _loading;
    private bool _wanted, _shimmering;
    private string? _key;
    private Brush? _accent;
    internal async void ShowIcon()
    {
        _wanted = true;
        if (FullSource != null) return;
        if (_key != null && Recent.Take(_key) is { } recent)
        {
            // Scrolling back to a card that was just released: no placeholder, only a short fade.
            Apply(recent, MotionVariant.Fade);
            return;
        }
        await EnsureIcon(false);
        if (!_wanted) ReleaseIcon();
    }
    internal void ReleaseIcon()
    {
        _wanted = false;
        if (FullSource != null && _key != null) Recent.Put(_key, FullSource);
        DisplayImage.Source = null;
        Placeholder.BeginAnimation(OpacityProperty, null);
        Placeholder.Opacity = 1;
        Placeholder.Visibility = Visibility.Visible;
        FullSource = null!;
    }
    internal Task EnsureIcon() => EnsureIcon(true);
    private async Task EnsureIcon(bool required)
    {
        if (FullSource != null) return;
        if (required) _wanted = true;
        Shimmer(true);
        try
        {
            var bitmap = await (_loading ??= ReadIcon());
            if (bitmap == null || FullSource != null) return;
            Apply(bitmap, MotionVariant.Zoom);
        }
        catch (Exception ex) { Log.Warning(ex, "Thumbnail {Name}", DisplayName); }
        finally { _loading = null; Shimmer(false); }
    }
    private void Apply(BitmapImage bitmap, MotionVariant reveal)
    {
        FullSource = bitmap;
        DisplayImage.Source = IsMap ? CropToCard(bitmap) : bitmap;
        if (!IsMap && !IsSpray && !IsCard) AccentRibbon.Fill = _accent ??= PickPortraitAccent(bitmap);
        if (IsVisible && SystemParameters.ClientAreaAnimation)
        {
            Motion.Show(ImageHost, reveal);
            Motion.CrossFade(Placeholder, ImageHost, .2);
        }
        else Placeholder.Visibility = Visibility.Collapsed;
        if (AppVM.MainVM.CurrentAsset == this) AppVM.MainVM.IconReady();
    }
    private void Shimmer(bool on)
    {
        if (on == _shimmering) return;
        _shimmering = on;
        // Only loading cards use the animated brush: every element drawn with it is redrawn on each
        // frame, and a list holds hundreds of cards, most of them off screen.
        Placeholder.Background = on ? Motion.Skeleton : Motion.SkeletonRest;
        if (on) Motion.AcquireSkeleton(); else Motion.ReleaseSkeleton();
    }
    private (GameObjectRef<UTexture2D> Color, GameObjectRef<UTexture2D>? Mask, GameObjectRef<UTexture2D>? Icon)? _spray;
    public ExportHelpers.SprayTexture? SpraySource
    {
        get
        {
            if (_spray is not var (color, mask, icon)) return null;
            var pixels = color.Value;
            // The export compares the icon with the color texture by reference.
            return new(pixels, mask?.Value, icon?.Path == color.Path ? pixels : icon?.Value);
        }
        init => _spray = value == null ? null
            : (new(value.Color), GameObjectRef<UTexture2D>.From(value.Mask), GameObjectRef<UTexture2D>.From(value.Icon));
    }
    // The disk cache entry of this card's thumbnail, or null when the game build is unknown.
    private string? ThumbnailPath()
    {
        var fingerprint = AppVM.CUE4ParseVM.ArchiveFingerprint;
        var variant = IsSpray ? "spray-rgba-v1:" + _spray?.Mask?.Path : "False";
        var key = _key ??= Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint + ":" + variant + ":" + _texture.Path)));
        return fingerprint == null ? null : Path.Combine(App.DataFolder.FullName, "thumbnails", key + ".png");
    }

    /// <summary>Writes the thumbnail to the disk cache when it is missing, without keeping the
    /// image in memory. Used by the startup preload so cards appear at once later.</summary>
    internal async Task<bool> WarmThumbnail(CancellationToken token)
    {
        if (ThumbnailPath() is not { } path || File.Exists(path)) return false;
        await DecodeGate.WaitAsync(token);
        try
        {
            if (File.Exists(path)) return false;
            var png = await Task.Run(() => CreateIconPng(Texture, IsSpray, SpraySource), CancellationToken.None);
            if (png == null) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path + ".tmp", png, CancellationToken.None);
            File.Move(path + ".tmp", path, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        finally { DecodeGate.Release(); }
    }

    private async Task<BitmapImage?> ReadIcon()
    {
        var spray = IsSpray;
        var path = ThumbnailPath();
        if (path != null)
        {
            // The gates are released from the worker: waiting for the UI thread while holding them
            // made every card queue behind whatever the dispatcher was doing.
            await CacheGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!_wanted) return null;
                var cached = await Task.Run(() =>
                {
                    if (!File.Exists(path)) return null;
                    try
                    {
                        var image = Decode(File.ReadAllBytes(path));
                        Storage.Touch(path);
                        return image;
                    }
                    catch (Exception ex) { Log.Debug(ex, "Discarding unreadable thumbnail"); return null; }
                }).ConfigureAwait(false);
                if (cached != null) return cached;
            }
            finally { CacheGate.Release(); }
        }
        await DecodeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Cards scrolled away while waiting give their turn to the ones now on screen.
            if (!_wanted) return null;
            return await Task.Run(() =>
            {
                var png = CreateIconPng(Texture, spray, SpraySource);
                if (png == null) return null;
                if (path != null)
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        File.WriteAllBytes(path, png);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                return Decode(png);
            }).ConfigureAwait(false);
        }
        finally { DecodeGate.Release(); }
    }
    private static BitmapImage Decode(byte[] png)
    {
        using var stream = new MemoryStream(png);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad; // read everything now so the stream can be disposed
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze(); // lets the UI thread use an image created on a worker thread
        return image;
    }

    /// <summary>A small most-recently-used set of released icons, so scrolling back is instant
    /// without keeping every icon of a long list in memory.</summary>
    private sealed class IconMemory(int capacity)
    {
        private readonly Dictionary<string, LinkedListNode<(string Key, BitmapImage Image)>> _items = new();
        private readonly LinkedList<(string Key, BitmapImage Image)> _order = new();
        public void Put(string key, BitmapImage image)
        {
            if (_items.Remove(key, out var old)) _order.Remove(old);
            _items[key] = _order.AddFirst((key, image));
            while (_items.Count > capacity) { _items.Remove(_order.Last!.Value.Key); _order.RemoveLast(); }
        }
        public BitmapImage? Take(string key)
        {
            if (!_items.Remove(key, out var node)) return null;
            _order.Remove(node);
            return node.Value.Image;
        }
    }
    private const int MaxIconSize = 384;

    public static BitmapImage? CreateIcon(UTexture2D texture, bool trimTransparent = false,
        ExportHelpers.SprayTexture? source = null, int maxSize = MaxIconSize) =>
        CreateIconPng(texture, trimTransparent, source, maxSize) is { } png ? Decode(png) : null;

    /// <summary>The item's art at a larger size than the tiles, for the quick preview. Call off the UI thread.</summary>
    internal BitmapImage? CreateLarge(int maxSize) => CreateIcon(Texture, IsSpray, SpraySource, maxSize);

    private static byte[]? CreateIconPng(UTexture2D texture, bool trimTransparent, ExportHelpers.SprayTexture? source, int maxSize = MaxIconSize)
    {
        using var decoded = source?.Decode(maxSize) ?? ExportHelpers.DecodeTexture(texture, maxSize)?.ToSkBitmap();
        if (decoded is null) return null;
        using var trimmed = trimTransparent ? CropTransparentBounds(decoded) : null;
        var bitmap = trimmed ?? decoded;

        // Previews are shown at most ~300 px wide. Keeping the full-size textures (up to 2048 px)
        // for hundreds of items cost several GB of memory.
        var scale = Math.Min(1.0, (double)maxSize / Math.Max(bitmap.Width, bitmap.Height));
        using var resized = scale < 1.0
            ? bitmap.Resize(new SKImageInfo(Math.Max(1, (int)(bitmap.Width * scale)), Math.Max(1, (int)(bitmap.Height * scale))), SKFilterQuality.High)
            : null;

        using var encoded = (resized ?? bitmap).Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static SKBitmap? CropTransparentBounds(SKBitmap bitmap)
    {
        int minX = bitmap.Width, minY = bitmap.Height, maxX = -1, maxY = -1;
        for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
            {
                if (bitmap.GetPixel(x, y).Alpha <= 10) continue;
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }

        if (maxX < minX || maxY < minY || (minX == 0 && minY == 0 &&
                                           maxX == bitmap.Width - 1 && maxY == bitmap.Height - 1))
            return null;

        int padding = Math.Max(4, (int)Math.Round(Math.Max(bitmap.Width, bitmap.Height) * 0.04));
        minX = Math.Max(0, minX - padding);
        minY = Math.Max(0, minY - padding);
        maxX = Math.Min(bitmap.Width - 1, maxX + padding);
        maxY = Math.Min(bitmap.Height - 1, maxY + padding);
        var cropped = new SKBitmap(maxX - minX + 1, maxY - minY + 1, bitmap.ColorType, bitmap.AlphaType);
        using var canvas = new SKCanvas(cropped);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(bitmap, new SKRect(minX, minY, maxX + 1, maxY + 1),
            new SKRect(0, 0, cropped.Width, cropped.Height));
        return cropped;
    }

    private static BitmapSource CropToCard(BitmapSource image)
    {
        const double cardRatio = 128.0 / 124.0;
        int width = image.PixelWidth, height = image.PixelHeight;
        var cropWidth = Math.Min(width, (int)Math.Round(height * cardRatio));
        var cropHeight = Math.Min(height, (int)Math.Round(cropWidth / cardRatio));
        var crop = new CroppedBitmap(image, new Int32Rect((width - cropWidth) / 2, (height - cropHeight) / 2, cropWidth, cropHeight));
        crop.Freeze();
        return crop;
    }

    private bool _starred;
    internal bool Starred
    {
        get => _starred;
        set { if (_starred == value) return; _starred = value; UpdateStar(); }
    }

    private void UpdateStar()
    {
        StarIcon.SetResourceReference(AppIcon.ForegroundProperty, _starred ? "AccentRedBrush" : "MainTextBrush");
        Star.Opacity = _starred || CardBody.IsMouseOver || IsKeyboardFocusWithin ? 1 : 0;
    }

    public Brush PortraitAccent { get; private set; } = Brushes.Transparent;

    // Tint the small ribbon from the actual portrait rather than assigning arbitrary character colors.
    private static Brush PickPortraitAccent(BitmapImage image)
    {
        var pixels = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int stride = pixels.PixelWidth * 4;
        var data = new byte[stride * pixels.PixelHeight];
        pixels.CopyPixels(data, stride, 0);
        double best = 0;
        Color chosen = Color.FromRgb(148, 57, 83);
        for (int i = 0; i < data.Length; i += 28)
        {
            if (i + 3 >= data.Length || data[i + 3] < 180) continue;
            double r = data[i + 2], g = data[i + 1], b = data[i];
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double saturation = max - min;
            double score = saturation * (1 - Math.Abs(max - 170) / 255);
            if (score <= best) continue;
            best = score;
            chosen = Color.FromRgb((byte)(r * .7), (byte)(g * .7), (byte)(b * .7));
        }
        var brush = new SolidColorBrush(chosen); brush.Freeze(); return brush;
    }

    // Cards only keep the paths of their game objects; see GameObjectRef.
    private readonly GameObjectRef<UObject> _ui, _main, _asset;
    public UObject UIAsset => _ui.Value;
    public UObject MainAsset => _main.Value;
    public string MainAssetPath => _main.Path;
    public string AssetPath => _asset.Path;
    public BitmapImage FullSource { get; set; }
    public BitmapImage? Minimap { get; set; }
    public bool IsMap => aType == EAssetType.Map;
    public bool IsSpray => aType == EAssetType.Spray;
    public bool IsCard => aType == EAssetType.Card;
    public bool IsAbilityProp => aType is EAssetType.AbilityProp or EAssetType.Flex;
    public bool HasMinimap => Minimap is not null;
    public UObject Asset => _asset.Value;
    public bool IsRandom { get; set; }
    public static readonly DependencyProperty DisplayNameProperty = DependencyProperty.Register(nameof(DisplayName), typeof(string), typeof(AssetSelectorItem), new PropertyMetadata(string.Empty));
    public string DisplayName { get => (string)GetValue(DisplayNameProperty); set => SetValue(DisplayNameProperty, value); }
    public EAssetType aType { get; set; }
    public string Description { get; set; }
    public string TooltipName { get; set; }
    public string ID { get; set; }
    public string AgentName { get; set; } = string.Empty;
    public string AgentCodename { get; set; } = string.Empty;

    public bool Match(string filter, bool useRegex = false)
    {
        if (useRegex)
            return Regex.IsMatch(DisplayName ?? string.Empty, filter) ||
                   Regex.IsMatch(ID ?? string.Empty, filter) ||
                   Regex.IsMatch(AgentName ?? string.Empty, filter);

        return (DisplayName?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (ID?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (AgentName?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false);
    }
}
