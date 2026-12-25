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
using ValorantPorting.AppUtils;

namespace ValorantPorting.Export;

public static partial class ExportHelpers
{
    internal static readonly AsyncLocal<CancellationToken> JobToken = new();
    // One export task per output file: the same texture is often referenced by several
    // materials, and exporting it twice in parallel made the writes collide (file in use).
    private static readonly ConcurrentDictionary<string, Lazy<Task>> PendingExports = new(StringComparer.OrdinalIgnoreCase);

    // Reuse only files successfully written by this process; old files may belong to another patch.
    private static readonly HashSet<string> CompletedExports = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object ExportCacheLock = new();
    private static readonly Dictionary<string, CachedExport> PersistentExports = new(StringComparer.OrdinalIgnoreCase);
    private static bool _persistentExportCacheLoaded;
    private static bool _persistentExportCacheDirty;
    private static long _persistentExportCacheRevision;

    private sealed class CachedExport
    {
        public string Fingerprint { get; set; } = string.Empty;
        public Dictionary<string, long> OutputLengths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly ExportOptions ExportOptions = new(
        meshFormat: EMeshFormat.ActorX,
        meshQuality: EMeshQuality.Highest,
        texturePlatform: ETexturePlatform.DesktopMobile,
        textureFormat: ETextureFormat.Png,
        exportMaterials: false,
        exportMorphTargets: false,
        socketFormat: ESocketFormat.None);
    
    // Main data asset of the export in progress, captured when it starts so that clicking
    // another item in the UI meanwhile cannot mix two assets. Exports never run concurrently.
    private static UObject MainAsset = null!;
    private static EAssetType CurrentAssetType;
    // Skin level to export, from 1; 0 exports the highest level.
    private static int MaxLevel;

    public static void BeginExport(UObject mainAsset, EAssetType assetType, int level = 0)
    {
        MainAsset = mainAsset;
        CurrentAssetType = assetType;
        MaxLevel = level;
    }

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

    public static void GunBuddy(List<ExportPart> exportParts, UObject asset)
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

    public static void AbilityProp(List<ExportPart> exportParts, UObject equippable) =>
        MeshComponents(exportParts, AbilityMeshComponents(equippable));

    public static void Flex(List<ExportPart> exportParts, UObject totem) =>
        MeshComponents(exportParts, FlexMeshes(totem));

    private static void MeshComponents(List<ExportPart> exportParts, List<UObject> components)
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

    private static void ApplyAbilityMaterialOverrides(UObject component, ExportPart part)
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
    
    private static void AddFullCharacter(UObject asset, List<ExportPart> parts)
    {
        var game = AppVM.CUE4ParseVM;
        foreach (var mesh in CharacterMeshes.Resolve(game, MainAsset, asset))
        {
            JobToken.Value.ThrowIfCancellationRequested();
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

    public static void Character(List<ExportPart> exportParts, UObject asset,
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

        if (AppSettings.Current.ImportAgentTools)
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
    
    
    public static void Weapon(List<ExportPart> exportParts, UObject style)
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
    private static bool HandMeshes(List<ExportPart> exportParts, UScriptMap hands, UObject? chroma)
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
    private static List<(string Bone, UBlueprintGeneratedClass Class, UBlueprintGeneratedClass Original)> Attachments()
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

    public static Tuple<USkeletalMesh, UMaterialInstanceConstant[], UMaterialInstanceConstant[], UStaticMesh, USkeletalMesh, UScriptMap?, bool>
        GetHighestLevel()
    {
        var mainAsset = MainAsset;
        // 
        USkeletalMesh highestMeshUsed = null;
        UMaterialInstanceConstant[] highestWeapMaterialUsed = { };
        UMaterialInstanceConstant[] highestMagMaterialUsed = { };
        UStaticMesh highestMagMeshUsed = null;
        USkeletalMesh highestCosmeticUsed = null;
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
                USkeletalMesh localMeshUsed = cosmeticIsWeapon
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
    private static IEnumerable<UBlueprintGeneratedClass> GunClasses()
    {
        if (!MainAsset.TryGetValue(out UBlueprintGeneratedClass equippable, "Equippable") ||
            equippable?.ClassDefaultObject?.Load() is not { } primary ||
            !primary.TryGetValue(out UBlueprintGeneratedClass gun, "Equippable"))
            yield break;
        for (UStruct? current = gun; current is UBlueprintGeneratedClass blueprint; current = current.SuperStruct?.Load() as UStruct)
            yield return blueprint;
    }

    public static USkeletalMesh? GetBaseWeapon()
    {
        foreach (var gun in GunClasses())
            if (gun.ClassDefaultObject?.Load() is { } defaults && defaults.TryGetValue(out UObject component, "Mesh1P") &&
                component.TryGetValue(out USkeletalMesh skeletalMesh, "SkeletalMesh"))
                return skeletalMesh;
        return null;
    }

    // The magazine is a component of the gun blueprint that its properties do not reference. The
    // secondary one is the speed loader, only shown while reloading.
    public static UStaticMesh? GetMagMesh()
    {
        foreach (var gun in GunClasses())
        {
            var path = gun.GetPathName();
            foreach (var export in AppVM.CUE4ParseVM.Provider.LoadPackageObjects(path[..path.LastIndexOf('.')]))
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

    public static int Mesh(USkeletalMesh? skeletalMesh, List<ExportPart> exportParts)
    {
        if (skeletalMesh is null) return -1;
        if (!skeletalMesh.TryConvert(out var convertedMesh, EMeshQuality.Highest)) return -1;
        if (convertedMesh.LODs.Count <= 0) return -1;

        var sections = convertedMesh.LODs[0].Sections;
        var exportPart = new ExportPart
        {
            SectionMaterials = sections.Select(section => section.MaterialIndex).ToArray(),
            MeshMaterials = skeletalMesh.SkeletalMaterials.Select(slot => slot.MaterialInterface?.Name ?? "").ToArray()
        };
        exportPart.MeshPath = skeletalMesh.GetPathName();
        exportPart.MeshName = skeletalMesh.Name + "_LOD0.ao";
        Save(skeletalMesh);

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

    public static int SMesh(UStaticMesh? staticMesh, List<ExportPart> exportParts)
    {
        if (staticMesh is null) return -1;
        if (!staticMesh.TryConvert(out var convertedMesh, EMeshQuality.Highest)) return -1;
        if (convertedMesh.LODs.Count <= 0) return -1;
        var sections = convertedMesh.LODs[0].Sections;
        var exportPart = new ExportPart
        {
            SectionMaterials = sections.Select(section => section.MaterialIndex).ToArray(),
            MeshMaterials = staticMesh.StaticMaterials.Select(slot => slot.MaterialInterface?.Name ?? "").ToArray()
        };
        exportPart.MeshPath = staticMesh.GetPathName();
        exportPart.MeshName = staticMesh.Name + "_LOD0.mo";
        Save(staticMesh);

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

    private static void PropBaseMaterial(UObject source, ExportMaterial output)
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
            Save(texture);
        }
    }

    /// <summary>Applies overrides numbered like the mesh's material array to the sections that use each material.</summary>
    public static void OverrideMaterials(UMaterialInstanceConstant[]? overrides, ExportPart part, List<ExportMaterial> exportMaterials)
    {
        if (overrides is null) return;
        for (var i = 0; i < overrides.Length; i++)
            if (overrides[i] is { } material) OverrideMaterial(material, i, part, exportMaterials);
    }

    /// <summary>Applies overrides made for another mesh, here the gun body, to the materials this part shares with it.</summary>
    private static void OverrideMaterialsByName(UMaterialInstanceConstant[] overrides, string[] sourceMaterials, ExportPart part,
        List<ExportMaterial> exportMaterials)
    {
        for (var index = 0; index < part.MeshMaterials.Length; index++)
        {
            var source = Array.FindIndex(sourceMaterials, name => name.Length > 0 && name == part.MeshMaterials[index]);
            if (source >= 0 && source < overrides.Length && overrides[source] is { } material)
                OverrideMaterial(material, index, part, exportMaterials);
        }
    }

    private static void OverrideMaterial(UMaterialInstanceConstant material, int materialIndex, ExportPart part, List<ExportMaterial> exportMaterials)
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

    public static (List<TextureParameter>, List<ScalarParameter>, List<VectorParameter>) MaterialParameters(UMaterialInstanceConstant materialInstance)
    {
        var textures = new List<TextureParameter>();
        var scalars = new List<ScalarParameter>();
        var vectors = new List<VectorParameter>();
        
        ParentMaterialInstanceParameters(materialInstance, textures, scalars, vectors);
        return (textures, scalars, vectors);
    }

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

    private static bool IsOverlay(string parameter, string path, bool decalSurface = false) =>
        Overlay(ParameterKey(parameter, decalSurface)) || (!decalSurface && Overlay(TextureKey(Path.GetFileNameWithoutExtension(path))));

    // The role ends a texture name, before any copy number such as _DF_2.
    private static string RoleSuffix(string name) =>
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

    public static void ParentMaterialInstanceParameters(UMaterialInstanceConstant materialInstance, List<TextureParameter> textures, List<ScalarParameter> scalars, List<VectorParameter> vectors, bool? decalSurface = null)
    {
        if (materialInstance == null) return;
        var decals = decalSurface ?? IsDecalSurface(materialInstance.Name);
        foreach (var parameter in materialInstance.TextureParameterValues)
        {
            if (parameter == null) continue;
            if (parameter.ParameterValue?.TryLoad(out UTexture2D texture) != true) continue;
            var name = parameter.ParameterInfo.Name.PlainText;
            if (IsOverlay(name, texture.Name, decals)) continue;
            var path = texture.GetPathName();
            // Keep inherited diffuse candidates behind the child. Blender can reject
            // missing files and black placeholders only after decoding the pixels.
            if (textures.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                (x.Value == path || !IsPrimaryDiffuse(name, path, decals)))) continue;
            textures.Add(new TextureParameter(name, path));
            Save(texture);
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
            vectors.Add(new VectorParameter(parameter.ParameterInfo.Name.PlainText, parameter.ParameterValue.Value));
        }

        if (materialInstance.Parent?.Load() is UMaterialInstanceConstant parent)
            ParentMaterialInstanceParameters(parent, textures, scalars, vectors, decals);
    }

    public static void Save(UObject obj)
    {
        JobToken.Value.ThrowIfCancellationRequested();
        // Highest LOD is written without suffix: Name.psk / Name.pskx / Name.png
        string[] extensions = obj switch
        {
            USkeletalMesh => ["psk", "pskx"],
            UStaticMesh => ["pskx"],
            UTexture2D => ["png", "hdr"],
            _ => []
        };
        if (extensions.Length == 0) return;

        var task = PendingExports.GetOrAdd(GetExportPath(obj, extensions[0]),
            _ => new Lazy<Task>(() => Task.Run(() => Export(obj, extensions)), LazyThreadSafetyMode.ExecutionAndPublication));
        _ = task.Value;
    }

    public static Task<string> ExportSprayTexture(UObject sprayData) => Task.Run(() =>
    {
        var source = ResolveSprayTexture(sprayData);
        using var bitmap = source.Decode();
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        // Keep the composited file separate from the raw diffuse and previously cached exports.
        var path = GetExportPath(source.Color, "rgba.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        try
        {
            using (var output = File.Create(temp)) png.SaveTo(output);
            JobToken.Value.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
        return path;
    }, JobToken.Value);

    /// <summary>The artworks of a player card: tall, wide and small.</summary>
    public static readonly string[] CardArtProperties = { "LargeArt", "WideArt", "SmallArt" };

    public static UTexture2D? CardArt(UObject card, string property) =>
        card.TryGetValue(out UTexture2D? texture, property) ? texture : null;

    /// <summary>Writes a player card artwork as a PNG file, once, and returns its path.</summary>
    public static Task<string> ExportCardArt(UObject card, string property) => Task.Run(() =>
    {
        var texture = CardArt(card, property) ?? throw new InvalidDataException(LocalizationManager.Format("ErrCardArt", property));
        var path = GetExportPath(texture, "png");
        if (File.Exists(path)) return path;
        using var bitmap = DecodeTexture(texture)?.ToSkBitmap() ?? throw new InvalidDataException(LocalizationManager.Format("ErrDecodeTexture", texture.Name));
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

    /// <summary>Decodes the smallest mip whose longest side still reaches <paramref name="minSize"/>,
    /// or the full texture when it is 0. A 2048 px texture costs 16 MB per decode, a 512 px mip 1 MB.</summary>
    public static CTexture? DecodeTexture(UTexture2D texture, int minSize = 0)
    {
        var index = texture.GetFirstMipIndex();
        var mips = texture.PlatformData.Mips;
        if (minSize > 0 && texture.PlatformData.VTData == null)
            for (var i = mips.Length - 1; i > index; i--)
                if (Math.Max(mips[i].SizeX, mips[i].SizeY) >= minSize && mips[i].EnsureValidBulkData(texture.MipDataProvider, i))
                {
                    index = i;
                    break;
                }
        return index < 0 ? null : texture.DecodeMip(index, new ExportOptions());
    }

    public sealed record SprayTexture(UTexture2D Color, UTexture2D? Mask, UTexture2D? Icon)
    {
        public SKBitmap Decode(int minSize = 0)
        {
            SKBitmap Read(UTexture2D texture)
            {
                var bitmap = DecodeTexture(texture, minSize)?.ToSkBitmap()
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
    }

    public static SprayTexture ResolveSprayTexture(UObject sprayData)
    {
        var icon = sprayData.TryGetValue(out UBlueprintGeneratedClass? ui, "UIData") &&
                   ui?.ClassDefaultObject?.Load() is { } data ? SprayFallbackIcon(data) : null;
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

                    foreach (var (texture, mask, priority) in FindSprayDiffuseTextures(material))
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

    public static UTexture2D? SprayFallbackIcon(UObject uiAsset)
    {
        foreach (var propertyName in new[] { "FullTransparentIcon", "fullTransparentIcon", "DisplayIcon" })
            if (uiAsset.TryGetValue(out UTexture2D? texture, propertyName) && texture is not null)
                return texture;
        return null;
    }

    private static IEnumerable<(UTexture2D Texture, UTexture2D? Mask, int Priority)> FindSprayDiffuseTextures(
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

    /// <summary>Waits for every export queued by <see cref="Save"/> and forgets the finished ones.</summary>
    public static async Task WaitForExports()
    {
        var pending = PendingExports.ToArray();
        try
        {
            await Task.WhenAll(pending.Select(entry => entry.Value.Value));
        }
        finally
        {
            foreach (var entry in pending)
                PendingExports.TryRemove(entry);
            PersistExportCache();
        }
    }

    // Publish complete files only. A cancelled session never exposes its partial writes.
    private static async Task<IReadOnlyList<ExportResult>> RunStaged(ExportSession session, ExportOptions options,
        IProgress<ExportProgress>? progress, CancellationToken token)
    {
        var staging = Directory.CreateDirectory(Path.Combine(App.DataFolder.FullName, "staging", Guid.NewGuid().ToString("N")));
        try
        {
            var results = await session.RunAsync(staging.FullName, options, progress, token);
            token.ThrowIfCancellationRequested();
            if (options.Equals(ExportOptions) && results.Any(r => !r.Success))
                throw new IOException(results.First(r => !r.Success).Error?.Message ?? "Export failed");
            foreach (var file in staging.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(App.AssetsFolder.FullName, Path.GetRelativePath(staging.FullName, file.FullName));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                file.MoveTo(target, true);
            }
            return results.Select(result => result with
            {
                DiskFilePaths = result.DiskFilePaths?.Select(path =>
                    Path.Combine(App.AssetsFolder.FullName, Path.GetRelativePath(staging.FullName,path))).ToArray()
            }).ToArray();
        }
        finally
        {
            try { staging.Delete(true); }
            catch (IOException ex) { AppLog.Warning(ex.Message); }
        }
    }

    private static void Export(UObject obj, string[] extensions)
    {
        var path = GetExportPath(obj, extensions[0]);
        lock (CompletedExports)
            if (CompletedExports.Contains(path) && extensions.Any(ext =>
                    File.Exists(GetExportPath(obj, ext)) && new FileInfo(GetExportPath(obj, ext)).Length > 0))
                return;

        if (TryUsePersistentExport(path, extensions))
        {
            lock (CompletedExports)
                CompletedExports.Add(path);
            return;
        }

        var session = new ExportSession();
        session.Add(obj);
        var results = RunStaged(session, ExportOptions, null, JobToken.Value).GetAwaiter().GetResult().ToArray();
        var failures = results.Where(result => !result.Success).ToArray();
        if (failures.Length > 0)
            throw new IOException($"Failed to export {obj.GetPathName()}: " +
                string.Join("; ", failures.Select(result => result.Error?.Message ?? result.ObjectPath)));
        if (results.Length == 0 || !extensions.Any(ext =>
                File.Exists(GetExportPath(obj, ext)) && new FileInfo(GetExportPath(obj, ext)).Length > 0))
            throw new IOException($"Export produced no file for {obj.GetPathName()}");
        RecordPersistentExport(path, extensions);
        lock (CompletedExports)
            CompletedExports.Add(path);
    }

    private static bool TryUsePersistentExport(string path, string[] extensions)
    {
        var cue4Parse = AppVM.CUE4ParseVM;
        if (string.IsNullOrEmpty(cue4Parse.ArchiveFingerprint) ||
            cue4Parse.LatestArchiveWriteTimeUtc is not { } latestArchiveWriteTime)
            return false;

        EnsurePersistentExportCacheLoaded(cue4Parse.ArchiveFingerprint);
        var relativePath = Path.GetRelativePath(App.AssetsFolder.FullName, path).Replace('\\', '/');
        lock (ExportCacheLock)
        {
            if (PersistentExports.TryGetValue(relativePath, out var cached) &&
                cached.Fingerprint.Equals(cue4Parse.ArchiveFingerprint, StringComparison.OrdinalIgnoreCase) &&
                extensions.Any(extension =>
                    cached.OutputLengths.TryGetValue(extension, out var expectedLength) &&
                    IsFileLength(GetExportPath(path, extension), expectedLength)))
                return true;
        }

        // An unindexed or changed output may be a partial file from a previous session.
        return false;
    }

    private static string GetExportPath(string primaryPath, string extension) =>
        Path.ChangeExtension(primaryPath, extension);

    private static bool IsFileLength(string path, long expectedLength) =>
        File.Exists(path) && expectedLength > 0 && new FileInfo(path).Length == expectedLength;

    private static void RecordPersistentExport(string path, string[] extensions)
    {
        var fingerprint = AppVM.CUE4ParseVM.ArchiveFingerprint;
        if (string.IsNullOrEmpty(fingerprint)) return;

        var outputLengths = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var extension in extensions)
        {
            var outputPath = GetExportPath(path, extension);
            if (File.Exists(outputPath))
            {
                var length = new FileInfo(outputPath).Length;
                if (length > 0) outputLengths[extension] = length;
            }
        }

        if (outputLengths.Count == 0) return;
        var relativePath = Path.GetRelativePath(App.AssetsFolder.FullName, path).Replace('\\', '/');
        StorePersistentExport(relativePath, fingerprint, outputLengths);
    }

    private static void StorePersistentExport(string relativePath, string fingerprint,
        Dictionary<string, long> outputLengths)
    {
        lock (ExportCacheLock)
        {
            EnsurePersistentExportCacheLoaded(fingerprint);
            PersistentExports[relativePath] = new CachedExport
            {
                Fingerprint = fingerprint,
                OutputLengths = outputLengths
            };
            _persistentExportCacheDirty = true;
            _persistentExportCacheRevision++;
        }
    }

    private static void EnsurePersistentExportCacheLoaded(string fingerprint)
    {
        lock (ExportCacheLock)
        {
            if (_persistentExportCacheLoaded) return;
            _persistentExportCacheLoaded = true;

            var cachePath = Path.Combine(App.DataFolder.FullName, "AssetExportCache.json");
            if (!File.Exists(cachePath)) return;

            try
            {
                var entries = JsonConvert.DeserializeObject<Dictionary<string, CachedExport>>(
                    File.ReadAllText(cachePath));
                if (entries is null) return;

                foreach (var (path, entry) in entries)
                {
                    if (entry is null || !entry.Fingerprint.Equals(fingerprint, StringComparison.OrdinalIgnoreCase) ||
                        entry.OutputLengths is null)
                        continue;
                    PersistentExports[path] = entry;
                }

                if (PersistentExports.Count != entries.Count)
                {
                    _persistentExportCacheDirty = true;
                    _persistentExportCacheRevision++;
                }
            }
            catch (JsonException ex)
            {
                AppLog.Warning($"Could not read the asset export cache; exports will be regenerated: {ex.Message}");
            }
            catch (IOException ex)
            {
                AppLog.Warning($"Could not read the asset export cache; exports will be regenerated: {ex.Message}");
            }
            catch (UnauthorizedAccessException ex)
            {
                AppLog.Warning($"Could not read the asset export cache; exports will be regenerated: {ex.Message}");
            }
        }
    }

    private static void PersistExportCache()
    {
        Dictionary<string, CachedExport> snapshot;
        long revision;
        lock (ExportCacheLock)
        {
            if (!_persistentExportCacheLoaded || !_persistentExportCacheDirty) return;
            snapshot = new Dictionary<string, CachedExport>(PersistentExports, StringComparer.OrdinalIgnoreCase);
            revision = _persistentExportCacheRevision;
        }

        var cachePath = Path.Combine(App.DataFolder.FullName, "AssetExportCache.json");
        var temporaryPath = cachePath + ".tmp";
        try
        {
            App.DataFolder.Create();
            File.WriteAllText(temporaryPath, JsonConvert.SerializeObject(snapshot));
            File.Move(temporaryPath, cachePath, true);

            lock (ExportCacheLock)
                if (_persistentExportCacheRevision == revision)
                    _persistentExportCacheDirty = false;
        }
        catch (IOException ex)
        {
            AppLog.Warning($"Could not save the asset export cache; future exports may take longer: {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            AppLog.Warning($"Could not save the asset export cache; future exports may take longer: {ex.Message}");
        }
    }

    // Mirrors CUE4Parse's output layout: provider-fixed package path (e.g. ShooterGame/Content/...)
    internal static string GetExportPath(UObject obj, string ext)
    {
        var path = obj.Owner?.Name ?? obj.GetPathName();
        path = (obj.Owner?.Provider?.FixPath(path) ?? path).SubstringBeforeLast('.');
        if (!path.SubstringAfterLast('/').Equals(obj.Name, StringComparison.OrdinalIgnoreCase))
            path += '/' + obj.Name;

        return Path.Combine(App.AssetsFolder.FullName, path.TrimStart('/')) + $".{ext}";
    }
}
