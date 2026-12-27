using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ValorantPorting.AppUtils;
using ValorantPorting.ViewModels;

namespace ValorantPorting.Features.Blender;

/// <summary>The Blender page: detect installations, manage them and tune the live connection.</summary>
public partial class BlenderPage : UserControl
{
    private MainViewModel VM = null!;
    private bool _initialized;

    public BlenderPage()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_initialized || DataContext is not MainViewModel vm) return;
        _initialized = true;
        VM = vm;
    }

    private bool ValidateBlenderPort()
    {
        BlenderPortInput.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (!Validation.GetHasError(BlenderPortInput)) return true;
        VM.ConnectionStatus = string.Empty;
        BlenderPortInput.Focus();
        return false;
    }

    private void OnSaveBlenderClick(object sender, RoutedEventArgs e)
    {
        if (!ValidateBlenderPort()) return;
        try { VM.Blender.Save(); VM.ConnectionStatus = LocalizationManager.Get("ConnectionSettingsSaved"); }
        catch (Exception ex) { VM.ConnectionStatus = LocalizationManager.Get("SettingsSaveError") + ex.Message; }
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
        var answer = MessageBox.Show(Window.GetWindow(this),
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
        var port = VM.Blender.Port;
        VM.ConnectionStatus = LocalizationManager.Get("CheckingBlender");
        try
        {
            if (VM.Blender.Installations.Count > 0)
            {
                var live = await VM.Blender.RefreshConnections();
                VM.ConnectionStatus = LocalizationManager.Format("BlenderSessions", live.Length);
                return;
            }
            var listening = await Task.Run(() => BlenderService.IsListening(port));
            if (VM.Blender.Port == port && !Validation.GetHasError(BlenderPortInput))
                VM.ConnectionStatus = listening
                    ? string.Format(LocalizationManager.Get("BlenderResponds"), port)
                    : string.Format(LocalizationManager.Get("NoBlenderResponse"), port);
        }
        catch (Exception ex) { VM.ConnectionStatus = string.Format(LocalizationManager.Get("ConnectionFailed"), ex.Message); }
        finally { TestConnectionButton.IsEnabled = true; }
    }

    private void OnDiscardBlenderClick(object sender, RoutedEventArgs e)
    {
        VM.Blender.Discard();
        BlenderPortInput.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        VM.ConnectionStatus = LocalizationManager.Get("ChangesDiscarded");
    }
}
