using System.Collections.Generic;

namespace ValorantPorting.Core.Export;

/// <summary>One asset sent to Blender: what the add-on imports and where the exported files are.</summary>
public class ExportData
{
    public required string Name;
    public List<ExportPart> Parts = new();
    public required string Type;
    public string? AnimationPath;
    public int? PoseFrame;
    public string? MapPath; // maps only: .usda stage holding the selected parts, relative to AssetsRoot
    public List<string>? MapParts; // maps only: optional parts included (Background, Effects)
    public string? MapMaterials; // maps only: .json manifest of the resolved materials, relative to AssetsRoot
    public string? SprayPath; // sprays only: transparent PNG texture, relative to AssetsRoot
}
