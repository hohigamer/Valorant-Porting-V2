using System.Collections.Generic;
using CUE4Parse.UE4.Objects.Core.Math;

namespace ValorantPorting.Core.Export;

public class ExportPart
{
    public List<ExportAttatchment> Attatchments = new();
    public List<ExportMaterial> Materials = new();
    public required string MeshName;
    public required string MeshPath;
    public List<ExportMaterial> OverrideMaterials = new();
    public string? Part;
    public List<ExportMaterial> StyleMaterials = new();
    // Material array index of each mesh section, and the material names of that array.
    // Overrides follow the array; Blender and the preview number slots by section.
    [Newtonsoft.Json.JsonIgnore] public int[] SectionMaterials = [];
    [Newtonsoft.Json.JsonIgnore] public string[] MeshMaterials = [];
}

public record ExportMaterial
{
    public string? BlendMode;
    public required string MaterialName;
    public string? MaterialNameToSwap;
    public string? ParentName;
    public List<ScalarParameter> Scalars = new();
    public int SlotIndex;
    public List<TextureParameter> Textures = new();
    public List<VectorParameter> Vectors = new();
}

public record ExportAttatchment
{
    public required string AttatchmentName;
    public required string BoneName;
    public FVector Offset;
    public FRotator Rotation;
}

public record TextureParameter(string Name, string Value);

public record ScalarParameter(string Name, float Value);

public record VectorParameter(string Name, FLinearColor Value);