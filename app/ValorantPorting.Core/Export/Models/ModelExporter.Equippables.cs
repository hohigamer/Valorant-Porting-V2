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

// Gun buddies, ability props and flexes.
public sealed partial class ModelExporter
{
    public void GunBuddy(List<ExportPart> exportParts, UObject asset)
    {
        // regional variants of a buddy keep the charm of a parent blueprint and only change its materials
        var type = asset.Class?.Load() as UBlueprintGeneratedClass;
        var charm = type is null ? asset.GetOrDefault<UObject?>("Charm") : Inherited<UObject>(type, "Charm");
        var index = charm switch
        {
            UStaticMesh staticMesh => SMesh(staticMesh, exportParts),
            USkeletalMesh skeletalMesh => Mesh(skeletalMesh, exportParts),
            _ => -1
        };
        if (index >= 0 && type is not null)
            OverrideMaterials(InheritedList(type, "Material Overrides"), exportParts[index], exportParts[index].OverrideMaterials);
    }

    public static List<UObject> AbilityMeshComponents(UObject equippable)
    {
        foreach (var propertyName in new[] { "Mesh3P", "Mesh1P" })
        {
            if (equippable.TryGetValue(out UObject component, propertyName) && HasAbilityMesh(component))
                return new List<UObject> { component };
        }

        if (equippable.TryGetValue(out UObject[]? components, "Meshes") && components is not null)
            return components.Where(HasAbilityMesh).ToList();

        return new List<UObject>();
    }

    private static bool HasAbilityMesh(UObject component) =>
        component is USkeletalMesh or UStaticMesh ||
        component.TryGetValue(out USkeletalMesh? _, "SkeletalMesh") ||
        component.TryGetValue(out UStaticMesh? _, "StaticMesh");

    /// <summary>
    /// The meshes a flex holds. Older flexes set them on the equippable's mesh components like an
    /// ability; newer ones leave those empty and name them on a Totem_CosmeticComponent, or attach
    /// one mesh per hand.
    /// </summary>
    public static List<UObject> FlexMeshes(UObject totem)
    {
        foreach (var propertyName in new[] { "Mesh1P", "Mesh3P" })
            if (totem.TryGetValue(out UObject component, propertyName) && HasAbilityMesh(component))
                return new List<UObject> { component };

        var meshes = new List<UObject>();
        foreach (var export in totem.Owner?.GetExports() ?? Enumerable.Empty<UObject>())
        {
            if (export.Class?.Name.Text.StartsWith("Totem_CosmeticComponent_", StringComparison.Ordinal) != true ||
                export.Class.Load() is not UBlueprintGeneratedClass cosmeticClass ||
                cosmeticClass.ClassDefaultObject.Load() is not { } cosmetic)
                continue;

            if (CosmeticMesh(cosmetic) is { } mesh) return new List<UObject> { mesh };
            if (cosmetic.TryGetValue(out UScriptMap hands, "Ares Totem Mesh Attachment Component Map"))
                foreach (var hand in hands.Properties.Values)
                    if (hand?.GetValue<UBlueprintGeneratedClass>()?.ClassDefaultObject.Load() is { } attachment &&
                        CosmeticMesh(attachment) is { } handMesh)
                        meshes.Add(handMesh);
            if (meshes.Count > 0) break;
        }
        return meshes;
    }

    // the first-person mesh carries the full materials; some flexes only have a third-person one
    private static USkeletalMesh? CosmeticMesh(UObject cosmetic) =>
        new[] { "1P Mesh", "3p Mesh" }.Select(name => cosmetic.TryGetValue(out USkeletalMesh? mesh, name) ? mesh : null)
            .FirstOrDefault(mesh => mesh is not null);

    public void AbilityProp(List<ExportPart> exportParts, UObject equippable) =>
        MeshComponents(exportParts, AbilityMeshComponents(equippable));

    public void Flex(List<ExportPart> exportParts, UObject totem) =>
        MeshComponents(exportParts, FlexMeshes(totem));

    private void MeshComponents(List<ExportPart> exportParts, List<UObject> components)
    {
        foreach (var component in components)
        {
            if (component is USkeletalMesh skeletalMesh)
            {
                var partIndex = Mesh(skeletalMesh, exportParts);
                if (partIndex >= 0) ApplyAbilityMaterialOverrides(component, exportParts[partIndex]);
            }
            else if (component is UStaticMesh staticMesh)
            {
                var partIndex = SMesh(staticMesh, exportParts);
                if (partIndex >= 0) ApplyAbilityMaterialOverrides(component, exportParts[partIndex]);
            }
            else if (component.TryGetValue(out USkeletalMesh? skeletalComponentMesh, "SkeletalMesh"))
            {
                var partIndex = Mesh(skeletalComponentMesh, exportParts);
                if (partIndex >= 0) ApplyAbilityMaterialOverrides(component, exportParts[partIndex]);
            }
            else if (component.TryGetValue(out UStaticMesh? staticComponentMesh, "StaticMesh"))
            {
                var partIndex = SMesh(staticComponentMesh, exportParts);
                if (partIndex >= 0) ApplyAbilityMaterialOverrides(component, exportParts[partIndex]);
            }
        }
    }

    private void ApplyAbilityMaterialOverrides(UObject component, ExportPart part)
    {
        foreach (var propertyName in new[] { "MaterialOverrides", "OverrideMaterials" })
        {
            if (!component.TryGetValue(out UMaterialInstanceConstant[]? overrides, propertyName) ||
                overrides is not { Length: > 0 })
                continue;
            OverrideMaterials(overrides, part, part.OverrideMaterials);
            return;
        }
    }
}
