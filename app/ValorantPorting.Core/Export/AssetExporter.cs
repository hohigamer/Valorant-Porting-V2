using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse_Conversion;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.Engine;
using ValorantPorting.Core.Contracts;
using ValorantPorting.Core.Localization;
using ValorantPorting.Core.Models;

namespace ValorantPorting.Core.Export;

/// <summary>Builds the <see cref="ExportData"/> of an asset and writes its files.</summary>
public sealed class AssetExporter
{
    private readonly SemaphoreSlim ExportGate = new(1, 1);
    private readonly IGameFiles game;
    private readonly ExportPaths paths;
    private readonly ModelExporter models;
    private readonly MapExporter maps;
    private readonly ImageExporter images;

    /// <param name="importAgentTools">Read when an agent is exported: whether its ability tools come with it.</param>
    public AssetExporter(IGameFiles game, ExportPaths paths, Func<bool> importAgentTools)
    {
        this.game = game;
        this.paths = paths;
        Files = new ExportFiles(game, paths);
        models = new ModelExporter(game, Files, importAgentTools);
        maps = new MapExporter(game, Files, paths);
        images = new ImageExporter(Files);
    }

    /// <summary>The game files written so far, shared by every export.</summary>
    public ExportFiles Files { get; }

    public async Task<ExportData> CreateMap(UObject mapData, string name, EMapParts parts,
        IProgress<ExportProgress>? progress, CancellationToken token = default)
    {
        await ExportGate.WaitAsync(token);
        try
        {
            var url = mapData.GetOrDefault<string>("MapURL");
            if (string.IsNullOrEmpty(url)) throw new InvalidOperationException(LocalizationManager.Get("ErrMapNoWorld"));
            if (!url.Contains('.')) url += "." + url[(url.LastIndexOf('/') + 1)..];

            var world = await Task.Run(() => game.Provider.LoadPackageObject<UWorld>(url));
            return new ExportData
            {
                Name = name,
                Type = nameof(EAssetType.Map),
                MapPath = await Task.Run(() => maps.Map(world, parts, progress, token)),
                MapParts = Enum.GetValues<EMapParts>().Where(part => part != EMapParts.None && parts.HasFlag(part))
                    .Select(part => part.ToString()).ToList(),
                MapMaterials = maps.MapMaterials(world)
            };
        }
        finally
        {
            ExportGate.Release();
        }
    }

    public async Task<string> ExportSprayTexture(UObject sprayData, CancellationToken token = default)
    {
        await ExportGate.WaitAsync(token);
        try
        {
            Files.JobToken.Value = token;
            return await images.ExportSprayTexture(sprayData);
        }
        finally
        {
            ExportGate.Release();
        }
    }

    /// <summary>Writes a player card artwork as a PNG file, once, and returns its path.</summary>
    public Task<string> ExportCardArt(UObject card, string property) => images.ExportCardArt(card, property);

    public async Task<ExportData> CreateSpray(UObject sprayData, string name, CancellationToken token = default)
    {
        var texturePath = await ExportSprayTexture(sprayData,token);
        return new ExportData
        {
            Name = name,
            Type = nameof(EAssetType.Spray),
            SprayPath = Path.GetRelativePath(paths.AssetsFolder.FullName, texturePath).Replace('\\', '/')
        };
    }

    public async Task<ExportData> Create(UObject asset, UObject mainAsset, EAssetType assetType, UObject? style,
        ECharacterPerspective characterPerspective = ECharacterPerspective.ThirdPerson, CancellationToken token = default, int level = 0)
    {
        await ExportGate.WaitAsync(token);
        Files.JobToken.Value = token;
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
                    models.BeginExport(mainAsset, assetType, level);
                    switch (assetType)
                    {
                        case EAssetType.Character:
                            models.Character(data.Parts, asset, characterPerspective);
                            break;
                        case EAssetType.Weapon:
                        case EAssetType.Melee:
                            models.Weapon(data.Parts, style);
                            break;
                        case EAssetType.GunBuddy:
                            models.GunBuddy(data.Parts, asset);
                            break;
                        case EAssetType.Prop:
                            models.SMesh((UStaticMesh)asset, data.Parts);
                            break;
                        case EAssetType.AbilityProp:
                            models.AbilityProp(data.Parts, asset);
                            break;
                        case EAssetType.Flex:
                            models.Flex(data.Parts, asset);
                            break;
                    }
                });
            }
            finally
            {
                // Drain writes even if assembling the export failed.
                await Files.WaitForExports();
            }
            return data;
        }
        finally
        {
            ExportGate.Release();
        }
    }
}
