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

/// <summary>Writes the game files an export references (meshes, textures), each once, into the assets folder.</summary>
public sealed class ExportFiles(IGameFiles game, ExportPaths paths)
{
    internal readonly AsyncLocal<CancellationToken> JobToken = new();
    // One export task per output file: the same texture is often referenced by several
    // materials, and exporting it twice in parallel made the writes collide (file in use).
    private readonly ConcurrentDictionary<string, Lazy<Task>> PendingExports = new(StringComparer.OrdinalIgnoreCase);

    // Reuse only files successfully written by this process; old files may belong to another patch.
    private readonly HashSet<string> CompletedExports = new(StringComparer.OrdinalIgnoreCase);
    private readonly PersistentExportCache Cache = new(game, paths);

    private static readonly ExportOptions ExportOptions = new(
        meshFormat: EMeshFormat.ActorX,
        meshQuality: EMeshQuality.Highest,
        texturePlatform: ETexturePlatform.DesktopMobile,
        textureFormat: ETextureFormat.Png,
        exportMaterials: false,
        exportMorphTargets: false,
        socketFormat: ESocketFormat.None);

    public void Save(UObject obj)
    {
        JobToken.Value.ThrowIfCancellationRequested();
        // Highest LOD is written without suffix: Name.psk / Name.pskx / Name.png
        string[] extensions = obj switch
        {
            USkeletalMesh => ["psk", "pskx"],
            UStaticMesh => ["pskx"],
            UTexture2D => ["png", "hdr"],
            _ => []
        };
        if (extensions.Length == 0) return;

        var task = PendingExports.GetOrAdd(GetExportPath(obj, extensions[0]),
            _ => new Lazy<Task>(() => Task.Run(() => Export(obj, extensions)), LazyThreadSafetyMode.ExecutionAndPublication));
        _ = task.Value;
    }

    /// <summary>Waits for every export queued by <see cref="Save"/> and forgets the finished ones.</summary>
    public async Task WaitForExports()
    {
        var pending = PendingExports.ToArray();
        try
        {
            await Task.WhenAll(pending.Select(entry => entry.Value.Value));
        }
        finally
        {
            foreach (var entry in pending)
                PendingExports.TryRemove(entry);
            Cache.PersistExportCache();
        }
    }

    internal Task<IReadOnlyList<ExportResult>> RunStaged(ExportSession session, ExportOptions options,
        IProgress<ExportProgress>? progress, CancellationToken token) =>
        RunStaged((staging, ct) => session.RunAsync(staging, options, progress, ct), options.Equals(ExportOptions), token);

    /// <summary>
    ///     Runs <paramref name="export" /> in a private staging folder, then moves its files into the assets folder.
    ///     Files are published complete or not at all: a cancelled or failed export leaves the assets as they were,
    ///     and each published file replaces the previous one in a single step. With <paramref name="requireSuccess" />,
    ///     one failed object fails the whole export.
    /// </summary>
    internal async Task<IReadOnlyList<ExportResult>> RunStaged(
        Func<string, CancellationToken, Task<IReadOnlyList<ExportResult>>> export, bool requireSuccess, CancellationToken token)
    {
        var staging = Directory.CreateDirectory(Path.Combine(paths.DataFolder.FullName, "staging", Guid.NewGuid().ToString("N")));
        try
        {
            var results = await export(staging.FullName, token);
            token.ThrowIfCancellationRequested();
            if (requireSuccess && results.Any(r => !r.Success))
                throw new IOException(results.First(r => !r.Success).Error?.Message ?? "Export failed");
            foreach (var file in staging.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(paths.AssetsFolder.FullName, Path.GetRelativePath(staging.FullName, file.FullName));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Publish(file, target);
            }
            return results.Select(result => result with
            {
                DiskFilePaths = result.DiskFilePaths?.Select(path =>
                    Path.Combine(paths.AssetsFolder.FullName, Path.GetRelativePath(staging.FullName,path))).ToArray()
            }).ToArray();
        }
        finally
        {
            // A cleanup failure must not hide the export's own error; AutoTrim removes what remains later.
            try { staging.Delete(true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warning(ex.Message); }
        }
    }

    // Blender reading an earlier export, or another export publishing the same texture, holds the target briefly.
    private static void Publish(FileInfo file, string target)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                file.MoveTo(target, true);
                return;
            }
            // Replacing a file another program opened without delete sharing is refused as access denied.
            catch (Exception ex) when (attempt < 20 && File.Exists(target)
                                       && ex is IOException { HResult: SharingViolation or LockViolation } or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }

    private const int SharingViolation = unchecked((int) 0x80070020), LockViolation = unchecked((int) 0x80070021);

    private void Export(UObject obj, string[] extensions)
    {
        var path = GetExportPath(obj, extensions[0]);
        lock (CompletedExports)
            if (CompletedExports.Contains(path) && extensions.Any(ext =>
                    File.Exists(GetExportPath(obj, ext)) && new FileInfo(GetExportPath(obj, ext)).Length > 0))
                return;

        if (Cache.TryUsePersistentExport(path, extensions))
        {
            lock (CompletedExports)
                CompletedExports.Add(path);
            return;
        }

        var session = new ExportSession();
        session.Add(obj);
        var results = RunStaged(session, ExportOptions, null, JobToken.Value).GetAwaiter().GetResult().ToArray();
        var failures = results.Where(result => !result.Success).ToArray();
        if (failures.Length > 0)
            throw new IOException($"Failed to export {obj.GetPathName()}: " +
                string.Join("; ", failures.Select(result => result.Error?.Message ?? result.ObjectPath)));
        if (results.Length == 0 || !extensions.Any(ext =>
                File.Exists(GetExportPath(obj, ext)) && new FileInfo(GetExportPath(obj, ext)).Length > 0))
            throw new IOException($"Export produced no file for {obj.GetPathName()}");
        Cache.RecordPersistentExport(path, extensions);
        lock (CompletedExports)
            CompletedExports.Add(path);
    }

    // A file exported earlier by this process, such as a whole map stage
    internal bool IsCompleted(string path)
    {
        lock (CompletedExports)
            return CompletedExports.Contains(path) && File.Exists(path);
    }

    internal void MarkCompleted(string path)
    {
        lock (CompletedExports)
            CompletedExports.Add(path);
    }

    // Mirrors CUE4Parse's output layout: provider-fixed package path (e.g. ShooterGame/Content/...)
    public string GetExportPath(UObject obj, string ext)
    {
        var path = obj.Owner?.Name ?? obj.GetPathName();
        path = (obj.Owner?.Provider?.FixPath(path) ?? path).SubstringBeforeLast('.');
        if (!path.SubstringAfterLast('/').Equals(obj.Name, StringComparison.OrdinalIgnoreCase))
            path += '/' + obj.Name;

        return Path.Combine(paths.AssetsFolder.FullName, path.TrimStart('/')) + $".{ext}";
    }
}
