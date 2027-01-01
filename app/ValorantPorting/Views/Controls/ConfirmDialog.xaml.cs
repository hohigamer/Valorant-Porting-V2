using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ValorantPorting.AppUtils;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Views.Controls;

/// <summary>The answer to a <see cref="ConfirmDialog"/>: whether it was confirmed, and its option.</summary>
public readonly record struct Confirmation(bool Confirmed, bool Option);

/// <summary>
/// An in-app confirmation above the whole window, for a choice that deserves a pause (removing
/// something). It cuts in with the slice, keeps the keyboard inside it and answers once closed.
/// </summary>
public partial class ConfirmDialog : UserControl
{
    private readonly TaskCompletionSource<Confirmation> _answer = new();
    private IInputElement? _returnFocus;
    private bool _closing;

    /// <summary>True while a dialog is open: the window shortcuts stand down.</summary>
    public static bool Showing { get; private set; }

    private ConfirmDialog() => InitializeComponent();

    /// <summary>
    /// Asks in the window of <paramref name="origin"/>. <paramref name="option"/> adds a check box,
    /// unchecked, whose state comes back with the answer. Escape, the scrim and Cancel decline.
    /// </summary>
    public static Task<Confirmation> Ask(FrameworkElement origin, string title, string body, string confirm, string? option = null)
    {
        if (Window.GetWindow(origin)?.FindName("DialogLayer") is not Panel layer)
            return Task.FromResult(new Confirmation(false, false));
        var dialog = new ConfirmDialog();
        dialog.Heading.Text = title;
        dialog.Body.Text = body;
        dialog.ConfirmButton.Content = confirm;
        dialog.CancelButton.Content = LocalizationManager.Get("Cancel");
        if (option != null)
        {
            dialog.OptionText.Text = option;
            dialog.Option.Visibility = Visibility.Visible;
        }
        dialog._returnFocus = Keyboard.FocusedElement;
        layer.Children.Add(dialog);
        Showing = true;
        dialog.UpdateLayout();
        PopupMotion.Open(dialog.Frame, dialog.Parts(), dialog.Scrim, PopupStyle.Slice);
        // the safe answer holds the keyboard: Enter right away never removes anything
        dialog.CancelButton.Focus();
        return dialog._answer.Task;
    }

    private FrameworkElement[] Parts() => [Heading, Body, Option, Actions];

    private async void Close(bool confirmed)
    {
        if (_closing) return;
        _closing = true;
        IsHitTestVisible = false;
        var answer = new Confirmation(confirmed, Option.IsChecked == true);
        await PopupMotion.Close(Frame, () => { }, Parts(), Scrim, PopupStyle.Slice);
        if (Parent is Panel layer) layer.Children.Remove(this);
        Showing = false;
        if (_returnFocus is UIElement { IsVisible: true } back) back.Focus();
        _answer.TrySetResult(answer);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close(false);
    private void OnConfirm(object sender, RoutedEventArgs e) => Close(true);

    private void OnScrimClick(object sender, MouseButtonEventArgs e) => Close(false);

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close(false);
    }
}
