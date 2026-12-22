using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse_Conversion;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.Engine;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.Export;

public class ExportData
{
    private static readonly SemaphoreSlim ExportGate = new(1, 1);

    public string Name;
    public List<ExportPart> Parts = new();
    public string Type;
    public string? AnimationPath;
    public int? PoseFrame;
    public string? MapPath; // maps only: .usda stage holding the selected parts, relative to AssetsRoot
    public List<string>? MapParts; // maps only: optional parts included (Background, Effects)
    public string? MapMaterials; // maps only: .json manifest of the resolved materials, relative to AssetsRoot
    public string? SprayPath; // sprays only: transparent PNG texture, relative to AssetsRoot

    public static async Task<UObject> CreateUiData(UBlueprintGeneratedClass asset)
    {
        return await Task.Run(() => asset.ClassDefaultObject.Load());
    }

    public static async Task<ExportData> CreateMap(UObject mapData, string name, EMapParts parts,
        IProgress<ExportProgress>? progress, CancellationToken token = default)
    {
        await ExportGate.WaitAsync(token);
        try
        {
            var url = mapData.GetOrDefault<string>("MapURL");
            if (string.IsNullOrEmpty(url)) throw new InvalidOperationException(AppUtils.LocalizationManager.Get("ErrMapNoWorld"));
            if (!url.Contains('.')) url += "." + url[(url.LastIndexOf('/') + 1)..];

            var world = await Task.Run(() => AppVM.CUE4ParseVM.Provider.LoadPackageObject<UWorld>(url));
            return new ExportData
            {
                Name = name,
                Type = nameof(EAssetType.Map),
                MapPath = await Task.Run(() => ExportHelpers.Map(world, parts, progress, token)),
                MapParts = Enum.GetValues<EMapParts>().Where(part => part != EMapParts.None && parts.HasFlag(part))
                    .Select(part => part.ToString()).ToList(),
                MapMaterials = ExportHelpers.MapMaterials(world)
            };
        }
        finally
        {
            ExportGate.Release();
        }
    }

    public static async Task<string> ExportSprayTexture(UObject sprayData, CancellationToken token = default)
    {
        await ExportGate.WaitAsync(token);
        try
        {
            ExportHelpers.JobToken.Value = token;
            return await ExportHelpers.ExportSprayTexture(sprayData);
        }
        finally
        {
            ExportGate.Release();
        }
    }

    public static async Task<ExportData> CreateSpray(UObject sprayData, string name, CancellationToken token = default)
    {
        var texturePath = await ExportSprayTexture(sprayData,token);
        return new ExportData
        {
            Name = name,
            Type = nameof(EAssetType.Spray),
            SprayPath = Path.GetRelativePath(App.AssetsFolder.FullName, texturePath).Replace('\\', '/')
        };
    }

    public static async Task<ExportData> Create(UObject asset, UObject mainAsset, EAssetType assetType, UObject style,
        ECharacterPerspective characterPerspective = ECharacterPerspective.ThirdPerson, CancellationToken token = default, int level = 0)
    {
        await ExportGate.WaitAsync(token);
        ExportHelpers.JobToken.Value = token;
        try
        {
            var data = new ExportData
            {
                Name = asset.GetOrDefault("DeveloperName", new FText("Unnamed")).Text,
                Type = assetType is EAssetType.Melee or EAssetType.AbilityProp or EAssetType.Flex
                    ? nameof(EAssetType.Weapon)
                    : assetType.ToString()
            };
            try
            {
                await Task.Run(() =>
                {
                    ExportHelpers.BeginExport(mainAsset, assetType, level);
                    switch (assetType)
                    {
                        case EAssetType.Character:
                            ExportHelpers.Character(data.Parts, asset, characterPerspective);
                            break;
                        case EAssetType.Weapon:
                        case EAssetType.Melee:
                            ExportHelpers.Weapon(data.Parts, style);
                            break;
                        case EAssetType.GunBuddy:
                            ExportHelpers.GunBuddy(data.Parts, asset);
                            break;
                        case EAssetType.Prop:
                            ExportHelpers.SMesh((UStaticMesh)asset, data.Parts);
                            break;
                        case EAssetType.AbilityProp:
                            ExportHelpers.AbilityProp(data.Parts, asset);
                            break;
                        case EAssetType.Flex:
                            ExportHelpers.Flex(data.Parts, asset);
                            break;
                    }
                });
            }
            finally
            {
                // Drain writes even if assembling the export failed.
                await ExportHelpers.WaitForExports();
            }
            return data;
        }
        finally
        {
            ExportGate.Release();
        }
    }
}
