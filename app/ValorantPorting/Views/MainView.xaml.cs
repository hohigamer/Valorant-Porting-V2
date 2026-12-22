using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ValorantPorting.Views.Extensions;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Objects.Engine;
using ValorantPorting.AppUtils;
using ValorantPorting.Export;
using ValorantPorting.Services;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;
using StyleSelector = ValorantPorting.Views.Controls.StyleSelector;

namespace ValorantPorting.Views;

public partial class MainView
{
    private bool _sortDescending;
    private int _lastPageIndex = 6;
    private bool _loaded;
    private bool _initializing;
    private bool _previewClosing;
    private CancellationTokenSource _previewTransition = new();
    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(140) };
    public MainView()
    {
        InitializeComponent();
        FillShortcuts(HelpKeys, false);
        FillShortcuts(SheetKeys, true);
        SourceInitialized += (_, _) => WindowFrame.Apply(this);
        Width = Math.Min(1672, Math.Max(MinWidth, SystemParameters.WorkArea.Width - 40));
        Height = Math.Min(941, Math.Max(MinHeight, SystemParameters.WorkArea.Height - 40));
        AppVM.MainVM = new MainViewModel();
        DataContext = AppVM.MainVM;
        if (GameKey.IsBundled)
        {
            GameKeyLabel.SetResourceReference(TextBlock.TextProperty, "GameKeyOverride");
            GameKeyHintText.SetResourceReference(TextBlock.TextProperty, "GameKeyOverrideHint");
            GameKeyInput.SetResourceReference(TagProperty, "GameKeyBuiltIn");
        }
        InitWorkspace();
        InitFiles();
        InitQueue();
        InitPageTransitions();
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

        AppLog.Logger = LoggerRtb;
        AppLog.ErrorWritten += ShowActivityError;
        foreach (var list in Browsers)
            list.Items.SortDescriptions.Add(new SortDescription(nameof(AssetSelectorItem.DisplayName), ListSortDirection.Ascending));
        _searchDelay.Tick += ApplySearch;
        Closed += (_, _) =>
        {
            AppLog.ErrorWritten -= ShowActivityError;
            _searchDelay.Stop();
            _searchDelay.Tick -= ApplySearch;
            _previewTransition.Cancel();
            _previewTransition.Dispose();
        };
    }

    private string[] _agents = Array.Empty<string>();
    private string[] _audioGroups = Array.Empty<string>();
    private bool _fillingFilters;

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

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (AppShell is not null) AppShell.Margin = WindowState == WindowState.Maximized ? WindowFrame.MaximizedInset(this) : new Thickness();
        if (MaximizeIcon is null) return;
        MaximizeIcon.Data = System.Windows.Media.Geometry.Parse(WindowState == WindowState.Maximized
            ? "M.5,2.5 L7.5,2.5 L7.5,9.5 L.5,9.5 Z M2.5,2.5 L2.5,.5 L9.5,.5 L9.5,7.5 L7.5,7.5"
            : "M.5,.5 L9.5,.5 L9.5,9.5 L.5,9.5 Z");
    }

    private void OnCloseWindowClick(object sender, RoutedEventArgs e) => Close();

    private void Navigate(int page) => AppVM.MainVM.ActivePage = page;
    // A startup error that Settings can fix leaves a notice there, and Settings stays shown instead of the log.
    private void ShowActivityError() { if (!VM.IsReady && string.IsNullOrEmpty(VM.GameFilesProblem)) Navigate(2); }

    private void OnNavigate(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && int.TryParse(button.Tag?.ToString(), out var page)) Navigate(page);
    }

    private async void OnWorkspaceSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, WorkspaceTabs) || AppVM.MainVM is null) return;
        var index = WorkspaceTabs.SelectedIndex;
        if (index == _lastPageIndex) return;
        FrameTrace.Mark($"page {index}");
        _lastPageIndex = index;
        if (_ready)
        {
            if (index == 0) ScheduleIcons();
            if (index == 2) _ = Diagnostics();
        }
        if (index == 1 && !AppVM.MainVM.RefreshFilesCommand.IsRunning)
        {
            _filesDirty = false;
            await AppVM.MainVM.RefreshFilesCommand.ExecuteAsync(null);
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;
        _ = VM.Blender.InitializeAsync();
        var splash = new StartupSplash();
        StartupLayer.Children.Add(splash);
        StartupLayer.Visibility = Visibility.Visible;
        // The splash covers the workspace: keep it out of layout while agents stream in, otherwise every
        // added card is templated and rendered under the splash and the logo stutters.
        WorkspaceTabs.Visibility = Visibility.Collapsed;
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (!AppSettings.Current.HasGame || GameKey.Effective is null)
            {
                await splash.SetupAsync();
                AppVM.MainVM.Settings.RefreshInstallation();
            }
            if (!AppSettings.Current.HasGame)
            {
                AppVM.MainVM.SettingsNotice = LocalizationManager.Get("MissingPaks");
                Navigate(4);
                return;
            }
            var loaded = await LoadCollection(new Progress<StartupProgress>(splash.Report));
            _timing = $"{_startup.Elapsed.TotalSeconds:F2} s";
            if (!IsLoaded) return;
            if (loaded && AppVM.CUE4ParseVM.AssetDataBuffers.Count == 0)
            {
                AppLog.Error("No asset registry data was found. Check the installation folder in App Settings.");
                Navigate(2);
                loaded = false;
            }
            // Lay the workspace out once, still hidden, before the overlay fades to reveal it.
            WorkspaceTabs.Visibility = Visibility.Visible;
            await Dispatcher.Yield(DispatcherPriority.Background);
            // Fade the overlay itself so the workspace underneath never changes size.
            StartupLayer.Background = null;
            await splash.RevealAsync(loaded);
        }
        finally
        {
            WorkspaceTabs.Visibility = Visibility.Visible;
            StartupLayer.Children.Clear();
            StartupLayer.Visibility = Visibility.Collapsed;
        }
        // Trim regenerable caches once the workspace is up; never blocks the UI.
        _ = Task.Run(() =>
        {
            try { Storage.AutoTrim(); }
            catch (Exception ex) { Log.Warning(ex, "Cache trim skipped"); }
        });
    }

    private async Task<bool> LoadCollection(IProgress<StartupProgress>? progress = null)
    {
        if (_initializing) return false;
        _initializing = true;
        try
        {
            await AppVM.MainVM.Initialize(progress);
            return true;
        }
        catch (Exception ex) when (ex is GameKeyException or GameSourceException)
        {
            AppLog.Error(ex.Message);
            AppVM.MainVM.GameFilesProblem = ex.Message;
            Navigate(4);
            return false;
        }
        catch (Exception ex)
        {
            AppLog.Error($"Could not load the collection: {ex.Message}");
            Navigate(2);
            return false;
        }
        finally { _initializing = false; }
    }

    private void OnBrowseInstallationClick(object sender, RoutedEventArgs e)
    {
        if (AppHelper.TrySelectFolder(out var path)) AppVM.MainVM.Settings.ArchivePath = path;
    }

    private async void OnClearStreamingCacheClick(object sender, RoutedEventArgs e)
    {
        var vm = AppVM.MainVM;
        try
        {
            await vm.Settings.ClearStreamingCacheAsync(AppVM.CUE4ParseVM?.StreamedGame);
            vm.SettingsNotice = LocalizationManager.Get("StreamingCacheCleared");
        }
        catch (Exception ex)
        {
            vm.SettingsNotice = LocalizationManager.Get("StreamingCacheClearError") + ex.Message;
            AppLog.Warning($"Could not clear the streamed game data: {ex.Message}");
        }
    }

    private void OnBrowseAnimationsClick(object sender, RoutedEventArgs e)
    {
        if (AppHelper.TrySelectFolder(out var path)) AppVM.MainVM.Settings.AnimationFolder = path;
    }

    private async void OnSaveSettingsClick(object sender, RoutedEventArgs e)
    {
        var vm = AppVM.MainVM;
        ArchivePathInput.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (vm.Settings.GameSource == EGameSource.Installed && !Directory.Exists(vm.Settings.ArchivePath))
        {
            vm.SettingsNotice = LocalizationManager.Get("InvalidPaks");
            ArchivePathInput.Focus();
            return;
        }
        GameKeyInput.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (!GameKey.IsAcceptable(vm.Settings.GameKey))
        {
            vm.SettingsNotice = LocalizationManager.Get("GameKeyInvalid");
            GameKeyInput.Focus();
            return;
        }
        if (_initializing || vm.IsBusy)
        {
            vm.SettingsNotice = LocalizationManager.Get("WaitForOperation");
            return;
        }
        try { vm.Settings.Save(); }
        catch (Exception ex) { vm.SettingsNotice = LocalizationManager.Get("SettingsSaveError") + ex.Message; return; }
        if (!vm.IsReady)
        {
            vm.Settings.AcceptLoadedSettings();
            vm.SettingsNotice = LocalizationManager.Get("SavedSettings");
            Navigate(0);
            await LoadCollection();
        }
        else
        {
            vm.RestartRequired = vm.Settings.IsRestartRequired;
            vm.SettingsNotice = vm.RestartRequired
                ? LocalizationManager.Get("RestartRequired")
                : LocalizationManager.Get("SavedSettings");
        }
    }

    private bool ValidateBlenderPort()
    {
        BlenderPortInput.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (!Validation.GetHasError(BlenderPortInput)) return true;
        AppVM.MainVM.ConnectionStatus = string.Empty;
        BlenderPortInput.Focus();
        return false;
    }

    private void OnSaveBlenderClick(object sender, RoutedEventArgs e)
    {
        if (!ValidateBlenderPort()) return;
        try { AppVM.MainVM.Blender.Save(); AppVM.MainVM.ConnectionStatus = LocalizationManager.Get("ConnectionSettingsSaved"); }
        catch (Exception ex) { AppVM.MainVM.ConnectionStatus = LocalizationManager.Get("SettingsSaveError") + ex.Message; }
    }

    private async void OnBrowseBlenderExecutableClick(object sender, RoutedEventArgs e)
    {
        if (AppHelper.TrySelectFile(
                LocalizationManager.Get("BlenderExecutablePath"),
                "Blender executable (blender.exe)|blender.exe",
                out var path))
            await VM.Blender.AddAsync(path);
    }

    private async void DetectBlenders(object sender, RoutedEventArgs e) => await VM.Blender.AddAsync(null);
    private void SelectBlenders(object sender, RoutedEventArgs e)
    {
        foreach (var item in VM.Blender.Installations) item.Selected = true;
    }
    private static BlenderInstallation Installation(object sender) => (BlenderInstallation)((FrameworkElement)sender).DataContext;
    private async void SyncBlender(object sender, RoutedEventArgs e) => await VM.Blender.SyncAsync(Installation(sender));
    private void LaunchBlender(object sender, RoutedEventArgs e) => VM.Blender.Launch(Installation(sender));
    private async void RemoveBlender(object sender, RoutedEventArgs e)
    {
        var item = Installation(sender);
        var answer = MessageBox.Show(this,
            LocalizationManager.Format("RemoveBlenderBody", item.Version),
            LocalizationManager.Get("RemoveBlenderTitle"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.Cancel) await VM.Blender.RemoveAsync(item, answer == MessageBoxResult.Yes);
    }

    private async void OnInstallBlenderAddonClick(object sender, RoutedEventArgs e)
    {
        if (!ValidateBlenderPort()) return;
        if (VM.Blender.IsDirty) OnSaveBlenderClick(sender, e);
        if (!VM.Blender.IsDirty) await VM.Blender.SyncAsync();
    }

    private async void OnTestConnectionClick(object sender, RoutedEventArgs e)
    {
        if (!ValidateBlenderPort()) return;
        TestConnectionButton.IsEnabled = false;
        var port = AppVM.MainVM.Blender.Port;
        AppVM.MainVM.ConnectionStatus = LocalizationManager.Get("CheckingBlender");
        try
        {
            if (VM.Blender.Installations.Count > 0)
            {
                var live = await VM.Blender.RefreshConnections();
                VM.ConnectionStatus = LocalizationManager.Format("BlenderSessions", live.Length);
                return;
            }
            var listening = await Task.Run(() => BlenderService.IsListening(port));
            if (AppVM.MainVM.Blender.Port == port && !Validation.GetHasError(BlenderPortInput))
                AppVM.MainVM.ConnectionStatus = listening
                    ? string.Format(LocalizationManager.Get("BlenderResponds"), port)
                    : string.Format(LocalizationManager.Get("NoBlenderResponse"), port);
        }
        catch (Exception ex) { AppVM.MainVM.ConnectionStatus = string.Format(LocalizationManager.Get("ConnectionFailed"), ex.Message); }
        finally { TestConnectionButton.IsEnabled = true; }
    }

    private void OnDiscardSettingsClick(object sender, RoutedEventArgs e)
    {
        AppVM.MainVM.Settings.Discard();
        AppVM.MainVM.SettingsNotice = LocalizationManager.Get("ChangesDiscarded");
    }

    private void OnDiscardBlenderClick(object sender, RoutedEventArgs e)
    {
        AppVM.MainVM.Blender.Discard();
        BlenderPortInput.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        AppVM.MainVM.ConnectionStatus = LocalizationManager.Get("ChangesDiscarded");
    }

    private async void OnAssetTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not TabControl tabControl) return;
        if (!ReferenceEquals(e.OriginalSource, tabControl)) return; // bubbled up from an asset ListBox
        if (AssetControls is null || AppVM.MainVM is null || tabControl.SelectedIndex < 0) return;
        await ClosePreview(animate: false);
        FrameTrace.Mark($"category {tabControl.SelectedIndex}");
        if (AppVM.AssetHandlerVM is null) return;

        var assetType = (EAssetType)((TabItem)tabControl.SelectedItem).Tag;
        foreach (var other in Browsers.Where(b => b != Active))
            foreach (var card in other.Items.OfType<AssetSelectorItem>()) card.ReleaseIcon();
        var handlers = AppVM.AssetHandlerVM.Handlers;
        handlers.TryGetValue(assetType, out var activeHandler);
        if (assetType is EAssetType.Animation or EAssetType.Audio) activeHandler = handlers[EAssetType.Character];
        foreach (var handlerData in handlers.Values.Distinct())
            if (_loadingIndex || ReferenceEquals(handlerData, activeHandler) || ReferenceEquals(handlerData, activeHandler?.PrerequisiteHandler))
                handlerData.PauseState.Unpause();
            else
                handlerData.PauseState.Pause();

        AppVM.MainVM.CurrentAssetType = assetType;
        AbilityAgentFilterFrame.Visibility = assetType == EAssetType.AbilityProp
            ? Visibility.Visible
            : Visibility.Collapsed;
        MapFilterFrame.Visibility = assetType == EAssetType.Prop ? Visibility.Visible : Visibility.Collapsed;
        AnimationFilters.Visibility = assetType == EAssetType.Animation ? Visibility.Visible : Visibility.Collapsed;
        AudioFilters.Visibility = assetType == EAssetType.Audio ? Visibility.Visible : Visibility.Collapsed;
        AssetActions.Visibility = assetType is EAssetType.Prop or EAssetType.Animation or EAssetType.Audio ? Visibility.Collapsed : Visibility.Visible;
        UpdateBrowsers();
        AppVM.MainVM.IsCategoryLoading = activeHandler is { IsLoaded: false };
        if (activeHandler is { IsLoaded: false })
        {
            await activeHandler.Execute();
            if (AppVM.MainVM.CurrentAssetType == assetType) AppVM.MainVM.IsCategoryLoading = false;
        }
        ScheduleIcons();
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

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        _searchDelay.Stop();
        _searchDelay.Start();
    }

    private void ApplySearch(object? sender, EventArgs e)
    {
        _searchDelay.Stop();
        if (AssetControls is null) return;
        AppVM.MainVM.EmptyCollectionText = AppVM.MainVM.IsAbilityPropsLoading &&
                                           AppVM.MainVM.CurrentAssetType == EAssetType.AbilityProp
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
                 string.IsNullOrEmpty(AppVM.MainVM.SelectedAbilityAgent) ||
                 asset.AgentCodename.Equals(AppVM.MainVM.SelectedAbilityAgent, StringComparison.OrdinalIgnoreCase));
            list.Items.Refresh();
        }
    }

    private void OnAbilityAgentFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, sender))
            ApplySearch(sender, e);
    }

    private void OnSortClick(object sender, RoutedEventArgs e)
    {
        _sortDescending = !_sortDescending;
        SortIcon.Kind = _sortDescending ? IconKind.SortDescending : IconKind.Sort;
        SortButton.SetResourceReference(ToolTipProperty, _sortDescending ? "SortedDescending" : "SortedAscending");
        UpdateBrowsers();
        foreach (var list in Browsers)
        {
            list.Items.SortDescriptions.Clear();
            list.Items.SortDescriptions.Add(new SortDescription(nameof(AssetSelectorItem.DisplayName),
                _sortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending));
        }
        if (AssetControls.SelectedContent is FrameworkElement content) Motion.Show(content, MotionVariant.Refresh);
    }

    private void OnRandomClick(object sender, RoutedEventArgs e)
    {
        ApplySearch(null, EventArgs.Empty);
        if (AssetControls.SelectedContent is not ListBox list || list.Items.Count == 0) return;
        var next = Random.Shared.Next(list.Items.Count > 1 && list.SelectedIndex >= 0
            ? list.Items.Count - 1 : list.Items.Count);
        if (list.Items.Count > 1 && list.SelectedIndex >= 0 && next >= list.SelectedIndex) next++;
        list.SelectedIndex = next;
        list.ScrollIntoView(list.SelectedItem);
    }

    private void CancelPreviewTransition()
    {
        _previewTransition.Cancel();
        _previewTransition.Dispose();
        _previewTransition = new CancellationTokenSource();
    }

    private async Task ClosePreview(bool animate = true)
    {
        if (AppVM.MainVM is null || (_previewClosing && animate)) return;
        CancelPreviewTransition();
        var token = _previewTransition.Token;
        _previewClosing = true;
        if (animate && AppVM.MainVM.CurrentAsset is not null && !await Motion.Dismiss(PreviewPanel, token)) return;
        if (token.IsCancellationRequested) return;
        AppVM.MainVM.CurrentAsset = null;
        AppVM.MainVM.Styles.Clear();
        AppVM.MainVM.Levels.Clear();
        AppVM.MainVM.CardArts.Clear();
        foreach (var list in Browsers)
            list.UnselectAll();
        Motion.Reset(PreviewPanel);
        Motion.Reset(PreviewContent);
        _previewClosing = false;
    }

    private async void OnClosePreviewClick(object sender, RoutedEventArgs e) => await ClosePreview();
    private void OnClearSearchClick(object sender, RoutedEventArgs e) { SearchBox.Clear(); SearchBox.Focus(); }

    private void OnAssetCardMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_previewClosing || sender is not ListBox list || e.OriginalSource is not DependencyObject source) return;
        if (ItemsControl.ContainerFromElement(list, source) is not ListBoxItem { IsSelected: true }) return;
        CancelPreviewTransition();
        _previewClosing = false;
        Motion.Show(PreviewPanel, MotionVariant.Drawer);
    }

    private async void OnAssetSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox listBox) return;
        if (!ReferenceEquals(e.OriginalSource, listBox)) return;
        if (!ReferenceEquals(listBox, AssetControls.SelectedContent)) return;
        VM.Selection = listBox.SelectedItems.Cast<AssetSelectorItem>().ToArray();
        if ((e.AddedItems.OfType<AssetSelectorItem>().LastOrDefault() ?? listBox.SelectedItem) is not AssetSelectorItem selected)
        {
            if (ReferenceEquals(listBox, AssetControls.SelectedContent))
            {
                await ClosePreview();
            }
            return;
        }

        var firstOpen = AppVM.MainVM.CurrentAsset is null || _previewClosing;
        var previousIndex = e.RemovedItems.Count > 0 ? listBox.Items.IndexOf(e.RemovedItems[0]) : -1;
        CancelPreviewTransition();
        _previewClosing = false;
        AppVM.MainVM.CurrentAsset = selected;
        selected.ShowIcon();
        AppVM.MainVM.Styles.Clear();
        AppVM.MainVM.Levels.Clear();
        AppVM.MainVM.CardArts.Clear();
        if (firstOpen)
        {
            Motion.Reset(PreviewContent);
            Motion.Show(PreviewPanel, MotionVariant.Drawer);
        }
        else
        {
            Motion.Show(PreviewContent, listBox.SelectedIndex >= previousIndex
                ? MotionVariant.SwapForward : MotionVariant.SwapBackward);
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
                    try { levels = ExportHelpers.VisualLevels(selected.MainAsset); }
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
            if (!ReferenceEquals(AppVM.MainVM.CurrentAsset, selected)) return;
            foreach (var level in levels) AppVM.MainVM.Levels.Add(new LevelOption(level, level == levels[^1]));

            var styleSelector = new StyleSelector(styles.ToArray(), styleChromas.ToArray());
            if (styleSelector.Options.Items.Count == 0) return;
            AppVM.MainVM.Styles.Add(styleSelector);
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
            var arts = await Task.Run(() => ExportHelpers.CardArtProperties
                .Where(property => ExportHelpers.CardArt(card.MainAsset, property) != null).ToArray());
            if (!ReferenceEquals(AppVM.MainVM.CurrentAsset, card) || arts.Length == 0) return;
            foreach (var art in arts)
            {
                var option = new CardArtOption(art, art == arts[0]);
                option.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(CardArtOption.IsSelected) && option.IsSelected) _ = PreviewCardArt(card, option);
                };
                AppVM.MainVM.CardArts.Add(option);
            }
            await PreviewCardArt(card, AppVM.MainVM.CardArts[0]);
        }
        catch (Exception ex)
        {
            AppLog.Warning($"Could not load the artworks of {card.DisplayName}: {ex.Message}");
        }
    }

    private static async Task PreviewCardArt(AssetSelectorItem card, CardArtOption option)
    {
        try
        {
            var image = await Task.Run(() => ExportHelpers.CardArt(card.MainAsset, option.Property) is { } texture
                ? AssetSelectorItem.CreateIcon(texture) : null);
            if (ReferenceEquals(AppVM.MainVM.CurrentAsset, card) && option.IsSelected) AppVM.MainVM.CardPreview = image;
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Could not preview the {Art} of {Name}", option.Property, card.DisplayName);
        }
    }

    private void OnClearLogClick(object sender, RoutedEventArgs e)
    {
        LoggerRtb.Document.Blocks.Clear();
    }

    private async void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (StartupLayer.IsVisible)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Q or Key.D or Key.F or Key.R)
                e.Handled = true;
            return;
        }
        if (HandleShortcut(e)) { e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Q) { Navigate(7); e.Handled = true; }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.D && VM.ActivePage == 0)
        { ToggleStars(this, e); e.Handled = true; }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            Navigate(0);
            await Dispatcher.InvokeAsync(() =>
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            }, DispatcherPriority.Loaded);
        }
        else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocused)
        {
            SearchBox.Clear();
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && VM.ActivePage != 6)
        {
            e.Handled = true;
            if (AppVM.MainVM.ActivePage == 0) await ClosePreview();
            else if (VM.ActivePage == 8) Navigate(0);
        }
    }

    private void OnPanelWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer scrollViewer) return;
        switch (e.Delta)
        {
            case < 0:
                scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset + 88);
                break;
            case > 0:
                scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset - 88);
                break;
        }
    }
}
