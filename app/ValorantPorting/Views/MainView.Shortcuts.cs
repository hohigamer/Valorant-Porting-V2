using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ValorantPorting.AppUtils;
using ValorantPorting.Export;
using ValorantPorting.Views.Controls;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Views;

/// <summary>Keyboard shortcuts, the shortcut sheet (F1) and the quick preview (Space).</summary>
public partial class MainView
{
    // Key parts starting with "Key" are localized (Ctrl is "Strg" in German, Space is "Espace" in French).
    private static readonly (string[] Keys, string Action)[] ShortcutList =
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

    private int _quickLookId;

    private void FillShortcuts(Panel panel, bool sheet)
    {
        panel.Children.Clear();
        foreach (var (keys, action) in ShortcutList)
        {
            var row = new DockPanel { Margin = sheet ? new Thickness(0, 0, 0, 12) : new Thickness(0, 0, 28, 10) };
            var caps = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (sheet) caps.Width = 168;
            foreach (var key in keys)
            {
                var text = new TextBlock();
                if (key.StartsWith("Key")) text.SetResourceReference(TextBlock.TextProperty, key); else text.Text = key;
                var cap = new Border { Child = text, Margin = new Thickness(0, 0, 4, 0) };
                cap.SetResourceReference(StyleProperty, "KeyCap");
                caps.Children.Add(cap);
            }
            DockPanel.SetDock(caps, Dock.Left);
            var label = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(sheet ? 0 : 6, 0, 0, 0), TextWrapping = TextWrapping.Wrap };
            label.SetResourceReference(TextBlock.TextProperty, action);
            label.Foreground = (Brush)FindResource("SubTextBrush");
            row.Children.Add(caps);
            row.Children.Add(label);
            panel.Children.Add(row);
        }
    }

    private bool OverlayOpen => Overlay.Visibility == Visibility.Visible;

    private void ShowOverlay(FrameworkElement content)
    {
        ShortcutSheet.Visibility = content == ShortcutSheet ? Visibility.Visible : Visibility.Collapsed;
        QuickLook.Visibility = content == QuickLook ? Visibility.Visible : Visibility.Collapsed;
        if (OverlayOpen) return;
        Overlay.Visibility = Visibility.Visible;
        Motion.Show(OverlayScrim, MotionVariant.Fade);
        Motion.Show(content, MotionVariant.Zoom);
    }

    private async void CloseOverlay()
    {
        if (!OverlayOpen) return;
        _quickLookId++;
        var content = QuickLook.Visibility == Visibility.Visible ? (FrameworkElement)QuickLook : ShortcutSheet;
        _ = Motion.Hide(OverlayScrim, MotionVariant.Fade);
        if (await Motion.Hide(content, MotionVariant.Zoom))
        {
            Overlay.Visibility = Visibility.Collapsed;
            QuickImage.Source = null;
        }
        // keep the keyboard on the card that was previewed, so the arrows keep browsing
        FocusSelected();
    }

    private void OnCloseOverlayClick(object sender, RoutedEventArgs e) => CloseOverlay();

    private void OnOverlayClick(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, OverlayScrim) || ReferenceEquals(e.OriginalSource, Overlay)) CloseOverlay();
    }

    private void OpenQuickLook()
    {
        if (VM.CurrentAsset is not AssetSelectorItem asset) return;
        ShowOverlay(QuickLook);
        UpdateQuickLook(asset);
    }

    // The preview opens at once with the tile art, then swaps in a sharper decode.
    private async void UpdateQuickLook(AssetSelectorItem asset)
    {
        var id = ++_quickLookId;
        QuickName.Text = asset.DisplayName;
        QuickPosition.Text = Active is { } list && list.Items.IndexOf(asset) is >= 0 and var index ? $"{index + 1} / {list.Items.Count}" : "";
        QuickImage.Source = VM.StyleImage;
        try
        {
            var art = asset.IsCard ? VM.CardArts.FirstOrDefault(a => a.IsSelected)?.Property : null;
            var large = await Task.Run(() => art != null && ExportHelpers.CardArt(asset.MainAsset, art) is { } texture
                ? AssetSelectorItem.CreateIcon(texture, maxSize: 1024)
                : asset.CreateLarge(1024));
            if (id == _quickLookId && large != null) QuickImage.Source = large;
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "Quick preview of {Name} kept the small art", asset.DisplayName); }
    }

    private void StepSelection(int delta)
    {
        if (Active is not { Items.Count: > 0 } list) return;
        var index = Math.Clamp(list.SelectedIndex + delta, 0, list.Items.Count - 1);
        if (index == list.SelectedIndex) return;
        list.SelectedIndex = index;
        list.ScrollIntoView(list.SelectedItem);
        FocusSelected();
        if (OverlayOpen && QuickLook.Visibility == Visibility.Visible && list.SelectedItem is AssetSelectorItem asset) UpdateQuickLook(asset);
    }

    private void FocusSelected()
    {
        if (Active is not { } list) return;
        Dispatcher.InvokeAsync(() =>
        {
            var item = list.SelectedItem ?? (list.Items.Count > 0 ? list.Items[0] : null);
            if (item == null) { list.Focus(); return; }
            if (list.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem container) container.Focus();
            else list.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void SelectCategory(int index)
    {
        if (index < 0 || index >= AssetControls.Items.Count) return;
        Navigate(0);
        AssetControls.SelectedIndex = index;
        FocusSelected();
    }

    private static bool Typing => Keyboard.FocusedElement is TextBoxBase or PasswordBox or ComboBox { IsEditable: true };

    // True when the keyboard is on a card of an asset list (not the props, animations or audio browsers).
    private bool OnAssetList => VM.ActivePage == 0 && Keyboard.FocusedElement is DependencyObject focused
        && (focused is ListBox l ? l : ItemsControl.ItemsControlFromItemContainer(focused) as ListBox) is { } list
        && ReferenceEquals(list, Active);

    /// <summary>Handles the app shortcuts; returns true when the key was used.</summary>
    private bool HandleShortcut(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;

        if (OverlayOpen)
        {
            switch (key)
            {
                case Key.Escape or Key.Space or Key.F1: CloseOverlay(); return true;
                case Key.Left or Key.Up when QuickLook.Visibility == Visibility.Visible: StepSelection(-1); return true;
                case Key.Right or Key.Down when QuickLook.Visibility == Visibility.Visible: StepSelection(1); return true;
                case Key.Enter when QuickLook.Visibility == Visibility.Visible: CloseOverlay(); Inspect(this, e); return true;
            }
            // the sheet and the preview sit above the app: nothing else reacts while they are open
            return mods == ModifierKeys.None || mods == ModifierKeys.Shift || key is Key.Tab;
        }

        if (key == Key.F1 && mods == ModifierKeys.None) { ShowOverlay(ShortcutSheet); return true; }

        // on AZERTY layouts the digits sit under Shift, so Ctrl+Shift+digit is accepted too
        if (mods is ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift) && key is >= Key.D1 and <= Key.D9)
        {
            SelectCategory(key - Key.D1);
            return true;
        }
        if (mods == ModifierKeys.Control)
        {
            if (key is >= Key.NumPad1 and <= Key.NumPad9) { SelectCategory(key - Key.NumPad1); return true; }
            if (key == Key.PageDown) { SelectCategory(AssetControls.SelectedIndex + 1); return true; }
            if (key == Key.PageUp) { SelectCategory(AssetControls.SelectedIndex - 1); return true; }
            if (key == Key.I && VM.ActivePage == 0) { Inspect(this, e); return true; }
            if (key == Key.E && VM.ActivePage == 0 && VM.CurrentAsset is AssetSelectorItem asset)
            {
                // the main button of the preview: Send to Blender, or Export PNG for a player card
                ICommand command = asset.IsCard ? VM.ExportSprayPngCommand : VM.ExportBlenderCommand;
                if (command.CanExecute(null)) command.Execute(null);
                return true;
            }
        }
        if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Q && VM.ActivePage == 0 && VM.CurrentAsset is AssetSelectorItem { IsCard: false })
        {
            SendSelection(this, e);
            return true;
        }

        if (mods == ModifierKeys.None && !Typing && OnAssetList && VM.CurrentAsset != null)
        {
            if (key == Key.Space) { OpenQuickLook(); return true; }
            if (key == Key.Enter) { Inspect(this, e); return true; }
        }
        return false;
    }
}
