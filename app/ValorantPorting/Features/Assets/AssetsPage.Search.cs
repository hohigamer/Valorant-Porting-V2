using System;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.Features.Assets;

/// <summary>The search box: typing is debounced, then every browser is filtered at once.</summary>
public partial class AssetsPage
{
    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(140) };

    private void InitSearch() => _searchDelay.Tick += ApplySearch;

    private void StopSearch()
    {
        _searchDelay.Stop();
        _searchDelay.Tick -= ApplySearch;
    }

    /// <summary>Moves the keyboard to the search box with its text selected.</summary>
    internal void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>Clears the search and leaves the box when it has the keyboard; false otherwise.</summary>
    internal bool LeaveSearch()
    {
        if (!SearchBox.IsKeyboardFocused) return false;
        SearchBox.Clear();
        Keyboard.ClearFocus();
        return true;
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        _searchDelay.Stop();
        _searchDelay.Start();
    }

    private void ApplySearch(object? sender, EventArgs e)
    {
        _searchDelay.Stop();
        if (AssetControls is null) return;
        VM.EmptyCollectionText = VM.IsAbilityPropsLoading &&
                                           VM.CurrentAssetType == EAssetType.AbilityProp
            ? LocalizationManager.Get("LoadingAbilityProps")
            : string.IsNullOrWhiteSpace(SearchBox.Text)
                ? LocalizationManager.Get("EmptyCollection")
                : LocalizationManager.Get("NoSearchResults");
        UpdateBrowsers();
        foreach (var list in Browsers)
        {
            list.Items.Filter = item => item is AssetSelectorItem asset &&
                asset.Match(SearchBox.Text) &&
                (!ReferenceEquals(list, AbilityPropsList) ||
                 string.IsNullOrEmpty(VM.SelectedAbilityAgent) ||
                 asset.AgentCodename.Equals(VM.SelectedAbilityAgent, StringComparison.OrdinalIgnoreCase));
            list.Items.Refresh();
        }
    }
}
