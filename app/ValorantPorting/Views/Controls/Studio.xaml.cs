using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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
    private record Part(string Label, ExportPart Source, string File);
    private record Map(string Label, string File, ExportMaterial? Material);
    private readonly AxisAngleRotation3D _yaw = new(new Vector3D(0, 1, 0), 0), _pitch = new(new Vector3D(1, 0, 0), 0);
    private readonly Transform3DGroup _orbit = new();
    private Point _pointer;
    private int _background;
    private MeshGeometry3D? _mesh, _edges;
    private readonly Dictionary<int, MeshGeometry3D> _sections = new();
    private readonly Dictionary<int, BitmapSource> _diffuse = new();
    private bool _buildingEdges;
    private int _change;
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
        _mesh = _edges = null;
        _sections.Clear();
        _diffuse.Clear();
        World.Content = null;
        Parts.ItemsSource = Textures.ItemsSource = null;
        Flat.Source = Swatch.Source = null;
        MaterialInfo.Text = "";
    }
    private int _returnPage;
    private void Back(object s, RoutedEventArgs e) => AppVM.MainVM.ActivePage = _returnPage;
    public void ShowTexture(string path)
    {
        Clear(); _returnPage = 1;
        Heading.Text = Path.GetFileName(path);
        Textures.ItemsSource = new[] { new Map(Heading.Text, path, null) };
        Textures.SelectedIndex = 0;
        Stats.Text = $"{new FileInfo(path).Length / 1024:N0} KB";
    }

    private static string Find(string value, params string[] extensions)
    {
        var path = value.TrimStart('/').Split('.')[0];
        if (path.StartsWith("Game/")) path = "ShooterGame/Content/" + path[5..];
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
        Stats.Text = LocalizationManager.Get("VPStatus");
        Busy = true;
        var id = _change;
        try
        {
            if (job.Asset?.IsMap == true)
            {
                await job.Asset.EnsureIcon();
                if (id != _change) return;
                Flat.Source = job.Asset.FullSource;
                Stats.Text = job.Asset.Description;
                return;
            }
            var data = await MainViewModel.Prepare(job, null, default);
            if (id != _change) return;
            if (data.SprayPath != null)
            {
                var png = Path.Combine(App.AssetsFolder.FullName, data.SprayPath);
                Flat.Source = Bitmap(png, 2048);
                Textures.ItemsSource = new[] { new Map(job.Name, png, null) };
                Textures.SelectedIndex = 0;
                Stats.Text = $"{new FileInfo(png).Length / 1024:N0} KB";
                return;
            }
            var parts = data.Parts.Select(p => new Part(p.MeshName, p, Find(p.MeshPath, ".psk", ".pskx", "_LOD0.psk", "_LOD0.pskx", "_Skelmesh.psk", "_Skelmesh.pskx"))).ToList();
            Parts.ItemsSource = parts;
            Parts.SelectedIndex = 0;
        }
        catch (Exception ex) { Stats.Text = ex.Message; }
        finally { Busy = false; }
    }
    private async void PartChanged(object s, RoutedEventArgs e)
    {
        if (Parts.SelectedItem is not Part part) return;
        var version = ++_change;
        _mesh = _edges = null;
        _sections.Clear();
        _diffuse.Clear();
        World.Content = null;
        try
        {
            var materials = part.Source.StyleMaterials.Concat(part.Source.OverrideMaterials).Concat(part.Source.Materials);
            var maps = materials.SelectMany(m => m.Textures.Select(t => new Map(m.MaterialName + " · " + t.Name, Find(t.Value, ".png"), m)))
                .OrderByDescending(t => t.Label.EndsWith("DF", StringComparison.OrdinalIgnoreCase) || t.Label.Contains("Diffuse", StringComparison.OrdinalIgnoreCase)).ToList();
            Textures.ItemsSource = maps;
            Textures.SelectedIndex = maps.Count > 0 ? 0 : -1;
            var sections = new Dictionary<int, MeshGeometry3D>();
            var diffuse = new Dictionary<int, BitmapSource>();
            var mesh = await Task.Run(() =>
            {
                var geometry = Parse(part.File, sections);
                foreach (var map in maps.Where(m => m.Material != null && File.Exists(m.File)))
                {
                    var slot = map.Material!.SlotIndex;
                    if (diffuse.ContainsKey(slot) || !sections.ContainsKey(slot)) continue;
                    try { diffuse[slot] = Bitmap(map.File, 512); }
                    catch (Exception ex) { Log.Debug(ex, "Cannot preview texture"); }
                }
                return geometry;
            });
            if (version != _change) return;
            _mesh = mesh;
            foreach (var item in sections) _sections[item.Key] = item.Value;
            foreach (var item in diffuse) _diffuse[item.Key] = item.Value;
            var bytes = maps.Select(m => m.File).Append(part.File).Distinct().Where(File.Exists).Sum(p => new FileInfo(p).Length);
            Stats.Text = $"{mesh.Positions.Count:N0} vertices   ·   {mesh.TriangleIndices.Count / 3:N0} triangles\n{bytes / 1048576d:N2} MB   ·   {maps.Count} textures";
            Reset(s, e); RenderMode(s, e);
        }
        catch (Exception ex) { Stats.Text = ex.Message; }
    }

    internal static MeshGeometry3D ReadMesh(string file) => Parse(file, new());
    private static MeshGeometry3D Parse(string file, Dictionary<int, MeshGeometry3D> sections)
    {
        var indices = new Dictionary<int, Int32Collection>();
        using var input = new BinaryReader(File.OpenRead(file));
        var points = new List<Point3D>();
        var mesh = new MeshGeometry3D();
        var stream = input.BaseStream;
        while (stream.Position < stream.Length)
        {
            var tag = Encoding.ASCII.GetString(input.ReadBytes(20)).TrimEnd('\0');
            input.ReadInt32();
            int stride = input.ReadInt32(), count = input.ReadInt32();
            long start = stream.Position, end = start + (long)stride * count;
            if (stride < 0 || count < 0 || end > stream.Length || count > 5000000) throw new InvalidDataException();
            if (tag is "PNTS0000" or "VTXW0000" or "FACE0000" or "FACE3200")
            {
                if (stride < (tag == "FACE0000" ? 7 : tag == "FACE3200" ? 13 : 12)) throw new InvalidDataException();
                for (int i = 0; i < count; i++)
                {
                    stream.Position = start + (long)i * stride;
                    switch (tag)
                    {
                        case "PNTS0000":
                            var x = input.ReadSingle(); var y = input.ReadSingle(); var z = input.ReadSingle();
                            points.Add(new Point3D(x, z, -y)); break;
                        case "VTXW0000":
                            mesh.Positions.Add(points[input.ReadInt32()]);
                            mesh.TextureCoordinates.Add(new Point(input.ReadSingle(), input.ReadSingle())); break;
                        default:
                            for (int k = 0; k < 3; k++)
                            {
                                int n = tag == "FACE0000" ? input.ReadUInt16() : input.ReadInt32();
                                if ((uint)n >= mesh.Positions.Count) throw new InvalidDataException();
                                mesh.TriangleIndices.Add(n);
                            }
                            var slot = input.ReadByte();
                            if (!indices.TryGetValue(slot, out var bucket)) indices.Add(slot, bucket = new Int32Collection());
                            for (int j = 3; j > 0; j--) bucket.Add(mesh.TriangleIndices[mesh.TriangleIndices.Count - j]);
                            break;
                    }
                }
            }
            stream.Position = end;
        }
        if (mesh.TriangleIndices.Count == 0) throw new InvalidDataException("Empty mesh");
        var b = mesh.Bounds;
        var center = new Point3D(b.X + b.SizeX / 2, b.Y + b.SizeY / 2, b.Z + b.SizeZ / 2);
        double scale = 2 / Math.Max(.001, Math.Max(b.SizeX, Math.Max(b.SizeY, b.SizeZ)));
        for (int i = 0; i < mesh.Positions.Count; i++) mesh.Positions[i] = (Point3D)((mesh.Positions[i] - center) * scale);
        mesh.Freeze();
        foreach (var item in indices)
        {
            var section = new MeshGeometry3D { Positions = mesh.Positions, TextureCoordinates = mesh.TextureCoordinates, TriangleIndices = item.Value };
            section.Freeze();
            sections.Add(item.Key, section);
        }
        return mesh;
    }

    private static BitmapSource Bitmap(string file, int width)
    {
        using var source = File.OpenRead(file);
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = width; image.StreamSource = source;
        image.EndInit(); image.Freeze(); return image;
    }
    private void ChannelChanged(object s, RoutedEventArgs e)
    {
        if (Swatch == null) return;
        Swatch.Source = null; MaterialInfo.Text = "";
        if (Textures.SelectedItem is not Map map) return;
        try
        {
            using var stream = File.OpenRead(map.File);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var m = map.Material;
            MaterialInfo.Text = $"{frame.PixelWidth} × {frame.PixelHeight}   {m?.BlendMode}\n{m?.ParentName}\n" +
                string.Join("\n", m?.Scalars.Select(p => $"{p.Name}  {p.Value:G3}") ?? Array.Empty<string>());
            var src = Bitmap(map.File, Math.Min(frame.PixelWidth, 1024));
            if (Channel.SelectedIndex > 0)
            {
                var converted = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                var bytes = new byte[src.PixelWidth * src.PixelHeight * 4];
                converted.CopyPixels(bytes, src.PixelWidth * 4, 0);
                int offset = new[] { 0, 2, 1, 0, 3 }[Channel.SelectedIndex];
                for (int i = 0; i < bytes.Length; i += 4)
                {
                    bytes[i] = bytes[i + 1] = bytes[i + 2] = bytes[i + offset]; bytes[i + 3] = 255;
                }
                src = BitmapSource.Create(src.PixelWidth, src.PixelHeight, 96, 96, PixelFormats.Bgra32, null, bytes, src.PixelWidth * 4);
            }
            Swatch.Source = src;
            if (map.Material == null) Flat.Source = src;
        }
        catch (Exception ex) { MaterialInfo.Text = ex.Message; }
        RenderMode(s, e);
    }
    private static MeshGeometry3D Wire(MeshGeometry3D mesh)
    {
        var edges = new MeshGeometry3D();
        var indices = mesh.TriangleIndices;
        if (indices.Count > 1200000) throw new InvalidDataException("Wireframe limited to 400,000 triangles");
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
    private async void RenderMode(object s, RoutedEventArgs e)
    {
        if (_mesh == null) return;
        var group = new Model3DGroup();
        group.Children.Add(new AmbientLight(Light.IsChecked == true ? Color.FromRgb(115, 115, 127) : Colors.White));
        if (Light.IsChecked == true) group.Children.Add(new DirectionalLight(Colors.White, new Vector3D(.4, -.7, -1)));
        var wire = Mode.SelectedIndex == 2;
        if (wire && _edges == null)
        {
            if (_buildingEdges) return;
            var original = _mesh;
            _buildingEdges = true;
            try
            {
                var result = await Task.Run(() => Wire(original));
                if (original != _mesh || Mode.SelectedIndex != 2) return;
                _edges = result;
            }
            catch (Exception ex) { Stats.Text = ex.Message; return; }
            finally { _buildingEdges = false; }
        }
        void Add(MeshGeometry3D geometry, Brush brush)
        {
            var material = new DiffuseMaterial(brush);
            group.Children.Add(new GeometryModel3D(geometry, material) { BackMaterial = material, Transform = _orbit });
        }
        if (Mode.SelectedIndex == 0 && _sections.Count > 0)
        {
            foreach (var section in _sections)
            {
                var bitmap = Textures.SelectedItem is Map selected && selected.Material?.SlotIndex == section.Key
                    ? Swatch.Source : _diffuse.GetValueOrDefault(section.Key);
                Add(section.Value, bitmap == null ? Brushes.Gainsboro : new ImageBrush(bitmap));
            }
        }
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
        _yaw.Angle = _pitch.Angle = 0;
        Camera.Position = new Point3D(0, 0, 10);
        Camera.Width = 2.5 * Math.Max(1, View.ActualWidth / Math.Max(View.ActualHeight, 1));
    }
    private void BackgroundClick(object s, RoutedEventArgs e) => Backdrop.Background = new Brush[] { Brushes.DimGray, Brushes.WhiteSmoke, Brushes.Black }[_background++ % 3];
    private BitmapSource? Image()
    {
        if (Flat.Source is BitmapSource image) return image;
        if (_mesh == null || View.ActualWidth < 1 || View.ActualHeight < 1) return null;
        var target = new RenderTargetBitmap((int)View.ActualWidth, (int)View.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        target.Render(View); target.Freeze(); return target;
    }
    private void Pin(object s, RoutedEventArgs e)
    {
        Pinned.Source = Pinned.Source == null ? Image() : null;
        Pinned.Visibility = Pinned.Source == null ? Visibility.Collapsed : Visibility.Visible;
    }
    private void Capture(object s, RoutedEventArgs e)
    {
        if (Image() is not { } result) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "PNG|*.png", DefaultExt = ".png" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(result));
            using var output = File.Create(dialog.FileName); encoder.Save(output);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message); }
    }
}
