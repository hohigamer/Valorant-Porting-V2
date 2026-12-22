using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using ValorantPorting.AppUtils;

namespace ValorantPorting.Services;

/// <summary>
///     Finds the .usmap mappings matching the installed Valorant patch.
///     Valorant uses unversioned properties: with mappings from another patch, assets "load" but
///     their properties are misread (empty agent list, crashes). So mappings must follow every patch.
/// </summary>
public static class MappingsService
{
    public static string? GameVersion { get; private set; }
    /// <summary>Riot manifest of the live release described by valorant-api.com, when it was queried.</summary>
    public static ulong? LiveManifestId { get; private set; }
    private const string VersionApiUrl = "https://valorant-api.com/v1/version";
    private const string MappingsUrlFormat = "https://media.valorant-api.com/mappings/{0}_br.usmap";
    private static readonly Regex BranchRegex = new(@"^release-\d{2}\.\d{2}$");
    private const int MaxMappingsBytes = 64 * 1024 * 1024;

    public static string MappingsFolder => Path.Combine(AppSettings.DirectoryPath.FullName, "Mappings");
    private static string BundledMappingsFolder => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mappings");

    /// <returns>Path of the mappings to use, or null if none could be found.</returns>
    public static string? Resolve(string? paksDirectory, IProgress<StartupProgress>? progress = null)
    {
        Directory.CreateDirectory(MappingsFolder);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        // 1. Patch of the installed game, read from its executable (exact match, works offline once cached).
        var branch = paksDirectory is null ? null : DetectInstalledBranch(paksDirectory);
        string? apiMappingsUrl = null;
        if (branch is null)
        {
            // 2. Live patch reported by valorant-api.com.
            progress?.Report(StartupStage.LiveVersion);
            (branch, apiMappingsUrl) = GetLiveBranch(http);
        }

        if (branch is not null)
        {
            GameVersion = branch;
            AppLog.Information($"VALORANT version: {branch}");
            var cachedPath = Path.Combine(MappingsFolder, branch + ".usmap");
            if (File.Exists(cachedPath)) return cachedPath;
            var bundledPath = Path.Combine(BundledMappingsFolder, branch + ".usmap");
            if (File.Exists(bundledPath)) return bundledPath;

            var url = IsTrustedMappingsUrl(apiMappingsUrl) ? apiMappingsUrl! : string.Format(MappingsUrlFormat, branch);
            try
            {
                Directory.CreateDirectory(MappingsFolder);
                progress?.Report(StartupStage.DownloadMappings);
                AppLog.Information($"Downloading mappings for {branch}...");
                var data = http.GetByteArrayAsync(url).GetAwaiter().GetResult();
                // Anything else (an HTML error page, a truncated body) would otherwise be cached
                // and reused on every start.
                if (!IsUsmap(data))
                    throw new InvalidDataException(AppUtils.LocalizationManager.Get("ErrMappingsFile"));
                var temp = cachedPath + ".tmp";
                File.WriteAllBytes(temp, data);
                File.Move(temp, cachedPath, overwrite: true);
                return cachedPath;
            }
            catch (Exception e)
            {
                AppLog.Warning($"Could not download mappings for {branch} ({e.Message}).");
            }
        }

        // 3. Fallback: newest mappings already on disk (may be outdated -> parsing errors).
        var newest = Directory.Exists(MappingsFolder)
            ? new DirectoryInfo(MappingsFolder).GetFiles("*.usmap")
                .OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault()
            : null;
        newest ??= Directory.Exists(BundledMappingsFolder)
            ? new DirectoryInfo(BundledMappingsFolder).GetFiles("*.usmap")
                .OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault()
            : null;
        if (newest is not null)
            AppLog.Warning($"Using possibly outdated mappings \"{newest.Name}\". If agents or skins are missing, check your internet connection and restart.");
        return newest?.FullName;
    }

    // Usmap files start with the 0x30C4 magic, stored little-endian like the rest of the format.
    public static bool IsUsmap(byte[] data) =>
        data.Length is >= 16 and <= MaxMappingsBytes && BinaryPrimitives.ReadUInt16LittleEndian(data) == 0x30C4;

    public static bool IsTrustedMappingsUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("media.valorant-api.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.EndsWith(".usmap", StringComparison.OrdinalIgnoreCase);

    private static (string? Branch, string? MappingsUrl) GetLiveBranch(HttpClient http)
    {
        try
        {
            var data = JObject.Parse(http.GetStringAsync(VersionApiUrl).GetAwaiter().GetResult())["data"];
            var branch = data?["branch"]?.ToString();
            if (ulong.TryParse(data?["manifestId"]?.ToString(), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var manifestId))
                LiveManifestId = manifestId;
            return (branch is not null && BranchRegex.IsMatch(branch) ? branch : null, data?["mappingsUrl"]?.ToString());
        }
        catch (Exception e)
        {
            Log.Warning("Could not query {0}: {1}", VersionApiUrl, e.Message);
            return (null, null);
        }
    }

    /// <summary>Reads the "release-XX.YY" string (UTF-16) embedded in VALORANT-Win64-Shipping.exe.</summary>
    private static string? DetectInstalledBranch(string paksDirectory)
    {
        try
        {
            // Paks = <install>/ShooterGame/Content/Paks
            var shooterGame = Directory.GetParent(paksDirectory)?.Parent;
            var exe = shooterGame is null ? null : Path.Combine(shooterGame.FullName, "Binaries", "Win64", "VALORANT-Win64-Shipping.exe");
            if (exe is null || !File.Exists(exe)) return null;

            var needle = Encoding.Unicode.GetBytes("release-");
            const int branchBytes = 13 * 2; // "release-XX.YY"
            var buffer = new byte[4 * 1024 * 1024];
            using var stream = File.OpenRead(exe);
            int read, carry = 0;
            while ((read = stream.Read(buffer, carry, buffer.Length - carry)) > 0)
            {
                var length = carry + read;
                var span = buffer.AsSpan(0, length);
                var offset = 0;
                int index;
                while ((index = span[offset..].IndexOf(needle)) >= 0)
                {
                    var start = offset + index;
                    if (start + branchBytes > length) break;
                    var candidate = Encoding.Unicode.GetString(buffer, start, branchBytes);
                    if (BranchRegex.IsMatch(candidate)) return candidate;
                    offset = start + 2;
                }

                // keep the tail so a string split across two chunks is still found
                carry = Math.Min(branchBytes, length);
                Array.Copy(buffer, length - carry, buffer, 0, carry);
            }
        }
        catch (Exception e)
        {
            Log.Warning("Could not detect the installed VALORANT version: {0}", e.Message);
        }

        return null;
    }
}
