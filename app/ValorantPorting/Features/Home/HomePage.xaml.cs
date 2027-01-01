using System.Windows;
using System.Windows.Controls;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Features.Home;

/// <summary>Landing page: the brand, a way into the collection and the community links.</summary>
public partial class HomePage : UserControl, IPageMotion
{
    public HomePage() => InitializeComponent();

    private void OnNavigate(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && int.TryParse(button.Tag?.ToString(), out var page) && DataContext is MainViewModel vm)
            vm.ActivePage = page;
    }

    // "Signal": the logo flickers on, the name is written left to right, the footer line draws out.
    public void Enter(Stage stage)
    {
        stage.Fade(Backdrop, 0, 1, 0, .24);
        stage.Keys(Logo, OpacityProperty, (0, 0), (0, .02), (1, .07), (.25, .11), (.9, .16), (.15, .2), (1, .26));
        stage.Scale(Logo, 1.12, 1, 0, .4);
        stage.Wipe(BrandTitle, Edge.Left, true, .08, .34, soft: .25).Move(BrandTitle, 0, 12, 0, 0, .08, .34);
        stage.Wipe(Subtitle, Edge.Left, true, .16, .26, soft: .3);
        stage.Wipe(BrowseButton, Edge.Left, true, .2, .26, soft: .3);
        stage.Scale(FooterLine, 0, 1, .1, .34, Stage.InOut, y: false);
        var links = Stage.Shown(Links.CommunityLinks);
        for (var i = 0; i < links.Count; i++)
            stage.Arrive(links[i], 0, 8, .16 + i * .025, .26);
    }

    public void Leave(Stage stage)
    {
        stage.Depart(Hero, -24, 0, 0, .2);
        stage.Depart(Footer, 0, 6, .02, .2);
        stage.Fade(Backdrop, 1, 0, .06, .2, Stage.Away);
    }
}
