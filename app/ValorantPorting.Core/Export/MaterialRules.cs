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


namespace ValorantPorting.Core.Export;

/// <summary>How material parameters and texture names are read: which texture is the colour map of a
/// surface, which ones are overlays, which parts show nothing at rest.</summary>
public static class MaterialRules
{
    // Mesh materials only. Spray exports have their own decal and mask resolver.
    private static string TextureKey(string name) => Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]", "");

    private static bool Overlay(string key) => key.Contains("decal") || key.Contains("overlay") ||
        key.Contains("secondary") || key.Contains("backgrounddiffuse") || key.Contains("bgdiffuse");

    // Stickers are often a mesh section of their own whose material is named after decals. Its
    // decal textures are then its own maps, not an overlay to keep off another surface.
    public static bool IsDecalSurface(string? material) => material != null && Overlay(TextureKey(material));

    // Parts with nothing to show: the empty transparent material skins use to remove a part, and
    // effect shells that only appear when the weapon is equipped (an effect material whose _Appear
    // is 0 and that has no color map), which would otherwise cover the whole model.
    public static bool IsHiddenAtRest(ExportMaterial material)
    {
        var parent = material.ParentName ?? "";
        if (material.Textures.Count == 0 && parent.Contains("Cheap_Transparent", StringComparison.OrdinalIgnoreCase)) return true;
        return (parent + material.MaterialName).Contains("VFX", StringComparison.OrdinalIgnoreCase) &&
               material.Scalars.Any(s => s.Name.Trim('_').Equals("Appear", StringComparison.OrdinalIgnoreCase) && s.Value == 0) &&
               !material.Textures.Any(t => t.Name.Contains("Albedo", StringComparison.OrdinalIgnoreCase) || t.Name.Contains("Diffuse", StringComparison.OrdinalIgnoreCase));
    }

    // On a sticker surface "Decal Texture" and "Decal NM" are its own diffuse and normal maps.
    private static string ParameterKey(string parameter, bool decalSurface) =>
        decalSurface ? TextureKey(parameter).Replace("decal", "") : TextureKey(parameter);

    internal static bool IsOverlay(string parameter, string path, bool decalSurface = false) =>
        Overlay(ParameterKey(parameter, decalSurface)) || (!decalSurface && Overlay(TextureKey(Path.GetFileNameWithoutExtension(path))));

    // The role ends a texture name, before any copy number such as _DF_2.
    internal static string RoleSuffix(string name) =>
        name.Split('_', StringSplitOptions.RemoveEmptyEntries).LastOrDefault(part => !part.All(char.IsDigit)) ?? "";

    public static bool IsPrimaryDiffuse(string parameter, string path, bool decalSurface = false)
    {
        if (string.IsNullOrWhiteSpace(path) || IsOverlay(parameter, path, decalSurface)) return false;
        var key = ParameterKey(parameter, decalSurface);
        // the coin buddies' sticker only has its season logo, white on black
        if (decalSurface && key is "texture" or "seasonlogo") return true;
        var stem = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        if (key.Contains("detail") || stem.Contains("detail")) return false;
        if (key is "diffuse" or "diffusea" or "albedo" or "basecolor" or "d" or "df" or "bc" or
            "basecolormap" or "basecolortexture" or "diffusetexture" or "diffusemap" or
            "albedotexture" or "albedomap" or "diffusetexturewithalphamask") return true;
        return !Regex.IsMatch(key, "diffuse|albedo|color|normal|mask|opacity|rough|metal|emiss|specular") &&
            RoleSuffix(stem) is "d" or "df" or "bc" or "basecolor" or "diffuse" or "albedo";
    }
}
