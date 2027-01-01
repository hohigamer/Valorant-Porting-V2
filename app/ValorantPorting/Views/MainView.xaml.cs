using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ValorantPorting.AppUtils;
using ValorantPorting.Services;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Views;

/// <summary>
/// The main window: its frame, the sidebar navigation, startup and the window-wide shortcuts. Each page
/// lives in Features/ and owns its own behaviour.
/// </summary>
public partial class MainView
{
    private int _lastPageIndex = 6;
    private bool _loaded;
    public MainView(MainViewModel vm)
    {
        InitializeComponent();
        Shortcuts.Fill(SheetKeys, true);
        var minimum = new Size(MinWidth, MinHeight);
        SourceInitialized += (_, _) =>
        {
            WindowFrame.Apply(this);
            WindowFrame.KeepInWorkArea(this, minimum);
        };
        // The first size must fit too; KeepInWorkArea follows the screen the window is on afterwards.
        MinWidth = Math.Min(MinWidth, SystemParameters.WorkArea.Width);
        MinHeight = Math.Min(MinHeight, SystemParameters.WorkArea.Height);
        Width = Math.Min(1672, Math.Max(MinWidth, SystemParameters.WorkArea.Width - 40));
        Height = Math.Min(941, Math.Max(MinHeight, SystemParameters.WorkArea.Height - 40));
        VM = vm;
        DataContext = vm;
        StudioView.Attach(vm);
        InitWorkspace();
        InitPageTransitions();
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

    private void Navigate(int page) => VM.ActivePage = page;

    private void OnNavigate(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && int.TryParse(button.Tag?.ToString(), out var page)) Navigate(page);
    }

    private async void OnWorkspaceSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, WorkspaceTabs) || VM is null) return;
        var index = WorkspaceTabs.SelectedIndex;
        if (index == _lastPageIndex) return;
        FrameTrace.Mark($"page {index}");
        _lastPageIndex = index;
        if (_ready)
        {
            if (index == 0) AssetsView.ScheduleIcons();
            if (index == 2) VM.RequestDiagnostics();
        }
        // only when the watcher saw a change: rebuilding the list mid-entrance cost a frame on every visit
        if (index == 1) await VM.Files.RefreshIfChanged();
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
            if (!VM.Preferences.HasGame || GameKey.Effective(VM.Preferences) is null)
            {
                await splash.SetupAsync(VM.Preferences);
                VM.Settings.RefreshInstallation();
            }
            if (!VM.Preferences.HasGame)
            {
                VM.SettingsNotice = LocalizationManager.Get("MissingPaks");
                Navigate(4);
                return;
            }
            var loaded = await LoadCollection(new Progress<StartupProgress>(splash.Report));
            VM.StartupTiming = $"{_startup.Elapsed.TotalSeconds:F2} s";
            if (!IsLoaded) return;
            if (loaded && VM.Game.AssetDataBuffers.Count == 0)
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
        WorkspaceTabs.Prepare();
        // and the asset categories, whose first opening laid out a screen of cards (35-50 ms) mid-transition
        AssetsView.AssetControls.Prepare();
        // the export list is read now, so the first visit to Files has nothing left to build
        _ = VM.Files.RefreshIfChanged();
        // Trim regenerable caches once the workspace is up; never blocks the UI.
        _ = Task.Run(() =>
        {
            try { Storage.AutoTrim(); }
            catch (Exception ex) { Log.Warning(ex, "Cache trim skipped"); }
        });
    }

    private async Task<bool> LoadCollection(IProgress<StartupProgress>? progress = null)
    {
        if (VM.Initializing) return false;
        VM.Initializing = true;
        try
        {
            await VM.Initialize(progress);
            return true;
        }
        catch (Exception ex) when (ex is GameKeyException or GameSourceException)
        {
            AppLog.Error(ex.Message);
            VM.GameFilesProblem = ex.Message;
            Navigate(4);
            return false;
        }
        catch (Exception ex)
        {
            AppLog.Error($"Could not load the collection: {ex.Message}");
            Navigate(2);
            return false;
        }
        finally { VM.Initializing = false; }
    }

    private async void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // an open confirmation owns the keyboard
        if (ConfirmDialog.Showing) return;
        if (StartupLayer.IsVisible)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Q or Key.D or Key.F or Key.R)
                e.Handled = true;
            return;
        }
        if (HandleShortcut(e)) { e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Q) { Navigate(7); e.Handled = true; }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.D && VM.ActivePage == 0)
        { AssetsView.ToggleStars(); e.Handled = true; }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            Navigate(0);
            await Dispatcher.InvokeAsync(AssetsView.FocusSearch, DispatcherPriority.Loaded);
        }
        else if (e.Key == Key.Escape && AssetsView.LeaveSearch())
        {
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && VM.ActivePage != 6)
        {
            e.Handled = true;
            if (VM.ActivePage == 0) await AssetsView.ClosePreview();
            else if (VM.ActivePage == 8) Navigate(0);
        }
    }
}
