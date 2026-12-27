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

// Agents: the detailed body, the first-person arms and the agent's tools.
public sealed partial class ModelExporter
{
    private void AddFullCharacter(UObject asset, List<ExportPart> parts)
    {
        foreach (var mesh in CharacterMeshes.Resolve(game, MainAsset, asset))
        {
            files.JobToken.Value.ThrowIfCancellationRequested();
            var index = Mesh(mesh, parts);
            if (index < 0) continue;
            if (mesh.TryGetValue(out UMaterialInstanceConstant[] overrides, "MaterialOverrides"))
                OverrideMaterials(overrides, parts[index], parts[index].OverrideMaterials);
            var count = CharacterMeshes.FaceCount(mesh);
            AppLog.Information($"Selected {mesh.Name} · {mesh.ReferenceSkeleton.FinalRefBoneInfo.Length} bones · {count} facial joints");
            if (count < 50)
                AppLog.Warning($"{mesh.Name} has a limited facial hierarchy. Keeping all available bones.");
            return;
        }
        throw new InvalidDataException(LocalizationManager.Get("ErrNoBodyMesh"));
    }

    public void Character(List<ExportPart> exportParts, UObject asset,
        ECharacterPerspective perspective)
    {
        var components = new List<UObject>();
        //1P Mesh
        if (perspective is ECharacterPerspective.Both or ECharacterPerspective.FirstPerson)
        {
            if (asset.TryGetValue(out UObject meshOverlay1P, "MeshOverlay1P") &&
                meshOverlay1P.Properties.Count >= 2)
            {
                components.Add(meshOverlay1P);
            }
            else if (asset.TryGetValue(out UObject mesh1P, "Mesh1P"))
            {
                components.Add(mesh1P);
            }
        }
        if (perspective is ECharacterPerspective.Both or ECharacterPerspective.ThirdPerson)
            AddFullCharacter(asset, exportParts);

        if (importAgentTools())
        {
            foreach (var propertyName in new[] { "AbilityMesh", "AbilityToolMesh", "GadgetMesh",
                         "SignatureMesh", "WeaponMesh", "UtilityMesh", "DeviceMesh" })
            {
                if (asset.TryGetValue(out UObject toolMesh, propertyName))
                    components.Add(toolMesh);
            }
        }
        foreach (var component in components)
        {
            if (component.TryGetValue(out USkeletalMesh skelMesh, "SkeletalMesh"))
            {
                var partIndex = Mesh(skelMesh, exportParts);
                if (partIndex < 0) continue;
                if (skelMesh.TryGetValue(out UMaterialInstanceConstant[] materialOverrides, "MaterialOverrides"))
                    OverrideMaterials(materialOverrides, exportParts[partIndex], exportParts[partIndex].OverrideMaterials);
            }
        }
    }
}
