using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ValorantPorting.AppUtils;
using ValorantPorting.Views.Controls;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Views;

/// <summary>
/// Keyboard shortcuts, the shortcut sheet (F1) and the quick preview (Space). Both overlays dim the whole
/// window, so they belong to it; the card browsing they drive is asked of the Assets page.
/// </summary>
public partial class MainView
{
    private int _quickLookId;

    private bool OverlayOpen => Overlay.Visibility == Visibility.Visible;

    private void ShowOverlay(FrameworkElement content)
    {
        ShortcutSheet.Visibility = content == ShortcutSheet ? Visibility.Visible : Visibility.Collapsed;
        QuickLook.Visibility = content == QuickLook ? Visibility.Visible : Visibility.Collapsed;
        if (OverlayOpen && !_overlayClosing) return;
        if (_overlayClosing) { PopupMotion.Cancel(ShortcutSheet); PopupMotion.Cancel(QuickLook); }
        _overlayClosing = false;
        Overlay.Visibility = Visibility.Visible;
        PopupMotion.Open(content, OverlayParts(content), OverlayScrim);
    }

    private bool _overlayClosing;

    // What slides in after the frame opens: the title, then each row.
    private FrameworkElement[] OverlayParts(FrameworkElement content) => content == ShortcutSheet
        ? new FrameworkElement[] { SheetTitle }.Concat(Stage.Shown(SheetKeys, 16)).ToArray()
        : new FrameworkElement[] { QuickImage, QuickCaption };

    private async void CloseOverlay()
    {
        if (!OverlayOpen || _overlayClosing) return;
        _quickLookId++;
        _overlayClosing = true;
        var content = QuickLook.Visibility == Visibility.Visible ? (FrameworkElement)QuickLook : ShortcutSheet;
        await PopupMotion.Close(content, () =>
        {
            Overlay.Visibility = Visibility.Collapsed;
            QuickImage.Source = null;
            _overlayClosing = false;
        }, OverlayParts(content), OverlayScrim);
        // keep the keyboard on the card that was previewed, so the arrows keep browsing
        AssetsView.FocusSelected();
    }

    private void OnCloseOverlayClick(object sender, RoutedEventArgs e) => CloseOverlay();

    private void OnOverlayClick(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, OverlayScrim) || ReferenceEquals(e.OriginalSource, Overlay)) CloseOverlay();
    }

    private bool QuickLookOpen => OverlayOpen && QuickLook.Visibility == Visibility.Visible;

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
        QuickPosition.Text = AssetsView.Active is { } list && list.Items.IndexOf(asset) is >= 0 and var index ? $"{index + 1} / {list.Items.Count}" : "";
        QuickImage.Source = VM.StyleImage;
        try
        {
            var art = asset.IsCard ? VM.CardArts.FirstOrDefault(a => a.IsSelected)?.Property : null;
            var large = await Task.Run(() => art != null && CardArt.Get(asset.MainAsset, art) is { } texture
                ? AssetSelectorItem.CreateIcon(texture, maxSize: 1024)
                : asset.CreateLarge(1024));
            if (id == _quickLookId && large != null) QuickImage.Source = large;
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "Quick preview of {Name} kept the small art", asset.DisplayName); }
    }

    private void StepSelection(int delta)
    {
        if (AssetsView.StepSelection(delta) is { } asset && QuickLookOpen) UpdateQuickLook(asset);
    }

    private static bool Typing => Keyboard.FocusedElement is TextBoxBase or PasswordBox or ComboBox { IsEditable: true };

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
                case Key.Enter when QuickLook.Visibility == Visibility.Visible: CloseOverlay(); AssetsView.Inspect(); return true;
            }
            // the sheet and the preview sit above the app: nothing else reacts while they are open
            return mods == ModifierKeys.None || mods == ModifierKeys.Shift || key is Key.Tab;
        }

        if (key == Key.F1 && mods == ModifierKeys.None) { ShowOverlay(ShortcutSheet); return true; }

        // on AZERTY layouts the digits sit under Shift, so Ctrl+Shift+digit is accepted too
        if (mods is ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift) && key is >= Key.D1 and <= Key.D9)
        {
            AssetsView.SelectCategory(key - Key.D1);
            return true;
        }
        if (mods == ModifierKeys.Control)
        {
            if (key is >= Key.NumPad1 and <= Key.NumPad9) { AssetsView.SelectCategory(key - Key.NumPad1); return true; }
            if (key == Key.PageDown) { AssetsView.SelectCategory(AssetsView.SelectedCategory + 1); return true; }
            if (key == Key.PageUp) { AssetsView.SelectCategory(AssetsView.SelectedCategory - 1); return true; }
            if (key == Key.I && VM.ActivePage == 0) { AssetsView.Inspect(); return true; }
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
            AssetsView.SendSelection();
            return true;
        }

        if (mods == ModifierKeys.None && !Typing && AssetsView.KeyboardOnCards && VM.CurrentAsset != null)
        {
            if (key == Key.Space) { OpenQuickLook(); return true; }
            if (key == Key.Enter) { AssetsView.Inspect(); return true; }
        }
        return false;
    }
}
