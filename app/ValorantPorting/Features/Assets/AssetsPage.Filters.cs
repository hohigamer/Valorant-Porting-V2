using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.Features.Assets;

/// <summary>The filters beside the search box: agent, map, animation and audio pickers.</summary>
public partial class AssetsPage
{
    private string[] _agents = Array.Empty<string>();
    private string[] _audioGroups = Array.Empty<string>();
    private bool _fillingFilters;

    private void InitFilters()
    {
        Animations.AgentsReady += agents =>
        {
            var selected = AnimationAgent.SelectedIndex > 0 ? AnimationAgent.SelectedItem as string : null;
            _agents = agents;
            AnimationAgent.ItemsSource = new[] { LocalizationManager.Get("AllAgents") }.Concat(agents).ToArray();
            AnimationAgent.SelectedIndex = Math.Max(0, AnimationAgent.Items.IndexOf(selected));
        };
        AudioPanel.GroupsReady += groups =>
        {
            var selected = AudioGroup.SelectedIndex > 0 ? AudioGroup.SelectedItem as string : null;
            _audioGroups = groups;
            _fillingFilters = true;
            AudioGroup.ItemsSource = new[] { LocalizationManager.Get("AudioAllGroups") }.Concat(groups).ToArray();
            AudioGroup.SelectedIndex = Math.Max(0, AudioGroup.Items.IndexOf(selected));
            _fillingFilters = false;
        };
        LocalizeFilters();
        LocalizationManager.LanguageChanged += LocalizeFilters;
    }

    private void LocalizeFilters()
    {
        var type = Math.Max(0, AnimationType.SelectedIndex);
        var agent = Math.Max(0, AnimationAgent.SelectedIndex);
        AnimationType.ItemsSource = Enumerable.Range(0, AnimationEntry.Categories.Length).Select(AnimationEntry.Label).ToArray();
        AnimationType.SelectedIndex = type;
        AnimationAgent.ItemsSource = new[] { LocalizationManager.Get("AllAgents") }.Concat(_agents).ToArray();
        AnimationAgent.SelectedIndex = Math.Min(agent, AnimationAgent.Items.Count - 1);
        _fillingFilters = true;
        var sound = Math.Max(0, AudioType.SelectedIndex);
        var group = Math.Max(0, AudioGroup.SelectedIndex);
        AudioType.ItemsSource = Enumerable.Range(0, AudioEntry.CategoryCount).Select(AudioEntry.Label).ToArray();
        AudioType.SelectedIndex = sound;
        AudioGroup.ItemsSource = new[] { LocalizationManager.Get("AudioAllGroups") }.Concat(_audioGroups).ToArray();
        AudioGroup.SelectedIndex = Math.Min(group, AudioGroup.Items.Count - 1);
        _fillingFilters = false;
    }

    /// <summary>Shows only the filters that apply to <paramref name="assetType"/>.</summary>
    private void ShowFilters(EAssetType assetType)
    {
        AbilityAgentFilterFrame.Visibility = assetType == EAssetType.AbilityProp
            ? Visibility.Visible
            : Visibility.Collapsed;
        MapFilterFrame.Visibility = assetType == EAssetType.Prop ? Visibility.Visible : Visibility.Collapsed;
        AnimationFilters.Visibility = assetType == EAssetType.Animation ? Visibility.Visible : Visibility.Collapsed;
        AudioFilters.Visibility = assetType == EAssetType.Audio ? Visibility.Visible : Visibility.Collapsed;
        AssetActions.Visibility = assetType is EAssetType.Prop or EAssetType.Animation or EAssetType.Audio ? Visibility.Collapsed : Visibility.Visible;
    }

    private void FilterProps(object sender, SelectionChangedEventArgs e) => UpdateBrowsers();
    private void FilterAnimations(object sender, SelectionChangedEventArgs e) => UpdateBrowsers();
    private void FilterAudio(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingFilters) return;
        // A new type lists other sources; the source filter starts over.
        if (sender == AudioType && AudioGroup.SelectedIndex > 0) { _fillingFilters = true; AudioGroup.SelectedIndex = 0; _fillingFilters = false; }
        UpdateBrowsers();
    }

    private void OnAbilityAgentFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, sender))
            ApplySearch(sender, e);
    }

    /// <summary>Applies the search, the filters and the sort order to the props, animations or audio browser on screen.</summary>
    private void UpdateBrowsers()
    {
        if (Animations != null && AssetControls.SelectedContent == Animations)
            Animations.Filter(SearchBox.Text, AnimationAgent.SelectedIndex > 0 ? AnimationAgent.SelectedItem as string : null,
                AnimationType.SelectedIndex > 0 ? AnimationEntry.Categories[AnimationType.SelectedIndex] : null, _sortDescending);
        if (AudioPanel != null && AssetControls.SelectedContent == AudioPanel)
            AudioPanel.Filter(SearchBox.Text, Math.Max(0, AudioType.SelectedIndex), AudioGroup.SelectedIndex > 0 ? AudioGroup.SelectedItem as string : null, _sortDescending);
        if (Props == null || AssetControls.SelectedContent != Props) return;
        Props.Filter(SearchBox.Text, MapFilter.SelectedIndex > 0 && MapFilter.SelectedItem is ComboBoxItem map ? (map.Tag ?? map.Content)?.ToString() : null, _sortDescending);
    }
}
