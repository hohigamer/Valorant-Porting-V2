using System;
using System.IO;
using ValorantPorting.AppUtils;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.Features.Files;

public enum FileKind { All, Texture, Mesh, Scene, Animation, Other }

public sealed record FileKindChip(FileKind Kind, string Label, int Count);

public sealed record ExportFileItem(string Name, string RelativePath, string FullPath, long Bytes, DateTime Modified)
{
    public FileKind Kind { get; } = Path.GetExtension(Name).ToLowerInvariant() switch
    {
        ".png" or ".tga" or ".dds" or ".hdr" => FileKind.Texture,
        ".psk" or ".pskx" or ".uemodel" or ".glb" or ".gltf" or ".fbx" or ".obj" => FileKind.Mesh,
        ".usd" or ".usda" or ".usdc" or ".usdz" => FileKind.Scene,
        ".psa" or ".ueanim" => FileKind.Animation,
        _ => FileKind.Other
    };
    public IconKind Icon => Kind switch
    {
        FileKind.Texture => IconKind.Palette,
        FileKind.Mesh => IconKind.Prop,
        FileKind.Scene => IconKind.Map,
        FileKind.Animation => IconKind.Animation,
        _ => IconKind.Files
    };
    public bool IsImage => Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
    public string Title => Path.GetFileNameWithoutExtension(Name);
    public string Extension => Path.GetExtension(Name).TrimStart('.').ToUpperInvariant();
    public string KindLabel => LocalizationManager.Get("FileKind" + Kind);
    /// <summary>The game folder the file came from, without the ShooterGame/Content prefix every export shares.</summary>
    public string Location
    {
        get
        {
            var folder = Path.GetDirectoryName(RelativePath)?.Replace('\\', '/') ?? "";
            foreach (var prefix in new[] { "ShooterGame/Content/", "ShooterGame/Content", "ShooterGame/" })
                if (folder.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { folder = folder[prefix.Length..]; break; }
            return folder.Length == 0 ? "/" : folder.Replace("/", "  /  ");
        }
    }
    public string Size => Format(Bytes);
    public string Date => Modified.ToString("g", System.Globalization.CultureInfo.CurrentCulture);
    public static string Format(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024d:N0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1048576d:N1} MB",
        _ => $"{bytes / 1073741824d:N2} GB"
    };
}
