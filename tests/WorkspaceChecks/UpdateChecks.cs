using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using ValorantPorting.Infrastructure.Updates;
using ValorantPorting.Services;

internal static class UpdateChecks
{
    private class FakeGitHub : HttpMessageHandler
    {
        public Func<HttpResponseMessage> Reply = () => new(HttpStatusCode.NotFound);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Headers.UserAgent.Count == 0) throw new Exception("Missing User-Agent");
            return Task.FromResult(Reply());
        }
    }

    private sealed class Counter : IProgress<(long Received, long Total)>
    {
        public long Bytes;
        public void Report((long Received, long Total) value) => Bytes = value.Received;
    }

    public static async Task Run(Action<bool,string> check)
    {
        var handler = new FakeGitHub();
        using var client = new HttpClient(handler);
        var updater = new GitHubUpdater(client);
        var token = CancellationToken.None;
        check(await updater.LatestAsync(token) == null, "Updater handles 404");
        const string file = "Valorant_Porting_V_2.10.0_Setup.exe";
        const string prefix = "https://github.com/hohigamer/Valorant-Porting-V2/releases/download/V_2.10.0/";
        check(new[] { file,"V_2.10.0","v2.10.0","2.10.0" }.All(tag =>
            GitHubUpdater.ParseVersion(tag) == new Version(2,10,0)) &&
            GitHubUpdater.ParseVersion(file) > GitHubUpdater.ParseVersion("v2.9.9"), "Updater version formats and numeric ordering");

        // Use our own built PE as a fixture. No installer or browser is started.
        var bytes = await File.ReadAllBytesAsync(Environment.ProcessPath!);
        var digest = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes));
        async Task<AppRelease> Release(params string[] names)
        {
            var json = JsonSerializer.Serialize(new { tag_name = "V_2.10.0", assets = names.Select(name =>
                new { name, browser_download_url = prefix + name, size = bytes.Length, digest }) });
            handler.Reply = () => new(HttpStatusCode.OK) { Content = new StringContent(json) };
            return (await updater.LatestAsync(token))!;
        }
        var release = await Release("portable.exe", file);
        check(release.IsSetup && release.Filename == file, "Updater prioritizes matching setup");
        check((await Release("portable.exe")).Filename == "portable.exe", "Updater executable fallback");
        var web = await Release("notes.zip", "Valorant_Porting_V_2.9.0_Setup.exe");
        check(web.Download == null && web.Page.AbsoluteUri.EndsWith("/tag/V_2.10.0"), "Updater browser fallback for missing or mismatched setup");
        var progress = new Counter();
        handler.Reply = () => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        var path = await updater.DownloadAsync(release, progress, token);
        try
        {
            check(progress.Bytes == bytes.Length && File.ReadAllBytes(path).SequenceEqual(bytes), "Updater stream and progress");
        }
        finally { File.Delete(path); Directory.Delete(Path.GetDirectoryName(path)!); }

        async Task Reject(AppRelease invalid, string reason)
        {
            try { await updater.DownloadAsync(invalid, progress, token); }
            catch (InvalidDataException) { check(true, reason); return; }
            throw new Exception(reason);
        }
        await Reject(release with { Digest = "sha256:bad" }, "Updater rejects incorrect checksum");
        await Reject(release with { Digest = null }, "Updater rejects missing checksum");
        await Reject(release with { Size = bytes.Length + 100 }, "Updater rejects truncated file");
        await Reject(release with { Download = new Uri("https://example.org/fake.exe") }, "Updater rejects untrusted download URL");
    }
}
