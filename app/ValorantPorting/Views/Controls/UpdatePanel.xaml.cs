using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using ValorantPorting.AppUtils;
using ValorantPorting.Services;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Views.Controls;

public partial class UpdatePanel : UserControl
{
    private readonly GitHubUpdater _updater = new();
    private AppRelease? _available;
    private CancellationTokenSource? _operation;
    private bool _started;
    private string? _statusKey;
    private object? _statusArg;
    private string? _actionKey = "UpdateCheck";
    private bool _flagged;

    public UpdatePanel() => InitializeComponent();

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        LocalizationManager.LanguageChanged -= Relocalize;
        LocalizationManager.LanguageChanged += Relocalize;
        if (_started) return;
        _started = true;
        if (DataContext is MainViewModel { Preferences.AutoCheckUpdates: true }) await RunAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        LocalizationManager.LanguageChanged -= Relocalize;
        _operation?.Cancel();
    }

    private async void OnAction(object sender, RoutedEventArgs e) => await RunAsync();

    private static string Text(string key, object? arg = null)
    {
        var text = LocalizationManager.Get(key);
        return arg == null ? text : string.Format(text, arg);
    }

    private void Relocalize()
    {
        ShowStatus(_statusKey == null ? "" : Text(_statusKey, _statusArg));
        if (_actionKey != null) ActionButton.Content = Text(_actionKey);
    }

    private void ShowStatus(string text)
    {
        Status.Text = text;
        StatusRow.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Present(string statusKey, string? actionKey, bool highlight = false, object? arg = null)
    {
        _statusKey = statusKey;
        _statusArg = arg;
        _actionKey = actionKey;
        ShowStatus(Text(statusKey, arg));
        Status.SetResourceReference(TextBlock.ForegroundProperty, highlight ? "AccentRedBrush" : "SubTextBrush");
        Frame.SetResourceReference(Border.BorderBrushProperty, highlight ? "AccentRedBrush" : "LineBrush");
        ActionButton.SetResourceReference(StyleProperty, highlight ? "PrimaryButton" : "SecondaryButton");
        ActionButton.Content = actionKey == null ? "" : Text(actionKey);
        ActionButton.Visibility = actionKey == null ? Visibility.Collapsed : Visibility.Visible;
        ProgressArea.Visibility = actionKey == null ? Visibility.Visible : Visibility.Collapsed;
        Bar.IsIndeterminate = false;
        Amount.Text = "";
        // An available update is the one important moment here: the panel is cut in again and keeps its brackets.
        if (highlight && actionKey != null && !_flagged && IsVisible) PopupMotion.Open(Frame, style: PopupStyle.Slice);
        else if (!highlight) PopupMotion.Cancel(Frame);
        _flagged = highlight;
    }

    private void Busy(string statusKey)
    {
        Present(statusKey, null, true);
        Bar.IsIndeterminate = true;
    }

    private async Task RunAsync()
    {
        if (_operation != null) return;
        var release = _available;
        using var operation = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        _operation = operation;
        try
        {
            if (release == null)
            {
                Busy("UpdateChecking");
                var latest = await _updater.LatestAsync(operation.Token);
                if (latest == null) Present("UpdateNoReleases", "UpdateCheck");
                else if (latest.Version <= GitHubUpdater.ParseVersion(Globals.APP_VERSION))
                    Present("UpdateCurrent", "UpdateCheck");
                else
                {
                    _available = latest;
                    Present("UpdateAvailable", latest.Download == null ? "UpdateViewRelease" : "UpdateNow", true,
                        latest.Version);
                    ActionButton.ToolTip = latest.Filename ?? latest.Page.AbsoluteUri;
                }
            }
            else if (release.Download == null)
            {
                using var browser = Process.Start(new ProcessStartInfo(release.Page.AbsoluteUri) { UseShellExecute = true });
            }
            else await InstallAsync(release, operation.Token);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested && !IsLoaded) { }
        catch (Exception ex)
        {
            Serilog.Log.Warning("Updater failed: {Reason}", ex.GetType().Name);
            Present(release == null ? "UpdateCheckFailed" : "UpdateFailed", "Retry");
            _available = null;
            ActionButton.ToolTip = null;
        }
        finally { _operation = null; }
    }

    private bool CanExit()
    {
        if (DataContext is not MainViewModel vm) return false;
        if (vm.Blender.IsInstallingAddon)
            Present("UpdateAddonBusy", "UpdateNow", true);
        else if (vm.Queue.IsBusy || vm.Queue.QueueRunning)
            Present("UpdateFinishExports", "UpdateNow", true);
        else if (vm.Settings.IsDirty || vm.Blender.IsDirty)
            Present("UpdateSaveFirst", "UpdateNow", true);
        else return true;
        return false;
    }

    private async Task InstallAsync(AppRelease release, CancellationToken token)
    {
        if (!CanExit()) return;
        Present("UpdateDownloading", null, true, 0);
        Bar.BeginAnimation(ProgressBar.ValueProperty, null);
        Bar.Value = 0;
        var progress = new Progress<(long Received, long Total)>(p =>
        {
            if (_operation?.Token != token || token.IsCancellationRequested) return;
            var percent = 100d * p.Received / p.Total;
            _statusArg = (int)percent;
            Status.Text = Text("UpdateDownloading", _statusArg);
            Amount.Text = $"{p.Received / 1e6:F1} / {p.Total / 1e6:F1} MB";
            if (SystemParameters.ClientAreaAnimation)
                Bar.BeginAnimation(ProgressBar.ValueProperty, new DoubleAnimation(percent, TimeSpan.FromMilliseconds(90)));
            else Bar.Value = percent;
        });
        var path = await _updater.DownloadAsync(release, progress, token);
        var launched = false;
        try
        {
            token.ThrowIfCancellationRequested();
            if (!CanExit()) return;
            Busy(release.IsSetup ? "UpdateLaunchingInstaller" : "UpdateLaunchingRelease");
            await Task.Delay(450, token);
            if (!CanExit()) return;
            // A new app version replaces this exe, so shortcuts and the next start use it.
            var replaced = release.IsSetup ? null : GitHubUpdater.ReplaceApp(path);
            var target = replaced ?? path;
            using var installer = Process.Start(new ProcessStartInfo(target)
            {
                WorkingDirectory = Path.GetDirectoryName(target)!,
                Arguments = release.IsSetup ? "" : App.AfterUpdateArgument,
                UseShellExecute = true
            }) ?? throw new InvalidOperationException();
            launched = true;
            if (replaced is not null) GitHubUpdater.Discard(path);
            Application.Current.Shutdown();
        }
        finally
        {
            if (!launched) GitHubUpdater.Discard(path);
        }
    }
}
