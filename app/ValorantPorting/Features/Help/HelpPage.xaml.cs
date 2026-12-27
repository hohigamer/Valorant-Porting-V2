using System.Windows.Controls;
using ValorantPorting.Views;

namespace ValorantPorting.Features.Help;

/// <summary>How-to steps, the keyboard-shortcut reference and a link to the docs.</summary>
public partial class HelpPage : UserControl
{
    public HelpPage()
    {
        InitializeComponent();
        Shortcuts.Fill(HelpKeys, false);
    }
}
