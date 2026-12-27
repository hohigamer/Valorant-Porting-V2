using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using ValorantPorting.AppUtils;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.Features.Studio;

/// <summary>
/// The Studio page: inspects an asset, a texture or a player card before it is sent. Each responsibility lives in its
/// own partial file (Variants, Parts, Mesh, Textures, Render, Camera, Toolbar); this file holds the state shared by
/// all of them and the entry points that open an item.
/// </summary>
public partial class StudioPage
{
    private record Part(string Label, ExportPart? Source, string File, Part[]? Members = null);
    private record Chroma(string Name, BitmapSource Icon, int Index);
    private record Map(string Label, string Name, string Group, string File, ExportMaterial? Material)
    {
        public BitmapSource? Thumb { get; init; }
        public int Member { get; init; }
        // a color map, which the textured view may draw
        public bool Color { get; init; }
    }
    private record Param(string Name, string Value);
    private bool _character;
    private int _change;
    private WorkItem? _job;
    private LevelOption[] _levels = [];
    private bool _keepView, _syncing;
    // Meshes and textures already read for this item, so a variant switch only reads what changed.
    private readonly ConcurrentDictionary<string, Shape> _shapes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, BitmapSource> _bitmaps = new(StringComparer.OrdinalIgnoreCase);
    public bool Busy { get; private set; }
    private MainViewModel _vm = null!;

    /// <summary>Connects the panel to the window's view model; the main window calls it once.</summary>
    public void Attach(MainViewModel vm)
    {
        _vm = vm;
        vm.ShowTextureRequested += ShowTexture;
        vm.InspectAssetRequested += Inspect;
    }

    // Opening an asset from the Assets page; ignored while the Studio is still loading the previous one.
    private async Task Inspect(AssetSelectorItem asset)
    {
        if (Busy) return;
        var job = _vm.Snapshot(asset);
        _vm.ActivePage = 8;
        await ShowAsset(job);
    }

    public StudioPage()
    {
        InitializeComponent();
        _orbit.Children.Add(new RotateTransform3D(_yaw));
        _orbit.Children.Add(new RotateTransform3D(_pitch));
        Unloaded += (_, _) => Clear();
    }

    private void Clear()
    {
        _change++;
        _job = null;
        foreach (var level in _levels) level.PropertyChanged -= LevelChanged;
        _levels = [];
        _shapes.Clear();
        _bitmaps.Clear();
        Chromas.ItemsSource = null;
        Levels.ItemsSource = null;
        _mesh = _edges = null;
        _sections.Clear();
        _diffuse.Clear();
        _hidden.Clear();
        _glass.Clear();
        World.Content = null;
        Parts.ItemsSource = Textures.ItemsSource = Params.ItemsSource = null;
        Flat.Source = Swatch.Source = null;
        StageMessage.Text = StatusStats.Text = Description.Text = "";
        foreach (var section in new UIElement[] { VariantSection, Description, MeshSection, TextureSection, MaterialSection, NoTextures }) section.Visibility = Visibility.Collapsed;
        Flatten(false);
        ShowPanel(true);
    }
    private void ShowPanel(bool show)
    {
        Inspector.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PanelGap.Width = new GridLength(show ? 20 : 0);
        PanelColumn.Width = new GridLength(show ? 312 : 0);
    }
    // flat items (textures, sprays, maps) have no camera: hide what only applies to a mesh
    private void Flatten(bool flat)
    {
        var mesh = flat ? Visibility.Collapsed : Visibility.Visible;
        Modes.Visibility = Light.Visibility = Recenter.Visibility = Hints.Visibility = mesh;
        TextureRule.Visibility = Textures.Visibility = SwatchFrame.Visibility = TextureName.Visibility = TextureInfo.Visibility = mesh;
        TextureDetail.Visibility = Visibility.Visible;
        TexturesHeading.SetResourceReference(TagProperty, flat ? "StudioChannel" : "StudioTextures");
    }
    private void Fail(Exception ex) { Log.Debug(ex, "Studio preview failed"); StageMessage.Text = ex.Message; }
    private int _returnPage;
    private void Back(object s, RoutedEventArgs e) => _vm.ActivePage = _returnPage;
    public void ShowTexture(string path)
    {
        Clear(); _returnPage = 1;
        Heading.Text = Path.GetFileName(path);
        ShowFlat(path, Heading.Text);
    }
    private void ShowFlat(string path, string name) => ShowFlat([new Map(name, name, "", path, null)], 0);
    private void ShowFlat(IReadOnlyList<Map> images, int selected)
    {
        Flatten(true);
        TextureSection.Visibility = Visibility.Visible;
        // several images (the artworks of a card): tiles to switch between them
        Textures.Visibility = images.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        Textures.ItemsSource = images;
        Textures.SelectedIndex = selected;
    }

    // Player cards: the artworks exactly as Export PNG writes them, the one picked in the browser first.
    private async Task ShowCard(AssetSelectorItem card)
    {
        var id = _change;
        StageMessage.Text = LocalizationManager.Get("StudioLoading");
        Busy = true;
        try
        {
            var images = new List<Map>();
            foreach (var property in CardArt.Properties)
            {
                if (CardArt.Get(card.MainAsset, property) == null) continue;
                var path = await _vm.Exporter.ExportCardArt(card.MainAsset, property);
                var label = new CardArtOption(property, false).Label;
                images.Add(new Map(label, label, "", path, null) { Thumb = await Task.Run(() => Cached(path, 160)) });
            }
            if (id != _change) return;
            StageMessage.Text = images.Count == 0 ? LocalizationManager.Get("StudioEmpty") : "";
            if (images.Count == 0) return;
            var picked = _vm.CardArts.FirstOrDefault(a => a.IsSelected)?.Label;
            ShowFlat(images, Math.Max(0, images.FindIndex(i => i.Label == picked)));
        }
        catch (Exception ex) { if (id == _change) Fail(ex); }
        finally { if (id == _change) Busy = false; }
    }

    private static string Find(string value, params string[] extensions)
    {
        var path = value.TrimStart('/').Split('.')[0];
        if (path.StartsWith("Game/")) path = "ShooterGame/Content/" + path[5..];
        else if (path.StartsWith("Engine/") && !path.StartsWith("Engine/Content/")) path = "Engine/Content/" + path[7..];
        var root = AppFolders.Assets.FullName + Path.DirectorySeparatorChar;
        var location = Path.GetFullPath(Path.Combine(root, path));
        if (!location.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        return extensions.Select(ext => location + ext).FirstOrDefault(File.Exists) ?? location + extensions[0];
    }
    public async Task ShowAsset(WorkItem job)
    {
        Clear();
        _returnPage = 0;
        Heading.Text = job.Name;
        _character = job.Asset?.aType == EAssetType.Character;
        if (job.Asset?.IsMap == true)
        {
            var id = _change;
            Flatten(true);
            await job.Asset.EnsureIcon();
            if (id != _change) return;
            Flat.Source = job.Asset.FullSource;
            Description.Text = job.Asset.Description;
            Description.Visibility = string.IsNullOrWhiteSpace(Description.Text) ? Visibility.Collapsed : Visibility.Visible;
            ShowPanel(Description.Visibility == Visibility.Visible);
            if (Flat.Source is BitmapSource map) StatusStats.Text = $"{map.PixelWidth} × {map.PixelHeight}";
            return;
        }
        if (job.Asset?.IsCard == true)
        {
            await ShowCard(job.Asset);
            return;
        }
        _job = job;
        ShowVariants(job);
        await Load(job, false);
    }
}
