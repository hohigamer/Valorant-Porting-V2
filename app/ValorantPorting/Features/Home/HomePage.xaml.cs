using System.Windows;
using System.Windows.Controls;
using ValorantPorting.ViewModels;

namespace ValorantPorting.Features.Home;

/// <summary>Landing page: the brand, a way into the collection and the community links.</summary>
public partial class HomePage : UserControl
{
    public HomePage() => InitializeComponent();

    private void OnNavigate(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && int.TryParse(button.Tag?.ToString(), out var page) && DataContext is MainViewModel vm)
            vm.ActivePage = page;
    }
}
