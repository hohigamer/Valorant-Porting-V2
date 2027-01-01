using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using ValorantPorting.AppUtils;
using ValorantPorting.Services;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Features.Settings;

/// <summary>The Settings page: game source, AES key, folders and the save/discard controls.</summary>
public partial class SettingsPage : UserControl, IPageMotion
{
    private MainViewModel VM = null!;
    private bool _initialized;

    public SettingsPage()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_initialized || DataContext is not MainViewModel vm) return;
        _initialized = true;
        VM = vm;
        // A build with a bundled AES key presents the field as an override of the built-in key.
        if (GameKey.IsBundled)
        {
            GameKeyLabel.SetResourceReference(TextBlock.TextProperty, "GameKeyOverride");
            GameKeyHintText.SetResourceReference(TextBlock.TextProperty, "GameKeyOverrideHint");
            GameKeyInput.SetResourceReference(FrameworkElement.TagProperty, "GameKeyBuiltIn");
        }
    }

    private void OnBrowseInstallationClick(object sender, RoutedEventArgs e)
    {
        if (AppHelper.TrySelectFolder(out var path)) VM.Settings.ArchivePath = path;
    }

    private async void OnClearStreamingCacheClick(object sender, RoutedEventArgs e)
    {
        var vm = VM;
        try
        {
            await vm.Settings.ClearStreamingCacheAsync(VM.Game?.StreamedGame);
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
        if (AppHelper.TrySelectFolder(out var path)) VM.Settings.AnimationFolder = path;
    }

    private async void OnSaveSettingsClick(object sender, RoutedEventArgs e)
    {
        var vm = VM;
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
        if (vm.Initializing || vm.Queue.IsBusy)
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
            await vm.RequestReloadCollection();
        }
        else
        {
            vm.RestartRequired = vm.Settings.IsRestartRequired;
            vm.SettingsNotice = vm.RestartRequired
                ? LocalizationManager.Get("RestartRequired")
                : LocalizationManager.Get("SavedSettings");
        }
    }

    private void OnDiscardSettingsClick(object sender, RoutedEventArgs e)
    {
        VM.Settings.Discard();
        VM.SettingsNotice = LocalizationManager.Get("ChangesDiscarded");
    }

    // "Diagonal sweep": the page is revealed behind a red band leaning like the logo strokes.
    public void Enter(Stage stage) => stage.Slant(SettingsScroll, true, 0, .56, Stage.InOut, band: 26);

    public void Leave(Stage stage) => stage.Slant(SettingsScroll, false, 0, .32, Stage.Away, band: 18);
}
