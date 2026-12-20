using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using ValorantPorting.AppUtils;
using ValorantPorting.Views.Extensions;
using ValorantPorting.ViewModels;

namespace ValorantPorting.Views;

public partial class StartupView
{
    private int _step;
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Completion => _completion.Task;
    public Task DetectInstallationAsync() => AppVM.StartupVM.CheckForInstallationAsync();
    public void FocusFirstAction() => ContinueButton.Focus();

    public StartupView()
    {
        InitializeComponent();
        AppVM.StartupVM = new StartupViewModel();
        DataContext = AppVM.StartupVM;
        if (Services.GameKey.IsBundled)
        {
            SetupKeyPanel.Visibility = Visibility.Collapsed;
            WelcomeGameDescription.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "SetupGameDescriptionBundled");
            SetupGameDescription.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "SetupGameDescriptionBundled");
        }
        ShowStep(0, forward: true);
    }

    private void OnClickContinue(object sender, RoutedEventArgs e)
    {
        if (_step == 0)
        {
            ShowStep(1, forward: true);
            return;
        }

        if (_step == 1)
        {
            if (AppVM.StartupVM.GameSource == EGameSource.Installed && !StartupViewModel.HasArchives(AppVM.StartupVM.ArchivePath))
            {
                AppVM.StartupVM.ErrorMessage = LocalizationManager.Get("SetupChoosePaksError");
                SetupPath.Focus();
                return;
            }

            if (!Services.GameKey.IsAcceptable(AppVM.StartupVM.GameKey))
            {
                AppVM.StartupVM.ErrorMessage = LocalizationManager.Get("GameKeyInvalid");
                SetupKey.Focus();
                return;
            }

            AppVM.StartupVM.ErrorMessage = string.Empty;
            ShowStep(2, forward: true);
            return;
        }

        try
        {
            AppVM.StartupVM.Save();
            ContinueButton.IsEnabled = false;
            _completion.TrySetResult();
        }
        catch (Exception ex)
        {
            AppVM.StartupVM.ErrorMessage = LocalizationManager.Get("SetupSaveError") + ex.Message;
            AppLog.Error($"Could not save first-run setup: {ex.Message}");
        }
    }

    private void OnClickBack(object sender, RoutedEventArgs e)
    {
        if (_step > 0) ShowStep(_step - 1, forward: false);
    }

    private void OnClickInstallation(object sender, RoutedEventArgs e)
    {
        if (AppHelper.TrySelectFolder(out var path))
        {
            AppVM.StartupVM.ArchivePath = path;
            AppVM.StartupVM.ErrorMessage = string.Empty;
        }
    }

    private void ShowStep(int step, bool forward)
    {
        _step = step;
        FrameworkElement activePanel = step switch
        {
            0 => WelcomePanel,
            1 => InstallationPanel,
            _ => FinishedPanel
        };
        WelcomePanel.Visibility = step == 0 ? Visibility.Visible : Visibility.Collapsed;
        InstallationPanel.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        FinishedPanel.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Motion.Show(activePanel, forward ? MotionVariant.PageForward : MotionVariant.PageBackward);

        StepLabel.Text = step switch
        {
            0 => LocalizationManager.Get("SetupStepOne"),
            1 => LocalizationManager.Get("SetupStepTwo"),
            _ => LocalizationManager.Get("SetupStepThree")
        };
        BackButton.Visibility = step == 0 ? Visibility.Collapsed : Visibility.Visible;
        ContinueButton.Content = LocalizationManager.Get(step switch
        {
            0 => "SetupGetStarted",
            1 => "SetupContinue",
            _ => "SetupOpenCollection"
        });
    }
}
