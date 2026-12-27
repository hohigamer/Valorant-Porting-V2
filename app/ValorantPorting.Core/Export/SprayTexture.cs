using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Meshes;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.Utils;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkiaSharp;
using ValorantPorting.Core.Localization;

namespace ValorantPorting.Core.Export;

/// <summary>The colour texture of a spray, with the mask and the icon that complete it.</summary>
public sealed record SprayTexture(UTexture2D Color, UTexture2D? Mask, UTexture2D? Icon)
{
    public SKBitmap Decode(int minSize = 0)
    {
        SKBitmap Read(UTexture2D texture)
        {
            var bitmap = TextureReader.Decode(texture, minSize)?.ToSkBitmap()
                         ?? throw new InvalidDataException(LocalizationManager.Format("ErrDecodeTexture", texture.Name));
            var longest = Math.Max(bitmap.Width, bitmap.Height);
            if (minSize <= 0 || longest <= minSize * 2) return bitmap;
            // Many sprays ship without mips, up to 4096 px: shrink them before the per-pixel
            // work below, which otherwise copies hundreds of MB for one thumbnail.
            var scale = minSize * 2.0 / longest;
            using (bitmap)
                return bitmap.Resize(bitmap.Info.WithSize(Math.Max(1, (int)(bitmap.Width * scale)),
                    Math.Max(1, (int)(bitmap.Height * scale))), SKFilterQuality.High);
        }
        using var color = Read(Color);
        var pixels = color.Pixels;
        if (pixels.Any(p => p.Alpha < 255) && pixels.Any(p => p.Alpha > 0))
            return color.Copy();

        if (Mask != null)
        {
            // Valorant packs decal coverage in AEM blue. Preserve soft edges and white artwork.
            using var mask = Read(Mask);
            using var scaled = mask.Width == color.Width && mask.Height == color.Height ? null :
                mask.Resize(color.Info, SKFilterQuality.High);
            var coverage = (scaled ?? mask).Pixels;
            if (coverage.Length == pixels.Length && coverage.Any(p => p.Blue < 255) && coverage.Any(p => p.Blue > 0))
            {
                for (int i = 0; i < pixels.Length; i++)
                    pixels[i] = pixels[i].WithAlpha(coverage[i].Blue);
                return new SKBitmap(color.Width, color.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul)
                    { Pixels = pixels };
            }
        }
        if (Icon != null && Icon != Color) return Read(Icon);
        return color.Copy();
    }


    public static SprayTexture Resolve(UObject sprayData)
    {
        var icon = sprayData.TryGetValue(out UBlueprintGeneratedClass? ui, "UIData") &&
                   ui?.ClassDefaultObject?.Load() is { } data ? FallbackIcon(data) : null;
        var provider = sprayData.Owner?.Provider
                       ?? throw new InvalidOperationException("The spray asset is not attached to a game-file provider.");
        if (!sprayData.TryGetValue<UBlueprintGeneratedClass[]>(out var levels, "Levels") ||
            levels is not { Length: > 0 })
            throw new InvalidDataException($"Spray '{sprayData.GetPathName()}' has no levels.");

        var candidates = new List<(UTexture2D Texture, UTexture2D? Mask, int Priority, long Pixels)>();
        var seenTextures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var levelClass in levels)
        {
            var level = levelClass?.ClassDefaultObject?.Load();
            if (level is null ||
                !level.TryGetValue(out UBlueprintGeneratedClass? sprayClass, "Spray") ||
                sprayClass?.ClassDefaultObject?.Load() is not { } spray ||
                !spray.TryGetValue<UBlueprintGeneratedClass[]>(out var effects, "SprayEffects"))
                continue;

            foreach (var effectClass in effects ?? Array.Empty<UBlueprintGeneratedClass>())
            {
                var effectPath = effectClass?.GetPathName().SubstringBeforeLast('.');
                if (string.IsNullOrWhiteSpace(effectPath) ||
                    !provider.TryLoadPackage(effectPath, out var effectPackage))
                    continue;

                foreach (var export in effectPackage.GetExports())
                {
                    if (!export.TryGetValue(out UMaterialInterface? decalMaterial, "DecalMaterial") ||
                        decalMaterial is not UMaterialInstanceConstant material)
                        continue;

                    foreach (var (texture, mask, priority) in FindDiffuseTextures(material))
                    {
                        if (!seenTextures.Add(texture.GetPathName())) continue;
                        var pixels = texture.PlatformData is { } platform
                            ? (long)platform.SizeX * platform.SizeY
                            : 0;
                        candidates.Add((texture, mask, priority, pixels));
                    }
                }
            }
        }

        if (candidates.Count > 0)
        {
            var best = candidates.OrderByDescending(candidate => candidate.Mask != null)
                .ThenByDescending(candidate => candidate.Pixels).ThenBy(candidate => candidate.Priority).First();
            return new(best.Texture, best.Mask, icon);
        }
        if (icon != null) return new(icon, null, icon);

        throw new FileNotFoundException(
            $"Could not resolve a DF, Diffuse, or Albedo texture for spray '{sprayData.GetPathName()}'.");
    }

    public static UTexture2D? FallbackIcon(UObject uiAsset)
    {
        foreach (var propertyName in new[] { "FullTransparentIcon", "fullTransparentIcon", "DisplayIcon" })
            if (uiAsset.TryGetValue(out UTexture2D? texture, propertyName) && texture is not null)
                return texture;
        return null;
    }

    private static IEnumerable<(UTexture2D Texture, UTexture2D? Mask, int Priority)> FindDiffuseTextures(
        UMaterialInstanceConstant material)
    {
        var visited = new HashSet<UMaterialInstanceConstant>();
        while (visited.Add(material))
        {
            var mask = material.TextureParameterValues
                .Where(p => p.Name.Equals("AEM", StringComparison.OrdinalIgnoreCase))
                .Select(p => p.ParameterValue?.Load()).OfType<UTexture2D>().FirstOrDefault();
            var textures = material.TextureParameterValues
                .OrderBy(parameter => parameter.Name.Equals("DF", StringComparison.OrdinalIgnoreCase) ? 0 :
                    parameter.Name.Equals("Diffuse", StringComparison.OrdinalIgnoreCase) ? 1 :
                    parameter.Name.Equals("Albedo", StringComparison.OrdinalIgnoreCase) ? 2 : 3)
                .Where(parameter =>
                    parameter.Name.Equals("DF", StringComparison.OrdinalIgnoreCase) ||
                    parameter.Name.Equals("Diffuse", StringComparison.OrdinalIgnoreCase) ||
                    parameter.Name.Equals("Albedo", StringComparison.OrdinalIgnoreCase));
            foreach (var parameter in textures)
                if (parameter.ParameterValue?.Load() is UTexture2D texture)
                    yield return (texture, mask, parameter.Name.Equals("DF", StringComparison.OrdinalIgnoreCase) ? 0 :
                        parameter.Name.Equals("Diffuse", StringComparison.OrdinalIgnoreCase) ? 1 : 2);

            // A parent material can contain a larger, unrelated default spray.
            if (textures.Any()) yield break;
            if (material.Parent?.Load() is not UMaterialInstanceConstant parent)
                break;
            material = parent;
        }
    }
}
