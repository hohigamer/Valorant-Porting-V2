using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using ValorantPorting.AppUtils;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Features.Studio;

/// <summary>The part on stage: its meshes, the material each slot ends up with and its texture tiles.</summary>
public partial class StudioPage
{
    private MeshGeometry3D? _mesh, _edges;
    private readonly Dictionary<int, MeshGeometry3D> _sections = new();
    private readonly Dictionary<int, BitmapSource> _diffuse = new();
    // slots whose final material is the empty one skins use to hide a part
    private readonly HashSet<int> _hidden = new();
    // slots of glass without a color map, drawn tinted and see-through
    private readonly HashSet<int> _glass = new();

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
        var onScreen = Stage.Shown(InspectorBody, 12);
        try
        {
            var members = part.Members ?? new[] { part };
            // the first map is the preview diffuse; flex materials call it Albedo
            var maps = members.SelectMany((member, i) => member.Source!.StyleMaterials.Concat(member.Source.OverrideMaterials).Concat(member.Source.Materials)
                    .SelectMany(m => m.Textures.Select(t => (Texture: t, Material: m, Member: i))))
                .Select(x => (x.Texture, x.Material, x.Member, Color: MaterialRules.IsPrimaryDiffuse(x.Texture.Name, x.Texture.Value, MaterialRules.IsDecalSurface(x.Material.MaterialName)) ||
                    x.Texture.Name.EndsWith("DF", StringComparison.OrdinalIgnoreCase) || x.Texture.Name.Contains("Diffuse", StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(x => x.Color)
                .Select(x => new Map(x.Material.MaterialName + " · " + x.Texture.Name, x.Texture.Name, x.Material.MaterialName, Find(x.Texture.Value, ".png", ".hdr"), x.Material)
                    { Member = x.Member, Color = x.Color }).ToList();
            // each slot ends up with the chroma's material, else the level's, else the mesh's, as in Blender
            var final = members.SelectMany((member, i) => member.Source!.Materials.Concat(member.Source.OverrideMaterials)
                    .Concat(member.Source.StyleMaterials).Select(m => (Slot: i * SlotRange + m.SlotIndex, Material: m)))
                .GroupBy(x => x.Slot).ToDictionary(g => g.Key, g => g.Last().Material);
            var hidden = final.Where(x => MaterialRules.IsHiddenAtRest(x.Value)).Select(x => x.Key).ToHashSet();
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
            if (!keep) Reveal(View, onScreen);
        }
        catch (Exception ex) { if (version == _change) Fail(ex); }
    }
}
