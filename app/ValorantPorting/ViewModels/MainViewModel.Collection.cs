using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ValorantPorting.AppUtils;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.ViewModels;

public sealed record AbilityPropAgentFilter(string Codename, string DisplayName);

/// <summary>The asset collection: the category lists, the ability prop agent filter, the search and the saved-list loader.</summary>
public partial class MainViewModel
{
    [ObservableProperty] private ObservableCollection<AssetSelectorItem> outfits = new();
    [ObservableProperty] private ObservableCollection<AssetSelectorItem> weapons = new();
    [ObservableProperty] private ObservableCollection<AssetSelectorItem> melees = new();
    [ObservableProperty] private ObservableCollection<AssetSelectorItem> gunbuddies = new();
    [ObservableProperty] private ObservableCollection<AssetSelectorItem> flexes = new();
    [ObservableProperty] private ObservableCollection<AssetSelectorItem> maps = new();
    [ObservableProperty] private ObservableCollection<AssetSelectorItem> sprays = new();
    [ObservableProperty] private ObservableCollection<AssetSelectorItem> cards = new();
    [ObservableProperty] private ObservableCollection<AssetSelectorItem> abilityProps = new();
    [ObservableProperty]
    private ObservableCollection<AbilityPropAgentFilter> abilityPropAgentFilters =
        new() { new(string.Empty, LocalizationManager.Get("AllAgents")) };
    [ObservableProperty] private string selectedAbilityAgent = string.Empty;
    [ObservableProperty] private bool isAbilityPropsLoading;
    // The open category is still scanning the registry; its list is empty because it is not loaded yet.
    [ObservableProperty] private bool isCategoryLoading;

    public void RefreshAbilityPropAgentFilters()
    {
        var filters = new ObservableCollection<AbilityPropAgentFilter>
        {
            new(string.Empty, LocalizationManager.Get("AllAgents"))
        };
        foreach (var group in AbilityProps
                     .Where(item => !string.IsNullOrWhiteSpace(item.AgentCodename) &&
                                    !string.IsNullOrWhiteSpace(item.AgentName))
                     .GroupBy(item => item.AgentCodename, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(group => group.First().AgentName, StringComparer.CurrentCultureIgnoreCase))
            filters.Add(new AbilityPropAgentFilter(group.Key, group.First().AgentName));

        AbilityPropAgentFilters = filters;
        if (!filters.Any(filter => filter.Codename == SelectedAbilityAgent))
            SelectedAbilityAgent = string.Empty;
    }

    public void AddAbilityPropAgentFilter(string codename, string agentName)
    {
        if (AbilityPropAgentFilters.Any(filter =>
                string.Equals(filter.Codename, codename, StringComparison.OrdinalIgnoreCase)))
            return;

        AbilityPropAgentFilters.Add(new AbilityPropAgentFilter(codename, agentName));
    }

    public EAssetType CurrentAssetType;
    public IEnumerable<AssetSelectorItem> AllAssets => Outfits.Concat(Weapons).Concat(Melees)
        .Concat(Gunbuddies).Concat(Maps).Concat(Sprays).Concat(AbilityProps).Concat(Flexes);
    public IEnumerable<AssetSelectorItem> Selection { get; set; } = Array.Empty<AssetSelectorItem>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearchActive))]
    private string searchText = string.Empty;
    public bool IsSearchActive => !string.IsNullOrWhiteSpace(SearchText);
    [RelayCommand] private void ClearSearch() => SearchText = string.Empty;

    /// <summary>True while a saved list is unpausing loaders, so category switches keep every handler running.</summary>
    internal bool LoadingIndex { get; private set; }

    /// <summary>Unpauses and runs the loaders for the given kinds; used when restoring a saved list.</summary>
    public async Task LoadKinds(IEnumerable<EAssetType> kinds)
    {
        if (!IsReady || AssetHandler is not { } handler) throw new InvalidOperationException(LocalizationManager.Get("VPStatus"));
        LoadingIndex = true;
        try
        {
            foreach (var kind in kinds.Distinct())
            {
                if (!handler.Handlers.TryGetValue(kind, out var h)) throw new InvalidDataException();
                if (h.PrerequisiteHandler is { } p) p.PauseState.Unpause();
                h.PauseState.Unpause();
                await h.Execute();
            }
        }
        finally { LoadingIndex = false; }
    }
}
