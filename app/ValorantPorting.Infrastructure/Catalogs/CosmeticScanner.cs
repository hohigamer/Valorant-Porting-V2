using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse.UE4.AssetRegistry.Objects;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.Engine;

namespace ValorantPorting.Infrastructure.Catalogs;

/// <summary>One cosmetic found by a <see cref="CosmeticScanner"/>: the objects its card and its export are built from.</summary>
/// <param name="Asset">What is exported: the skin level, the charm attachment, the character blueprint...</param>
/// <param name="UIAsset">Name, description and icon.</param>
/// <param name="MainAsset">The data asset listed by the asset registry.</param>
/// <param name="Icon">The card thumbnail.</param>
public sealed record Cosmetic(EAssetType Type, UObject Asset, UObject UIAsset, UObject MainAsset, UTexture2D Icon)
{
    public SprayTexture? Spray { get; init; }
    public UTexture2D? Minimap { get; init; }
    public string AgentName { get; init; } = string.Empty;
    public string AgentCodename { get; init; } = string.Empty;

    /// <summary>The localized name, or the asset name for the few cosmetics that ship without one.</summary>
    public static string DisplayName(UObject uiAsset) =>
        uiAsset.GetOrDefault("DisplayName", new FText("")).Text is { } name && !string.IsNullOrWhiteSpace(name)
            ? name.Trim()
            : Regex.Replace(uiAsset.Name ?? string.Empty, "_?(UIData|PrimaryAsset)$", "", RegexOptions.IgnoreCase).Replace('_', ' ').Trim();
}

/// <summary>An agent found by the character scan; ability props are grouped and illustrated by agent.</summary>
public sealed record AgentEntry(string Codename, string Name, string MainPath, GameObjectRef<UTexture2D> Icon);

/// <summary>
/// Finds every cosmetic of one category in the asset registry and loads what its card needs.
/// A scan runs once per session, on worker threads, and can be paused between two items.
/// </summary>
public sealed class CosmeticScanner
{
    private readonly string[] _classNames;
    private readonly Func<UObject, UTexture2D?> _icon;
    private readonly RunOnce _run = new();
    private volatile bool _loaded;
    private int _added;
    // Some cosmetics have two asset paths that resolve to the same visible entry: dedupe on what is shown.
    private readonly ConcurrentDictionary<string, byte> _seen = new();
    private readonly ConcurrentQueue<AgentEntry> _agents = new();

    private CosmeticScanner(EAssetType type, Func<UObject, UTexture2D?> icon, params string[] classNames)
    {
        Type = type;
        _icon = icon;
        _classNames = classNames;
    }

    public EAssetType Type { get; }
    public ScanGate Gate { get; } = new();
    public WorkCounter Progress { get; } = new();
    /// <summary>A scan that must finish first: ability props need the agents.</summary>
    public CosmeticScanner? Prerequisite { get; private init; }
    public bool HasStarted => _run.HasStarted;
    public bool IsLoaded => _loaded;
    /// <summary>The agents found so far; complete once the character scan is loaded.</summary>
    public IReadOnlyList<AgentEntry> Agents => _agents.ToArray();

    /// <summary>The scanners of every card category, by type.</summary>
    public static IReadOnlyDictionary<EAssetType, CosmeticScanner> All()
    {
        var characters = new CosmeticScanner(EAssetType.Character, DisplayIcon, "CharacterDataAsset");
        return new[]
        {
            characters,
            new CosmeticScanner(EAssetType.Weapon, DisplayIcon, "EquippableSkinDataAsset"),
            new CosmeticScanner(EAssetType.Melee, DisplayIcon, "EquippableSkinDataAsset"),
            new CosmeticScanner(EAssetType.GunBuddy, DisplayIcon, "EquippableCharmDataAsset"),
            new CosmeticScanner(EAssetType.Map, MapIcon, "MapDataAsset"),
            new CosmeticScanner(EAssetType.Spray, SprayTexture.FallbackIcon, "SprayDataAsset"),
            new CosmeticScanner(EAssetType.AbilityProp, DisplayIcon, "AbilityDataAsset") { Prerequisite = characters },
            new CosmeticScanner(EAssetType.Flex, DisplayIcon, "TotemDataAsset"),
            new CosmeticScanner(EAssetType.Card, DisplayIcon, "PlayerCardDataAsset"),
        }.ToDictionary(scanner => scanner.Type);
    }

    private static UTexture2D? DisplayIcon(UObject uiAsset)
    {
        uiAsset.TryGetValue(out UTexture2D? icon, "DisplayIcon");
        return icon;
    }

    // The 16:9 loading screen; the 456x100 list banner is too small to be readable on a card.
    private static UTexture2D? MapIcon(UObject uiAsset)
    {
        foreach (var name in new[] { "ListViewIconTall", "ListViewIcon", "BackgroundImage" })
            if (uiAsset.TryGetValue(out UTexture2D? image, name) && image?.PlatformData is { } platform &&
                platform.SizeX >= platform.SizeY && platform.SizeX >= 1000)
                return image;
        return null;
    }

    /// <summary>
    /// Scans the category once, calling <paramref name="found"/> on a worker thread for each new cosmetic.
    /// Every later call returns the same task, so callers that arrive mid-scan wait for its end. A scan that
    /// failed runs again on the next call and only adds what the first one missed.
    /// </summary>
    public Task Run(GameSession game, Func<Cosmetic, Task> found) => _run.Run(() => Task.Run(() => Scan(game, found)));

    private async Task Scan(GameSession game, Func<Cosmetic, Task> found)
    {
        if (game.AssetDataBuffers.Count == 0)
        {
            AppLog.Warning("Asset handler could not initialize because no asset data buffers were available.");
            return;
        }
        try
        {
            var agents = Type == EAssetType.AbilityProp ? AgentLookup() : null;
            var items = Find(game, agents);
            AppLog.Information($"{Type} handler found {items.Count} matching items.");
            // A scan run again after a failure counts on from where the first one stopped.
            Progress.Total = Progress.Done + items.Count;
            var clock = Stopwatch.StartNew();

            if (Type == EAssetType.Map)
            {
                // Few entries, and deterministic: when two maps share a name (The Range has a V1 and a
                // V2 data asset) the newest one, sorted last by path, must win the dedupe.
                foreach (var data in items.OrderByDescending(item => item.ObjectPath, StringComparer.OrdinalIgnoreCase))
                {
                    await TryLoad(game, data, agents, found);
                    Progress.Add();
                }
            }
            else
            {
                await Parallel.ForEachAsync(items, async (data, _) =>
                {
                    try { await TryLoad(game, data, agents, found); }
                    finally { Progress.Add(); }
                });
            }
            AppLog.Information($"{Type} handler loaded {_added} items in {clock.Elapsed.TotalSeconds:F1}s.");
            _loaded = true;
        }
        catch (Exception ex)
        {
            AppLog.Error($"{Type} handler failed after {_added} items, it will try again: {ex.Message}");
            throw;
        }
    }

    private List<FAssetData> Find(GameSession game, IReadOnlyDictionary<string, AgentEntry>? agents)
    {
        var items = new List<FAssetData>();
        var seenTypes = new HashSet<string>();
        var added = new HashSet<string>();
        foreach (var data in game.AssetDataBuffers)
        {
            if (data?.TagsAndValues is null) continue;
            foreach (var tag in data.TagsAndValues)
            {
                if (tag.Key.PlainText != "PrimaryAssetType") continue;
                seenTypes.Add(tag.Value);
                if (!_classNames.Contains(tag.Value)) continue;

                if (Type == EAssetType.AbilityProp)
                {
                    var codename = GetAgentCodename(data.ObjectPath);
                    if (codename is null || agents?.ContainsKey(codename) != true ||
                        data.ObjectPath.Contains("/Console/", StringComparison.OrdinalIgnoreCase) ||
                        data.ObjectPath.Contains("NPE", StringComparison.OrdinalIgnoreCase) ||
                        data.ObjectPath.Contains("Random", StringComparison.OrdinalIgnoreCase))
                        continue;
                }
                if (Type is EAssetType.Weapon or EAssetType.Melee && (Type == EAssetType.Melee) != IsMelee(data)) continue;
                if (added.Add(data.ObjectPath)) items.Add(data);
            }
        }
        if (items.Count == 0)
            AppLog.Warning($"No items found for {string.Join(", ", _classNames)}. Available PrimaryAssetType values: {string.Join(", ", seenTypes)}");
        return items;
    }

    private Dictionary<string, AgentEntry> AgentLookup()
    {
        var agents = (Prerequisite?.Agents ?? Array.Empty<AgentEntry>())
            .GroupBy(agent => agent.Codename, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        if (agents.Count == 0)
            AppLog.Warning("Ability props could not be grouped because no agent assets were loaded.");
        return agents;
    }

    // One broken cosmetic must not stop the rest of its category.
    private async Task TryLoad(GameSession game, FAssetData data, IReadOnlyDictionary<string, AgentEntry>? agents, Func<Cosmetic, Task> found)
    {
        try
        {
            if (await Load(game, data, agents) is { } cosmetic) await found(cosmetic);
        }
        catch (Exception ex)
        {
            AppLog.Warning($"[{Type}] Skipped {data.ObjectPath}: {ex.Message}");
        }
    }

    private async Task<Cosmetic?> Load(GameSession game, FAssetData data, IReadOnlyDictionary<string, AgentEntry>? agents)
    {
        await Gate.WaitAsync();
        var path = data.ObjectPath;
        if (path.Contains("NPE") || path.Contains("Random")) return null;

        UObject loaded;
        try
        {
            loaded = game.Provider.LoadPackageObject(path);
        }
        catch
        {
            try
            {
                loaded = game.Provider.LoadPackageObject(path + "_C");
            }
            catch (Exception ex)
            {
                AppLog.Warning($"[{Type}] LoadPackageObject failed even with _C fallback for: {path}\n{ex}");
                return null;
            }
        }
        if (loaded == null) return null;
        if (loaded is not UBlueprintGeneratedClass blueprint)
        {
            AppLog.Warning($"[{Type}] Loaded asset was not a UBlueprintGeneratedClass for: {path} (actual type: {loaded.GetType().Name})");
            return null;
        }
        var main = blueprint.ClassDefaultObject?.Load();
        if (main == null)
        {
            AppLog.Warning($"[{Type}] ClassDefaultObject was null/failed to load for: {path}");
            return null;
        }

        var asset = main;
        var uiAsset = new UObject();
        AgentEntry? agent = null;
        var codename = string.Empty;

        if (Type != EAssetType.AbilityProp && main.TryGetValue(out UBlueprintGeneratedClass? uiClass, "UIData") &&
            uiClass?.ClassDefaultObject?.Load() is { } ui)
            uiAsset = ui;

        var loadable = "None";
        switch (Type)
        {
            case EAssetType.Character:
                loadable = "Character";
                break;
            case EAssetType.Weapon:
            case EAssetType.Melee:
            {
                if (!main.TryGetValue<UBlueprintGeneratedClass[]>(out var levels, "Levels"))
                {
                    AppLog.Warning($"[Weapon] No 'Levels' property found for: {path}");
                    return null;
                }
                if (levels is not { Length: > 0 })
                {
                    AppLog.Warning($"[Weapon] 'Levels' property was empty for: {path}");
                    return null;
                }
                if (levels[0]?.ClassDefaultObject?.Load() is not { } level)
                {
                    AppLog.Warning($"[Weapon] Levels[0].ClassDefaultObject.Load() returned null for: {path}");
                    return null;
                }
                asset = level;
                if ((Type == EAssetType.Melee) != IsMelee(data, main, uiAsset, asset)) return null;
                break;
            }
            case EAssetType.Map:
                // the world itself is only loaded on export: it pulls in hundreds of packages
                if (string.IsNullOrEmpty(main.GetOrDefault<string>("MapURL"))) return null;
                break;
            case EAssetType.AbilityProp:
            {
                codename = GetAgentCodename(path) ?? string.Empty;
                if (agents is null || !agents.TryGetValue(codename, out agent) ||
                    !main.TryGetValue(out UBlueprintGeneratedClass? equippableClass, "Equippable") ||
                    equippableClass?.ClassDefaultObject?.Load() is not { } equippable)
                    return null;
                asset = equippable;
                if (ModelExporter.AbilityMeshComponents(asset).Count == 0) return null;
                if (main.TryGetValue(out UBlueprintGeneratedClass? abilityUi, "UIData") &&
                    abilityUi?.ClassDefaultObject?.Load() is { } abilityUiAsset)
                    uiAsset = abilityUiAsset;
                break;
            }
            case EAssetType.Flex:
            {
                // the totem equippable holds what the agent shows off
                if (!main.TryGetValue(out UBlueprintGeneratedClass? totemClass, "Totem") ||
                    totemClass?.ClassDefaultObject?.Load() is not { } totem)
                    return null;
                asset = totem;
                if (ModelExporter.FlexMeshes(asset).Count == 0) return null;
                break;
            }
            case EAssetType.GunBuddy:
            {
                if (!main.TryGetValue<UBlueprintGeneratedClass[]>(out var levels, "Levels") || levels is not { Length: > 0 } ||
                    levels[0]?.ClassDefaultObject?.Load() is not { } level)
                    return null;
                asset = level;
                loadable = "CharmAttachment";
                break;
            }
        }

        if (loadable != "None")
        {
            if (!asset.TryGetValue(out UBlueprintGeneratedClass? loadableClass, loadable) ||
                loadableClass?.ClassDefaultObject?.Load() is not { } loadableObject)
                return null;
            asset = loadableObject;
        }

        // Some agents (e.g. KAY/O) have two data assets with different UI assets but the same
        // display name, so the name is part of the key for agents.
        var key = Type switch
        {
            EAssetType.Character or EAssetType.Map => uiAsset.GetOrDefault("DisplayName", new FText("")).Text,
            EAssetType.AbilityProp => $"{codename}:{uiAsset.Name}",
            _ => uiAsset.Name
        };
        if (string.IsNullOrEmpty(key)) key = uiAsset.Name;
        // the registry lists most items twice (Asset and Asset_C): skip the second before decoding its texture
        if (!string.IsNullOrEmpty(key) && _seen.ContainsKey(key)) return null;

        UTexture2D? icon;
        SprayTexture? spray = null;
        if (Type == EAssetType.Spray)
        {
            try
            {
                spray = SprayTexture.Resolve(main);
                icon = spray.Color;
            }
            catch (Exception ex)
            {
                AppLog.Warning($"[Spray] Could not resolve its local full-resolution texture for {path}; using the icon fallback: {ex.Message}");
                icon = SprayTexture.FallbackIcon(uiAsset);
            }
        }
        else icon = _icon(uiAsset);
        if (icon is null && Type != EAssetType.AbilityProp) return null;

        if (!string.IsNullOrEmpty(key) && !_seen.TryAdd(key, 0)) return null; // added under another asset path

        // Ability props without an icon of their own show their agent.
        icon ??= agent?.Icon.Value;
        if (icon == null) return null;

        UTexture2D? minimap = null;
        if (Type == EAssetType.Map) uiAsset.TryGetValue(out minimap, "DisplayIcon");

        if (Type == EAssetType.Character)
        {
            var mainPath = main.Owner == null ? string.Empty : main.GetPathName();
            if (GetAgentCodename(mainPath) is { } agentCodename)
                _agents.Enqueue(new AgentEntry(agentCodename, Cosmetic.DisplayName(uiAsset), mainPath, new GameObjectRef<UTexture2D>(icon, game)));
        }

        Interlocked.Increment(ref _added);
        return new Cosmetic(Type, asset, uiAsset, main, icon)
        {
            Spray = spray,
            Minimap = minimap,
            AgentName = agent?.Name ?? string.Empty,
            AgentCodename = codename
        };
    }

    /// <summary>The agent folder a character asset lives in, such as "Wushu" for Jett, or null outside /Characters/.</summary>
    public static string? GetAgentCodename(string path)
    {
        const string marker = "/Characters/";
        var start = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        var codename = path[(start + marker.Length)..].Split('/')[0];
        return string.IsNullOrWhiteSpace(codename) ? null : codename;
    }

    /// <summary>Whether a skin belongs to a melee weapon, from its path, its registry tags or its properties.</summary>
    public static bool IsMelee(FAssetData data, params UObject[] assets)
    {
        if (IsMeleePath(data.ObjectPath)) return true;
        if (data.TagsAndValues?.Any(tag => tag.Key.PlainText.Contains("Category", StringComparison.OrdinalIgnoreCase) &&
                                           IsMeleeCategory(tag.Value)) == true)
            return true;
        return assets.SelectMany(asset => asset.Properties).Any(property =>
            property.Name.Text.Contains("Category", StringComparison.OrdinalIgnoreCase) && IsMeleeCategory(property.Tag?.ToString()));
    }

    // Some Valorant builds omit the category enum from skin data; package and chroma paths retain it.
    public static bool IsMeleePath(string? path) =>
        path?.Contains("/Equippables/Melee/", StringComparison.OrdinalIgnoreCase) == true;

    public static bool IsMeleeCategory(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var enumValue = value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        var category = enumValue.Split(':', '.').LastOrDefault();
        return string.Equals(category, "Melee", StringComparison.OrdinalIgnoreCase);
    }
}
