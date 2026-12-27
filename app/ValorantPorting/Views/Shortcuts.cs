using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ValorantPorting.Views;

/// <summary>The keyboard-shortcut list and the row builder shared by the Help page and the F1 sheet.</summary>
public static class Shortcuts
{
    // Key parts starting with "Key" are localized (Ctrl is "Strg" in German, Space is "Espace" in French).
    public static readonly (string[] Keys, string Action)[] List =
    {
        (["KeyCtrl", "F"], "KeySearch"),
        (["KeyCtrl", "1 – 9"], "KeyCategory"),
        (["↑", "↓", "←", "→"], "KeyBrowse"),
        (["KeySpace"], "KeyQuickLook"),
        (["KeyEnter"], "KeyInspect"),
        (["KeyCtrl", "E"], "KeySend"),
        (["KeyCtrl", "KeyShift", "Q"], "KeyAddQueue"),
        (["KeyCtrl", "D"], "KeyFavorite"),
        (["KeyCtrl", "Q"], "KeyQueue"),
        (["F1"], "KeyHelp"),
        (["KeyEsc"], "KeyClosePreview"),
    };

    public static void Fill(Panel panel, bool sheet)
    {
        panel.Children.Clear();
        foreach (var (keys, action) in List)
        {
            var row = new DockPanel { Margin = sheet ? new Thickness(0, 0, 0, 12) : new Thickness(0, 0, 28, 10) };
            var caps = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (sheet) caps.Width = 168;
            foreach (var key in keys)
            {
                var text = new TextBlock();
                if (key.StartsWith("Key")) text.SetResourceReference(TextBlock.TextProperty, key); else text.Text = key;
                var cap = new Border { Child = text, Margin = new Thickness(0, 0, 4, 0) };
                cap.SetResourceReference(FrameworkElement.StyleProperty, "KeyCap");
                caps.Children.Add(cap);
            }
            DockPanel.SetDock(caps, Dock.Left);
            var label = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(sheet ? 0 : 6, 0, 0, 0), TextWrapping = TextWrapping.Wrap };
            label.SetResourceReference(TextBlock.TextProperty, action);
            label.Foreground = (Brush)panel.FindResource("SubTextBrush");
            row.Children.Add(caps);
            row.Children.Add(label);
            panel.Children.Add(row);
        }
    }
}
