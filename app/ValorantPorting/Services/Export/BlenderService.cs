using System;
using Newtonsoft.Json;
using ValorantPorting.AppUtils;
using ValorantPorting.Export;
using ValorantPorting.Export.Blender;
using ValorantPorting.Services.Export;

namespace ValorantPorting.Services;

public static partial class BlenderService
{
    public static int Port => AppSettings.Current.BlenderPort is >= 1024 and <= 65535
        ? AppSettings.Current.BlenderPort : Globals.BLENDER_PORT;

    public static bool IsListening() => IsListening(Port);
    public static bool IsListening(int port) => SocketServiceBase.Ping(port);

    public static void Send(ExportData data, BlenderExportSettings settings, BlenderTarget target, string job)
    {
        var export = new
        {
            JobId = job,
            TargetSession = target.Session,
            Data = data,
            Settings = settings,
            AssetsRoot = App.AssetsFolder.FullName.Replace("\\", "/")
        };

        SocketServiceBase.SendMessage(target.Port, JsonConvert.SerializeObject(export), requireReceipt: true);
    }
}
