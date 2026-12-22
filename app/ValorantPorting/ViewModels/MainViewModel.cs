using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CUE4Parse_Conversion;
using CUE4Parse.UE4.Assets.Exports;
using ValorantPorting.AppUtils;
using ValorantPorting.Export;
using ValorantPorting.Export.Blender;
using ValorantPorting.Services;
using ValorantPorting.Views;
using ValorantPorting.Views.Controls;
using StyleSelector = ValorantPorting.Views.Controls.StyleSelector;

namespace ValorantPorting.ViewModels;

public sealed record AbilityPropAgentFilter(string Codename, string DisplayName);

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

public partial class MainViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StyleImage))]
    [NotifyPropertyChangedFor(nameof(StyleVisibility))]
    private IExportableAsset? currentAsset;

    [ObservableProperty] private int activePage = 6;

    // Settings shows how much game data streaming left on disk; it changes while assets are browsed.
    partial void OnActivePageChanged(int value)
    {
        if (value == 4) _ = Settings.RefreshStreamingCacheAsync();
    }
    [ObservableProperty] private bool restartRequired;
    [ObservableProperty] private string emptyCollectionText = LocalizationManager.Get("EmptyCollection");
    [ObservableProperty] private string settingsNotice = "";
    // Why the game files could not be loaded at startup, shown at the top of Game files where it is fixed.
    [ObservableProperty] private string gameFilesProblem = "";
    [ObservableProperty] private string connectionStatus = "";
    private ECharacterPerspective _characterPerspective =
        AppSettings.Current.CharacterPerspective is ECharacterPerspective.FirstPerson or ECharacterPerspective.ThirdPerson
            ? AppSettings.Current.CharacterPerspective
            : ECharacterPerspective.ThirdPerson;
    public ECharacterPerspective CharacterPerspective
    {
        get => _characterPerspective;
        set
        {
            if (value is not (ECharacterPerspective.FirstPerson or ECharacterPerspective.ThirdPerson) ||
                !SetProperty(ref _characterPerspective, value)) return;
            AppSettings.Current.CharacterPerspective = value;
            OnPropertyChanged(nameof(IsFirstPersonSelected));
            OnPropertyChanged(nameof(IsThirdPersonSelected));
        }
    }

    public bool IsFirstPersonSelected
    {
        get => CharacterPerspective == ECharacterPerspective.FirstPerson;
        set { if (value) CharacterPerspective = ECharacterPerspective.FirstPerson; }
    }

    public bool IsThirdPersonSelected
    {
        get => CharacterPerspective == ECharacterPerspective.ThirdPerson;
        set { if (value) CharacterPerspective = ECharacterPerspective.ThirdPerson; }
    }
    [ObservableProperty] private ObservableCollection<ExportFileItem> exportFiles = new();
    public SettingsViewModel Settings { get; } = new();
    public BlenderViewModel Blender { get; } = new();

    public MainViewModel()
    {
        LocalizationManager.LanguageChanged += RelabelFiles;
        Blender.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(Blender.Port)) ConnectionStatus = string.Empty;
        };
        Settings.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(Settings.GameSource) or nameof(Settings.ArchivePath) or nameof(Settings.Language) or nameof(Settings.AppLanguage))
                SettingsNotice = string.Empty;
            if (args.PropertyName is nameof(Settings.GameSource) or nameof(Settings.ArchivePath) or nameof(Settings.GameKey))
                GameFilesProblem = string.Empty;
            if (args.PropertyName == nameof(Settings.AppLanguage))
            {
                ConnectionStatus = string.Empty;
                EmptyCollectionText = LocalizationManager.Get("EmptyCollection");
                RefreshAbilityPropAgentFilters();
            }
        };
    }

    // Every exported file is listed at once: the list is virtualized, so only visible rows cost anything.
    private ExportFileItem[] _index = Array.Empty<ExportFileItem>();
    [ObservableProperty] private string fileFilter = "";
    [ObservableProperty] private FileKind fileKind = FileKind.All;
    [ObservableProperty] private ExportFileItem? selectedFile;
    [ObservableProperty] private string fileSummary = "";
    [ObservableProperty] private bool hasExports;
    public ObservableCollection<FileKindChip> FileKinds { get; } = new();
    partial void OnFileFilterChanged(string value) => FilterFiles();
    private void RelabelFiles()
    {
        IndexKinds();
        FilterFiles();
    }
    partial void OnFileKindChanged(FileKind value) => FilterFiles();
    private void FilterFiles()
    {
        var files = _index.Where(f => (FileKind == FileKind.All || f.Kind == FileKind) &&
            (FileFilter.Length == 0 || f.RelativePath.Contains(FileFilter, StringComparison.OrdinalIgnoreCase))).ToArray();
        var selected = SelectedFile;
        ExportFiles = new ObservableCollection<ExportFileItem>(files);
        SelectedFile = selected is not null ? files.FirstOrDefault(f => f.FullPath == selected.FullPath) : null;
        FileSummary = string.Format(LocalizationManager.Get("FilesSummary"), files.Length, ExportFileItem.Format(files.Sum(f => f.Bytes)));
    }
    private void IndexKinds()
    {
        var chips = Enum.GetValues<FileKind>()
            .Select(kind => new FileKindChip(kind, LocalizationManager.Get("FileKind" + kind),
                kind == FileKind.All ? _index.Length : _index.Count(f => f.Kind == kind)))
            .Where(chip => chip.Kind == FileKind.All || chip.Count > 0).ToArray();
        // Replace the chips only when something changed, so a background refresh never resets the selection.
        if (!chips.SequenceEqual(FileKinds))
        {
            var kind = FileKind;
            FileKinds.Clear();
            foreach (var chip in chips) FileKinds.Add(chip);
            FileKind = chips.Any(c => c.Kind == kind) ? kind : FileKind.All;
        }
        HasExports = _index.Length > 0;
    }

    [RelayCommand]
    public async Task RefreshFiles()
    {
        try
        {
            var files = await Task.Run(() => Directory.Exists(App.AssetsFolder.FullName)
                ? Directory.EnumerateFiles(App.AssetsFolder.FullName, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
                    .Select(path => new FileInfo(path)).OrderByDescending(file => file.LastWriteTimeUtc)
                    .Select(file => new ExportFileItem(file.Name,
                        Path.GetRelativePath(App.AssetsFolder.FullName, file.FullName).Replace('\\', '/'), file.FullName,
                        file.Length, file.LastWriteTime)).ToArray()
                : Array.Empty<ExportFileItem>());
            _index = files;
            IndexKinds();
            FilterFiles();
        }
        catch (Exception ex)
        {
            AppLog.Error($"Could not list exported files: {ex.Message}");
        }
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
            InitialDirectory = App.AssetsFolder.FullName,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(Application.Current.MainWindow) != true) return;

        try
        {
            ExportStatus = LocalizationManager.Get("ExportingPng");
            var texturePath = art != null
                ? await ExportHelpers.ExportCardArt(asset.MainAsset, art.Property)
                : await ExportData.ExportSprayTexture(asset.MainAsset);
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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearchActive))]
    private string searchText = string.Empty;
    public bool IsSearchActive => !string.IsNullOrWhiteSpace(SearchText);
    [RelayCommand] private void ClearSearch() => SearchText = string.Empty;

    [ObservableProperty] private string exportStatus = "";

    public EAssetType CurrentAssetType;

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


    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoadingVisibility))]
    private bool isReady;

    [ObservableProperty] private ObservableCollection<AssetSelectorItem> outfits = new();
    [ObservableProperty] private ObservableCollection<StyleSelector> styles = new();
    public ObservableCollection<LevelOption> Levels { get; } = new();
    /// <summary>Skin level to export, or 0 for the highest one.</summary>
    public int SelectedLevel => Levels.FirstOrDefault(l => l.IsSelected) is { Highest: false } level ? level.Number : 0;
    [ObservableProperty] private ObservableCollection<AssetSelectorItem> weapons = new();
    [ObservableProperty] private ObservableCollection<AssetSelectorItem> melees = new();
    [ObservableProperty] private ObservableCollection<AssetSelectorItem> gunbuddies = new();
    [ObservableProperty] private ObservableCollection<AssetSelectorItem> flexes = new();
    [ObservableProperty] private ObservableCollection<AssetSelectorItem> maps = new();
    [ObservableProperty] private ObservableCollection<AssetSelectorItem> sprays = new();
    [ObservableProperty] private ObservableCollection<AssetSelectorItem> cards = new();
    /// <summary>Player cards: the artworks the card has, the selected one is previewed and exported.</summary>
    public ObservableCollection<CardArtOption> CardArts { get; } = new();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StyleImage))]
    private ImageSource? cardPreview;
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

    public ImageSource StyleImage => CardPreview ?? currentAsset?.FullSource;
    public Visibility StyleVisibility => currentAsset is null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility LoadingVisibility => IsReady ? Visibility.Collapsed : Visibility.Visible;

    public async Task Initialize(IProgress<StartupProgress>? progress = null)
    {
        await Task.Run(async () =>
        {
            var loadTime = new Stopwatch();
            loadTime.Start();

            progress?.Report(StartupStage.Engine);
            AppVM.CUE4ParseVM =
                new CUE4ParseViewModel(AppSettings.Current.GameSource, AppSettings.Current.ArchivePath);
            await AppVM.CUE4ParseVM.Initialize(progress);
            loadTime.Stop();

            AppLog.Information($"Finished loading game files in {Math.Round(loadTime.Elapsed.TotalSeconds, 3)}s");

            // create the handlers before showing the UI as ready, otherwise a tab clicked in
            // between was ignored and never loaded
            progress?.Report(StartupStage.Agents);
            AppVM.AssetHandlerVM = new AssetHandlerViewModel();
            IsReady = true;
            // Load every category behind the splash; it keeps the default tab first.
            await AssetPreloader.Run(AppVM.AssetHandlerVM, AppVM.CUE4ParseVM, progress);
        });
    }

    public UObject GetSelectedStyles()
    {
        return Styles
            .Select(style => style.Options.SelectedItem as StyleSelectorItem)
            .FirstOrDefault(item => item is not null)?.ObjectData;
    }

    [RelayCommand]
    public void Menu(string parameter)
    {
        switch (parameter)
        {
            case "Open_Assets":
                AppHelper.Launch(App.AssetsFolder.FullName);
                break;
            case "Open_Data":
                AppHelper.Launch(App.DataFolder.FullName);
                break;
            case "Open_Exports":
                AppHelper.Launch(App.ExportsFolder.FullName);
                break;
            case "File_Restart":
                AppVM.Restart();
                break;
            case "File_Quit":
                AppVM.Quit();
                break;
            case "Settings_Options":
                ActivePage = 4;
                break;
            case "Settings_Startup":
                ActivePage = 4;
                break;
            case "Tools_Update":
                AppHelper.Launch(Globals.GITHUB_URL + "/releases");
                break;
            case "Help_GitHub":
                AppHelper.Launch(Globals.GITHUB_URL);
                break;
            case "Help_About":
                AdonisUI.Controls.MessageBox.Show(new AdonisUI.Controls.MessageBoxModel
                {
                    Caption = LocalizationManager.Get("AboutTitle"),
                    Icon = AdonisUI.Controls.MessageBoxImage.Information,
                    Text = $"Valorant Porting {Globals.APP_VERSION}\n\n" +
                           LocalizationManager.Get("AboutBody") + "\n\n" +
                           Globals.GITHUB_URL,
                    Buttons = new[] { AdonisUI.Controls.MessageBoxButtons.Ok() }
                });
                break;
            case "Settings_Blender":
                ActivePage = 3;
                break;
        }
    }

}
public enum FileKind { All, Texture, Mesh, Scene, Animation, Other }

public sealed record FileKindChip(FileKind Kind, string Label, int Count);

public sealed record ExportFileItem(string Name, string RelativePath, string FullPath, long Bytes, DateTime Modified)
{
    public FileKind Kind { get; } = Path.GetExtension(Name).ToLowerInvariant() switch
    {
        ".png" or ".tga" or ".dds" or ".hdr" => FileKind.Texture,
        ".psk" or ".pskx" or ".uemodel" or ".glb" or ".gltf" or ".fbx" or ".obj" => FileKind.Mesh,
        ".usd" or ".usda" or ".usdc" or ".usdz" => FileKind.Scene,
        ".psa" or ".ueanim" => FileKind.Animation,
        _ => FileKind.Other
    };
    public IconKind Icon => Kind switch
    {
        FileKind.Texture => IconKind.Palette,
        FileKind.Mesh => IconKind.Prop,
        FileKind.Scene => IconKind.Map,
        FileKind.Animation => IconKind.Animation,
        _ => IconKind.Files
    };
    public bool IsImage => Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
    public string Title => Path.GetFileNameWithoutExtension(Name);
    public string Extension => Path.GetExtension(Name).TrimStart('.').ToUpperInvariant();
    public string KindLabel => LocalizationManager.Get("FileKind" + Kind);
    /// <summary>The game folder the file came from, without the ShooterGame/Content prefix every export shares.</summary>
    public string Location
    {
        get
        {
            var folder = Path.GetDirectoryName(RelativePath)?.Replace('\\', '/') ?? "";
            foreach (var prefix in new[] { "ShooterGame/Content/", "ShooterGame/Content", "ShooterGame/" })
                if (folder.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { folder = folder[prefix.Length..]; break; }
            return folder.Length == 0 ? "/" : folder.Replace("/", "  /  ");
        }
    }
    public string Size => Format(Bytes);
    public string Date => Modified.ToString("g", System.Globalization.CultureInfo.CurrentCulture);
    public static string Format(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024d:N0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1048576d:N1} MB",
        _ => $"{bytes / 1073741824d:N2} GB"
    };
}
