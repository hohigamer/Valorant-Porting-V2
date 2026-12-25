using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using ValorantPorting.Export;
using ValorantPorting.ViewModels;
using ValorantPorting.AppUtils;

namespace ValorantPorting.Views.Controls;

public partial class Studio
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
    private static readonly Brush[] Backgrounds =
    {
        Frozen(Color.FromRgb(0x0B, 0x13, 0x1B)), Frozen(Color.FromRgb(0x3A, 0x3F, 0x45)), Frozen(Color.FromRgb(0xE6, 0xE6, 0xE6)), Frozen(Colors.Black)
    };
    private static Brush Frozen(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }
    private readonly AxisAngleRotation3D _yaw = new(new Vector3D(0, 1, 0), 0), _pitch = new(new Vector3D(1, 0, 0), 0);
    private readonly Transform3DGroup _orbit = new();
    private Point _pointer;
    private int _background, _mode, _channel;
    private double _front;
    private bool _character;
    private MeshGeometry3D? _mesh, _edges;
    private readonly Dictionary<int, MeshGeometry3D> _sections = new();
    private readonly Dictionary<int, BitmapSource> _diffuse = new();
    // slots whose final material is the empty one skins use to hide a part
    private readonly HashSet<int> _hidden = new();
    // slots of glass without a color map, drawn tinted and see-through
    private readonly HashSet<int> _glass = new();
    private static readonly Brush Glass = Frozen(new SolidColorBrush(Color.FromArgb(0x70, 0x6E, 0x86, 0x96)));
    private static Brush Frozen(Brush brush) { brush.Freeze(); return brush; }
    private bool _buildingEdges;
    private int _change;
    private WorkItem? _job;
    private LevelOption[] _levels = [];
    private bool _keepView, _syncing;
    // Meshes and textures already read for this item, so a variant switch only reads what changed.
    private readonly ConcurrentDictionary<string, Shape> _shapes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, BitmapSource> _bitmaps = new(StringComparer.OrdinalIgnoreCase);
    public bool Busy { get; private set; }
    public Studio()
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
    private void Back(object s, RoutedEventArgs e) => AppVM.MainVM.ActivePage = _returnPage;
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
            foreach (var property in ExportHelpers.CardArtProperties)
            {
                if (ExportHelpers.CardArt(card.MainAsset, property) == null) continue;
                var path = await ExportHelpers.ExportCardArt(card.MainAsset, property);
                var label = new CardArtOption(property, false).Label;
                images.Add(new Map(label, label, "", path, null) { Thumb = await Task.Run(() => Cached(path, 160)) });
            }
            if (id != _change) return;
            StageMessage.Text = images.Count == 0 ? LocalizationManager.Get("StudioEmpty") : "";
            if (images.Count == 0) return;
            var picked = AppVM.MainVM.CardArts.FirstOrDefault(a => a.IsSelected)?.Label;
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
        var root = App.AssetsFolder.FullName + Path.DirectorySeparatorChar;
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

    // Exports the job (files already on disk are reused) and lists its parts. A variant switch
    // keeps the camera, the open part and the meshes already read, so only what changed is loaded.
    private async Task Load(WorkItem job, bool keep)
    {
        var id = ++_change;
        if (!keep) StageMessage.Text = LocalizationManager.Get("StudioLoading");
        Busy = true;
        try
        {
            var data = await MainViewModel.Prepare(job, null, default);
            if (id != _change) return;
            StageMessage.Text = "";
            if (data.SprayPath != null)
            {
                ShowFlat(Path.Combine(App.AssetsFolder.FullName, data.SprayPath), job.Name);
                return;
            }
            var parts = data.Parts.Select(p => new Part(p.MeshName, p, Find(p.MeshPath, ".psk", ".pskx", "_LOD0.psk", "_LOD0.pskx", "_Skelmesh.psk", "_Skelmesh.pskx"))).ToList();
            if (parts.Count == 0) { StageMessage.Text = LocalizationManager.Get("StudioEmpty"); return; }
            // the assembled model is what Blender receives: every part, attachments on their bones
            if (parts.Count > 1) parts.Insert(0, new Part(LocalizationManager.Get("StudioWhole"), null, "", parts.ToArray()));
            var index = keep ? Math.Clamp(Parts.SelectedIndex, 0, parts.Count - 1) : 0;
            MeshSection.Visibility = Visibility.Visible;
            Parts.Visibility = parts.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            PartName.Visibility = parts.Count > 1 ? Visibility.Collapsed : Visibility.Visible;
            PartName.Text = parts[0].Label; PartName.ToolTip = parts[0].Label;
            _keepView = keep && _mesh != null;
            Parts.ItemsSource = parts;
            Parts.SelectedIndex = index;
        }
        catch (Exception ex) { if (id == _change) Fail(ex); }
        finally { Busy = false; }
    }

    private void ShowVariants(WorkItem job)
    {
        if (job.Asset is not { aType: EAssetType.Weapon or EAssetType.Melee } asset || !ReferenceEquals(AppVM.MainVM.CurrentAsset, asset)) return;
        var selector = AppVM.MainVM.Styles.FirstOrDefault();
        var chromas = selector?.Options.Items.OfType<StyleSelectorItem>().Select((item, i) => new Chroma(item.DisplayName, item.IconSource, i)).ToList() ?? new();
        _levels = AppVM.MainVM.Levels.ToArray();
        ChromaGroup.Visibility = chromas.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        LevelGroup.Visibility = _levels.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        LevelGroup.Margin = new Thickness(0, chromas.Count > 1 ? 18 : 0, 0, 0);
        if (chromas.Count < 2 && _levels.Length < 2) return;
        _syncing = true;
        Chromas.ItemsSource = chromas;
        Chromas.SelectedIndex = selector?.Options.SelectedIndex ?? -1;
        _syncing = false;
        Levels.ItemsSource = _levels;
        foreach (var level in _levels) level.PropertyChanged += LevelChanged;
        VariantSection.Visibility = Visibility.Visible;
    }

    private void ChromaChanged(object s, SelectionChangedEventArgs e)
    {
        if (_syncing || Chromas.SelectedItem is not Chroma chroma || AppVM.MainVM.Styles.FirstOrDefault() is not { } selector) return;
        // the preview panel follows, so what is sent afterwards is what was inspected
        selector.Options.SelectedIndex = chroma.Index;
        _ = Switch();
    }

    private void LevelChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LevelOption.IsSelected) && s is LevelOption { IsSelected: true }) _ = Switch();
    }

    private async Task Switch()
    {
        if (_job?.Asset is not { } asset || !ReferenceEquals(AppVM.MainVM.CurrentAsset, asset)) return;
        _job = AppVM.MainVM.Snapshot(asset);
        Heading.Text = _job.Name;
        await Load(_job, true);
    }

    private async void PartChanged(object s, RoutedEventArgs e)
    {
        if (Parts.SelectedItem is not Part part) return;
        var version = ++_change;
        var keep = _keepView;
        _keepView = false;
        if (!keep)
        {
            _mesh = _edges = null;
            World.Content = null;
            Textures.ItemsSource = null;
            TextureSection.Visibility = MaterialSection.Visibility = Visibility.Collapsed;
            PartSize.Text = StatusStats.Text = "";
            StageMessage.Text = LocalizationManager.Get("StudioLoading");
        }
        try
        {
            var members = part.Members ?? new[] { part };
            // the first map is the preview diffuse; flex materials call it Albedo
            var maps = members.SelectMany((member, i) => member.Source!.StyleMaterials.Concat(member.Source.OverrideMaterials).Concat(member.Source.Materials)
                    .SelectMany(m => m.Textures.Select(t => (Texture: t, Material: m, Member: i))))
                .Select(x => (x.Texture, x.Material, x.Member, Color: ExportHelpers.IsPrimaryDiffuse(x.Texture.Name, x.Texture.Value, ExportHelpers.IsDecalSurface(x.Material.MaterialName)) ||
                    x.Texture.Name.EndsWith("DF", StringComparison.OrdinalIgnoreCase) || x.Texture.Name.Contains("Diffuse", StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(x => x.Color)
                .Select(x => new Map(x.Material.MaterialName + " · " + x.Texture.Name, x.Texture.Name, x.Material.MaterialName, Find(x.Texture.Value, ".png", ".hdr"), x.Material)
                    { Member = x.Member, Color = x.Color }).ToList();
            // each slot ends up with the chroma's material, else the level's, else the mesh's, as in Blender
            var final = members.SelectMany((member, i) => member.Source!.Materials.Concat(member.Source.OverrideMaterials)
                    .Concat(member.Source.StyleMaterials).Select(m => (Slot: i * SlotRange + m.SlotIndex, Material: m)))
                .GroupBy(x => x.Slot).ToDictionary(g => g.Key, g => g.Last().Material);
            var hidden = final.Where(x => ExportHelpers.IsHiddenAtRest(x.Value)).Select(x => x.Key).ToHashSet();
            var glass = final.Where(x => (x.Value.ParentName ?? x.Value.MaterialName).Contains("Glass", StringComparison.OrdinalIgnoreCase))
                .Select(x => x.Key).ToHashSet();
            var sections = new Dictionary<int, MeshGeometry3D>();
            var diffuse = new Dictionary<int, BitmapSource>();
            var (mesh, tiles) = await Task.Run(() =>
            {
                var shapes = members.Select(m => _shapes.GetOrAdd(m.File, Read)).ToArray();
                var geometry = Build(shapes, Place(members, shapes), sections);
                foreach (var map in maps.Where(m => m.Color && m.Material != null && File.Exists(m.File)))
                {
                    var slot = map.Member * SlotRange + map.Material!.SlotIndex;
                    if (diffuse.ContainsKey(slot) || !sections.ContainsKey(slot) ||
                        !ReferenceEquals(final.GetValueOrDefault(slot), map.Material)) continue;
                    try { diffuse[slot] = Recolor(Cached(map.File, 512), map.Material); }
                    catch (Exception ex) { Log.Debug(ex, "Cannot preview texture"); }
                }
                // a material on several sections is listed once
                var thumbs = maps.DistinctBy(map => (map.Label, map.File)).Select(map =>
                {
                    try { return File.Exists(map.File) ? map with { Thumb = Cached(map.File, 160) } : map; }
                    catch (Exception ex) { Log.Debug(ex, "Cannot preview texture"); return map; }
                }).ToList();
                return (geometry, thumbs);
            });
            if (version != _change) return;
            StageMessage.Text = "";
            _mesh = mesh;
            _edges = null;
            _sections.Clear();
            _diffuse.Clear();
            _hidden.Clear();
            _hidden.UnionWith(hidden);
            _glass.Clear();
            _glass.UnionWith(glass);
            // agents face the camera; weapons and props read best side on
            _front = _character ? -90 : 0;
            foreach (var item in sections) _sections[item.Key] = item.Value;
            foreach (var item in diffuse) _diffuse[item.Key] = item.Value;
            var bytes = maps.Select(m => m.File).Concat(members.Select(m => m.File)).Distinct().Where(File.Exists).Sum(p => new FileInfo(p).Length);
            StatusStats.Text = $"{mesh.Positions.Count:N0} {LocalizationManager.Get("StudioVertices")}   ·   {mesh.TriangleIndices.Count / 3:N0} {LocalizationManager.Get("StudioTriangles")}";
            PartSize.Text = $"{bytes / 1048576d:N2} MB   ·   {maps.Select(m => m.File).Distinct().Count()} {LocalizationManager.Get("StudioTextures").ToLowerInvariant()}";
            TextureSection.Visibility = Visibility.Visible;
            NoTextures.Visibility = tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            TextureDetail.Visibility = tiles.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            // a variant switch keeps the kind of map shown, now from the variant's own materials
            var shown = (Textures.SelectedItem as Map)?.Name;
            var view = new ListCollectionView(tiles);
            if (tiles.Select(t => t.Group).Distinct().Count() > 1) view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Map.Group)));
            Textures.ItemsSource = view;
            // the grouped view orders the tiles by material: select the tile itself, not its position in the list
            Textures.SelectedItem = tiles.Count == 0 ? null : (keep ? tiles.FirstOrDefault(t => t.Name == shown) : null) ?? tiles[0];
            if (!keep) Reset(s, e);
            RenderMode(s, e);
        }
        catch (Exception ex) { if (version == _change) Fail(ex); }
    }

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

    // Material slots of the assembled model are numbered per part.
    private const int SlotRange = 1000;

    /// <summary>A mesh as read from its ActorX file, in Unreal space, with its bones in model space.</summary>
    private sealed class Shape
    {
        public required Point3D[] Points;
        public required Point[] Uvs;
        public required int[] Triangles;
        public required Dictionary<int, int[]> Slots;
        public required Dictionary<string, Pose> Bones;
    }
    private readonly record struct Pose(Quaternion Rotation, Vector3D Offset)
    {
        public static readonly Pose Identity = new(Quaternion.Identity, new Vector3D());
        public Point3D Apply(Point3D point) => (Point3D)(Offset + Turn(Rotation, (Vector3D)point));
        // the child is expressed in this pose's space
        public Pose Then(Pose child) => new(Rotation * child.Rotation, Offset + Turn(Rotation, child.Offset));
        private static Vector3D Turn(Quaternion q, Vector3D v)
        {
            var u = new Vector3D(q.X, q.Y, q.Z);
            var t = 2 * Vector3D.CrossProduct(u, v);
            return v + q.W * t + Vector3D.CrossProduct(u, t);
        }
    }

    internal static MeshGeometry3D ReadMesh(string file) => Build([Read(file)], [Pose.Identity], new());

    private static Shape Read(string file)
    {
        var points = new List<Point3D>();
        var wedges = new List<Point3D>();
        var uvs = new List<Point>();
        var triangles = new List<int>();
        var slots = new Dictionary<int, List<int>>();
        var bones = new Dictionary<string, Pose>(StringComparer.OrdinalIgnoreCase);
        using var input = new BinaryReader(File.OpenRead(file));
        var stream = input.BaseStream;
        while (stream.Position < stream.Length)
        {
            var tag = Encoding.ASCII.GetString(input.ReadBytes(20)).TrimEnd('\0');
            input.ReadInt32();
            int stride = input.ReadInt32(), count = input.ReadInt32();
            long start = stream.Position, end = start + (long)stride * count;
            if (stride < 0 || count < 0 || end > stream.Length || count > 5000000) throw new InvalidDataException();
            var skeleton = tag.StartsWith("REFSKELT");
            if (tag is "PNTS0000" or "VTXW0000" or "FACE0000" or "FACE3200" || skeleton)
            {
                if (stride < (tag == "FACE0000" ? 7 : tag == "FACE3200" ? 13 : skeleton ? 120 : 12)) throw new InvalidDataException();
                var world = new Pose[skeleton ? count : 0];
                for (int i = 0; i < count; i++)
                {
                    stream.Position = start + (long)i * stride;
                    switch (tag)
                    {
                        // ActorX mirrors Y; undo it to work in Unreal space
                        case "PNTS0000":
                            var x = input.ReadSingle(); var y = input.ReadSingle(); var z = input.ReadSingle();
                            points.Add(new Point3D(x, -y, z)); break;
                        case "VTXW0000":
                            var point = input.ReadInt32();
                            if ((uint)point >= points.Count) throw new InvalidDataException();
                            wedges.Add(points[point]);
                            uvs.Add(new Point(input.ReadSingle(), input.ReadSingle())); break;
                        case "FACE0000" or "FACE3200":
                            for (int k = 0; k < 3; k++)
                            {
                                int n = tag == "FACE0000" ? input.ReadUInt16() : input.ReadInt32();
                                if ((uint)n >= wedges.Count) throw new InvalidDataException();
                                triangles.Add(n);
                            }
                            var slot = input.ReadByte();
                            if (!slots.TryGetValue(slot, out var bucket)) slots.Add(slot, bucket = new List<int>());
                            bucket.AddRange(triangles.GetRange(triangles.Count - 3, 3));
                            break;
                        default:
                            var name = Encoding.ASCII.GetString(input.ReadBytes(64)).TrimEnd('\0', ' ');
                            input.ReadInt32(); input.ReadInt32();
                            var parent = input.ReadInt32();
                            // the writer mirrors Y and stores the root rotation inverted
                            float qx = input.ReadSingle(), qy = -input.ReadSingle(), qz = input.ReadSingle(), qw = input.ReadSingle();
                            if (i == 0) qw = -qw;
                            float px = input.ReadSingle(), py = -input.ReadSingle(), pz = input.ReadSingle();
                            var local = new Pose(new Quaternion(qx, qy, qz, qw), new Vector3D(px, py, pz));
                            world[i] = i == 0 || (uint)parent >= i ? local : world[parent].Then(local);
                            bones.TryAdd(name, world[i]);
                            break;
                    }
                }
            }
            stream.Position = end;
        }
        if (triangles.Count == 0) throw new InvalidDataException(AppUtils.LocalizationManager.Get("ErrEmptyMesh"));
        return new Shape
        {
            Points = wedges.ToArray(), Uvs = uvs.ToArray(), Triangles = triangles.ToArray(),
            Slots = slots.ToDictionary(p => (int)p.Key, p => p.Value.ToArray()), Bones = bones
        };
    }

    // Where each part sits in the assembled model: an attachment follows the bone it hangs from.
    private static Pose[] Place(IReadOnlyList<Part> members, Shape[] shapes)
    {
        var poses = Enumerable.Repeat(Pose.Identity, members.Count).ToArray();
        var placed = new bool[members.Count];
        void Visit(int index)
        {
            placed[index] = true;
            foreach (var attachment in members[index].Source!.Attatchments)
            {
                var child = -1;
                for (var i = 0; i < members.Count && child < 0; i++)
                    if (!placed[i] && members[i].Source!.MeshName == attachment.AttatchmentName) child = i;
                if (child < 0) continue;
                if (attachment.BoneName != null && shapes[index].Bones.TryGetValue(attachment.BoneName, out var bone))
                    poses[child] = poses[index].Then(bone);
                Visit(child);
            }
        }
        var attached = members.SelectMany(m => m.Source!.Attatchments.Select(a => a.AttatchmentName)).ToHashSet();
        for (var i = 0; i < members.Count; i++)
            if (!placed[i] && !attached.Contains(members[i].Source!.MeshName)) Visit(i);
        return poses;
    }

    // One mesh for the solid and wire modes and one per material slot for the textured one,
    // fitted to two units around the origin.
    private static MeshGeometry3D Build(Shape[] shapes, Pose[] poses, Dictionary<int, MeshGeometry3D> sections)
    {
        var positions = new List<Point3D>();
        var uvs = new PointCollection();
        var indices = new Int32Collection();
        var buckets = new Dictionary<int, Int32Collection>();
        for (var i = 0; i < shapes.Length; i++)
        {
            var offset = positions.Count;
            // Unreal is Z up; the view is Y up
            foreach (var point in shapes[i].Points) { var p = poses[i].Apply(point); positions.Add(new Point3D(p.X, p.Z, p.Y)); }
            foreach (var uv in shapes[i].Uvs) uvs.Add(uv);
            foreach (var n in shapes[i].Triangles) indices.Add(offset + n);
            foreach (var slot in shapes[i].Slots)
            {
                var bucket = new Int32Collection(slot.Value.Length);
                foreach (var n in slot.Value) bucket.Add(offset + n);
                buckets[i * SlotRange + slot.Key] = bucket;
            }
        }
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        foreach (var p in positions)
        {
            minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y); minZ = Math.Min(minZ, p.Z);
            maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y); maxZ = Math.Max(maxZ, p.Z);
        }
        var center = new Point3D((minX + maxX) / 2, (minY + maxY) / 2, (minZ + maxZ) / 2);
        var scale = 2 / Math.Max(.001, Math.Max(maxX - minX, Math.Max(maxY - minY, maxZ - minZ)));
        var points = new Point3DCollection(positions.Count);
        foreach (var p in positions) points.Add((Point3D)((p - center) * scale));
        points.Freeze(); uvs.Freeze(); indices.Freeze();
        var mesh = new MeshGeometry3D { Positions = points, TextureCoordinates = uvs, TriangleIndices = indices };
        mesh.Freeze();
        foreach (var item in buckets)
        {
            item.Value.Freeze();
            var section = new MeshGeometry3D { Positions = points, TextureCoordinates = uvs, TriangleIndices = item.Value };
            section.Freeze();
            sections.Add(item.Key, section);
        }
        return mesh;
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
                Flat.Source = src;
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
    private static MeshGeometry3D Wire(MeshGeometry3D mesh)
    {
        var edges = new MeshGeometry3D();
        var indices = mesh.TriangleIndices;
        if (indices.Count > 1200000) throw new InvalidDataException(AppUtils.LocalizationManager.Get("ErrWireframeLimit"));
        for (int i = 0; i < indices.Count; i++)
        {
            var a = mesh.Positions[indices[i]];
            var b = mesh.Positions[indices[i % 3 == 2 ? i - 2 : i + 1]];
            var d = Vector3D.CrossProduct(b - a, new Vector3D(0, 0, 1));
            if (d.LengthSquared < 1e-14) continue;
            d.Normalize(); d *= .00065;
            int first = edges.Positions.Count;
            edges.Positions.Add(a - d); edges.Positions.Add(a + d); edges.Positions.Add(b + d); edges.Positions.Add(b - d);
            foreach (int n in new[] { 0, 1, 2, 2, 3, 0 }) edges.TriangleIndices.Add(first + n);
        }
        edges.Freeze(); return edges;
    }
    private void ModeChecked(object s, RoutedEventArgs e)
    {
        _mode = int.Parse((string)((FrameworkElement)s).Tag);
        RenderMode(s, e);
    }
    private async void RenderMode(object s, RoutedEventArgs e)
    {
        if (_mesh == null) return;
        var group = new Model3DGroup();
        group.Children.Add(new AmbientLight(Light.IsChecked == true ? Color.FromRgb(115, 115, 127) : Colors.White));
        if (Light.IsChecked == true) group.Children.Add(new DirectionalLight(Colors.White, new Vector3D(.4, -.7, -1)));
        var wire = _mode == 2;
        if (wire && _edges == null)
        {
            if (_buildingEdges) return;
            var original = _mesh;
            _buildingEdges = true;
            try
            {
                var result = await Task.Run(() => Wire(original));
                if (original != _mesh || _mode != 2) return;
                _edges = result;
            }
            catch (Exception ex) { Fail(ex); return; }
            finally { _buildingEdges = false; }
        }
        void Add(MeshGeometry3D geometry, Brush brush)
        {
            var material = new DiffuseMaterial(brush);
            group.Children.Add(new GeometryModel3D(geometry, material) { BackMaterial = material, Transform = _orbit });
        }
        if (_mode == 0 && _sections.Count > 0)
            // see-through glass last, so the parts behind it are already drawn
            foreach (var section in _sections.Where(section => !_hidden.Contains(section.Key))
                         .OrderBy(section => _glass.Contains(section.Key) && !_diffuse.ContainsKey(section.Key)))
                // UVs index the whole texture and repeat outside 0..1, as in the game; the default
                // mapping would stretch the texture over the bounds of the UVs instead
                Add(section.Value, _diffuse.GetValueOrDefault(section.Key) is { } bitmap
                    ? new ImageBrush(bitmap) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 1, 1) }
                    : _glass.Contains(section.Key) ? Glass : Brushes.Gainsboro);
        else Add(wire ? _edges! : _mesh!, Brushes.Gainsboro);
        World.Content = group;
    }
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
