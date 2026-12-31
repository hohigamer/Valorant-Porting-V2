using System.Diagnostics;
using System.IO;
using ValorantPorting.AppUtils;
using ValorantPorting.Core.Export;
using ValorantPorting.Infrastructure.Blender;
using ValorantPorting.Services;

internal static class BlenderChecks
{
    private static readonly BlenderAddonInstaller Addons = new(AddonPackage.Open);

    public static async Task Install(string path)
    {
        var temp = Directory.CreateTempSubdirectory("vp-blender-profile-");
        Environment.SetEnvironmentVariable("BLENDER_USER_RESOURCES", temp.FullName);
        try
        {
            var version = await BlenderAddonInstaller.DetectVersionAsync(path);
            var folder = BlenderAddonInstaller.AddonDirectory(version);
            if (!folder.StartsWith(temp.FullName + Path.DirectorySeparatorChar)
                || Addons.Status(version) != "NOT SYNCED") throw new Exception("Unexpected profile");
            await Addons.InstallAsync(path, 24283);
            if (!File.Exists(Path.Combine(temp.FullName,"config","userpref.blend"))
                || Addons.Status(version) != "SYNCED") throw new Exception("Enable failed");
            File.AppendAllText(Path.Combine(folder,"server.py"), "\n# Simulate an older build\n");
            if (Addons.Status(version) != "UPDATE AVAILABLE") throw new Exception("Stale files missed");
            await Addons.InstallAsync(path, 24283);
            if (Addons.Status(version) != "SYNCED") throw new Exception("Sync failed");
            Console.WriteLine($"PASS Blender {version} install, enable, stale file detection and resync in temporary profile");
        }
        finally { temp.Delete(true); }
    }

    public static async Task Run(string[] paths)
    {
        if (paths.Length != 2) throw new ArgumentException("Supply two blender.exe paths");
        var processes = new List<Process>();
        var endpoints = new List<BlenderTarget>();
        try
        {
            foreach (var path in paths)
            {
                var version = await BlenderAddonInstaller.DetectVersionAsync(path);
                var start = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var arg in new[] { "--background", "--factory-startup", "--python-exit-code", "1",
                    "--python", Path.GetFullPath("tests/blender/blender_receiver.py"), "--", (endpoints.FirstOrDefault()?.Port ?? 0).ToString() })
                    start.ArgumentList.Add(arg);
                var process = Process.Start(start)!;
                processes.Add(process);
                for (var i=0; i<100 && !process.HasExited; i++)
                {
                    var running = await BlenderService.Discover([path]);
                    var match = running.SingleOrDefault(t => (int?)t.Info?["pid"] == process.Id);
                    if (match != null)
                    {
                        if (!BlenderAddonInstaller.IsRunning(path, version)) throw new Exception("Missing lock check");
                        endpoints.Add(match);
                        Console.WriteLine($"PASS {match.Label} detected at {match.Port}, running profile protected");
                        break;
                    }
                    await Task.Delay(150);
                }
                if (endpoints.Count != processes.Count) throw new Exception("Receiver not discovered");
            }
            if (endpoints[0].Port == endpoints[1].Port || (await BlenderService.Resolve([], endpoints[0].Port)).Length != 0)
                throw new Exception("Port collision or unselected route");
            var payload = new ExportData { Type="VPTest", Name="Delivery test" };
            var job = Guid.NewGuid().ToString("N");
            try
            {
                BlenderService.Send(payload, new(), endpoints[0] with { Session=endpoints[1].Session }, job);
                throw new Exception("Wrong session was accepted");
            }
            catch (IOException) { Console.WriteLine("PASS wrong session rejected"); }
            await Task.WhenAll(endpoints.Select(async target =>
            {
                await Task.Run(() => BlenderService.Send(payload, new(), target, job));
                for (var i=0; i<10; i++)
                {
                    var status = await BlenderService.Query(target.Port, job);
                    if ((string?)status?["stage"] == "Completed" && (string?)status?["detail"] == target.Session)
                        return;
                    await Task.Delay(80);
                }
                throw new Exception("Missing completion");
            }));
            Console.WriteLine("PASS independent receipts and completion for the same job on two Blender processes");

            // One Blender crashes while the other stays open: the app must see that this one is gone, quickly.
            processes[0].Kill();
            processes[0].WaitForExit();
            if (BlenderService.IsRunning(endpoints[0]) || !BlenderService.IsRunning(endpoints[1]))
                throw new Exception("The closed Blender is still seen as running, or the open one as closed");
            var clock = Stopwatch.StartNew();
            if (await BlenderService.Query(endpoints[0].Port, job) != null) throw new Exception("A closed Blender answered");
            var query = clock.Elapsed;
            clock.Restart();
            try
            {
                await Task.Run(() => BlenderService.Send(payload, new(), endpoints[0], Guid.NewGuid().ToString("N")));
                throw new Exception("A closed Blender accepted an export");
            }
            catch (IOException) { }
            if (query > TimeSpan.FromSeconds(3) || clock.Elapsed > TimeSpan.FromSeconds(10))
                throw new Exception($"Too slow to notice the closed Blender: query {query.TotalSeconds:F1} s, send {clock.Elapsed.TotalSeconds:F1} s");
            if (await BlenderService.Query(endpoints[1].Port, job) == null) throw new Exception("The open Blender stopped answering");
            Console.WriteLine($"PASS closed Blender detected while another stays open (query {query.TotalMilliseconds:F0} ms, send fails in {clock.Elapsed.TotalSeconds:F1} s)");
        }
        finally
        {
            foreach (var process in processes)
            {
                using (process)
                {
                    if (!process.WaitForExit(5000)) process.Kill();
                }
            }
        }
    }
}
