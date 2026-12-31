using System;
using System.Diagnostics;
using Newtonsoft.Json;

namespace ValorantPorting.Infrastructure.Blender;

public static partial class BlenderService
{
    public const int DefaultPort = 24283;

    /// <summary>The configured port, or the default one if it is out of range.</summary>
    public static int ValidPort(int port) => port is >= 1024 and <= 65535 ? port : DefaultPort;

    public static bool IsListening(int port) => SocketServiceBase.Ping(port);

    /// <summary>
    ///     Whether the Blender behind <paramref name="target" /> still runs: its own process when the add-on reported it,
    ///     so another open Blender cannot keep a crashed one's import waiting; otherwise any Blender.
    /// </summary>
    public static bool IsRunning(BlenderTarget target)
    {
        if ((int?)target.Info?["pid"] is { } pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited && process.ProcessName.Equals("blender", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
        }
        var processes = Process.GetProcessesByName("blender");
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    public static void Send(ExportData data, BlenderExportSettings settings, BlenderTarget target, string job)
    {
        var export = new
        {
            JobId = job,
            TargetSession = target.Session,
            Data = data,
            Settings = settings,
            AssetsRoot = AppFolders.Assets.FullName.Replace("\\", "/")
        };

        SocketServiceBase.SendMessage(target.Port, JsonConvert.SerializeObject(export));
    }
}
