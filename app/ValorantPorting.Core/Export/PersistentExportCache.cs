using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Meshes;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.Utils;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkiaSharp;
using ValorantPorting.Core.Contracts;
using ValorantPorting.Core.Diagnostics;

namespace ValorantPorting.Core.Export;

/// <summary>Remembers, in AssetExportCache.json, the files written for the current game version so a
/// later session reuses them instead of exporting them again.</summary>
internal sealed class PersistentExportCache(IGameFiles game, ExportPaths paths)
{
    private readonly object ExportCacheLock = new();
    private readonly Dictionary<string, CachedExport> PersistentExports = new(StringComparer.OrdinalIgnoreCase);
    private bool _persistentExportCacheLoaded;
    private bool _persistentExportCacheDirty;
    private long _persistentExportCacheRevision;

    private sealed class CachedExport
    {
        public string Fingerprint { get; set; } = string.Empty;
        public Dictionary<string, long> OutputLengths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    internal bool TryUsePersistentExport(string path, string[] extensions)
    {
        var cue4Parse = game;
        if (string.IsNullOrEmpty(cue4Parse.ArchiveFingerprint) ||
            cue4Parse.LatestArchiveWriteTimeUtc is not { } latestArchiveWriteTime)
            return false;

        EnsurePersistentExportCacheLoaded(cue4Parse.ArchiveFingerprint);
        var relativePath = Path.GetRelativePath(paths.AssetsFolder.FullName, path).Replace('\\', '/');
        lock (ExportCacheLock)
        {
            if (PersistentExports.TryGetValue(relativePath, out var cached) &&
                cached.Fingerprint.Equals(cue4Parse.ArchiveFingerprint, StringComparison.OrdinalIgnoreCase) &&
                extensions.Any(extension =>
                    cached.OutputLengths.TryGetValue(extension, out var expectedLength) &&
                    IsFileLength(GetExportPath(path, extension), expectedLength)))
                return true;
        }

        // An unindexed or changed output may be a partial file from a previous session.
        return false;
    }

    private static string GetExportPath(string primaryPath, string extension) =>
        Path.ChangeExtension(primaryPath, extension);

    private static bool IsFileLength(string path, long expectedLength) =>
        File.Exists(path) && expectedLength > 0 && new FileInfo(path).Length == expectedLength;

    internal void RecordPersistentExport(string path, string[] extensions)
    {
        var fingerprint = game.ArchiveFingerprint;
        if (string.IsNullOrEmpty(fingerprint)) return;

        var outputLengths = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var extension in extensions)
        {
            var outputPath = GetExportPath(path, extension);
            if (File.Exists(outputPath))
            {
                var length = new FileInfo(outputPath).Length;
                if (length > 0) outputLengths[extension] = length;
            }
        }

        if (outputLengths.Count == 0) return;
        var relativePath = Path.GetRelativePath(paths.AssetsFolder.FullName, path).Replace('\\', '/');
        StorePersistentExport(relativePath, fingerprint, outputLengths);
    }

    private void StorePersistentExport(string relativePath, string fingerprint,
        Dictionary<string, long> outputLengths)
    {
        lock (ExportCacheLock)
        {
            EnsurePersistentExportCacheLoaded(fingerprint);
            PersistentExports[relativePath] = new CachedExport
            {
                Fingerprint = fingerprint,
                OutputLengths = outputLengths
            };
            _persistentExportCacheDirty = true;
            _persistentExportCacheRevision++;
        }
    }

    private void EnsurePersistentExportCacheLoaded(string fingerprint)
    {
        lock (ExportCacheLock)
        {
            if (_persistentExportCacheLoaded) return;
            _persistentExportCacheLoaded = true;

            var cachePath = Path.Combine(paths.DataFolder.FullName, "AssetExportCache.json");
            if (!File.Exists(cachePath)) return;

            try
            {
                var entries = JsonConvert.DeserializeObject<Dictionary<string, CachedExport>>(
                    File.ReadAllText(cachePath));
                if (entries is null) return;

                foreach (var (path, entry) in entries)
                {
                    // A hand-edited or damaged entry is dropped, never trusted.
                    if (entry?.Fingerprint is null || !entry.Fingerprint.Equals(fingerprint, StringComparison.OrdinalIgnoreCase) ||
                        entry.OutputLengths is null)
                        continue;
                    PersistentExports[path] = entry;
                }

                if (PersistentExports.Count != entries.Count)
                {
                    _persistentExportCacheDirty = true;
                    _persistentExportCacheRevision++;
                }
            }
            catch (JsonException ex)
            {
                AppLog.Warning($"Could not read the asset export cache; exports will be regenerated: {ex.Message}");
            }
            catch (IOException ex)
            {
                AppLog.Warning($"Could not read the asset export cache; exports will be regenerated: {ex.Message}");
            }
            catch (UnauthorizedAccessException ex)
            {
                AppLog.Warning($"Could not read the asset export cache; exports will be regenerated: {ex.Message}");
            }
        }
    }

    internal void PersistExportCache()
    {
        Dictionary<string, CachedExport> snapshot;
        long revision;
        lock (ExportCacheLock)
        {
            if (!_persistentExportCacheLoaded || !_persistentExportCacheDirty) return;
            snapshot = new Dictionary<string, CachedExport>(PersistentExports, StringComparer.OrdinalIgnoreCase);
            revision = _persistentExportCacheRevision;
        }

        var cachePath = Path.Combine(paths.DataFolder.FullName, "AssetExportCache.json");
        var temporaryPath = cachePath + ".tmp";
        try
        {
            paths.DataFolder.Create();
            File.WriteAllText(temporaryPath, JsonConvert.SerializeObject(snapshot));
            File.Move(temporaryPath, cachePath, true);

            lock (ExportCacheLock)
                if (_persistentExportCacheRevision == revision)
                    _persistentExportCacheDirty = false;
        }
        catch (IOException ex)
        {
            AppLog.Warning($"Could not save the asset export cache; future exports may take longer: {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            AppLog.Warning($"Could not save the asset export cache; future exports may take longer: {ex.Message}");
        }
    }
}
