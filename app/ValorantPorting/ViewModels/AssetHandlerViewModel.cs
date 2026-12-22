using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CUE4Parse.UE4.AssetRegistry.Objects;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.Engine;
using ValorantPorting.AppUtils;
using ValorantPorting.Export;
using ValorantPorting.Services;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.ViewModels;

public class AssetHandlerViewModel
{
    private readonly AssetHandlerData _buddyHandler = new()
    {
        AssetType = EAssetType.GunBuddy,
        TargetCollection = AppVM.MainVM.Gunbuddies,
        ClassNames = new List<string> { "EquippableCharmDataAsset" },
        IconGetter = UI_Asset =>
        {
            UI_Asset.TryGetValue(out UTexture2D? previewImage, "DisplayIcon");
            return previewImage;
        }
    };

    private readonly AssetHandlerData _characterHandler = new()
    {
        AssetType = EAssetType.Character,
        TargetCollection = AppVM.MainVM.Outfits,
        ClassNames = new List<string> { "CharacterDataAsset" },
        IconGetter = UI_Asset =>
        {
            UI_Asset.TryGetValue(out UTexture2D? previewImage, "DisplayIcon");
            return previewImage;
        }
    };

    private readonly AssetHandlerData _weaponHandler =
        CreateWeaponHandler(EAssetType.Weapon, AppVM.MainVM.Weapons);

    private readonly AssetHandlerData _meleeHandler =
        CreateWeaponHandler(EAssetType.Melee, AppVM.MainVM.Melees);

    private readonly AssetHandlerData _mapHandler = new()
    {
        AssetType = EAssetType.Map,
        TargetCollection = AppVM.MainVM.Maps,
        ClassNames = new List<string> { "MapDataAsset" },
        // the 16:9 loading screen; the 456x100 list banner is too small to be readable on a card
        IconGetter = UI_Asset =>
        {
            foreach (var name in new[] { "ListViewIconTall", "ListViewIcon", "BackgroundImage" })
                if (UI_Asset.TryGetValue(out UTexture2D? image, name) && image.PlatformData is { } platform &&
                    platform.SizeX >= platform.SizeY && platform.SizeX >= 1000)
                    return image;
            return null;
        }
    };

    private readonly AssetHandlerData _sprayHandler = new()
    {
        AssetType = EAssetType.Spray,
        TargetCollection = AppVM.MainVM.Sprays,
        ClassNames = new List<string> { "SprayDataAsset" },
        IconGetter = ExportHelpers.SprayFallbackIcon
    };

    private readonly AssetHandlerData _abilityPropHandler = new()
    {
        AssetType = EAssetType.AbilityProp,
        TargetCollection = AppVM.MainVM.AbilityProps,
        ClassNames = new List<string> { "AbilityDataAsset" },
        IconGetter = GetDisplayIcon
    };

    private readonly AssetHandlerData _flexHandler = new()
    {
        AssetType = EAssetType.Flex,
        TargetCollection = AppVM.MainVM.Flexes,
        ClassNames = new List<string> { "TotemDataAsset" },
        IconGetter = GetDisplayIcon
    };

    private readonly AssetHandlerData _cardHandler = new()
    {
        AssetType = EAssetType.Card,
        TargetCollection = AppVM.MainVM.Cards,
        ClassNames = new List<string> { "PlayerCardDataAsset" },
        IconGetter = GetDisplayIcon
    };

    public readonly Dictionary<EAssetType, AssetHandlerData> Handlers;

    private static AssetHandlerData CreateWeaponHandler(EAssetType type,
        ObservableCollection<AssetSelectorItem> targetCollection) => new()
    {
        AssetType = type,
        TargetCollection = targetCollection,
        ClassNames = new List<string> { "EquippableSkinDataAsset" },
        IconGetter = GetDisplayIcon
    };

    private static UTexture2D? GetDisplayIcon(UObject uiAsset)
    {
        uiAsset.TryGetValue(out UTexture2D? previewImage, "DisplayIcon");
        return previewImage;
    }


    public AssetHandlerViewModel()
    {
        Handlers = new Dictionary<EAssetType, AssetHandlerData>
        {
            { EAssetType.Character, _characterHandler },
            { EAssetType.Weapon, _weaponHandler },
            { EAssetType.Melee, _meleeHandler },
            { EAssetType.GunBuddy, _buddyHandler },
            { EAssetType.Map, _mapHandler },
            { EAssetType.Spray, _sprayHandler },
            { EAssetType.AbilityProp, _abilityPropHandler },
            { EAssetType.Flex, _flexHandler },
            { EAssetType.Card, _cardHandler },
        };
        _abilityPropHandler.PrerequisiteHandler = _characterHandler;
    }
}

public class AssetHandlerData
{
    public EAssetType AssetType;
    public List<string> ClassNames;
    public Func<UObject, UTexture2D?> IconGetter;
    public ObservableCollection<AssetSelectorItem> TargetCollection;
    public bool HasStarted { get; private set; }
    public bool IsLoaded { get; private set; }
    public Pauser PauseState { get; } = new();
    public WorkCounter Progress { get; } = new();
    public AssetHandlerData? PrerequisiteHandler { get; set; }
    private Task? _executionTask;
    private int _added;

    // Some characters have 2 distinct underlying asset paths that both resolve to the same
    // visible entry (same UI name/icon) - dedupe on that name so it only loads once.
    private readonly ConcurrentDictionary<string, byte> _seenDisplayIds = new();

    public async Task Execute()
    {
        if (HasStarted)
        {
            if (_executionTask is not null) await _executionTask;
            return;
        }
        HasStarted = true;

        var cue4ParseVm = AppVM.CUE4ParseVM;
        if (cue4ParseVm is null || cue4ParseVm.AssetDataBuffers is null || cue4ParseVm.AssetDataBuffers.Count == 0)
        {
            AppLog.Warning("Asset handler could not initialize because no asset data buffers were available.");
            return;
        }

        if (TargetCollection is null || ClassNames is null || IconGetter is null)
        {
            AppLog.Warning("Asset handler could not initialize because one or more required configuration values were missing.");
            return;
        }

        if (PrerequisiteHandler is not null)
            await PrerequisiteHandler.Execute();

        if (AssetType == EAssetType.AbilityProp)
            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                AppVM.MainVM.IsAbilityPropsLoading = true;
                AppVM.MainVM.EmptyCollectionText = LocalizationManager.Get("LoadingAbilityProps");
            });

        try
        {
            // the scan below walks the whole asset registry: keep it off the UI thread
            _executionTask = Task.Run(() => LoadAll(cue4ParseVm));
            await _executionTask;
            AssetPreloader.SettleAfterScan();
        }
        finally
        {
            IsLoaded = true;
            if (AssetType == EAssetType.AbilityProp)
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    AppVM.MainVM.IsAbilityPropsLoading = false;
                    AppVM.MainVM.RefreshAbilityPropAgentFilters();
                    AppVM.MainVM.EmptyCollectionText = string.IsNullOrWhiteSpace(AppVM.MainVM.SearchText)
                        ? LocalizationManager.Get("EmptyCollection")
                        : LocalizationManager.Get("NoSearchResults");
                });
        }
    }

    private async Task LoadAll(CUE4ParseViewModel cue4ParseVm)
    {
        var abilityAgents = AssetType == EAssetType.AbilityProp ? BuildAbilityAgentLookup() : null;
        var items = new List<FAssetData>();
        var seenTypes = new HashSet<string>();
        var addedPaths = new HashSet<string>();
        foreach (var variable in cue4ParseVm.AssetDataBuffers)
        {
            if (variable is null || variable.TagsAndValues is null) continue;

            foreach (var tagsAndValue in variable.TagsAndValues)
            {
                if (tagsAndValue.Key.PlainText == "PrimaryAssetType")
                    seenTypes.Add(tagsAndValue.Value);

                if (ClassNames.Contains(tagsAndValue.Value) && tagsAndValue.Key.PlainText == "PrimaryAssetType")
                {
                    if (AssetType == EAssetType.AbilityProp)
                    {
                        var codename = GetAgentCodename(variable.ObjectPath);
                        if (codename is null || abilityAgents?.ContainsKey(codename) != true ||
                            variable.ObjectPath.Contains("/Console/", StringComparison.OrdinalIgnoreCase) ||
                            variable.ObjectPath.Contains("NPE", StringComparison.OrdinalIgnoreCase) ||
                            variable.ObjectPath.Contains("Random", StringComparison.OrdinalIgnoreCase))
                            continue;
                    }

                    if (AssetType is EAssetType.Weapon or EAssetType.Melee)
                    {
                        var isMelee = IsMelee(variable);
                        if ((AssetType == EAssetType.Melee) != isMelee) continue;
                    }

                    if (addedPaths.Add(variable.ObjectPath))
                        items.Add(variable);
                }
            }
        }

        if (items.Count == 0)
        {
            AppLog.Warning($"No items found for {string.Join(", ", ClassNames)}. Available PrimaryAssetType values: {string.Join(", ", seenTypes)}");
        }

        AppLog.Information($"{AssetType} handler found {items.Count} matching items.");
        Progress.Total = items.Count;
        var clock = Stopwatch.StartNew();

        if (AssetType == EAssetType.Map)
        {
            // Few entries, and deterministic: when two maps share a name (The Range has a V1 and a
            // V2 data asset) the newest one, sorted last by path, must win the dedupe.
            foreach (var data in items.OrderByDescending(item => item.ObjectPath, StringComparer.OrdinalIgnoreCase))
            {
                await DoLoad(data);
                Progress.Add();
            }
        }
        else
        {
            await Parallel.ForEachAsync(items, async (data, token) =>
            {
                try { await DoLoad(data, abilityAgents: abilityAgents); }
                finally { Progress.Add(); }
            });
        }
        AppLog.Information($"{AssetType} handler loaded {_added} items in {clock.Elapsed.TotalSeconds:F1}s.");

    }

    private Dictionary<string, AssetSelectorItem> BuildAbilityAgentLookup()
    {
        var agents = AppVM.MainVM.Outfits
            .Select(agent => (Agent: agent, Codename: GetAgentCodename(agent.MainAssetPath)))
            .Where(item => !string.IsNullOrEmpty(item.Codename))
            .GroupBy(item => item.Codename!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Agent, StringComparer.OrdinalIgnoreCase);
        if (agents.Count == 0)
            AppLog.Warning("Ability props could not be grouped because no agent assets were loaded.");
        return agents;
    }

    private static string? GetAgentCodename(string path)
    {
        const string marker = "/Characters/";
        var start = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        var codename = path[(start + marker.Length)..].Split('/')[0];
        return string.IsNullOrWhiteSpace(codename) ? null : codename;
    }

    private async Task DoLoad(FAssetData data, bool random = false,
        IReadOnlyDictionary<string, AssetSelectorItem>? abilityAgents = null)
    {
        await PauseState.WaitIfPaused();
        var actualAsset = new UObject();
        var uiAsset = new UObject();
        var firstTag = data.ObjectPath;

        if (firstTag.Contains("NPE") || firstTag.Contains("Random")) return;

        try
        {
            actualAsset = AppVM.CUE4ParseVM.Provider.LoadPackageObject(firstTag);
        }
        catch
        {
            try
            {
                actualAsset = AppVM.CUE4ParseVM.Provider.LoadPackageObject(firstTag + "_C");
            }
            catch (Exception ex2)
            {
                AppLog.Warning($"[{AssetType}] LoadPackageObject failed even with _C fallback for: {firstTag}\n{ex2}");
                return;
            }
        }
        if (actualAsset == null) return;

        if (actualAsset is not UBlueprintGeneratedClass uBlueprintGeneratedClass)
        {
            AppLog.Warning($"[{AssetType}] Loaded asset was not a UBlueprintGeneratedClass for: {firstTag} (actual type: {actualAsset.GetType().Name})");
            return;
        }

        var classDefaultObject = uBlueprintGeneratedClass.ClassDefaultObject?.Load();
        if (classDefaultObject == null)
        {
            AppLog.Warning($"[{AssetType}] ClassDefaultObject was null/failed to load for: {firstTag}");
            return;
        }

        actualAsset = classDefaultObject;
        var mainA = actualAsset;
        AssetSelectorItem? abilityAgent = null;
        var abilityCodename = string.Empty;

        if (AssetType != EAssetType.AbilityProp &&
            actualAsset.TryGetValue(out UBlueprintGeneratedClass? uiObject, "UIData"))
        {
            var uiDefaultObject = uiObject?.ClassDefaultObject?.Load();
            if (uiDefaultObject != null)
                uiAsset = uiDefaultObject;
        }

        // switch on asset type
        var loadable = "None";
        var itemAssetType = AssetType;
        switch (AssetType)
        {
            case EAssetType.Character:
                loadable = "Character";
                break;
            case EAssetType.Weapon:
            case EAssetType.Melee:
            {
                var hasLevels = actualAsset.TryGetValue<UBlueprintGeneratedClass[]>(out var bGg, "Levels");
                if (!hasLevels)
                {
                    AppLog.Warning($"[Weapon] No 'Levels' property found for: {firstTag}");
                    return;
                }
                if (bGg is not { Length: > 0 })
                {
                    AppLog.Warning($"[Weapon] 'Levels' property was empty for: {firstTag}");
                    return;
                }
                var weaponDefaultObject = bGg[0]?.ClassDefaultObject?.Load();
                if (weaponDefaultObject is null)
                {
                    AppLog.Warning($"[Weapon] Levels[0].ClassDefaultObject.Load() returned null for: {firstTag}");
                    return;
                }

                actualAsset = weaponDefaultObject;
                var isMelee = IsMelee(data, mainA, uiAsset, actualAsset);
                if ((AssetType == EAssetType.Melee) != isMelee) return;
                loadable = "None";
                break;
            }
            case EAssetType.Map:
            {
                // the world itself is only loaded on export: it pulls in hundreds of packages
                if (string.IsNullOrEmpty(actualAsset.GetOrDefault<string>("MapURL"))) return;
                break;
            }
            case EAssetType.Spray:
                loadable = "None";
                break;
            case EAssetType.AbilityProp:
            {
                abilityCodename = GetAgentCodename(firstTag) ?? string.Empty;
                if (abilityAgents is null || !abilityAgents.TryGetValue(abilityCodename, out abilityAgent) ||
                    !actualAsset.TryGetValue(out UBlueprintGeneratedClass? equippableClass, "Equippable") ||
                    equippableClass?.ClassDefaultObject?.Load() is not { } equippable)
                    return;

                actualAsset = equippable;
                if (ExportHelpers.AbilityMeshComponents(actualAsset).Count == 0) return;
                loadable = "None";
                break;
            }
            case EAssetType.Flex:
            {
                // the totem equippable holds what the agent shows off
                if (!actualAsset.TryGetValue(out UBlueprintGeneratedClass? totemClass, "Totem") ||
                    totemClass?.ClassDefaultObject?.Load() is not { } totem)
                    return;

                actualAsset = totem;
                if (ExportHelpers.FlexMeshes(actualAsset).Count == 0) return;
                loadable = "None";
                break;
            }
            case EAssetType.GunBuddy:
            {
                if (actualAsset.TryGetValue<UBlueprintGeneratedClass[]>(out var bGb, "Levels") &&
                    bGb is { Length: > 0 } &&
                    bGb[0]?.ClassDefaultObject?.Load() is { } buddyDefaultObject)
                {
                    actualAsset = buddyDefaultObject;
                }
                else
                {
                    return;
                }

                loadable = "CharmAttachment";
                break;
            }
        }

        if (loadable != "None")
        {
            if (actualAsset.TryGetValue(out UBlueprintGeneratedClass? blueprintObject, loadable))
            {
                var blueprintDefaultObject = blueprintObject?.ClassDefaultObject?.Load();
                if (blueprintDefaultObject != null)
                    actualAsset = blueprintDefaultObject;
                else
                    return;
            }
            else
            {
                return;
            }
        }

        if (AssetType == EAssetType.AbilityProp &&
            mainA.TryGetValue(out UBlueprintGeneratedClass? abilityUiObject, "UIData"))
        {
            var uiDefaultObject = abilityUiObject?.ClassDefaultObject?.Load();
            if (uiDefaultObject != null)
                uiAsset = uiDefaultObject;
        }

        // Some agents (e.g. KAY/O) have two data assets with different UI assets but the same
        // display name, so the name is part of the key for agents.
        var dedupeKey = AssetType switch
        {
            EAssetType.Character or EAssetType.Map => uiAsset.GetOrDefault("DisplayName", new FText("")).Text,
            EAssetType.AbilityProp => $"{abilityCodename}:{uiAsset.Name}",
            _ => uiAsset.Name
        };
        if (string.IsNullOrEmpty(dedupeKey)) dedupeKey = uiAsset.Name;
        // the registry lists most items twice (Asset and Asset_C): skip the second before decoding its texture
        if (!string.IsNullOrEmpty(dedupeKey) && _seenDisplayIds.ContainsKey(dedupeKey)) return;

        UTexture2D? previewImage;
        ExportHelpers.SprayTexture? sprayTexture = null;
        if (AssetType == EAssetType.Spray)
        {
            try
            {
                sprayTexture = ExportHelpers.ResolveSprayTexture(mainA);
                previewImage = sprayTexture.Color;
            }
            catch (Exception ex)
            {
                AppLog.Warning($"[Spray] Could not resolve its local full-resolution texture for {firstTag}; using the icon fallback: {ex.Message}");
                previewImage = ExportHelpers.SprayFallbackIcon(uiAsset);
            }
        }
        else
        {
            previewImage = IconGetter(uiAsset);
        }
        if (previewImage is null && AssetType != EAssetType.AbilityProp) return;

        if (!string.IsNullOrEmpty(dedupeKey) && !_seenDisplayIds.TryAdd(dedupeKey, 0))
            return; // already added this one under a different asset path, skip the duplicate

        var source = previewImage ?? abilityAgent?.Texture;
        if (source == null) return;

        BitmapImage? minimap = null;
        if (AssetType == EAssetType.Map && uiAsset.TryGetValue(out UTexture2D? minimapTexture, "DisplayIcon"))
        {
            try { minimap = AssetSelectorItem.CreateIcon(minimapTexture); }
            catch (Exception ex) { AppLog.Warning($"[Map] Could not decode the minimap of {firstTag}: {ex.Message}"); }
        }

        Interlocked.Increment(ref _added);
        await Application.Current.Dispatcher.InvokeAsync(
            () =>
            {
                TargetCollection.Add(new AssetSelectorItem(actualAsset, uiAsset, mainA, source, random, itemAssetType)
                {
                    Minimap = minimap,
                    SpraySource = sprayTexture,
                    AgentName = abilityAgent?.DisplayName ?? string.Empty,
                    AgentCodename = abilityCodename
                });
                if (AssetType == EAssetType.AbilityProp)
                    AppVM.MainVM.AddAbilityPropAgentFilter(abilityCodename, abilityAgent?.DisplayName ?? string.Empty);
            },
            DispatcherPriority.Background);
    }

    private static bool IsMelee(FAssetData data, params UObject[] assets)
    {
        if (IsMeleeAssetPath(data.ObjectPath)) return true;

        if (data.TagsAndValues?.Any(tag =>
                (tag.Key.PlainText.Contains("Category", StringComparison.OrdinalIgnoreCase) &&
                 IsMeleeCategoryValue(tag.Value))) == true)
            return true;

        return assets.SelectMany(asset => asset.Properties).Any(property =>
            (property.Name.Text.Contains("Category", StringComparison.OrdinalIgnoreCase) &&
             IsMeleeCategoryValue(property.Tag?.ToString())));
    }

    // Some Valorant builds omit the category enum from skin data; package and chroma paths retain it.
    private static bool IsMeleeAssetPath(string? value) =>
        value?.Contains("/Equippables/Melee/", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsMeleeCategoryValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var enumValue = value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        var category = enumValue.Split(':', '.').LastOrDefault();
        return string.Equals(category, "Melee", StringComparison.OrdinalIgnoreCase);
    }
}
