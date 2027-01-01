using System.Windows;
using System.Windows.Controls;
using ValorantPorting.Views;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Features.Help;

/// <summary>How-to steps, the keyboard-shortcut reference and a link to the docs.</summary>
public partial class HelpPage : UserControl, IPageMotion
{
    public HelpPage()
    {
        InitializeComponent();
        Shortcuts.Fill(HelpKeys, false);
    }

    // "Unroll": a red line draws across the top, then the card unrolls beneath it.
    public void Enter(Stage stage)
    {
        stage.TitleIn(this);
        var w = HelpCard.ActualWidth;
        stage.Bar(HelpCard, new Rect(w / 2, 0, 0, 2), new Rect(0, 0, w, 2), .06, .24, Stage.InOut, .42, .16);
        stage.Wipe(HelpCard, Edge.Top, true, .18, .34, soft: .04).Scan(HelpCard, Edge.Top, true, .18, .34);
        stage.Follow(HelpCard, HelpBody, .2, .34);
    }

    // The content lifts away and the card rolls back up into the line, which retracts.
    public void Leave(Stage stage)
    {
        stage.TitleOut(this);
        stage.Depart(HelpBody, 0, -6, 0, .14);
        var w = HelpCard.ActualWidth;
        stage.Wipe(HelpCard, Edge.Top, false, .04, .22, Stage.Away, .04).Scan(HelpCard, Edge.Top, false, .04, .22);
        stage.Bar(HelpCard, new Rect(0, 0, w, 2), new Rect(w / 2, 0, 0, 2), .22, .12, Stage.Away, .28, .06);
    }
}
