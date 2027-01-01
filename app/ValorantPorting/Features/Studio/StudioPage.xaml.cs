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
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Features.Studio;

/// <summary>
/// The Studio page: inspects an asset, a texture or a player card before it is sent. Each responsibility lives in its
/// own partial file (Variants, Parts, Mesh, Textures, Render, Camera, Toolbar); this file holds the state shared by
/// all of them and the entry points that open an item.
/// </summary>
public partial class StudioPage : IPageMotion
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
        // the page is emptied and titled before it shows: its entrance never plays over the previous asset
        var showing = ShowAsset(job);
        _vm.ActivePage = 8;
        await showing;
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
        _reveal?.Stop();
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
    // "Bench": the title writes in, the view opens from the left behind a red edge and the inspector
    // slides in from the right like the preview drawer it replaces; leaving folds them back.
    public void Enter(Stage stage)
    {
        stage.Wipe(Header, Edge.Left, true, 0, .36, soft: .3).Move(Header, -14, 0, 0, 0, 0, .42);
        stage.Wipe(StageFrame, Edge.Left, true, .06, .36, soft: .05).Scan(StageFrame, Edge.Left, true, .06, .36);
        if (!Inspector.IsVisible) return;
        stage.Wipe(Inspector, Edge.Right, true, .14, .32, soft: .04).Scan(Inspector, Edge.Right, true, .14, .32);
        stage.Arrive(InspectorBody, 12, 0, .24, .3);
    }

    public void Leave(Stage stage)
    {
        stage.Depart(Header, -10, 0, 0, .18);
        stage.Fade(StageFrame, 1, 0, .04, .22, Stage.Away).Scale(StageFrame, 1, .985, .04, .26, Stage.Away);
        if (Inspector.IsVisible) stage.Depart(Inspector, 24, 0, 0, .2);
    }

    private Stage? _reveal;
    // A model or image that finished loading settles into the view, the inspector's sections rising after it.
    // Sections in <paramref name="shown"/> were already on screen and stay still.
    private void Reveal(FrameworkElement view, ICollection<FrameworkElement>? shown = null)
    {
        _reveal?.Stop();
        if (Motion.Reduced || !IsVisible) return;
        UpdateLayout();
        var stage = new Stage { StopAtEnd = true, Name = "studio reveal" };
        stage.Fade(view, 0, 1, 0, .24).Scale(view, .96, 1, 0, .42);
        var sections = Stage.Shown(InspectorBody, 12).Where(s => shown?.Contains(s) != true).ToList();
        for (var i = 0; i < sections.Count; i++) stage.Arrive(sections[i], 0, 10, .08 + i * .05, .3);
        _reveal = stage.Run();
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
            Reveal(Flat);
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
