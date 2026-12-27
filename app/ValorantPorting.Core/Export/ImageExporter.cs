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

/// <summary>Writes the images of sprays and player cards as PNG files.</summary>
public sealed class ImageExporter(ExportFiles files)
{
    public Task<string> ExportSprayTexture(UObject sprayData) => Task.Run(() =>
    {
        var source = SprayTexture.Resolve(sprayData);
        using var bitmap = source.Decode();
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        // Keep the composited file separate from the raw diffuse and previously cached exports.
        var path = files.GetExportPath(source.Color, "rgba.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        try
        {
            using (var output = File.Create(temp)) png.SaveTo(output);
            files.JobToken.Value.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
        return path;
    }, files.JobToken.Value);

    /// <summary>Writes a player card artwork as a PNG file, once, and returns its path.</summary>
    public Task<string> ExportCardArt(UObject card, string property) => Task.Run(() =>
    {
        var texture = CardArt.Get(card, property) ?? throw new InvalidDataException(LocalizationManager.Format("ErrCardArt", property));
        var path = files.GetExportPath(texture, "png");
        if (File.Exists(path)) return path;
        using var bitmap = TextureReader.Decode(texture)?.ToSkBitmap() ?? throw new InvalidDataException(LocalizationManager.Format("ErrDecodeTexture", texture.Name));
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = File.Create(temp)) png.SaveTo(output);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
        return path;
    });
}
