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

// Weapons and melees: skin levels, chromas, magazine, attachments and hand pieces.
public sealed partial class ModelExporter
{
    /// <summary>Levels of a weapon skin that change its model or materials, numbered from 1.
    /// The others only add effects, animations or sounds, which are not exported.</summary>
    public static int[] VisualLevels(UObject mainAsset)
    {
        if (!mainAsset.TryGetValue(out UBlueprintGeneratedClass[] levels, "Levels") || levels.Length < 2) return [];
        var visual = new List<int> { 1 };
        for (var i = 1; i < levels.Length; i++)
        {
            try
            {
                if (levels[i]?.ClassDefaultObject?.Load() is not { } level ||
                    !level.TryGetValue(out UBlueprintGeneratedClass attachment, "SkinAttachment") ||
                    attachment?.ClassDefaultObject?.Load() is not { } ready) continue;
                if (ready.TryGetValue(out USkeletalMesh _, "Weapon 1P Cosmetic", "Weapon 1P", "NewMesh") ||
                    ready.TryGetValue(out UMaterialInstanceConstant[] _, "1p MaterialOverrides", "1pMagazine MaterialOverrides") ||
                    ready.TryGetValue(out UStaticMesh _, "Magazine 1P", "SpeedLoader"))
                    visual.Add(i + 1);
            }
            catch (Exception ex) { Serilog.Log.Debug(ex, "Skipped a skin level"); }
        }
        return visual.Count > 1 ? visual.ToArray() : [];
    }

    public void Weapon(List<ExportPart> exportParts, UObject? style)
    {
        var levelTuple = GetHighestLevel();
        var handledStyle = style != null ? HandleStyle(style) : null;
        // a melee held in both hands, such as Golem's staff and sword, can clear the main mesh and
        // attach a mesh per hand instead
        if (levelTuple.Item7 && levelTuple.Item6 is { } hands && HandMeshes(exportParts, hands, handledStyle)) return;

        //gun mesh (falls back to the base gun mesh when no level overrides it)
        var gunIndex = Mesh(levelTuple.Item1 ?? GetBaseWeapon(), exportParts);
        if (gunIndex < 0)
        {
            AppLog.Warning("The weapon body mesh could not be exported.");
            return;
        }
        var gunPart = exportParts[gunIndex];
        OverrideMaterials(levelTuple.Item2, gunPart, gunPart.OverrideMaterials);

        // A chroma lists the materials of the first-person mesh exported here, and of the simpler
        // third-person one, which gives several parts the same material. A few chromas only have the latter.
        var styleGunMaterials = FirstList(handledStyle, "MaterialOverrides", "3p Material Overrides");
        OverrideMaterials(styleGunMaterials, gunPart, gunPart.StyleMaterials);

        // a cosmetic follows the gun's root, where the gun itself is placed. Flat ones, such as the
        // Aquarium fish, are only a carrier for what the game adds, left out.
        if (levelTuple.Item5 is { } cosmetic && cosmetic.ImportedBounds.BoxExtent is var extent &&
            Math.Min(extent.X, Math.Min(extent.Y, extent.Z)) > 0.01f &&
            Mesh(cosmetic, exportParts) is var cosmeticIndex and >= 0)
            OverrideMaterialsByName(styleGunMaterials, gunPart.MeshMaterials, exportParts[cosmeticIndex], exportParts[cosmeticIndex].StyleMaterials);

        //mag mesh
        var magIndex = SMesh(levelTuple.Item4 ?? GetMagMesh(), exportParts);
        if (magIndex >= 0)
        {
            var magPart = exportParts[magIndex];
            OverrideMaterials(levelTuple.Item3, magPart, magPart.OverrideMaterials);

            // Older chromas leave the magazine out: it then takes the chroma of the gun materials it shares.
            var magOverrides = FirstList(handledStyle, "1pMagazine MaterialOverrides", "3pMagazineMaterial Overrides");
            if (magOverrides.Length > 0)
                OverrideMaterials(magOverrides, magPart, magPart.StyleMaterials);
            else
                OverrideMaterialsByName(styleGunMaterials, gunPart.MeshMaterials, magPart, magPart.StyleMaterials);

            //attach mag to gun body
            gunPart.Attatchments.Add(new ExportAttatchment
            {
                BoneName = "Magazine_Main",
                AttatchmentName = magPart.MeshName
            });
        }

        // the scope and the muzzle the gun carries, in the skin's version
        foreach (var (bone, attachmentClass, original) in Attachments())
        {
            if (attachmentClass.ClassDefaultObject.Load() is not { } attachment ||
                Inherited<USkeletalMesh>(attachmentClass, "1pReflexMesh", "1p Mesh") is not { } attachmentMesh ||
                // some skins hide a muzzle with an empty first-person mesh
                attachmentMesh.ImportedBounds.BoxExtent.Size() < 0.01f)
                continue;
            var attachmentIndex = Mesh(attachmentMesh, exportParts);
            if (attachmentIndex < 0) continue;
            var attachmentPart = exportParts[attachmentIndex];
            gunPart.Attatchments.Add(new ExportAttatchment
            {
                BoneName = bone,
                AttatchmentName = attachmentPart.MeshName
            });
            // skin attachments often inherit their materials from a parent blueprint, like their mesh
            var own = InheritedList(attachmentClass, AttachmentMaterials);
            // a few first-person meshes reference a material missing from the game files
            if (own.Length == 0 && attachmentPart.Materials.Count < attachmentPart.SectionMaterials.Length)
                own = InheritedList(attachmentClass, "3pMaterialOverrides", "3p MaterialOverrides");
            OverrideMaterials(own, attachmentPart, attachmentPart.OverrideMaterials);

            if (style != null)
            {
                if (GetStyleAttatchmentMats(style, attachmentClass.GetPathName(), original.GetPathName()) is { } styleAttachmentMats)
                    OverrideMaterials(styleAttachmentMats, attachmentPart, attachmentPart.StyleMaterials);
                // some chromas only list the gun: the attachment takes the chroma of the materials it shares with it
                else
                    OverrideMaterialsByName(styleGunMaterials, gunPart.MeshMaterials, attachmentPart, attachmentPart.StyleMaterials);
            }
        }

        // the piece held in the other hand, such as the Ninja kunai's
        if (levelTuple.Item6 is { } offhand) HandMeshes(exportParts, offhand, handledStyle);
    }

    // Each hand's mesh, in the chroma's materials for that hand.
    private bool HandMeshes(List<ExportPart> exportParts, UScriptMap hands, UObject? chroma)
    {
        var exported = false;
        foreach (var (slot, value) in hands.Properties)
        {
            if (value?.GetValue<UBlueprintGeneratedClass>() is not { } handClass ||
                Inherited<USkeletalMesh>(handClass, "1P Mesh", "3P Mesh", "3p Mesh") is not { } handMesh)
                continue;
            var handIndex = Mesh(handMesh, exportParts);
            if (handIndex < 0) continue;
            exported = true;
            var handPart = exportParts[handIndex];
            if (chroma != null && HandMaterials(chroma, slot?.GenericValue?.ToString()) is { Length: > 0 } handMaterials)
                OverrideMaterials(handMaterials, handPart, handPart.StyleMaterials);
        }
        return exported;
    }

    // The first value a blueprint class or one of its parents sets.
    private static T? Inherited<T>(UBlueprintGeneratedClass type, params string[] names) where T : class
    {
        for (UStruct? current = type; current is UBlueprintGeneratedClass blueprint; current = current.SuperStruct?.Load() as UStruct)
            if (blueprint.ClassDefaultObject.Load() is { } defaults && defaults.TryGetValue(out T value, names) && value != null)
                return value;
        return null;
    }

    /// <summary>The attachments the gun always carries, each in the skin's version when it has one,
    /// with the bone it hangs from. Guns without that list get the skin's attachments.</summary>
    private List<(string Bone, UBlueprintGeneratedClass Class, UBlueprintGeneratedClass Original)> Attachments()
    {
        var skin = new Dictionary<string, UBlueprintGeneratedClass>(StringComparer.OrdinalIgnoreCase);
        if (MainAsset.TryGetValue(out UScriptMap overrides, "AttachmentOverrides"))
            foreach (var (key, value) in overrides.Properties)
                if (key?.GenericValue is FSoftObjectPath original && value?.GenericValue is FSoftObjectPath replacement &&
                    replacement.TryLoad(out var loaded) && loaded is UBlueprintGeneratedClass replacementClass)
                    skin[original.ToString()] = replacementClass;

        string Bone(UBlueprintGeneratedClass type, string socket) =>
            socket.Contains("Reflex", StringComparison.OrdinalIgnoreCase) || Inherited<USkeletalMesh>(type, "1pReflexMesh") != null
                ? "Reflex"
                : Inherited<string>(type, "SocketName") ?? "Barrel";

        var attachments = new List<(string, UBlueprintGeneratedClass, UBlueprintGeneratedClass)>();
        if (MainAsset.TryGetValue(out UBlueprintGeneratedClass equippable, "Equippable") &&
            equippable?.ClassDefaultObject?.Load() is { } primary &&
            primary.TryGetValue(out UBlueprintGeneratedClass[] forced, "ForcedAttachments"))
        {
            foreach (var item in forced)
            {
                if (item?.ClassDefaultObject?.Load() is not { } data ||
                    !data.TryGetValue(out UBlueprintGeneratedClass original, "Attachment") || original == null)
                    continue;
                var socket = data.TryGetValue(out UObject socketAsset, "Socket") ? socketAsset?.Name ?? "" : "";
                var chosen = skin.GetValueOrDefault(original.GetPathName()) ?? original;
                attachments.Add((Bone(chosen, socket), chosen, original));
            }
            return attachments;
        }
        foreach (var chosen in skin.Values)
            attachments.Add((Bone(chosen, ""), chosen, chosen));
        return attachments;
    }

    private static UMaterialInstanceConstant[] InheritedList(UBlueprintGeneratedClass type, params string[] names)
    {
        // a blueprint stores only what it changes: the first class that sets one of the lists wins, even when it empties it
        for (UStruct? current = type; current is UBlueprintGeneratedClass blueprint; current = current.SuperStruct?.Load() as UStruct)
            if (blueprint.ClassDefaultObject.Load() is { } defaults && defaults.Properties.Any(p => names.Contains(p.Name.Text)))
                return FirstList(defaults, names);
        return [];
    }

    private static UMaterialInstanceConstant[] FirstList(UObject? source, params string[] names) =>
        names.Select(name => source?.GetOrDefault(name, Array.Empty<UMaterialInstanceConstant>()) ?? [])
            .FirstOrDefault(list => list.Length > 0) ?? [];

    public static UObject? HandleStyle(UObject style)
    {
        if (style is not UBlueprintGeneratedClass bpGnCast) return null;
        var styleClassDefaultObject = bpGnCast.ClassDefaultObject.Load();
        if (styleClassDefaultObject != null && styleClassDefaultObject.TryGetValue(out UBlueprintGeneratedClass attachmentOverrides, "EquippableSkinChroma"))
            return attachmentOverrides.ClassDefaultObject.Load();
        return null;
    }

    public Tuple<USkeletalMesh?, UMaterialInstanceConstant[], UMaterialInstanceConstant[], UStaticMesh?, USkeletalMesh?, UScriptMap?, bool>
        GetHighestLevel()
    {
        var mainAsset = MainAsset;
        // 
        USkeletalMesh? highestMeshUsed = null;
        UMaterialInstanceConstant[] highestWeapMaterialUsed = { };
        UMaterialInstanceConstant[] highestMagMaterialUsed = { };
        UStaticMesh? highestMagMeshUsed = null;
        USkeletalMesh? highestCosmeticUsed = null;
        UScriptMap? highestHandsUsed = null;
        var meshCleared = false;
        //
        if (!mainAsset.TryGetValue(out UBlueprintGeneratedClass[] levels, "Levels"))
            levels = Array.Empty<UBlueprintGeneratedClass>();
        // Each level only lists what it changes, so a level is the sum of it and the ones before.
        var count = MaxLevel > 0 ? Math.Min(MaxLevel, levels.Length) : levels.Length;
        for (var i = 0; i < count; i++)
        {
            var activeO = levels[i];
            var cdoLo = activeO?.ClassDefaultObject?.Load();
            UBlueprintGeneratedClass localUob;
            if (cdoLo != null && cdoLo.TryGetValue(out localUob, "SkinAttachment") &&
                localUob?.ClassDefaultObject?.Load() is { } ready)
            {
                ready.TryGetValue(out USkeletalMesh cosmeticMesh, "Weapon 1P Cosmetic");
                ready.TryGetValue(out USkeletalMesh actualWeaponMesh, "Weapon 1P");
                ready.TryGetValue(out USkeletalMesh newMesh, "NewMesh");

                // Default true = safe fallback (matches old baseline) if we can't read bone data at all.
                bool cosmeticLooksLikeAWeapon = true;

                // Real gun-mechanism bone names confirmed present on every tested weapon mesh
                // (Cyberknight, Revolver Lv2 Edge, Daedalus) and absent on the Aquarium2 fish mesh.
                // "Magazine_Main" (the original guess) never actually exists on any of these meshes -
                // that's why both attempt 2a and 2b failed no matter which way the default was flipped.
                string[] weaponIndicatorBones = { "Muzzle", "Mag_Holder", "Hammer", "Gun_Buddy", "Magazine_Extra" };

                if (cosmeticMesh?.ReferenceSkeleton?.FinalRefBoneInfo is { Length: > 0 } bones)
                    cosmeticLooksLikeAWeapon = bones.Any(bone =>
                        weaponIndicatorBones.Contains(bone.Name.Text, StringComparer.OrdinalIgnoreCase));

                // a cosmetic that is not a gun, such as the Alien radio, is added to the gun of this
                // level or of an earlier one
                var cosmeticIsWeapon = CurrentAssetType == EAssetType.Melee || cosmeticLooksLikeAWeapon;
                USkeletalMesh? localMeshUsed = cosmeticIsWeapon
                    ? (cosmeticMesh ?? actualWeaponMesh ?? newMesh)
                    : (actualWeaponMesh ?? newMesh);
                if (localMeshUsed != null) highestMeshUsed = localMeshUsed;
                // a level can also set the mesh to none, when its hands hold the meshes
                meshCleared = localMeshUsed == null && (meshCleared || ready.Properties.Any(p => p.Name.Text == "NewMesh"));
                if (cosmeticMesh != null) highestCosmeticUsed = cosmeticIsWeapon ? null : cosmeticMesh;
                ready.TryGetValue(out UMaterialInstanceConstant[] localMatUsed, "1p MaterialOverrides");
                if (localMatUsed != null) highestWeapMaterialUsed = localMatUsed;
                ready.TryGetValue(out UMaterialInstanceConstant[] magOverrides, "1pMagazine MaterialOverrides");
                if (magOverrides != null) highestMagMaterialUsed = magOverrides;
                // a revolver's SpeedLoader only shows while reloading
                ready.TryGetValue(out UStaticMesh magMesh, "Magazine 1P");
                if (magMesh != null) highestMagMeshUsed = magMesh;
                // melees held in both hands, such as Golem's staff and sword, attach one mesh per hand
                if (ready.TryGetValue(out UScriptMap hands, "Ares Equippable Mesh Attachment Component Map"))
                    highestHandsUsed = hands;
            }
        }

        return Tuple.Create(highestMeshUsed, highestWeapMaterialUsed, highestMagMaterialUsed, highestMagMeshUsed, highestCosmeticUsed, highestHandsUsed, meshCleared);
    }
    
    
    
    // The gun blueprint of the skin's weapon, then the ones it derives from: some guns, such as the
    // Outlaw, inherit their mesh components from a parent blueprint.
    private IEnumerable<UBlueprintGeneratedClass> GunClasses()
    {
        if (!MainAsset.TryGetValue(out UBlueprintGeneratedClass equippable, "Equippable") ||
            equippable?.ClassDefaultObject?.Load() is not { } primary ||
            !primary.TryGetValue(out UBlueprintGeneratedClass gun, "Equippable"))
            yield break;
        for (UStruct? current = gun; current is UBlueprintGeneratedClass blueprint; current = current.SuperStruct?.Load() as UStruct)
            yield return blueprint;
    }

    public USkeletalMesh? GetBaseWeapon()
    {
        foreach (var gun in GunClasses())
            if (gun.ClassDefaultObject?.Load() is { } defaults && defaults.TryGetValue(out UObject component, "Mesh1P") &&
                component.TryGetValue(out USkeletalMesh skeletalMesh, "SkeletalMesh"))
                return skeletalMesh;
        return null;
    }

    // The magazine is a component of the gun blueprint that its properties do not reference. The
    // secondary one is the speed loader, only shown while reloading.
    public UStaticMesh? GetMagMesh()
    {
        foreach (var gun in GunClasses())
        {
            var path = gun.GetPathName();
            foreach (var export in game.Provider.LoadPackage(path[..path.LastIndexOf('.')]).GetExports())
                if (export.Name.StartsWith("Magazine_1P", StringComparison.Ordinal) && export.GetOrDefault("bVisible", true) &&
                    export.TryGetValue(out UStaticMesh staticMesh, "StaticMesh"))
                    return staticMesh;
        }
        return null;
    }

    // A chroma lists the materials of each hand mesh by the slot the hand holds it in.
    private static UMaterialInstanceConstant[] HandMaterials(UObject chroma, string? slot)
    {
        if (!chroma.TryGetValue(out FStructFallback[] entries, "Attachment Component Material Overrides")) return [];
        foreach (var entry in entries)
        {
            // the fields carry the blueprint's generated suffixes
            FPropertyTag? Field(string prefix) => entry.Properties.FirstOrDefault(p => p.Name.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (!string.Equals(Field("Slot")?.Tag?.GenericValue?.ToString(), slot, StringComparison.OrdinalIgnoreCase))
                continue;
            return Field("1PMaterials") is { } materials ? entry.GetOrDefault(materials.Name.Text, Array.Empty<UMaterialInstanceConstant>()) : [];
        }
        return [];
    }

    // The first-person attachment mesh keeps its own materials when only third-person ones are listed.
    private static readonly string[] AttachmentMaterials = { "MaterialOverrides", "1p MaterialOverrides", "1p Material Overrides" };

    /// <summary>A chroma's materials for one attachment of the skin. Chromas key it by the skin's
    /// attachment class, or by the gun's base one.</summary>
    public static UMaterialInstanceConstant[]? GetStyleAttatchmentMats(UObject style, params string[] attachmentClasses)
    {
        if (style is not UBlueprintGeneratedClass chroma || chroma.ClassDefaultObject.Load() is not { } chromaObject) return null;
        // the chroma component first: the chroma itself can carry inherited defaults
        foreach (var source in new[] { HandleStyle(style), chromaObject })
        {
            if (source == null || !source.TryGetValue(out UScriptMap overrides, "AttachmentOverrides")) continue;
            foreach (var (key, value) in overrides.Properties)
            {
                if (key?.GenericValue is not FSoftObjectPath attachment ||
                    !attachmentClasses.Contains(attachment.ToString(), StringComparer.OrdinalIgnoreCase) ||
                    value?.GenericValue is not FSoftObjectPath target || !target.TryLoad(out var loaded) ||
                    loaded is not UBlueprintGeneratedClass targetClass || targetClass.ClassDefaultObject.Load() is not { } targetObject)
                    continue;
                var materials = FirstList(targetObject, AttachmentMaterials);
                return materials.Length > 0 ? materials : null;
            }
        }
        return null;
    }
}
