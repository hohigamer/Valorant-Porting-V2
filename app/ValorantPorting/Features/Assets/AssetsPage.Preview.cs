using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Objects.Engine;
using ValorantPorting.AppUtils;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;
using ValorantPorting.Views.Extensions;
using StyleSelector = ValorantPorting.Views.Controls.StyleSelector;

namespace ValorantPorting.Features.Assets;

/// <summary>
/// The preview drawer: opens on the selected card, swaps its content when the selection moves, lists
/// the styles, levels or card artworks, and closes with its dismiss animation.
/// </summary>
public partial class AssetsPage
{
    private bool _previewClosing;
    private CancellationTokenSource _previewTransition = new();

    private void StopPreview()
    {
        _previewTransition.Cancel();
        _previewTransition.Dispose();
    }

    private void CancelPreviewTransition()
    {
        _previewTransition.Cancel();
        _previewTransition.Dispose();
        _previewTransition = new CancellationTokenSource();
    }

    /// <summary>Closes the drawer and clears the selection; <paramref name="animate"/> plays the dismiss motion first.</summary>
    internal async Task ClosePreview(bool animate = true)
    {
        if (VM is null || (_previewClosing && animate)) return;
        CancelPreviewTransition();
        var token = _previewTransition.Token;
        _previewClosing = true;
        if (animate && VM.CurrentAsset is not null) { PopupMotion.Cancel(PreviewPanel); if (!await Motion.Dismiss(PreviewPanel, token)) return; }
        if (token.IsCancellationRequested) return;
        VM.CurrentAsset = null;
        VM.Styles.Clear();
        VM.Levels.Clear();
        VM.CardArts.Clear();
        foreach (var list in Browsers)
            list.UnselectAll();
        Motion.Reset(PreviewPanel);
        Motion.Reset(PreviewContent);
        _previewClosing = false;
    }

    private async void OnClosePreviewClick(object sender, RoutedEventArgs e) => await ClosePreview();

    // Pressing the selected card while the drawer is closing brings the drawer back.
    private void OnAssetCardMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_previewClosing || sender is not ListBox list || e.OriginalSource is not DependencyObject source) return;
        if (ItemsControl.ContainerFromElement(list, source) is not ListBoxItem { IsSelected: true }) return;
        CancelPreviewTransition();
        _previewClosing = false;
        PopupMotion.Drawer(PreviewPanel);
    }

    /// <summary>Shows <paramref name="selected"/> in the drawer; <paramref name="forward"/> sets the swap direction.</summary>
    private async Task ShowPreview(AssetSelectorItem selected, bool forward)
    {
        var firstOpen = VM.CurrentAsset is null || _previewClosing;
        CancelPreviewTransition();
        _previewClosing = false;
        VM.CurrentAsset = selected;
        selected.ShowIcon();
        VM.Styles.Clear();
        VM.Levels.Clear();
        VM.CardArts.Clear();
        if (firstOpen)
        {
            Motion.Reset(PreviewContent);
            PopupMotion.Drawer(PreviewPanel);
        }
        else
        {
            Motion.Show(PreviewContent, forward ? MotionVariant.SwapForward : MotionVariant.SwapBackward);
        }

        if (selected.IsCard)
        {
            await ShowCardArts(selected);
            return;
        }

        try
        {
            var chromas = selected.MainAsset.GetOrDefault("Chromas", Array.Empty<UObject>());
            var styles = new List<UObject>();
            var styleChromas = new List<UObject>();
            var levels = Array.Empty<int>();
            // loading the packages off the UI thread keeps the drawer animation smooth;
            // one broken chroma must not hide the others
            await Task.Run(() =>
            {
                if (selected.aType is EAssetType.Weapon or EAssetType.Melee)
                {
                    try { levels = ModelExporter.VisualLevels(selected.MainAsset); }
                    catch (Exception ex) { Serilog.Log.Debug(ex, "Could not read the levels of {Name}", selected.DisplayName); }
                }
                foreach (var chroma in chromas)
                {
                    try
                    {
                        if (chroma is not UBlueprintGeneratedClass style) continue;
                        if (style.ClassDefaultObject.Load()?.GetOrDefault<UObject>("UIData") is not UBlueprintGeneratedClass uiClass) continue;
                        if (uiClass.ClassDefaultObject.Load() is not { } ui) continue;
                        styles.Add(ui);
                        styleChromas.Add(chroma);
                    }
                    catch (Exception ex) { Serilog.Log.Debug(ex, "Skipped a chroma of {Name}", selected.DisplayName); }
                }
            });

            // the user may have clicked another item while the styles were loading
            if (!ReferenceEquals(VM.CurrentAsset, selected)) return;
            foreach (var level in levels) VM.Levels.Add(new LevelOption(level, level == levels[^1]));

            var styleSelector = new StyleSelector(styles.ToArray(), styleChromas.ToArray());
            if (styleSelector.Options.Items.Count == 0) return;
            VM.Styles.Add(styleSelector);
        }
        catch (Exception ex)
        {
            AppLog.Warning($"Could not load the styles of {selected.DisplayName}: {ex.Message}");
        }
    }

    /// <summary>Lists the artworks of a player card and previews the tall one.</summary>
    private async Task ShowCardArts(AssetSelectorItem card)
    {
        try
        {
            var arts = await Task.Run(() => CardArt.Properties
                .Where(property => CardArt.Get(card.MainAsset, property) != null).ToArray());
            if (!ReferenceEquals(VM.CurrentAsset, card) || arts.Length == 0) return;
            foreach (var art in arts)
            {
                var option = new CardArtOption(art, art == arts[0]);
                option.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(CardArtOption.IsSelected) && option.IsSelected) _ = PreviewCardArt(card, option);
                };
                VM.CardArts.Add(option);
            }
            await PreviewCardArt(card, VM.CardArts[0]);
        }
        catch (Exception ex)
        {
            AppLog.Warning($"Could not load the artworks of {card.DisplayName}: {ex.Message}");
        }
    }

    private async Task PreviewCardArt(AssetSelectorItem card, CardArtOption option)
    {
        try
        {
            var image = await Task.Run(() => CardArt.Get(card.MainAsset, option.Property) is { } texture
                ? AssetSelectorItem.CreateIcon(texture) : null);
            if (ReferenceEquals(VM.CurrentAsset, card) && option.IsSelected) VM.CardPreview = image;
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Could not preview the {Art} of {Name}", option.Property, card.DisplayName);
        }
    }
}
