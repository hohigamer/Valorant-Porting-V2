using System.Diagnostics;
using Newtonsoft.Json.Linq;
using ValorantPorting.Infrastructure.Blender;

namespace ValorantPorting.Tests.Blender;

public sealed class BlenderLivenessTests
{
    private static BlenderTarget Target(int pid) => new("blender.exe", 24283, "session", JObject.FromObject(new { pid }));

    [Fact]
    public void A_target_whose_process_has_exited_is_not_running()
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false })!;
        process.WaitForExit();

        Assert.False(BlenderService.IsRunning(Target(process.Id)));
    }

    [Fact]
    public void A_live_process_that_is_not_blender_does_not_count()
    {
        // The reported process id was reused by another program after Blender closed.
        Assert.False(BlenderService.IsRunning(Target(Environment.ProcessId)));
    }

    [Fact]
    public void Without_a_process_id_any_blender_counts()
    {
        var anyBlender = Process.GetProcessesByName("blender");
        foreach (var process in anyBlender) process.Dispose();

        Assert.Equal(anyBlender.Length > 0, BlenderService.IsRunning(new BlenderTarget("blender.exe", 24283, null, null)));
    }
}
