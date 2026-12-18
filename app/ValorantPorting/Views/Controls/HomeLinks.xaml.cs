using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using ValorantPorting.AppUtils;

namespace ValorantPorting.Views.Controls;

public partial class HomeLinks : UserControl
{
    public HomeLinks() => InitializeComponent();

    private void LaunchLink(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: string url } || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps) return;
        try { AppHelper.Launch(uri.AbsoluteUri); }
        catch (Win32Exception)
        {
            MessageBox.Show(Window.GetWindow(this), LocalizationManager.Get("HomeLinkError") + "\n" + url,
                "Valorant Porting", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
