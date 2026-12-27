using System.Diagnostics;
using System.Linq;
using System.Windows;
using Ookii.Dialogs.Wpf;

namespace ValorantPorting.AppUtils;

public static class AppHelper
{
    public static void Restart()
    {
        Launch(System.AppDomain.CurrentDomain.FriendlyName, false);
        Application.Current.Shutdown();
    }

    public static void Quit() => Application.Current.Shutdown();

    public static void Launch(string location, bool shellExecute = true)
    {
        Process.Start(new ProcessStartInfo { FileName = location, UseShellExecute = shellExecute });
    }

    public static bool TrySelectFolder(out string selectedPath)
    {
        var fileExplorer = new VistaFolderBrowserDialog { ShowNewFolderButton = true };

        if (fileExplorer.ShowDialog() == true)
        {
            selectedPath = fileExplorer.SelectedPath;
            return true;
        }

        selectedPath = string.Empty;
        return false;
    }

    public static bool TrySelectFile(string title, string filter, out string selectedPath)
    {
        var fileDialog = new VistaOpenFileDialog
        {
            Title = title,
            Filter = filter,
            CheckFileExists = true,
            Multiselect = false
        };

        if (fileDialog.ShowDialog() == true)
        {
            selectedPath = fileDialog.FileName;
            return true;
        }

        selectedPath = string.Empty;
        return false;
    }
}