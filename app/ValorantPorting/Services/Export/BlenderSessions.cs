using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ValorantPorting.AppUtils;

namespace ValorantPorting.Services;

public sealed record BlenderTarget(string Path, int Port, string? Session, JObject? Info)
{
    public string Label => Session == null ? $"UDP {Port}" : $"Blender {Info?["blender"]} · {Info?["pid"]}";
}

public static partial class BlenderService
{
    public static async Task<JObject?> Query(int port, string key)
    {
        try
        {
            using var client = new UdpClient();
            client.Connect(IPAddress.Loopback, port);
            using var timeout = new CancellationTokenSource(1200);
            await client.SendAsync(Encoding.ASCII.GetBytes("\0VP1:" + key), timeout.Token);
            var result = await client.ReceiveAsync(timeout.Token);
            return JObject.Parse(Encoding.UTF8.GetString(result.Buffer));
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or JsonException) { return null; }
    }

    // Only read registrations for live Blender PIDs. A crash can leave a stale file.
    private static async Task<BlenderTarget?> Probe(Process process, HashSet<string> paths)
    {
        using (process)
        try
        {
            var path = process.MainModule?.FileName;
            if (path == null || !paths.Contains(path)) return null;
            var file = Path.Combine(AppSettings.DirectoryPath.FullName, "BlenderSessions", $"{process.Id}.json");
            if (!File.Exists(file)) return null;
            var marker = JObject.Parse(await File.ReadAllTextAsync(file).ConfigureAwait(false));
            if (!int.TryParse((string?)marker["port"], out var port) || port is < 1024 or > 65535) return null;
            var session = (string?)marker["session"];
            if (!Guid.TryParseExact(session, "N", out _)) return null;
            var info = await Query(port, "info").ConfigureAwait(false);
            if ((string?)info?["session"] != session || (int?)info?["pid"] != process.Id || process.HasExited)
                return null;
            return new(path, port, session, info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or JsonException or ArgumentException or FormatException or OverflowException)
        {
            Serilog.Log.Debug(ex, "Blender session no longer available");
            return null;
        }
    }

    public static async Task<BlenderTarget[]> Discover(string[] paths)
    {
        if (paths.Length == 0) return [];
        var wanted = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = await Task.WhenAll(Process.GetProcessesByName("blender").Select(p => Probe(p, wanted)));
        return targets.OfType<BlenderTarget>().DistinctBy(t => t.Port).ToArray();
    }

    // Null preserves the original manual port. An empty selection never broadcasts.
    public static async Task<BlenderTarget[]> Resolve(string[]? paths, int port)
    {
        if (paths != null) return await Discover(paths);
        var info = await Query(port, "info");
        if (info == null && !await Task.Run(() => IsListening(port))) return [];
        return [new("", port, (string?)info?["session"], info)];
    }
}
