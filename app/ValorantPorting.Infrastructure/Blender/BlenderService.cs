using System;
using Newtonsoft.Json;

namespace ValorantPorting.Infrastructure.Blender;

public static partial class BlenderService
{
    public const int DefaultPort = 24283;

    /// <summary>The configured port, or the default one if it is out of range.</summary>
    public static int ValidPort(int port) => port is >= 1024 and <= 65535 ? port : DefaultPort;

    public static bool IsListening(int port) => SocketServiceBase.Ping(port);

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
