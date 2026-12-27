using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ValorantPorting.AppUtils;

namespace ValorantPorting.Features.Studio;

/// <summary>The render modes: textured, solid and wireframe, lit or flat.</summary>
public partial class StudioPage
{
    private int _mode;
    private bool _buildingEdges;
    private static readonly Brush Glass = Frozen(new SolidColorBrush(Color.FromArgb(0x70, 0x6E, 0x86, 0x96)));
    private static Brush Frozen(Brush brush) { brush.Freeze(); return brush; }

    private static MeshGeometry3D Wire(MeshGeometry3D mesh)
    {
        var edges = new MeshGeometry3D();
        var indices = mesh.TriangleIndices;
        if (indices.Count > 1200000) throw new InvalidDataException(LocalizationManager.Get("ErrWireframeLimit"));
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
}
