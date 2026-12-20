using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;

using ValorantPorting.AppUtils;

namespace ValorantPorting.Services.Streaming;

/// <summary>
///     Decompressed chunks kept on disk, one file each, so assets opened again are read locally. Chunk ids name the
///     same bytes in every patch, so the cache survives game updates; a chunk unused for <see cref="Lifetime" /> is
///     removed by <see cref="Trim" />. The cache is best-effort: a failed write only costs a later download.
/// </summary>
internal sealed class ChunkCache
{
    private readonly string _directory;
    // Chunks known to be on disk this session, each touched once, so a read costs no extra metadata access.
    private readonly ConcurrentDictionary<ulong, byte> _present = new();
    private int _writeFailures;

    public ChunkCache(string directory, TimeSpan lifetime)
    {
        _directory = directory;
        Lifetime = lifetime;
        Directory.CreateDirectory(directory);
    }

    public TimeSpan Lifetime { get; }

    // 256 subfolders keep each directory small.
    private string PathOf(ulong id) => Path.Combine(_directory, (id >> 56).ToString("X2"), id.ToString("X16"));

    /// <summary>Reads a whole chunk, or returns null when it is not cached (or the cached copy is unusable).</summary>
    public byte[]? TryRead(ulong id, int size)
    {
        var path = PathOf(id);
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (RandomAccess.GetLength(handle) != size) return Discard(id, path);
            var data = GC.AllocateUninitializedArray<byte>(size);
            if (RandomAccess.Read(handle, data, 0) != size) return Discard(id, path);
            if (_present.TryAdd(id, 0)) Touch(path);
            return data;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            _present.TryRemove(id, out _);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Whether the chunk is on disk; checked against the file system once per session.</summary>
    public bool Contains(ulong id)
    {
        if (_present.ContainsKey(id)) return true;
        if (!File.Exists(PathOf(id))) return false;
        _present.TryAdd(id, 0);
        Touch(PathOf(id));
        return true;
    }

    public void Write(ulong id, ReadOnlySpan<byte> data)
    {
        // A chunk id names its content, so a copy already on disk is the same bytes.
        if (_present.ContainsKey(id)) return;
        var path = PathOf(id);
        var temp = $"{path}.{Environment.CurrentManagedThreadId}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var handle = File.OpenHandle(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                RandomAccess.Write(handle, data, 0);
            // Readers only ever see complete chunks.
            File.Move(temp, path, overwrite: true);
            _present.TryAdd(id, 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            // Written by a concurrent download of the same chunk, and possibly being read: nothing was lost.
            if (File.Exists(path))
            {
                _present.TryAdd(id, 0);
                return;
            }
            if (Interlocked.Increment(ref _writeFailures) == 1)
                AppLog.Warning($"Streamed game data could not be cached on disk, it will be downloaded again: {e.Message}");
        }
    }

    /// <summary>Removes chunks unused for <see cref="Lifetime" /> and files left by an interrupted write.</summary>
    public (int Files, long Bytes) Trim()
    {
        var expiry = DateTime.UtcNow - Lifetime;
        var abandoned = DateTime.UtcNow.AddHours(-1);
        int files = 0;
        long bytes = 0;
        foreach (var file in Enumerate())
        {
            var isTemp = file.Extension.Equals(".tmp", StringComparison.OrdinalIgnoreCase);
            if (file.LastWriteTimeUtc >= (isTemp ? abandoned : expiry)) continue;
            var length = file.Length;
            if (!TryDelete(file.FullName)) continue;
            files++;
            bytes += length;
        }
        return (files, bytes);
    }

    public long MeasureBytes() => Enumerate().Sum(file => file.Length);

    /// <summary>Deletes every cached chunk.</summary>
    public void Clear()
    {
        foreach (var file in Enumerate()) TryDelete(file.FullName);
        _present.Clear();
    }

    private System.Collections.Generic.IEnumerable<FileInfo> Enumerate()
    {
        var root = new DirectoryInfo(_directory);
        if (!root.Exists) return [];
        return root.EnumerateFiles("*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true
        });
    }

    private byte[]? Discard(ulong id, string path)
    {
        _present.TryRemove(id, out _);
        TryDelete(path);
        return null;
    }

    // Refreshes the date the trim looks at; once a day is enough for a lifetime counted in days.
    private static void Touch(string path)
    {
        try
        {
            var now = DateTime.UtcNow;
            if (File.GetLastWriteTimeUtc(path) < now.AddDays(-1)) File.SetLastWriteTimeUtc(path, now);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
