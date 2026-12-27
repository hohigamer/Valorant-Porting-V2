using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ValorantPorting.Infrastructure.Caching;

public static class Storage
{
    public record Usage(double Assets, double Textures, double Cache, double Temp, double Logs, bool Writable)
    {
        public double Total => Assets + Cache + Temp + Logs;
    }

    // Regenerable caches only. Exported assets are never touched: Blender scenes reference them.
    private const long ThumbnailBudget = 256L << 20;
    private const int ThumbnailDays = 60;
    private static string Root(string name) => Path.Combine(AppFolders.Data.FullName, name);
    private static IEnumerable<FileInfo> Files(string directory)
    {
        var dir = new DirectoryInfo(directory);
        if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) yield break;
        foreach (var f in dir.EnumerateFiles("*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true
        }))
            if (f.Exists) yield return f;
    }
    public static Usage Measure()
    {
        double Size(string path) => Files(path).Sum(f => f.Length) / 1048576d;
        bool writable = false;
        try
        {
            using var probe = new FileStream(Path.Combine(AppFolders.Assets.FullName, Guid.NewGuid() + ".tmp"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            writable = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var assets = Files(AppFolders.Assets.FullName).ToArray();
        return new(assets.Sum(f => f.Length) / 1048576d,
            assets.Where(f => f.Extension.Equals(".png", StringComparison.OrdinalIgnoreCase)).Sum(f => f.Length) / 1048576d,
            Size(Root("thumbnails")), Size(Root("staging")), Size(Root("Logs")), writable);
    }

    /// <summary>Keeps the app cache small without user input: abandoned staging folders and the
    /// least recently used thumbnails beyond the budget are removed.</summary>
    public static void AutoTrim()
    {
        var root = new DirectoryInfo(Root("staging"));
        if (root.Exists && !root.Attributes.HasFlag(FileAttributes.ReparsePoint))
            foreach (var dir in root.EnumerateDirectories())
                if (Guid.TryParseExact(dir.Name, "N", out _) && dir.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)
                   && !dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    try { dir.Delete(true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        long total = 0;
        foreach (var file in Files(Root("thumbnails")).OrderByDescending(f => f.LastWriteTimeUtc))
        {
            var key = Path.GetFileNameWithoutExtension(file.Name);
            if (file.Extension != ".png" || key.Length != 64 || !key.All(Uri.IsHexDigit)) continue;
            total += file.Length;
            if (total > ThumbnailBudget || (DateTime.UtcNow - file.LastWriteTimeUtc).TotalDays > ThumbnailDays)
                try { file.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Marks a cached thumbnail as recently used so the trim keeps it.</summary>
    public static void Touch(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.Exists && file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7)) file.LastWriteTimeUtc = DateTime.UtcNow;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
