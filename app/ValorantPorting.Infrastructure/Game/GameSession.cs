using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.AssetRegistry;
using CUE4Parse.UE4.AssetRegistry.Objects;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using ValorantPorting.Core.Contracts;

namespace ValorantPorting.Infrastructure.Game;

/// <summary>The game files opened from the chosen source: providers, keys, mappings and asset registry.</summary>
public sealed class GameSession : IGameFiles
{
    public static readonly VersionContainer Version = new(EGame.GAME_Valorant);
    private static readonly FGuid ZeroGuid = new();
    // oodle-data-shared.dll from OodleUE release 2026-06-04-1357 (clang-cl-x64-release.zip).
    private const string OodleSha256 = "cba19529d0a3b5ec9c630e95652af01e123ae29a34a8a5f7507f5bcf23d9e82b";

    public readonly List<FAssetData> AssetDataBuffers = new();
    public readonly ValorantPortingFileProvider Provider = null!;
    AbstractFileProvider IGameFiles.Provider => Provider;

    public FAssetRegistryState? AssetRegistry;
    public string? ArchiveFingerprint { get; private set; }
    public DateTime? LatestArchiveWriteTimeUtc { get; private set; }

    public EGameSource Source { get; }
    /// <summary>The release streamed from Riot, when <see cref="Source" /> is online.</summary>
    public StreamedGame? StreamedGame { get; private set; }

    private readonly string? _paksDirectory;
    private readonly GameKeys _keys;
    private readonly ELanguage _language;

    /// <param name="language">Game language: the locale of the release streamed in online mode.</param>
    public GameSession(EGameSource source, string? directory, GameKeys keys, ELanguage language)
    {
        Source = source;
        _keys = keys;
        _language = language;
        if (source == EGameSource.Online)
        {
            Provider = new ValorantPortingFileProvider(true, Version);
            return;
        }

        if (!Directory.Exists(directory))
        {
            AppLog.Warning(
                "Installation Not Found, Valorant installation path does not exist or has not been set. Please go to settings to verify you've set the right path and restart. The program will not work properly on Local Installation mode if you do not set it.");
            return;
        }

        _paksDirectory = directory;
        Provider = new ValorantPortingFileProvider(new DirectoryInfo(directory), SearchOption.AllDirectories, true, Version);
    }

    public async Task Initialize(IProgress<StartupProgress>? progress = null)
    {
        if (Provider is null) return;

        progress?.Report(StartupStage.GameVersion);
        if (Source == EGameSource.Online)
        {
            try
            {
                StreamedGame = await StreamedGame.OpenAsync(StreamedGame.LocaleOf(_language));
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
            {
                AppLog.Error($"Could not open the release streamed from Riot: {e.Message}");
                throw new GameSourceException(LocalizationManager.Get("StreamingUnavailable"), e);
            }
        }
        var mappingsPath = MappingsService.Resolve(_paksDirectory, progress);
        // Right after a patch, valorant-api.com can still describe the previous release, and its mappings misread
        // the new one.
        if (StreamedGame is not null && MappingsService.LiveManifestId is { } described && described != StreamedGame.Release.ManifestId)
            AppLog.Warning($"Riot serves release {StreamedGame.Release.ManifestId:X16} but valorant-api.com still describes " +
                $"{described:X16}: mappings may not match until it updates. If assets are missing, restart the app later.");
        progress?.Report(StartupStage.Mappings);
        if (mappingsPath is null)
            AppLog.Warning("No mappings file available. Agents and skins will fail to load; check your internet connection and restart.");
        else
            Provider.MappingsContainer = new FileUsmapTypeMappingsProvider(mappingsPath);

        progress?.Report(StartupStage.Compression);
        var oodlePath = Path.Combine(AppFolders.Data.FullName, CUE4Parse.Compression.OodleHelper.OodleFileName);
        if (!File.Exists(oodlePath))
        {
            var legacyOodlePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                CUE4Parse.Compression.OodleHelper.OodleFileName);
            if (File.Exists(legacyOodlePath))
            {
                File.Copy(legacyOodlePath, oodlePath);
            }
            else
            {
                AppLog.Information("Oodle DLL not found locally, downloading a known-good copy from GitHub...");
                using var oodleHttpClient = new System.Net.Http.HttpClient();
                var temp = oodlePath + ".tmp";
                var downloaded = await CUE4Parse.Compression.OodleHelper.DownloadOodleDllFromOodleUEAsync(oodleHttpClient, temp);
                // The DLL is loaded into this process: only keep the exact build CUE4Parse pins.
                // Update the hash together with the CUE4Parse submodule if its OodleUE release changes.
                if (downloaded && File.Exists(temp) && Convert.ToHexStringLower(
                        System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(temp))) == OodleSha256)
                {
                    File.Move(temp, oodlePath, overwrite: true);
                }
                else
                {
                    File.Delete(temp);
                    AppLog.Warning("Automatic Oodle download from GitHub failed or returned an unexpected file.");
                }
            }
        }
        if (File.Exists(oodlePath))
        {
            CUE4Parse.Compression.OodleHelper.Initialize(oodlePath);
        }
        else
        {
            AppLog.Warning($"Oodle DLL could not be found or downloaded to \"{oodlePath}\". Compressed assets will fail to load.");
        }
        progress?.Report(StartupStage.Archives);
        if (StreamedGame is not null) StreamedGame.Mount(Provider);
        else Provider.InitializeLocal();
        progress?.Report(StartupStage.Keys);
        await InitializeKeys();

        progress?.Report(StartupStage.VirtualPaths);
        Provider.LoadVirtualPaths();

        progress?.Report(StartupStage.Registry);
        Provider.TryCreateReader("ShooterGame/AssetRegistry.bin", out var assetArchive);
        if (assetArchive is not null)
        {
            AssetRegistry = new FAssetRegistryState(assetArchive);
            AssetDataBuffers.AddRange(AssetRegistry.PreallocatedAssetDataBuffers);
        }
        else
        {
            AppLog.Warning("AssetRegistry.bin could not be loaded, so the asset handler will not have registry data to initialize.");
        }

        progress?.Report(StartupStage.Cache);
        if (StreamedGame is not null)
        {
            // A streamed release never changes under its manifest id.
            ArchiveFingerprint = StreamedGame.Fingerprint;
            LatestArchiveWriteTimeUtc = DateTime.UtcNow;
            return;
        }
        try
        {
            (ArchiveFingerprint, LatestArchiveWriteTimeUtc) = GetArchiveFingerprint(_paksDirectory);
        }
        catch (IOException ex)
        {
            AppLog.Warning($"Could not fingerprint the Valorant archives; persistent asset export caching is disabled: {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            AppLog.Warning($"Could not fingerprint the Valorant archives; persistent asset export caching is disabled: {ex.Message}");
        }
    }

    private static (string Fingerprint, DateTime LatestWriteTimeUtc) GetArchiveFingerprint(string? directory)
    {
        if (string.IsNullOrEmpty(directory))
            throw new InvalidDataException(LocalizationManager.Get("ErrArchiveFolder"));

        var archiveFiles = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(path => new FileInfo(path))
            .Where(file => file.Extension.Equals(".pak", StringComparison.OrdinalIgnoreCase) ||
                           file.Extension.Equals(".utoc", StringComparison.OrdinalIgnoreCase) ||
                           file.Extension.Equals(".ucas", StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => Path.GetRelativePath(directory, file.FullName), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (archiveFiles.Length == 0)
            throw new InvalidDataException(LocalizationManager.Get("ErrNoArchives"));

        var fingerprintInput = new StringBuilder();
        foreach (var file in archiveFiles)
        {
            fingerprintInput.Append(Path.GetRelativePath(directory, file.FullName).Replace('\\', '/'))
                .Append('\0').Append(file.Length)
                .Append('\0').Append(file.LastWriteTimeUtc.Ticks)
                .Append('\n');
        }

        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprintInput.ToString())));
        return (fingerprint, archiveFiles.Max(file => file.LastWriteTimeUtc));
    }

    private async Task InitializeKeys()
    {
        // The built-in key, or the override saved in Settings. Never log the key itself.
        var mainKey = _keys.Effective ?? throw new GameKeyException(LocalizationManager.Get("GameKeyMissing"));
        var mounted = await Provider.SubmitKeyAsync(ZeroGuid, new FAesKey(mainKey));
        var usedBundled = mainKey == _keys.Bundled;
        if (mounted == 0 && !usedBundled && _keys.Bundled is { } bundled)
        {
            // A key saved by an older version may be outdated; a newer build ships the current one.
            mounted = await Provider.SubmitKeyAsync(ZeroGuid, new FAesKey(bundled));
            usedBundled = mounted > 0;
            if (usedBundled) AppLog.Warning("The AES key from Settings was rejected; using the built-in key");
        }
        if (mounted == 0 && Provider.RequiredKeys.Contains(ZeroGuid))
            throw new GameKeyException(LocalizationManager.Get(_keys.Override is null ? "GameKeyBundledRejected" : "GameKeyRejected"));
        AppLog.Information(usedBundled ? "Game files opened with the built-in AES key" : "Game files opened with the AES key from Settings");

        if (_keys.DynamicKeys is not { Count: > 0 } dynamicKeys) return;
        var keys = new Dictionary<FGuid, FAesKey>();
        foreach (var dynamicKey in dynamicKeys)
        {
            if (string.IsNullOrWhiteSpace(dynamicKey?.Key) || string.IsNullOrWhiteSpace(dynamicKey.GUID)) continue;
            try
            {
                keys[new FGuid(dynamicKey.GUID)] = new FAesKey(dynamicKey.Key);
            }
            catch (Exception ex)
            {
                AppLog.Warning($"Ignored invalid dynamic AES key \"{dynamicKey.Name}\": {ex.Message}");
            }
        }
        if (keys.Count > 0) await Provider.SubmitKeysAsync(keys);
    }
}
