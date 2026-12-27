using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace ValorantPorting.Infrastructure.Updates;

public sealed record AppRelease(Version Version, Uri Page, Uri? Download, string? Filename,
    long Size, string? Digest, bool IsSetup);

public sealed class GitHubUpdater
{
    private const string Repo = "hohigamer/Valorant-Porting-V2";
    private const string Releases = "https://github.com/" + Repo + "/releases/";
    private const long MaxBytes = 1024L * 1024 * 1024;
    private static readonly HttpClient Shared = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 4 * 1024 * 1024
    };
    private readonly HttpClient _client;
    public GitHubUpdater(HttpClient? client = null) => _client = client ?? Shared;

    private static HttpRequestMessage Request(Uri url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("ValorantPorting/" + ProductInfo.Version);
        return request;
    }

    private static readonly Regex Setup = new(@"\AValorant_Porting_V_(\d+\.\d+\.\d+)_Setup\.exe\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static Version ParseVersion(string value)
    {
        var text = value.Trim();
        var match = Setup.Match(text);
        if (!match.Success)
            match = Regex.Match(text, @"\A(?:[vV]_?)?([0-9]+\.[0-9]+\.[0-9]+)\z");
        if (!match.Success || !Version.TryParse(match.Groups[1].Value, out var version))
            throw new InvalidDataException(LocalizationManager.Get("ErrUpdateVersion"));
        return version;
    }

    public async Task<AppRelease?> LatestAsync(CancellationToken token)
    {
        using var request = Request(new Uri("https://api.github.com/repos/" + Repo + "/releases/latest"));
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await _client.SendAsync(request, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var data = JObject.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        var tag = (string?)data["tag_name"] ?? throw new InvalidDataException();
        var version = ParseVersion(tag);
        var page = new Uri(Releases + "tag/" + Uri.EscapeDataString(tag));
        if (Uri.TryCreate((string?)data["html_url"], UriKind.Absolute, out var html)
            && html.AbsoluteUri.StartsWith(Releases, StringComparison.OrdinalIgnoreCase)) page = html;

        var assets = (data["assets"] as JArray ?? new JArray()).OfType<JObject>()
            .Where(a => ((string?)a["name"])?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true)
            .ToList();
        // Never substitute a setup package for a different version.
        var setup = assets.FirstOrDefault(a => Setup.IsMatch((string)a["name"]!)
            && ParseVersion((string)a["name"]!) == version);
        var file = setup ?? assets.FirstOrDefault(a => !Setup.IsMatch((string)a["name"]!));
        if (file == null) return new(version, page, null, null, 0, null, false);

        var name = (string)file["name"]!;
        var prefix = Releases + "download/" + Uri.EscapeDataString(tag) + "/";
        if (!Uri.TryCreate((string?)file["browser_download_url"], UriKind.Absolute, out var url)
            || !url.AbsoluteUri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || Uri.UnescapeDataString(url.AbsolutePath.Split('/').Last()) != name)
            throw new InvalidDataException(LocalizationManager.Get("ErrUpdateLocation"));
        return new(version, page, url, name, (long?)file["size"] ?? 0, (string?)file["digest"], setup != null);
    }

    private async Task<HttpResponseMessage> OpenAsync(Uri url, CancellationToken token)
    {
        for (int i = 0; i < 5; i++)
        {
            using var request = Request(url);
            var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)
                    || response.Headers.Location is not { } redirect) throw new HttpRequestException();
                url = new Uri(url, redirect);
                if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
                    url.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com" or
                        "github-releases.githubusercontent.com"))
                    throw new InvalidDataException(LocalizationManager.Get("ErrUpdateRedirect"));
            }
        }
        throw new HttpRequestException();
    }

    public async Task<string> DownloadAsync(AppRelease release, IProgress<(long Received, long Total)> progress,
        CancellationToken token)
    {
        if (release.Download == null || !release.Download.AbsoluteUri.StartsWith(Releases + "download/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        using var response = await OpenAsync(release.Download, token).ConfigureAwait(false);
        var total = response.Content.Headers.ContentLength ?? release.Size;
        if (total is <= 0 or > MaxBytes || (release.Size > 0 && total != release.Size))
            throw new InvalidDataException(LocalizationManager.Get("ErrUpdateSize"));

        var folder = Directory.CreateTempSubdirectory("ValorantPorting-");
        var path = Path.Combine(folder.FullName, release.IsSetup
            ? $"Valorant_Porting_V_{release.Version}_Setup.exe" : $"ValorantPorting-{release.Version}.exe");
        try
        {
            await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
                FileShare.None, 81920, FileOptions.Asynchronous);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            var timer = Stopwatch.StartNew();
            int count;
            while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                if (output.Position + count > total) throw new InvalidDataException();
                hash.AppendData(buffer, 0, count);
                await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                if (timer.ElapsedMilliseconds >= 70 || output.Position == total)
                {
                    progress.Report((output.Position, total));
                    timer.Restart();
                }
            }
            await output.FlushAsync(token).ConfigureAwait(false);
            // The file is launched afterwards, so the checksum GitHub publishes for every asset is required.
            if (output.Length != total || release.Digest == null ||
                !string.Equals(release.Digest, "sha256:" + Convert.ToHexString(hash.GetHashAndReset()), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(LocalizationManager.Get("ErrUpdateCorrupted"));

            output.Position = 0;
            if (!IsExecutable(output)) throw new InvalidDataException(LocalizationManager.Get("ErrUpdateExecutable"));
            return path;
        }
        catch
        {
            Discard(path);
            throw;
        }
    }

    private static bool IsExecutable(Stream stream)
    {
        try
        {
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            return pe.PEHeaders.PEHeader != null && !pe.PEHeaders.IsDll && pe.PEHeaders.IsExe;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    // Windows lets a running exe be renamed: the downloaded one takes its place, and the old one is kept
    // as .old until the next start. Returns the path to launch, or null when the folder is not writable.
    public static string? ReplaceApp(string downloaded)
    {
        var current = Environment.ProcessPath;
        if (current is null || !current.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        var next = current + ".new";
        var old = current + ".old";
        try
        {
            File.Copy(downloaded, next, overwrite: true);
            File.Move(current, old, overwrite: true);
            try { File.Move(next, current); }
            catch
            {
                File.Move(old, current);
                throw;
            }
            return current;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Serilog.Log.Warning("Could not replace the app, starting the update from its download folder: {Reason}", ex.Message);
            try { File.Delete(next); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            return null;
        }
    }

    // The previous instance may still be exiting, so retry for a while.
    public static void RemoveReplacedApp()
    {
        if (Environment.ProcessPath is not { } current || !File.Exists(current + ".old")) return;
        Task.Run(async () =>
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    File.Delete(current + ".old");
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    await Task.Delay(500).ConfigureAwait(false);
                }
            }
        });
    }

    public static void Discard(string path)
    {
        try { File.Delete(path); Directory.Delete(Path.GetDirectoryName(path)!); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
