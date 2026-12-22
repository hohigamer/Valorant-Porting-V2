using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.Versions;

using ValorantPorting.AppUtils;

namespace ValorantPorting.Services.Streaming;

/// <summary>
///     The live VALORANT release read straight from Riot's CDN, the way the Riot Client installs it, so the app works
///     without the game installed. Only the parts of files that are opened are downloaded; they are cached on disk for
///     <see cref="CacheLifetime" /> after their last use, never kept as a full copy of the game.
/// </summary>
public sealed class StreamedGame : IDisposable
{
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromDays(7);
    private const string PaksFolder = "ShooterGame/Content/Paks/";

    private readonly HttpClient _http;
    private readonly ChunkStore _store;
    private readonly IReadOnlyList<StreamedFile> _files;

    private StreamedGame(HttpClient http, RiotRelease release, RiotManifest manifest, ChunkCache cache)
    {
        _http = http;
        Release = release;
        Cache = cache;
        _store = new ChunkStore(http, release, manifest, cache);
        _files = manifest.Files.Select(file => new StreamedFile(file, _store)).ToArray();
    }

    public RiotRelease Release { get; }
    public StreamStatistics Statistics => _store.Statistics;
    internal ChunkCache Cache { get; }
    /// <summary>Changes with every patch, like the archive fingerprint of an installed game.</summary>
    public string Fingerprint => $"riot-{Release.ManifestId:X16}";

    public static string DefaultCacheFolder => Path.Combine(App.DataFolder.FullName, "Streaming");
    private static string ChunksFolder => Path.Combine(DefaultCacheFolder, "Chunks");
    private static string ManifestsFolder => Path.Combine(DefaultCacheFolder, "Manifests");

    /// <summary>Size on disk of the downloaded game data, manifests included.</summary>
    public static long MeasureCache()
    {
        var root = new DirectoryInfo(DefaultCacheFolder);
        if (!root.Exists) return 0;
        return root.EnumerateFiles("*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true
        }).Sum(file => file.Length);
    }

    /// <summary>
    ///     Deletes the downloaded game data. The manifest of a release being streamed stays, and what it reads next
    ///     is simply downloaded again.
    /// </summary>
    public static void ClearCache(StreamedGame? running)
    {
        (running?.Cache ?? new ChunkCache(ChunksFolder, CacheLifetime)).Clear();
        if (!Directory.Exists(ManifestsFolder)) return;
        var kept = running is null ? null : $"{running.Release.ManifestId:X16}.manifest";
        foreach (var file in Directory.EnumerateFiles(ManifestsFolder))
            if (!string.Equals(Path.GetFileName(file), kept, StringComparison.OrdinalIgnoreCase))
                try { File.Delete(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Finds the live release and reads its manifest (downloaded once per patch).</summary>
    /// <param name="locale">Riot locale whose localized archives are used, such as "en_US".</param>
    public static async Task<StreamedGame> OpenAsync(string locale, string? cacheFolder = null,
        CancellationToken cancellationToken = default)
    {
        cacheFolder ??= DefaultCacheFolder;
        var http = CreateHttpClient();
        try
        {
            var release = await RiotRelease.GetLiveAsync(http, cancellationToken).ConfigureAwait(false);
            var data = await LoadManifestAsync(http, release, Path.Combine(cacheFolder, "Manifests"), cancellationToken)
                .ConfigureAwait(false);
            var manifest = RiotManifest.Parse(data, entry => IsMounted(entry, locale));
            if (manifest.Id != release.ManifestId)
                throw new InvalidDataException(AppUtils.LocalizationManager.Get("ErrRiotOtherRelease"));

            var cache = new ChunkCache(Path.Combine(cacheFolder, "Chunks"), CacheLifetime);
            _ = Task.Run(() =>
            {
                var (files, bytes) = cache.Trim();
                if (files > 0) AppLog.Information($"Removed {files} streamed chunks unused for {CacheLifetime.TotalDays:0} days ({bytes / 1048576d:F0} MB)");
            }, CancellationToken.None);

            AppLog.Information($"Streaming VALORANT release {release.ManifestId:X16} from Riot ({manifest.Files.Count} archives)");
            return new StreamedGame(http, release, manifest, cache);
        }
        catch
        {
            http.Dispose();
            throw;
        }
    }

    /// <summary>
    ///     Registers the archives in the provider. Their tables of contents are read in full by CUE4Parse, so they are
    ///     fetched first, in parallel; everything else is read on demand.
    /// </summary>
    public void Mount(AbstractVfsFileProvider provider)
    {
        var watch = Stopwatch.StartNew();
        var byPath = _files.ToDictionary(file => file.Manifest.Path, StringComparer.OrdinalIgnoreCase);
        var archives = _files.Where(file => HasExtension(file, ".utoc") || HasExtension(file, ".pak")).ToArray();

        Parallel.ForEach(archives.Where(file => HasExtension(file, ".utoc")),
            new ParallelOptions { MaxDegreeOfParallelism = 4 }, file => _store.Fetch(file.Manifest));

        Parallel.ForEach(archives, new ParallelOptions { MaxDegreeOfParallelism = 8 }, file =>
            provider.RegisterRandomAccessVfs(new StreamedArchive(file, provider.Versions), null,
                container => byPath.TryGetValue(container, out var partition)
                    ? new StreamedArchive(partition, provider.Versions)
                    : throw new FileNotFoundException(AppUtils.LocalizationManager.Format("ErrNotInRelease", container))));

        AppLog.Information($"Mounted {archives.Length} streamed archives in {watch.Elapsed.TotalSeconds:F1} s ({Statistics})");
    }

    /// <summary>Riot locale of the game language chosen in Settings.</summary>
    public static string LocaleOf(ELanguage language) => language switch
    {
        ELanguage.French => "fr_FR",
        ELanguage.German => "de_DE",
        ELanguage.Italian => "it_IT",
        ELanguage.Spanish => "es_ES",
        ELanguage.SpanishLatin or ELanguage.SpanishMexico => "es_MX",
        ELanguage.Arabic => "ar_AE",
        ELanguage.Japanese => "ja_JP",
        ELanguage.Korean => "ko_KR",
        ELanguage.Polish => "pl_PL",
        ELanguage.Portuguese or ELanguage.PortugueseBrazil => "pt_BR",
        ELanguage.Russian => "ru_RU",
        ELanguage.Turkish => "tr_TR",
        ELanguage.Chinese => "zh_CN",
        ELanguage.TraditionalChinese => "zh_TW",
        ELanguage.Thai => "th_TH",
        ELanguage.Indonesian => "id_ID",
        ELanguage.VietnameseVietnam => "vi_VN",
        _ => "en_US"
    };

    // What an installation for this locale contains: shared archives, the mature content most regions get, and the
    // archives of the locale. Regional rating logos are left out.
    private static bool IsMounted(ManifestEntry entry, string locale) =>
        entry.Path.StartsWith(PaksFolder, StringComparison.OrdinalIgnoreCase)
        && Path.GetExtension(entry.Path).ToLowerInvariant() is ".pak" or ".utoc" or ".ucas"
        && (entry.Locales.Count == 0 || entry.Locales.Contains(locale) || entry.Locales.All(tag => tag == "mature"));

    private static bool HasExtension(StreamedFile file, string extension) =>
        file.Manifest.Path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    private static async Task<byte[]> LoadManifestAsync(HttpClient http, RiotRelease release, string folder,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{release.ManifestId:X16}.manifest");
        if (File.Exists(path))
        {
            var cached = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            try
            {
                if (RiotManifest.ReadId(cached) == release.ManifestId) return cached;
            }
            catch (InvalidDataException) { }
        }

        AppLog.Information($"Downloading the manifest of VALORANT release {release.ManifestId:X16}...");
        var data = await http.GetByteArrayAsync(release.ManifestUrl, cancellationToken).ConfigureAwait(false);
        if (RiotManifest.ReadId(data) != release.ManifestId)
            throw new InvalidDataException(AppUtils.LocalizationManager.Get("ErrRiotOtherRelease"));
        var temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, data, cancellationToken).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);

        // Manifests of older patches are of no use anymore.
        foreach (var old in Directory.EnumerateFiles(folder, "*.manifest").Where(file => file != path))
            try { File.Delete(old); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return data;
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            // Enough for the reader threads and read-ahead together without queueing behind each other.
            MaxConnectionsPerServer = 24,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
            AutomaticDecompression = DecompressionMethods.None
        };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"ValorantPorting/{Globals.APP_VERSION}");
        return http;
    }

    public void Dispose()
    {
        _store.Dispose();
        _http.Dispose();
    }
}
