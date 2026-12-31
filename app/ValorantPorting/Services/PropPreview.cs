using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion.Meshes;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;
using CUE4Parse.UE4.Objects.Core.Math;
using SkiaSharp;
using System.Windows.Media.Imaging;

namespace ValorantPorting.Services;

public static class PropPreview
{
    public enum Detail { Card = 256, Inspector = 1024 }

    private static SKBitmap? Read(UTexture2D? image, int size, CancellationToken token)
    {
        if (image == null) return null;
        token.ThrowIfCancellationRequested();
        try
        {
            using var original = image.Decode(size, new ExportOptions(), token)?.ToSkBitmap();
            if (original == null) return null;
            var scale = Math.Min(1d, (double)size / Math.Max(original.Width, original.Height));
            return original.Resize(new SKImageInfo(Math.Max(1,(int)(original.Width*scale)),
                Math.Max(1,(int)(original.Height*scale)), SKColorType.Rgba8888, SKAlphaType.Unpremul), SKFilterQuality.Medium);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Debug(ex, "Preview texture unavailable {Texture}", image.Name);
            return null;
        }
    }

    private static Brush? Surface(UMaterialInterface? source, int size, CancellationToken token)
    {
        var seen = new HashSet<UMaterialInstanceConstant>();
        var textures = new Dictionary<string,UTexture2D>(StringComparer.OrdinalIgnoreCase);
        FLinearColor? tint = null;
        EBlendMode? blend = null;
        while (source is UMaterialInstanceConstant m && seen.Add(m))
        {
            if (m.BasePropertyOverrides is { bOverride_BlendMode: true } overrides)
                blend ??= overrides.BlendMode;
            foreach (var t in m.TextureParameterValues)
            {
                if (textures.ContainsKey(t.Name)) continue;
                if (t.ParameterValue is { } value && value.TryLoad<UTexture2D>(out var image)) textures[t.Name] = image;
            }
            foreach (var v in m.VectorParameterValues)
                if (v.Name is "DiffuseColor" or "BaseColor" or "Base Color" or "Layer A Tint" or "Tint")
                    tint ??= v.ParameterValue;
            source = m.Parent?.Load() as UMaterialInterface;
        }
        blend ??= (source as UMaterial)?.BlendMode;
        var opaque = blend == EBlendMode.BLEND_Opaque;
        UTexture2D? Find(params string[] names) => names.Select(k=>textures.GetValueOrDefault(k)).FirstOrDefault(t=>t!=null);
        var color = Find("Diffuse","Albedo","Base Color","BaseColor","DF","Diffuse A","Diffuse B","Base Color Texture","Diffuse Texture");
        if (color == null && source is UMaterial root && root.Name != "WorldGridMaterial")
            color = root.ReferencedTextures.Where(t=>t != null && (t.Name.EndsWith("_DF",StringComparison.OrdinalIgnoreCase) ||
                t.Name.EndsWith("_Albedo",StringComparison.OrdinalIgnoreCase))).Select(t=>t!.Load()).OfType<UTexture2D>().FirstOrDefault();

        using var diffuse = Read(color,size,token);
        if (diffuse == null)
            return tint is {} c ? new SolidColorBrush(Color.FromScRgb(1,c.R,c.G,c.B)) : null;

        // Unreal's diffuse is sRGB. Tint and packed occlusion are linear, and cutouts
        // can use either diffuse alpha or a separate grayscale texture.
        var orm = Find("ORM","ORM A");
        using var packed = Read(orm ?? Find("MRA","MRA A","MRAE"),size,token);
        using var mask = opaque ? null : Read(Find("Opacity","Opacity Mask","OpacityMask","Alpha","Alpha Mask"),size,token);
        var aoPixels = packed?.Pixels;
        var maskPixels = mask?.Pixels;
        var pixels = diffuse.Pixels;
        var w = diffuse.Width; var h = diffuse.Height;
        static byte Multiply(byte channel, double value) => (byte)Math.Clamp(channel*value+.5,0,255);
        var r = Math.Pow(Math.Max(0,tint?.R ?? 1),1/2.2);
        var g = Math.Pow(Math.Max(0,tint?.G ?? 1),1/2.2);
        var b = Math.Pow(Math.Max(0,tint?.B ?? 1),1/2.2);
        var occlusion = Enumerable.Range(0,256).Select(i=>Math.Pow(i/255d,1/2.2)).ToArray();
        var bytes = new byte[w*h*4];
        for (int y=0; y<h; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x=0; x<w; x++)
            {
                int Sample(SKBitmap map) => (y*map.Height/h)*map.Width + x*map.Width/w;
                int i=y*w+x;
                var p=pixels[i];
                var shade=1d;
                if (aoPixels != null)
                {
                    var sample=aoPixels[Sample(packed!)];
                    shade=occlusion[orm != null ? sample.Red : sample.Blue];
                }
                bytes[i*4] = Multiply(p.Blue,b*shade);
                bytes[i*4+1] = Multiply(p.Green,g*shade);
                bytes[i*4+2] = Multiply(p.Red,r*shade);
                bytes[i*4+3] = opaque ? byte.MaxValue : maskPixels == null ? p.Alpha : maskPixels[Sample(mask!)].Red;
            }
        }
        var bitmap = BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bytes,w*4);
        bitmap.Freeze();
        return new ImageBrush(bitmap) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0,0,1,1) };
    }

    public static Model3DGroup Build(UStaticMesh mesh, Detail detail, CancellationToken token)
    {
        if (!MeshDtos.TryConvert(mesh, EMeshQuality.Highest, out var model) || model.LODs.Count == 0)
            throw new InvalidDataException(LocalizationManager.Get("ErrNoLod"));
        var lod = model.LODs[0];
        var result = new Model3DGroup();
        var positions = new Point3DCollection(lod.Vertices.Length);
        var uv = new PointCollection(lod.Vertices.Length);
        var normals = new Vector3DCollection(lod.Vertices.Length);
        foreach (var v in lod.Vertices)
        {
            positions.Add(new Point3D(v.Position.X, v.Position.Z, v.Position.Y));
            normals.Add(new Vector3D(v.Normal.X, v.Normal.Z, v.Normal.Y));
            uv.Add(new Point(v.Uv.U, v.Uv.V));
        }
        positions.Freeze(); uv.Freeze(); normals.Freeze();
        var materials = new Dictionary<int,Brush>();
        foreach (var section in lod.Sections)
        {
            token.ThrowIfCancellationRequested();
            if (section.NumFaces == 0) continue;
            var indices = new Int32Collection(section.NumFaces * 3);
            for (int i = section.FirstIndex; i < section.FirstIndex + section.NumFaces * 3; i++)
                indices.Add((int)lod.Indices[i]);
            var geo = new MeshGeometry3D { Positions = positions, Normals = normals, TextureCoordinates = uv, TriangleIndices = indices };
            if (!materials.TryGetValue(section.MaterialIndex, out var brush))
            {
                try
                {
                    brush = Surface(model.GetMaterial(section)?.Material?.Load() as UMaterialInterface, (int)detail, token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Debug(ex, "Preview material unavailable on {Mesh}", mesh.Name);
                }
                brush ??= new SolidColorBrush(Color.FromRgb(176,192,211));
                materials[section.MaterialIndex] = brush;
            }
            var surface = new DiffuseMaterial(brush);
            result.Children.Add(new GeometryModel3D(geo,surface) { BackMaterial = surface });
        }
        var b = result.Bounds;
        if (b.IsEmpty) throw new InvalidDataException(LocalizationManager.Get("ErrEmptyGeometry"));
        double scale = 1.55 / Math.Max(.001, Math.Max(b.SizeX, Math.Max(b.SizeY, b.SizeZ)));
        var transform = new Transform3DGroup();
        transform.Children.Add(new TranslateTransform3D(-b.X-b.SizeX/2, -b.Y-b.SizeY/2, -b.Z-b.SizeZ/2));
        transform.Children.Add(new ScaleTransform3D(scale,scale,scale));
        result.Transform = transform;
        result.Freeze();
        return result;
    }
}
