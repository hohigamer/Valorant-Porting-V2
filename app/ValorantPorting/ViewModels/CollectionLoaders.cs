using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ValorantPorting.Services;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.ViewModels;

/// <summary>The loaders of the card categories, by type. The scans themselves are <see cref="CosmeticScanner"/>s.</summary>
public sealed class CollectionLoaders
{
    public IReadOnlyDictionary<EAssetType, CollectionLoader> Handlers { get; }

    public CollectionLoaders(MainViewModel main)
    {
        var scanners = CosmeticScanner.All();
        var targets = new Dictionary<EAssetType, ObservableCollection<AssetSelectorItem>>
        {
            [EAssetType.Character] = main.Outfits,
            [EAssetType.Weapon] = main.Weapons,
            [EAssetType.Melee] = main.Melees,
            [EAssetType.GunBuddy] = main.Gunbuddies,
            [EAssetType.Map] = main.Maps,
            [EAssetType.Spray] = main.Sprays,
            [EAssetType.AbilityProp] = main.AbilityProps,
            [EAssetType.Flex] = main.Flexes,
            [EAssetType.Card] = main.Cards,
        };
        var loaders = scanners.ToDictionary(pair => pair.Key, pair => new CollectionLoader(main, pair.Value, targets[pair.Key]));
        foreach (var loader in loaders.Values)
            if (loader.Scanner.Prerequisite is { } prerequisite) loader.Prerequisite = loaders[prerequisite.Type];
        Handlers = loaders;
    }

    public CollectionLoader Characters => Handlers[EAssetType.Character];
}

/// <summary>Fills one category list with the cards of its scan, on the UI thread and at background priority.</summary>
public sealed class CollectionLoader(MainViewModel main, CosmeticScanner scanner, ObservableCollection<AssetSelectorItem> target)
{
    private readonly RunOnce _load = new();

    public CosmeticScanner Scanner { get; } = scanner;
    public ObservableCollection<AssetSelectorItem> TargetCollection { get; } = target;
    public CollectionLoader? Prerequisite { get; internal set; }
    public ScanGate Gate => Scanner.Gate;
    public WorkCounter Progress => Scanner.Progress;
    public bool IsLoaded => Scanner.IsLoaded;

    /// <summary>Loads the category once; later calls wait for the same load, or start it again if it failed.</summary>
    public Task Execute()
    {
        // Not remembered: the category loads once the game files are.
        if (main.Game is not { } game) { AppLog.Warning("Asset handler could not initialize because no game files are loaded."); return Task.CompletedTask; }
        return _load.Run(() => Load(game));
    }

    private async Task Load(GameSession game)
    {
        if (Prerequisite is not null) await Prerequisite.Execute();

        var props = Scanner.Type == EAssetType.AbilityProp;
        if (props)
            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                main.IsAbilityPropsLoading = true;
                main.EmptyCollectionText = LocalizationManager.Get("LoadingAbilityProps");
            });
        try
        {
            await Scanner.Run(game, Add);
            if (Scanner.IsLoaded) AssetPreloader.SettleAfterScan();
        }
        finally
        {
            if (props)
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    main.IsAbilityPropsLoading = false;
                    main.RefreshAbilityPropAgentFilters();
                    main.EmptyCollectionText = string.IsNullOrWhiteSpace(main.SearchText)
                        ? LocalizationManager.Get("EmptyCollection")
                        : LocalizationManager.Get("NoSearchResults");
                });
        }
    }

    // Runs on a scan worker: the minimap is decoded here, only the card itself is built on the UI thread.
    private async Task Add(Cosmetic cosmetic)
    {
        BitmapImage? minimap = null;
        if (cosmetic.Minimap is { } texture)
        {
            try { minimap = AssetSelectorItem.CreateIcon(texture); }
            catch (Exception ex) { AppLog.Warning($"[Map] Could not decode the minimap of {cosmetic.MainAsset.Name}: {ex.Message}"); }
        }
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            TargetCollection.Add(new AssetSelectorItem(main, cosmetic.Asset, cosmetic.UIAsset, cosmetic.MainAsset, cosmetic.Icon, assetType: cosmetic.Type)
            {
                Minimap = minimap,
                SpraySource = cosmetic.Spray,
                AgentName = cosmetic.AgentName,
                AgentCodename = cosmetic.AgentCodename
            });
            if (cosmetic.Type == EAssetType.AbilityProp)
                main.AddAbilityPropAgentFilter(cosmetic.AgentCodename, cosmetic.AgentName);
        }, DispatcherPriority.Background);
    }
}
