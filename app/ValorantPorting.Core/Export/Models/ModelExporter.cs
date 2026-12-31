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
using ValorantPorting.Core.Contracts;
using ValorantPorting.Core.Diagnostics;
using ValorantPorting.Core.Localization;
using ValorantPorting.Core.Models;
using static ValorantPorting.Core.Export.MaterialRules;

namespace ValorantPorting.Core.Export;

/// <summary>Assembles the parts of a model export (meshes, materials and their overrides) and queues the files
/// they reference. One export runs at a time; <see cref="BeginExport"/> captures its asset.</summary>
public sealed partial class ModelExporter(IGameFiles game, ExportFiles files, Func<bool> importAgentTools)
{
    // Main data asset of the export in progress, captured when it starts so that clicking
    // another item in the UI meanwhile cannot mix two assets. Exports never run concurrently.
    private UObject MainAsset = null!;
    private EAssetType CurrentAssetType;
    // Skin level to export, from 1; 0 exports the highest level.
    private int MaxLevel;

    public void BeginExport(UObject mainAsset, EAssetType assetType, int level = 0)
    {
        MainAsset = mainAsset;
        CurrentAssetType = assetType;
        MaxLevel = level;
    }

    public int Mesh(USkeletalMesh? skeletalMesh, List<ExportPart> exportParts)
    {
        if (skeletalMesh is null) return -1;
        if (!MeshDtos.TryConvert(skeletalMesh, EMeshQuality.Highest, out var convertedMesh)) return -1;
        if (convertedMesh.LODs.Count <= 0) return -1;

        var sections = convertedMesh.LODs[0].Sections;
        var exportPart = new ExportPart
        {
            SectionMaterials = sections.Select(section => section.MaterialIndex).ToArray(),
            MeshMaterials = skeletalMesh.SkeletalMaterials.Select(slot => slot.MaterialInterface?.Name ?? "").ToArray(),
            MeshPath = skeletalMesh.GetPathName(),
            MeshName = skeletalMesh.Name + "_LOD0.ao"
        };
        files.Save(skeletalMesh);

        for (var idx = 0; idx < sections.Length; idx++)
        {
            var section = sections[idx];

            if (convertedMesh.GetMaterial(section)?.Material is not { } materialIndex || !materialIndex.TryLoad(out var material)) continue;

            var exportMaterial = new ExportMaterial
            {
                MaterialName = material.Name,
                SlotIndex = idx
            };

            if (material is UMaterialInstanceConstant materialInstance)
            {
                var (textures, scalars, vectors) = MaterialParameters(materialInstance);
                exportMaterial.Textures = textures;
                exportMaterial.Scalars = scalars;
                exportMaterial.Vectors = vectors;
                if (materialInstance.Parent != null)
                    exportMaterial.ParentName = materialInstance.Parent.Name;
            }

            exportPart.Materials.Add(exportMaterial);
        }

        exportParts.Add(exportPart);
        return exportParts.Count - 1;
    }

    public int SMesh(UStaticMesh? staticMesh, List<ExportPart> exportParts)
    {
        if (staticMesh is null) return -1;
        if (!MeshDtos.TryConvert(staticMesh, EMeshQuality.Highest, out var convertedMesh)) return -1;
        if (convertedMesh.LODs.Count <= 0) return -1;
        var sections = convertedMesh.LODs[0].Sections;
        var exportPart = new ExportPart
        {
            SectionMaterials = sections.Select(section => section.MaterialIndex).ToArray(),
            MeshMaterials = staticMesh.StaticMaterials.Select(slot => slot.MaterialInterface?.Name ?? "").ToArray(),
            MeshPath = staticMesh.GetPathName(),
            MeshName = staticMesh.Name + "_LOD0.mo"
        };
        files.Save(staticMesh);

        for (var idx = 0; idx < sections.Length; idx++)
        {
            var section = sections[idx];


            if (convertedMesh.GetMaterial(section)?.Material is not { } materialIndex || !materialIndex.TryLoad(out var material)) continue;

            var exportMaterial = new ExportMaterial
            {
                MaterialName = material.Name,
                SlotIndex = idx
            };

            if (material is UMaterialInstanceConstant materialInstance)
            {
                var (textures, scalars, vectors) = MaterialParameters(materialInstance);
                exportMaterial.Textures = textures;
                exportMaterial.Scalars = scalars;
                exportMaterial.Vectors = vectors;
                if(materialInstance.Parent != null)
                    exportMaterial.ParentName = materialInstance.Parent.Name;
            }

            if (CurrentAssetType == EAssetType.Prop) PropBaseMaterial(material, exportMaterial);
            exportPart.Materials.Add(exportMaterial);
        }

        exportParts.Add(exportPart);
        return exportParts.Count - 1;
    }

    private void PropBaseMaterial(UObject source, ExportMaterial output)
    {
        var seen = new HashSet<UObject>();
        var current = source;
        while (current is UMaterialInstanceConstant instance && seen.Add(current) &&
               instance.Parent?.Load() is {} parent) current = parent;
        if (current is not UMaterial root) return;
        output.BlendMode = root.BlendMode.ToString();
        var diffuseOnly = output.Textures.Count != 0;
        var decals = IsDecalSurface(output.MaterialName);
        if (output.Textures.Any(t => IsPrimaryDiffuse(t.Name, t.Value, decals))) return;
        foreach (var reference in root.ReferencedTextures)
        {
            if (reference?.Load() is not UTexture2D texture) continue;
            var role = RoleSuffix(texture.Name).ToUpperInvariant() switch
            {
                "DF" or "D" or "BC" or "BASECOLOR" or "ALBEDO" or "DIFFUSE" => "Diffuse",
                "NM" or "N" or "NORMAL" => "Normal",
                "MRA" or "MRAE" => "MRA",
                "ORM" => "ORM",
                "ALPHA" or "OPACITY" or "MASK" => "Opacity",
                _ => null
            };
            if (role == null || (diffuseOnly && role != "Diffuse") || IsOverlay(role, texture.Name, decals)) continue;
            if (role != "Diffuse" && output.Textures.Any(t => t.Name == role)) continue;
            output.Textures.Add(new TextureParameter(role, texture.GetPathName()));
            files.Save(texture);
        }
    }

    /// <summary>Applies overrides numbered like the mesh's material array to the sections that use each material.</summary>
    public void OverrideMaterials(UMaterialInstanceConstant[]? overrides, ExportPart part, List<ExportMaterial> exportMaterials)
    {
        if (overrides is null) return;
        for (var i = 0; i < overrides.Length; i++)
            if (overrides[i] is { } material) OverrideMaterial(material, i, part, exportMaterials);
    }

    /// <summary>Applies overrides made for another mesh, here the gun body, to the materials this part shares with it.</summary>
    private void OverrideMaterialsByName(UMaterialInstanceConstant[] overrides, string[] sourceMaterials, ExportPart part,
        List<ExportMaterial> exportMaterials)
    {
        for (var index = 0; index < part.MeshMaterials.Length; index++)
        {
            var source = Array.FindIndex(sourceMaterials, name => name.Length > 0 && name == part.MeshMaterials[index]);
            if (source >= 0 && source < overrides.Length && overrides[source] is { } material)
                OverrideMaterial(material, index, part, exportMaterials);
        }
    }

    private void OverrideMaterial(UMaterialInstanceConstant material, int materialIndex, ExportPart part, List<ExportMaterial> exportMaterials)
    {
        try
        {
            var swapPath = material.GetOrDefault<FSoftObjectPath>("MaterialToSwap").AssetPathName.PlainText;
            var exportMaterial = new ExportMaterial
            {
                MaterialName = material.Name,
                MaterialNameToSwap = string.IsNullOrEmpty(swapPath) ? string.Empty : swapPath.SubstringAfterLast(".")
            };
            var (textures, scalars, vectors) = MaterialParameters(material);
            exportMaterial.Textures = textures;
            exportMaterial.Scalars = scalars;
            exportMaterial.Vectors = vectors;
            if (material.Parent != null)
                exportMaterial.ParentName = material.Parent.Name;

            for (var section = 0; section < part.SectionMaterials.Length; section++)
                if (part.SectionMaterials[section] == materialIndex)
                    exportMaterials.Add(exportMaterial with { SlotIndex = section });
        }
        catch (Exception ex)
        {
            AppLog.Warning($"Skipped a material override due to an error: {ex.Message}");
        }
    }

    public (List<TextureParameter>, List<ScalarParameter>, List<VectorParameter>) MaterialParameters(UMaterialInstanceConstant materialInstance)
    {
        var textures = new List<TextureParameter>();
        var scalars = new List<ScalarParameter>();
        var vectors = new List<VectorParameter>();
        
        ParentMaterialInstanceParameters(materialInstance, textures, scalars, vectors);
        return (textures, scalars, vectors);
    }

    public void ParentMaterialInstanceParameters(UMaterialInstanceConstant materialInstance, List<TextureParameter> textures, List<ScalarParameter> scalars, List<VectorParameter> vectors, bool? decalSurface = null)
    {
        if (materialInstance == null) return;
        var decals = decalSurface ?? IsDecalSurface(materialInstance.Name);
        foreach (var parameter in materialInstance.TextureParameterValues)
        {
            if (parameter == null) continue;
            if (parameter.ParameterValue is not { } value || !value.TryLoad<UTexture2D>(out var texture)) continue;
            var name = parameter.ParameterInfo.Name.PlainText;
            if (IsOverlay(name, texture.Name, decals)) continue;
            var path = texture.GetPathName();
            // Keep inherited diffuse candidates behind the child. Blender can reject
            // missing files and black placeholders only after decoding the pixels.
            if (textures.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                (x.Value == path || !IsPrimaryDiffuse(name, path, decals)))) continue;
            textures.Add(new TextureParameter(name, path));
            files.Save(texture);
        }

        foreach (var parameter in materialInstance.ScalarParameterValues)
        {
            if (parameter == null) continue;
            if (scalars.Any(x => x.Name.Equals(parameter.Name))) continue;
            scalars.Add(new ScalarParameter(parameter.ParameterInfo.Name.PlainText, parameter.ParameterValue));
        }

        foreach (var parameter in materialInstance.VectorParameterValues)
        {
            if (parameter == null) continue;
            if (parameter.ParameterValue is null) continue;
            if (vectors.Any(x => x.Name.Equals(parameter.Name))) continue;
            vectors.Add(new VectorParameter(parameter.ParameterInfo?.Name.PlainText ?? parameter.Name, parameter.ParameterValue.Value));
        }

        if (materialInstance.Parent?.Load() is UMaterialInstanceConstant parent)
            ParentMaterialInstanceParameters(parent, textures, scalars, vectors, decals);
    }
}
