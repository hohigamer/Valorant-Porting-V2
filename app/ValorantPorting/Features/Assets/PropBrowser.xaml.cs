using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using ValorantPorting.AppUtils;
using ValorantPorting.Services;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Features.Assets;

/// <summary>One prop card. Only cards on screen hold a thumbnail; the rest are a few strings.</summary>
public partial class PropCard(PropEntry entry) : ObservableObject
{
    public PropEntry Entry { get; } = entry;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasThumbnail))] private ImageSource? _thumbnail;
    [ObservableProperty] private bool _isSelected, _failed;
    public bool HasThumbnail => Thumbnail != null;
    internal CancellationTokenSource? Work;
    internal MotionVariant? Entrance;
}

public partial class PropBrowser : UserControl
{
    // Card thumbnails are rendered once, cached on disk at twice the card size and kept in memory
    // only for the most recent cards. Live 3D previews are reserved for the inspector.
    private const double CardWidth = 136, CardHeight = 108, Pitch = 162;
    private static readonly Thumbnails Memory = new(240);
    private static readonly SemaphoreSlim Builders = new(Math.Clamp(Environment.ProcessorCount / 4, 1, 3)), Readers = new(4);
    private readonly List<PropEntry> _all = new();
    private PropEntry[] _matches = Array.Empty<PropEntry>();
    private CancellationTokenSource _selection = new();
    private PropCard? _selected;
    private int _columns;
    private bool _started, _complete, _descending, _stale, _filtered;
    private double _indexed;
    private string _query = "", _map = "";
    private Point _start;
    private double _yaw, _pitch;

    private MainViewModel _vm = null!;

    /// <summary>Connects the panel to the window's view model; the main window calls it once.</summary>
    public void Attach(MainViewModel vm) => _vm = vm;

    public PropBrowser()
    {
        InitializeComponent();
        LocalizationManager.LanguageChanged += () => { if (IsLoaded) Refresh(true); else _stale = true; };
    }
    private async void Open(object sender, RoutedEventArgs e)
    {
        // The rows are kept while the tab is away: rebuilding every card on each visit held the
        // UI thread ~50 ms at the start of the slide.
        if (_started) { if (_stale) Refresh(true); _stale = false; return; }
        if (_vm.Game?.Provider == null) return;
        _started = true;
        Refresh(false);
        try
        {
            // Usually already indexed by the startup preload; otherwise keep the count moving.
            var counter = new WorkCounter();
            var index = PropCatalog.LoadAsync(_vm.Game, counter);
            var scanned = !index.IsCompleted;
            while (!index.IsCompleted)
            {
                _indexed = counter.Fraction;
                UpdateCount();
                await Task.WhenAny(index, Task.Delay(250));
            }
            _all.AddRange(await index);
            _complete = true;
            if (scanned) AssetPreloader.SettleAfterScan();
            if (IsLoaded) Refresh(true); else _stale = true;
        }
        catch (Exception ex)
        {
            _started = false;
            Empty.Text = ex.Message;
            Log.Error(ex, "Prop discovery failed");
        }
    }
    public void Filter(string query, string? map, bool descending)
    {
        // Opening the tab applies the filters again: unchanged, the rows and the scroll position stay.
        if (_filtered && query.Trim() == _query && (map ?? "") == _map && descending == _descending) return;
        _filtered = true;
        _query = query.Trim(); _map = map ?? ""; _descending = descending;
        Refresh(false);
        if (IsVisible) Motion.Show(Rows, MotionVariant.Refresh);
    }

    /// <summary>Rebuilds the rows. Growth while indexing keeps the reading position; a new search
    /// starts from the top.</summary>
    private void Refresh(bool keepPosition)
    {
        var matches = _all.Where(p => (_map.Length == 0 || p.Map == _map) &&
            (p.Name.Contains(_query, StringComparison.OrdinalIgnoreCase) || p.Path.Contains(_query, StringComparison.OrdinalIgnoreCase)));
        _matches = (_descending ? matches.OrderByDescending(p => p.Name) : matches.OrderBy(p => p.Name)).ToArray();
        Layout(keepPosition);
        UpdateCount();
    }
    private void Layout(bool keepPosition)
    {
        var viewer = Viewer();
        var offset = keepPosition ? viewer?.VerticalOffset ?? 0 : 0;
        var columns = Math.Max(1, (int)((Rows.ActualWidth - 18) / Pitch));
        _columns = columns;
        Rows.ItemsSource = _matches.Chunk(columns)
            .Select(chunk => chunk.Select(p => new PropCard(p) { IsSelected = p == _selected?.Entry }).ToArray())
            .ToArray();
        if (viewer == null) return;
        if (offset > 0) Dispatcher.BeginInvoke(() => viewer.ScrollToVerticalOffset(offset), DispatcherPriority.Loaded);
        else viewer.ScrollToTop();
    }
    private ScrollViewer? Viewer() =>
        VisualTreeHelper.GetChildrenCount(Rows) > 0 && VisualTreeHelper.GetChild(Rows, 0) is Border { Child: ScrollViewer viewer } ? viewer : null;
    private void Resize(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && Math.Max(1, (int)((Rows.ActualWidth - 18) / Pitch)) != _columns && _matches.Length > 0)
        {
            // Keep the first visible prop in view when the number of columns changes.
            var viewer = Viewer();
            var first = viewer == null ? 0 : (int)(viewer.VerticalOffset / 180) * Math.Max(1, _columns);
            Layout(false);
            var row = first / Math.Max(1, _columns);
            if (viewer != null && row > 0) Dispatcher.BeginInvoke(() => viewer.ScrollToVerticalOffset(row * 180), DispatcherPriority.Loaded);
        }
    }
    private void UpdateCount()
    {
        Motion.SwapText(Count, _complete
            ? string.Format(LocalizationManager.Get("PropsCount"), _matches.Length)
            : string.Format(LocalizationManager.Get("PropsIndexing"), _indexed));
        var empty = _matches.Length > 0 ? "" : LocalizationManager.Get(_complete ? "PropsNone" : "PropsFinding");
        if (empty.Length > 0 && Empty.Text != empty) Motion.Show(Empty, MotionVariant.Rise);
        Empty.Text = empty;
    }
    private void Leave(object sender, RoutedEventArgs e)
    {
        _selection.Cancel(); Model.Content = null;
    }

    private async void CardLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PropCard card } || card.Thumbnail != null || card.Failed || card.Work != null) return;
        var key = CacheKey(card.Entry);
        if (Memory.Get(key) is { } remembered) { card.Thumbnail = remembered; return; }
        var work = card.Work = new CancellationTokenSource();
        var token = work.Token;
        try
        {
            // Cards flung past during a fast scroll are unloaded before this delay ends and cost nothing.
            await Task.Delay(90, token);
            var image = await Cached(key, token);
            card.Entrance = MotionVariant.Fade;
            if (image == null)
            {
                image = await Render(card.Entry, key, token);
                card.Entrance = MotionVariant.Zoom;
            }
            if (token.IsCancellationRequested) return;
            Memory.Put(key, image);
            card.Thumbnail = image;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) card.Failed = true;
            Log.Debug(ex, "Thumbnail {Prop}", card.Entry.Path);
        }
        finally
        {
            if (card.Work == work) card.Work = null;
            work.Dispose();
        }
    }
    private void CardUnloaded(object sender, RoutedEventArgs e)
    {
        // Recycled or scrolled away: stop its work and let the bitmap go (the memory cache keeps recent ones).
        if (sender is not FrameworkElement { DataContext: PropCard card }) return;
        card.Work?.Cancel();
        card.Thumbnail = null;
    }
    private void Arrived(object sender, DataTransferEventArgs e)
    {
        if (sender is not Image { Source: not null, DataContext: PropCard card } image) return;
        // Thumbnails already in memory appear instantly; only new arrivals animate.
        if (card.Entrance is { } entrance) Motion.Show(image, entrance);
        card.Entrance = null;
    }

    private string CacheKey(PropEntry prop) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        _vm.Game.ArchiveFingerprint + ":prop-card-v1:" + prop.Path)));
    private static string CachePath(string key) => Path.Combine(AppFolders.Data.FullName, "thumbnails", key + ".png");
    private int DevicePixels() => (int)Math.Round(CardWidth * Math.Clamp(VisualTreeHelper.GetDpi(this).DpiScaleX, 1, 2));

    private async Task<ImageSource?> Cached(string key, CancellationToken token)
    {
        if (_vm.Game.ArchiveFingerprint == null) return null;
        var width = DevicePixels();
        await Readers.WaitAsync(token);
        try
        {
            return await Task.Run(() =>
            {
                var path = CachePath(key);
                if (!File.Exists(path)) return null;
                try
                {
                    var image = Decode(File.ReadAllBytes(path), width);
                    Storage.Touch(path);
                    return image;
                }
                catch (Exception ex) { Log.Debug(ex, "Discarding unreadable prop thumbnail"); return null; }
            }, token);
        }
        finally { Readers.Release(); }
    }
    private async Task<ImageSource> Render(PropEntry prop, string key, CancellationToken token)
    {
        Model3DGroup model;
        await Builders.WaitAsync(token);
        try { model = await Task.Run(() => PropPreview.Build(prop.Load(_vm.Game), PropPreview.Detail.Card, token), token); }
        finally { Builders.Release(); }
        token.ThrowIfCancellationRequested();
        // WPF rasterizes 3D in software: do it on the renderer thread, never on the UI thread.
        var png = await OffscreenRenderer.Run(() => Snapshot(model));
        var width = DevicePixels();
        var persist = _vm.Game.ArchiveFingerprint != null;
        return await Task.Run(() =>
        {
            if (persist)
                try
                {
                    var path = CachePath(key);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(path, png);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return Decode(png, width);
        }, CancellationToken.None);
    }

    /// <summary>A background STA thread with its own dispatcher, so offscreen rendering never costs a UI frame.</summary>
    private static class OffscreenRenderer
    {
        private static readonly Lazy<Dispatcher> Thread = new(() =>
        {
            Dispatcher? dispatcher = null;
            using var ready = new ManualResetEventSlim();
            var thread = new System.Threading.Thread(() =>
            {
                dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            }) { IsBackground = true, Name = "Prop thumbnails", Priority = ThreadPriority.BelowNormal };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
            return dispatcher!;
        });
        public static Task<T> Run<T>(Func<T> work) => Thread.Value.InvokeAsync(work, DispatcherPriority.Background).Task;
    }

    private static readonly Model3DGroup CardLights = Lights();
    private static Model3DGroup Lights()
    {
        var group = new Model3DGroup();
        group.Children.Add(new AmbientLight(Color.FromRgb(0x70, 0x78, 0x88)));
        group.Children.Add(new DirectionalLight(Colors.White, new Vector3D(1, -2, -2)));
        group.Freeze();
        return group;
    }
    /// <summary>Renders the model offscreen at twice the card size; downscaling gives smooth edges.</summary>
    private static byte[] Snapshot(Model3DGroup model)
    {
        const int scale = 2;
        var view = new Viewport3D
        {
            Width = CardWidth, Height = CardHeight,
            Camera = new OrthographicCamera(new Point3D(3, 2, 5), new Vector3D(-3, -2, -5), new Vector3D(0, 1, 0), 2.35)
        };
        view.Children.Add(new ModelVisual3D { Content = CardLights });
        view.Children.Add(new ModelVisual3D { Content = model });
        view.Measure(new Size(CardWidth, CardHeight));
        view.Arrange(new Rect(0, 0, CardWidth, CardHeight));
        var target = new RenderTargetBitmap((int)CardWidth * scale, (int)CardHeight * scale, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        target.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
    private static BitmapImage Decode(byte[] png, int width)
    {
        using var stream = new MemoryStream(png);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = width; // hold exactly what the screen shows, not the 2x master
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>Bounded most-recently-used bitmaps: memory stays flat however far the list scrolls.</summary>
    private sealed class Thumbnails(int capacity)
    {
        private readonly Dictionary<string, LinkedListNode<(string Key, ImageSource Image)>> _items = new();
        private readonly LinkedList<(string Key, ImageSource Image)> _order = new();
        public ImageSource? Get(string key)
        {
            if (!_items.TryGetValue(key, out var node)) return null;
            _order.Remove(node); _order.AddFirst(node);
            return node.Value.Image;
        }
        public void Put(string key, ImageSource image)
        {
            if (_items.Remove(key, out var old)) _order.Remove(old);
            _items[key] = _order.AddFirst((key, image));
            while (_items.Count > capacity) { _items.Remove(_order.Last!.Value.Key); _order.RemoveLast(); }
        }
    }

    private void Choose(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PropCard card }) return;
        Select(card);
    }
    private async void Select(PropCard? card)
    {
        if (card != null && card.Entry == _selected?.Entry) return;
        if (_selected != null) _selected.IsSelected = false;
        // The rows may have been rebuilt: mark every visible card for this prop.
        foreach (var row in Rows.ItemsSource?.Cast<PropCard[]>() ?? Enumerable.Empty<PropCard[]>())
            foreach (var other in row)
                other.IsSelected = card != null && other.Entry == card.Entry;
        _selected = card;
        _selection.Cancel(); _selection.Dispose(); _selection = new();
        var token = _selection.Token;
        if (card == null)
        {
            PopupMotion.Cancel(Drawer);
            if (Drawer.Visibility == Visibility.Visible && await Motion.Dismiss(Drawer, token)) Drawer.Visibility = Visibility.Collapsed;
            Model.Content = null;
            return;
        }
        var prop = card.Entry;
        var opening = Drawer.Visibility != Visibility.Visible;
        Drawer.Visibility = Visibility.Visible;
        if (opening) PopupMotion.Drawer(Drawer);
        else Motion.Show(Stage, MotionVariant.SwapForward);
        Model.Content = null;
        Title.Text = prop.Name; Title.ToolTip = prop.Path;
        Status.Text = ""; Message.Text = LocalizationManager.Get("PreviewLoading"); Import.IsEnabled = false;
        _yaw = .58; _pitch = .32; Camera.Width = 2.5; SetCamera();
        try
        {
            var model = await Task.Run(() => PropPreview.Build(prop.Load(_vm.Game), PropPreview.Detail.Inspector, token), token);
            if (token.IsCancellationRequested) return;
            Model.Content = model; Message.Text = ""; Import.IsEnabled = true;
            Motion.Show(Inspector, MotionVariant.Zoom);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) Message.Text = ex.Message; }
    }
    private void SetCamera()
    {
        var v = new Vector3D(Math.Sin(_yaw) * Math.Cos(_pitch), Math.Sin(_pitch), Math.Cos(_yaw) * Math.Cos(_pitch)) * 5;
        Camera.Position = new Point3D(v.X, v.Y, v.Z); Camera.LookDirection = -v;
    }
    private void StartOrbit(object sender, MouseButtonEventArgs e) { _start = e.GetPosition(this); ((Grid)sender).CaptureMouse(); }
    private void EndOrbit(object sender, MouseButtonEventArgs e) => ((Grid)sender).ReleaseMouseCapture();
    private void Orbit(object sender, MouseEventArgs e)
    {
        if (!((Grid)sender).IsMouseCaptured) return;
        var point = e.GetPosition(this); var delta = point - _start; _start = point;
        _yaw -= delta.X * .012; _pitch = Math.Clamp(_pitch + delta.Y * .012, -1.54, 1.54); SetCamera();
    }
    private void Zoom(object sender, MouseWheelEventArgs e) { Camera.Width = Math.Clamp(Camera.Width * Math.Pow(.86, e.Delta / 120d), .08, 10); e.Handled = true; }
    private void Close(object sender, RoutedEventArgs e) => Select(null);
    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _selected != null) { Select(null); e.Handled = true; }
    }
    private void Send(object sender, RoutedEventArgs e)
    {
        if (_selected?.Entry is not { } prop) return;
        var job = _vm.ImportProp(prop);
        Status.SetBinding(TextBlock.TextProperty, new Binding(nameof(WorkItem.Status)) { Source = job });
        Motion.Pulse(Import);
    }
}
