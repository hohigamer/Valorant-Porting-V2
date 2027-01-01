using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ValorantPorting.AppUtils;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.ViewModels;

/// <summary>The open page, and the requests one page makes of another through the window (reload, diagnostics, Studio).</summary>
public partial class MainViewModel
{
    [ObservableProperty] private int activePage = 6;

    // Settings shows how much game data streaming left on disk; it changes while assets are browsed.
    partial void OnActivePageChanged(int value)
    {
        if (value == 4) _ = Settings.RefreshStreamingCacheAsync();
    }

    /// <summary>Raised when the Settings page saves before the app is ready and the collection must
    /// (re)load; the window subscribes and runs its startup load. Null until the window subscribes.</summary>
    public event Func<Task>? ReloadCollectionRequested;

    /// <summary>Asks the window to (re)load the asset collection; completes when the load finishes.</summary>
    public Task RequestReloadCollection() => ReloadCollectionRequested?.Invoke() ?? Task.CompletedTask;

    /// <summary>Raised to ask the Diagnostics page to re-run its checks; the page subscribes on load.</summary>
    public event Action? DiagnosticsRequested;

    /// <summary>Asks the Diagnostics page to refresh its live status and machine details.</summary>
    public void RequestDiagnostics() => DiagnosticsRequested?.Invoke();

    /// <summary>Raised when a texture should be opened in the Studio; the Studio panel subscribes on attach.</summary>
    public event Action<string>? ShowTextureRequested;

    /// <summary>Switches to the Studio and previews the texture at <paramref name="path"/>.</summary>
    public void InspectTexture(string path)
    {
        // filled before it shows, so its entrance plays over the new texture
        ShowTextureRequested?.Invoke(path);
        ActivePage = 8;
    }

    /// <summary>Raised when an asset should be opened in the Studio; the Studio panel subscribes on attach.</summary>
    public event Func<AssetSelectorItem, Task>? InspectAssetRequested;

    /// <summary>Opens <paramref name="asset"/> in the Studio; completes once the Studio has shown it.</summary>
    public Task InspectAsset(AssetSelectorItem asset) => InspectAssetRequested?.Invoke(asset) ?? Task.CompletedTask;

    [RelayCommand]
    public void Menu(string parameter)
    {
        switch (parameter)
        {
            case "Open_Assets":
                AppHelper.Launch(AppFolders.Assets.FullName);
                break;
            case "Open_Data":
                AppHelper.Launch(AppFolders.Data.FullName);
                break;
            case "Open_Exports":
                AppHelper.Launch(AppFolders.Exports.FullName);
                break;
            case "File_Restart":
                AppHelper.Restart();
                break;
            case "File_Quit":
                AppHelper.Quit();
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
