using System.Linq;
using System.Windows.Controls;
using ValorantPorting.AppUtils;

namespace ValorantPorting.Features.Assets;

/// <summary>Switching category: pauses the loaders of the other categories and runs the selected one.</summary>
public partial class AssetsPage
{
    /// <summary>The index of the selected category tab.</summary>
    internal int SelectedCategory => AssetControls.SelectedIndex;

    /// <summary>Opens the Assets page on the category at <paramref name="index"/>; ignored out of range.</summary>
    internal void SelectCategory(int index)
    {
        if (index < 0 || index >= AssetControls.Items.Count) return;
        VM.ActivePage = 0;
        AssetControls.SelectedIndex = index;
        FocusSelected();
    }

    private async void OnAssetTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not TabControl tabControl) return;
        if (!ReferenceEquals(e.OriginalSource, tabControl)) return; // bubbled up from an asset ListBox
        if (AssetControls is null || VM is null || tabControl.SelectedIndex < 0) return;
        await ClosePreview(animate: false);
        FrameTrace.Mark($"category {tabControl.SelectedIndex}");
        if (VM.AssetHandler is null) return;

        var assetType = (EAssetType)((TabItem)tabControl.SelectedItem).Tag;
        ReleaseHiddenBrowsers();
        var handlers = VM.AssetHandler.Handlers;
        handlers.TryGetValue(assetType, out var activeHandler);
        if (assetType is EAssetType.Animation or EAssetType.Audio) activeHandler = handlers[EAssetType.Character];
        foreach (var handlerData in handlers.Values.Distinct())
            if (VM.LoadingIndex || ReferenceEquals(handlerData, activeHandler) || ReferenceEquals(handlerData, activeHandler?.PrerequisiteHandler))
                handlerData.PauseState.Unpause();
            else
                handlerData.PauseState.Pause();

        VM.CurrentAssetType = assetType;
        ShowFilters(assetType);
        UpdateBrowsers();
        VM.IsCategoryLoading = activeHandler is { IsLoaded: false };
        if (activeHandler is { IsLoaded: false })
        {
            await activeHandler.Execute();
            if (VM.CurrentAssetType == assetType) VM.IsCategoryLoading = false;
        }
        ScheduleIcons();
    }
}
