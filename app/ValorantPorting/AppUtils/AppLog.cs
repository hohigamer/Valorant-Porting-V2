using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace ValorantPorting.AppUtils;

public static class AppLog
{
    public static RichTextBox Logger;
    public static event Action? ErrorWritten;
    private static readonly BrushConverter BrushConverter = new();

    // Prefix and message go in one dispatcher call so lines logged from parallel loaders never interleave.
    // Queued, not awaited: a loader must never wait for the UI thread, which may itself be waiting for the loader.
    private static void Write(string prefix, string color, string text)
    {
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var document = Logger.Document;

            var tag = new TextRange(document.ContentEnd, document.ContentEnd) { Text = prefix };
            tag.ApplyPropertyValue(TextElement.ForegroundProperty, BrushConverter.ConvertFromString(color)!);
            tag.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold);

            var line = new TextRange(document.ContentEnd, document.ContentEnd) { Text = text + '\n' };
            line.ApplyPropertyValue(TextElement.ForegroundProperty, BrushConverter.ConvertFromString(Globals.WHITE)!);
            line.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Normal);

            Logger.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    public static void Information(string text)
    {
        Log.Information(text);
        Write("[INF] ", Globals.BLUE, text);
    }

    public static void Warning(string text)
    {
        Log.Warning(text);
        Write("[WRN] ", Globals.YELLOW, text);
    }

    public static void Error(string text)
    {
        Log.Error(text);
        Write("[ERR] ", Globals.RED, text);
        Application.Current.Dispatcher.InvokeAsync(() => ErrorWritten?.Invoke());
    }
}