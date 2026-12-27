using System;
using Serilog;
using Serilog.Events;

namespace ValorantPorting.Core.Diagnostics;

/// <summary>Messages for the user: written to the log file and shown in the app's activity log.</summary>
public static class AppLog
{
    /// <summary>Raised on the calling thread; the app's log view marshals to the UI itself.</summary>
    public static event Action<LogEventLevel, string>? Written;

    public static void Information(string text)
    {
        Log.Information(text);
        Written?.Invoke(LogEventLevel.Information, text);
    }

    public static void Warning(string text)
    {
        Log.Warning(text);
        Written?.Invoke(LogEventLevel.Warning, text);
    }

    public static void Error(string text)
    {
        Log.Error(text);
        Written?.Invoke(LogEventLevel.Error, text);
    }
}
