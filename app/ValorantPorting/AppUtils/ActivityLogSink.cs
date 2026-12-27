using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Serilog.Events;

namespace ValorantPorting.AppUtils;

/// <summary>Shows the messages of <see cref="AppLog"/> in the activity log of the window.</summary>
public sealed class ActivityLogSink : IDisposable
{
    private static readonly BrushConverter BrushConverter = new();
    private readonly RichTextBox _view;
    private readonly Action _errorWritten;

    public ActivityLogSink(RichTextBox view, Action errorWritten)
    {
        _view = view;
        _errorWritten = errorWritten;
        AppLog.Written += OnWritten;
    }

    public void Dispose() => AppLog.Written -= OnWritten;

    private void OnWritten(LogEventLevel level, string text)
    {
        switch (level)
        {
            case LogEventLevel.Error:
                Write("[ERR] ", Globals.RED, text);
                Application.Current.Dispatcher.InvokeAsync(_errorWritten);
                break;
            case LogEventLevel.Warning:
                Write("[WRN] ", Globals.YELLOW, text);
                break;
            default:
                Write("[INF] ", Globals.BLUE, text);
                break;
        }
    }

    // Prefix and message go in one dispatcher call so lines logged from parallel loaders never interleave.
    // Queued, not awaited: a loader must never wait for the UI thread, which may itself be waiting for the loader.
    private void Write(string prefix, string color, string text)
    {
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var document = _view.Document;

            var tag = new TextRange(document.ContentEnd, document.ContentEnd) { Text = prefix };
            tag.ApplyPropertyValue(TextElement.ForegroundProperty, BrushConverter.ConvertFromString(color)!);
            tag.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold);

            var line = new TextRange(document.ContentEnd, document.ContentEnd) { Text = text + '\n' };
            line.ApplyPropertyValue(TextElement.ForegroundProperty, BrushConverter.ConvertFromString(Globals.WHITE)!);
            line.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Normal);

            _view.ScrollToEnd();
        }, DispatcherPriority.Background);
    }
}
