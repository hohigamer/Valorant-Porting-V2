using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CUE4Parse.UE4.Assets.Exports;
using ValorantPorting.AppUtils;
using ValorantPorting.Views.Controls;
using StyleSelector = ValorantPorting.Views.Controls.StyleSelector;

namespace ValorantPorting.ViewModels;

/// <summary>One level of a weapon skin in the preview; the last one is the fully upgraded skin.</summary>
public sealed partial class LevelOption(int number, bool highest) : ObservableObject
{
    public int Number { get; } = number;
    public bool Highest { get; } = highest;
    public string Label { get; } = number.ToString();
    public string Help { get; } = string.Format(LocalizationManager.Get("SkinLevelName"), number);
    [ObservableProperty] private bool isSelected = highest;
}

public sealed partial class CardArtOption(string property, bool selected) : ObservableObject
{
    /// <summary>The card property holding the texture: LargeArt, WideArt or SmallArt.</summary>
    public string Property { get; } = property;
    public string Label { get; } = LocalizationManager.Get(Key(property));
    public string Help { get; } = LocalizationManager.Get(Key(property) + "Help");
    [ObservableProperty] private bool isSelected = selected;
    private static string Key(string property) => property switch { "WideArt" => "CardWide", "SmallArt" => "CardSmall", _ => "CardTall" };
}

/// <summary>The preview drawer: the selected asset, its chromas, levels and card artworks, and the PNG export.</summary>
public partial class MainViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StyleImage))]
    [NotifyPropertyChangedFor(nameof(StyleVisibility))]
    private IExportableAsset? currentAsset;

    [ObservableProperty] private System.Windows.Thickness drawerMargin = new(0, 0, 352, 0);
    public void IconReady() => OnPropertyChanged(nameof(StyleImage));

    [ObservableProperty] private string exportStatus = "";

    // The status lives in the preview: a finished export must not follow the next selection.
    partial void OnCurrentAssetChanged(IExportableAsset? value)
    {
        ExportStatus = "";
        CardPreview = null;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StyleImage))]
    [NotifyPropertyChangedFor(nameof(StyleVisibility))]
    private List<IExportableAsset> extendedAssets = new();

    [ObservableProperty] private ObservableCollection<StyleSelector> styles = new();
    public ObservableCollection<LevelOption> Levels { get; } = new();
    /// <summary>Skin level to export, or 0 for the highest one.</summary>
    public int SelectedLevel => Levels.FirstOrDefault(l => l.IsSelected) is { Highest: false } level ? level.Number : 0;
    /// <summary>Player cards: the artworks the card has, the selected one is previewed and exported.</summary>
    public ObservableCollection<CardArtOption> CardArts { get; } = new();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StyleImage))]
    private ImageSource? cardPreview;

    public ImageSource? StyleImage => CardPreview ?? CurrentAsset?.FullSource;
    public Visibility StyleVisibility => CurrentAsset is null ? Visibility.Collapsed : Visibility.Visible;

    public UObject? GetSelectedStyles()
    {
        return Styles
            .Select(style => style.Options.SelectedItem as StyleSelectorItem)
            .FirstOrDefault(item => item is not null)?.ObjectData;
    }

    [RelayCommand]
    public async Task ExportSprayPng()
    {
        if (CurrentAsset is not AssetSelectorItem { aType: EAssetType.Spray or EAssetType.Card } asset)
        {
            AppLog.Warning("Select a spray or a player card before exporting a PNG.");
            return;
        }
        var art = asset.IsCard ? CardArts.FirstOrDefault(a => a.IsSelected) ?? CardArts.FirstOrDefault() : null;
        if (asset.IsCard && art == null) return;

        var safeName = string.Concat(asset.DisplayName.Select(character =>
            Path.GetInvalidFileNameChars().Contains(character) ? '_' : character)).Trim();
        if (string.IsNullOrWhiteSpace(safeName)) safeName = asset.IsCard ? "Card" : "Spray";
        if (art != null && CardArts.Count > 1) safeName += " (" + art.Label + ")";

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            AddExtension = true,
            DefaultExt = ".png",
            FileName = safeName + ".png",
            Filter = "PNG image (*.png)|*.png",
            InitialDirectory = AppFolders.Assets.FullName,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(Application.Current.MainWindow) != true) return;

        try
        {
            ExportStatus = LocalizationManager.Get("ExportingPng");
            var texturePath = art != null
                ? await Exporter.ExportCardArt(asset.MainAsset, art.Property)
                : await Exporter.ExportSprayTexture(asset.MainAsset);
            if (!Path.GetFullPath(texturePath).Equals(Path.GetFullPath(dialog.FileName), StringComparison.OrdinalIgnoreCase))
                await Task.Run(() => File.Copy(texturePath, dialog.FileName, true));
            if (ReferenceEquals(CurrentAsset, asset))
                ExportStatus = LocalizationManager.Get(asset.IsCard ? "CardExported" : "SprayExported");
            AppLog.Information($"Exported PNG for {asset.DisplayName} to {dialog.FileName}");
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(CurrentAsset, asset))
                ExportStatus = LocalizationManager.Get(asset.IsCard ? "CardExportFailed" : "SprayExportFailed");
            AppLog.Error($"PNG export of {asset.DisplayName} failed: {ex.Message}");
            Serilog.Log.Error(ex, "PNG export failed");
        }
    }
}
