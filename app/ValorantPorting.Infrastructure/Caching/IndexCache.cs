using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Serilog;

namespace ValorantPorting.Infrastructure.Caching;

/// <summary>Counts finished work items so a long scan can report how far it is.</summary>
public sealed class WorkCounter
{
    private int _total, _done;
    public int Total { get => Volatile.Read(ref _total); set => Volatile.Write(ref _total, value); }
    public int Done => Volatile.Read(ref _done);
    public void Add(int count = 1) => Interlocked.Add(ref _done, count);
    public double Fraction => Total <= 0 ? 0 : Math.Min(1, (double)Done / Total);
}

/// <summary>Catalogues built by scanning game packages, kept on disk per game build.</summary>
public static class IndexCache
{
    // Half the cores: the scans stay fast without starving the UI thread or filling memory with
    // packages that are read at the same time.
    public static int Workers => Math.Clamp(Environment.ProcessorCount / 2, 2, 8);

    private record Index<T>(string Fingerprint, T[] Items);

    public static T[]? Load<T>(string file, string? fingerprint)
    {
        var path = Path.Combine(AppFolders.Data.FullName, file);
        if (fingerprint == null || !File.Exists(path)) return null;
        try
        {
            using var input = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
            var cache = JsonSerializer.Deserialize<Index<T>>(input);
            return cache?.Fingerprint == fingerprint && cache.Items is { Length: > 0 } ? cache.Items : null;
        }
        catch (Exception ex) { Log.Debug(ex, "Rebuilding {File}", file); return null; }
    }

    public static void Save<T>(string file, string? fingerprint, T[] items)
    {
        if (fingerprint == null || items.Length == 0) return;
        var path = Path.Combine(AppFolders.Data.FullName, file);
        try
        {
            using (var output = new GZipStream(File.Create(path + ".tmp"), CompressionLevel.Fastest))
                JsonSerializer.Serialize(output, new Index<T>(fingerprint, items));
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception ex) { Log.Debug(ex, "Could not persist {File}", file); }
    }

    /// <summary>Reads every source on several threads and returns the results in the source order,
    /// so deduplication stays the same as a sequential scan.</summary>
    public static IEnumerable<TResult> Ordered<TSource, TResult>(IReadOnlyList<TSource> sources,
        Func<TSource, List<TResult>> read, WorkCounter? counter = null)
    {
        if (counter != null) counter.Total = sources.Count;
        return sources.AsParallel().AsOrdered().WithDegreeOfParallelism(Workers)
            .Select(source =>
            {
                try { return read(source); }
                finally { counter?.Add(); }
            })
            .SelectMany(batch => batch);
    }
}
