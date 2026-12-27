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
using ValorantPorting.Features.Blender;
using ValorantPorting.Features.Files;
using ValorantPorting.Features.Queue;
using ValorantPorting.Features.Settings;
using ValorantPorting.Services;
using ValorantPorting.Views;
using ValorantPorting.Views.Controls;
using StyleSelector = ValorantPorting.Views.Controls.StyleSelector;

namespace ValorantPorting.ViewModels;

/// <summary>
/// The window's view model: the game session, the page view models and the lifecycle. Each concern lives in its
/// own partial file (Navigation, Collection, Preview, Library, Jobs); the Files page and the export queue have their own view models.
/// </summary>
public partial class MainViewModel : ObservableObject
{
    [ObservableProperty] private bool restartRequired;
    [ObservableProperty] private string emptyCollectionText = LocalizationManager.Get("EmptyCollection");
    [ObservableProperty] private string settingsNotice = "";
    // Why the game files could not be loaded at startup, shown at the top of Game files where it is fixed.
    [ObservableProperty] private string gameFilesProblem = "";
    [ObservableProperty] private string connectionStatus = "";
    private ECharacterPerspective _characterPerspective;
    public ECharacterPerspective CharacterPerspective
    {
        get => _characterPerspective;
        set
        {
            if (value is not (ECharacterPerspective.FirstPerson or ECharacterPerspective.ThirdPerson) ||
                !SetProperty(ref _characterPerspective, value)) return;
            Preferences.CharacterPerspective = value;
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
    public SettingsViewModel Settings { get; }
    public BlenderViewModel Blender { get; }
    public FilesViewModel Files { get; }
    public ExportQueueViewModel Queue { get; }

    /// <summary>The saved preferences, edited by Settings and read by every export.</summary>
    public AppSettings Preferences { get; }

    /// <summary>The game files, once <see cref="Initialize"/> has opened them.</summary>
    public GameSession Game { get; private set; } = null!;

    public AssetExporter Exporter { get; private set; } = null!;

    /// <summary>The collection loaders, created when the game files are open.</summary>
    public CollectionLoaders? Loaders { get; private set; }

    public MainViewModel(AppSettings preferences, BlenderAddonInstaller addons)
    {
        Preferences = preferences;
        _characterPerspective = preferences.CharacterPerspective is ECharacterPerspective.FirstPerson or ECharacterPerspective.ThirdPerson
            ? preferences.CharacterPerspective
            : ECharacterPerspective.ThirdPerson;
        Settings = new SettingsViewModel(preferences);
        Blender = new BlenderViewModel(preferences, addons);
        Files = new FilesViewModel(AppFolders.Assets.FullName);
        Queue = new ExportQueueViewModel(preferences, Blender, Prepare);
        // The status lives in the preview, so it only follows the job of the asset shown there.
        Queue.Reported += (job, summary) => { if (CurrentAsset == job.Asset) ExportStatus = summary; };
        Queue.Delivered += Remember;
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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoadingVisibility))]
    private bool isReady;

    public Visibility LoadingVisibility => IsReady ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>How long startup took, shown on the Diagnostics page; set by the window once loaded.</summary>
    internal string StartupTiming { get; set; } = "";

    /// <summary>True while the window is loading the asset collection; guards re-entrant loads.</summary>
    internal bool Initializing { get; set; }

    /// <summary>Uses the loaded game files, and an exporter writing from them.</summary>
    public void UseGame(GameSession game)
    {
        Game = game;
        Exporter = new AssetExporter(game, AppFolders.ExportPaths, () => Preferences.ImportAgentTools);
    }

    public async Task Initialize(IProgress<StartupProgress>? progress = null)
    {
        await Task.Run(async () =>
        {
            var loadTime = new Stopwatch();
            loadTime.Start();

            progress?.Report(StartupStage.Engine);
            UseGame(new GameSession(Preferences.GameSource, Preferences.ArchivePath, GameKey.For(Preferences), Preferences.Language));
            await Game.Initialize(progress);
            loadTime.Stop();

            AppLog.Information($"Finished loading game files in {Math.Round(loadTime.Elapsed.TotalSeconds, 3)}s");

            // create the handlers before showing the UI as ready, otherwise a tab clicked in
            // between was ignored and never loaded
            progress?.Report(StartupStage.Agents);
            Loaders = new CollectionLoaders(this);
            IsReady = true;
            // Load every category behind the splash; it keeps the default tab first.
            await AssetPreloader.Run(Loaders, Game, progress);
        });
    }
}
