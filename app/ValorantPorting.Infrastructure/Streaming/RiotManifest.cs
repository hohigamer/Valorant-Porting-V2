using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using ZstdSharp;

namespace ValorantPorting.Infrastructure.Streaming;

/// <summary>
///     One piece of a release file: its bytes are a zstd frame stored at <see cref="BundleOffset" /> in a bundle of
///     the CDN, and land at <see cref="FileOffset" /> once decompressed. Riot derives chunk ids from their content, so
///     an id names the same bytes in every patch.
/// </summary>
public readonly record struct ManifestChunk(
    ulong Id, long FileOffset, int UncompressedSize, int BundleIndex, uint BundleOffset, int CompressedSize);

/// <summary>A file of the release, described by the chunks it is made of.</summary>
public sealed class ManifestFile
{
    internal ManifestFile(string path, long size, IReadOnlyList<string> locales, ManifestChunk[] chunks)
    {
        Path = path;
        Size = size;
        Locales = locales;
        Chunks = chunks;
    }

    /// <summary>Path relative to the game folder, with forward slashes.</summary>
    public string Path { get; }
    public long Size { get; }
    /// <summary>Locale tags Riot installs the file for; empty when every installation gets it.</summary>
    public IReadOnlyList<string> Locales { get; }
    internal ManifestChunk[] Chunks { get; }

    /// <summary>Index of the chunk holding the byte at <paramref name="offset" />.</summary>
    internal int ChunkAt(long offset)
    {
        int low = 0, high = Chunks.Length - 1;
        while (low < high)
        {
            var middle = (low + high + 1) >> 1;
            if (Chunks[middle].FileOffset <= offset) low = middle;
            else high = middle - 1;
        }
        return low;
    }
}

/// <summary>What the manifest says about a file before its chunks are resolved.</summary>
public readonly record struct ManifestEntry(string Path, long Size, IReadOnlyList<string> Locales);

/// <summary>
///     Reader for the "RMAN" release manifests the Riot Client installs games from: a small header followed by a
///     zstd-compressed FlatBuffer listing bundles, languages, files and directories.
/// </summary>
public sealed class RiotManifest
{
    private const int HeaderSize = 28;
    private const int MaxBodySize = 512 << 20;

    private RiotManifest(ulong id, ulong[] bundleIds, IReadOnlyList<ManifestFile> files)
    {
        Id = id;
        BundleIds = bundleIds;
        Files = files;
    }

    public ulong Id { get; }
    /// <summary>Bundle ids, indexed by <see cref="ManifestChunk.BundleIndex" />.</summary>
    public IReadOnlyList<ulong> BundleIds { get; }
    public IReadOnlyList<ManifestFile> Files { get; }

    /// <summary>Reads the id from the header only, to validate a cached manifest cheaply.</summary>
    public static ulong ReadId(ReadOnlySpan<byte> data)
    {
        ReadHeader(data, out _, out _, out var id, out _);
        return id;
    }

    /// <param name="data">The whole manifest file.</param>
    /// <param name="include">
    ///     Selects the files to keep. Only their chunks are resolved, which keeps the result small: the full
    ///     release lists more than a million chunks.
    /// </param>
    public static RiotManifest Parse(ReadOnlySpan<byte> data, Func<ManifestEntry, bool> include)
    {
        ReadHeader(data, out var bodyOffset, out var bodyLength, out var id, out var bodySize);
        var body = new byte[bodySize];
        using (var zstd = new Decompressor())
        {
            bool complete;
            try
            {
                complete = zstd.TryUnwrap(data.Slice(bodyOffset, bodyLength), body, out var written) && written == bodySize;
            }
            catch (ZstdException e)
            {
                throw new InvalidDataException(LocalizationManager.Get("ErrManifestCorrupted"), e);
            }
            if (!complete) throw new InvalidDataException(LocalizationManager.Get("ErrManifestCorrupted"));
        }

        try
        {
            return Parse(id, new FlatBuffer(body), include);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException(LocalizationManager.Get("ErrManifestCorrupted"), e);
        }
    }

    private static void ReadHeader(ReadOnlySpan<byte> data, out int bodyOffset, out int bodyLength, out ulong id,
        out int bodySize)
    {
        if (data.Length < HeaderSize || !data[..4].SequenceEqual("RMAN"u8))
            throw new InvalidDataException(LocalizationManager.Get("ErrManifestNotRiot"));
        if (data[4] != 2)
            throw new InvalidDataException(LocalizationManager.Format("ErrManifestVersion", data[4], data[5]));

        bodyOffset = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
        bodyLength = BinaryPrimitives.ReadInt32LittleEndian(data[12..]);
        id = BinaryPrimitives.ReadUInt64LittleEndian(data[16..]);
        bodySize = BinaryPrimitives.ReadInt32LittleEndian(data[24..]);
        if (bodyOffset < HeaderSize || bodyLength <= 0 || (long) bodyOffset + bodyLength > data.Length
            || bodySize is <= 0 or > MaxBodySize)
            throw new InvalidDataException(LocalizationManager.Get("ErrManifestCorrupted"));
    }

    // Table and field numbers, as Riot's schema declares them.
    private const int RootBundles = 0, RootLanguages = 1, RootFiles = 2, RootDirectories = 3;
    private const int BundleId = 0, BundleChunks = 1;
    private const int ChunkId = 0, ChunkCompressedSize = 1, ChunkUncompressedSize = 2;
    private const int LanguageId = 0, LanguageName = 1;
    private const int FileName = 3, FileDirectory = 1, FileSize = 2, FileLocales = 4, FileChunks = 7;
    private const int DirectoryId = 0, DirectoryParent = 1, DirectoryName = 2;

    private static RiotManifest Parse(ulong id, FlatBuffer buffer, Func<ManifestEntry, bool> include)
    {
        var root = buffer.Root;

        // Locale flags: bit n stands for the language with id n + 1.
        var localeNames = new string?[64];
        foreach (var language in buffer.Tables(root, RootLanguages))
        {
            var bit = buffer.Byte(language, LanguageId) - 1;
            if (bit is >= 0 and < 64) localeNames[bit] = buffer.String(language, LanguageName);
        }

        var directories = new Dictionary<ulong, (ulong Parent, string Name)>();
        foreach (var directory in buffer.Tables(root, RootDirectories))
            directories[buffer.UInt64(directory, DirectoryId)] =
                (buffer.UInt64(directory, DirectoryParent), buffer.String(directory, DirectoryName) ?? string.Empty);

        // Chunk ids of the selected files, resolved to their bundle below.
        var selected = new List<(ManifestEntry Entry, ulong[] Chunks)>();
        var locations = new Dictionary<ulong, ChunkLocation>();
        foreach (var file in buffer.Tables(root, RootFiles))
        {
            var name = buffer.String(file, FileName);
            if (string.IsNullOrEmpty(name)) continue;
            var entry = new ManifestEntry(DirectoryPath(directories, buffer.UInt64(file, FileDirectory)) + name,
                checked((long) buffer.UInt64(file, FileSize)), Locales(localeNames, buffer.UInt64(file, FileLocales)));
            if (!include(entry)) continue;

            var chunks = buffer.UInt64s(file, FileChunks);
            foreach (var chunk in chunks) locations.TryAdd(chunk, ChunkLocation.Unresolved);
            selected.Add((entry, chunks));
        }

        var bundles = buffer.Tables(root, RootBundles);
        var bundleIds = new ulong[bundles.Count];
        for (var b = 0; b < bundles.Count; b++)
        {
            var bundle = bundles[b];
            bundleIds[b] = buffer.UInt64(bundle, BundleId);
            long offset = 0;
            foreach (var chunk in buffer.Tables(bundle, BundleChunks))
            {
                var compressed = checked((int) buffer.UInt32(chunk, ChunkCompressedSize));
                ref var location = ref CollectionsMarshal.GetValueRefOrNullRef(locations, buffer.UInt64(chunk, ChunkId));
                if (!System.Runtime.CompilerServices.Unsafe.IsNullRef(ref location) && location.Bundle < 0)
                    location = new ChunkLocation(b, checked((uint) offset), compressed,
                        checked((int) buffer.UInt32(chunk, ChunkUncompressedSize)));
                offset += compressed;
            }
        }

        var files = new List<ManifestFile>(selected.Count);
        foreach (var (entry, chunkIds) in selected)
        {
            var chunks = new ManifestChunk[chunkIds.Length];
            long fileOffset = 0;
            for (var i = 0; i < chunkIds.Length; i++)
            {
                var location = locations[chunkIds[i]];
                if (location.Bundle < 0)
                    throw new InvalidDataException(LocalizationManager.Format("ErrManifestPart", entry.Path));
                chunks[i] = new ManifestChunk(chunkIds[i], fileOffset, location.UncompressedSize, location.Bundle,
                    location.Offset, location.CompressedSize);
                fileOffset += location.UncompressedSize;
            }
            if (fileOffset != entry.Size)
                throw new InvalidDataException(LocalizationManager.Format("ErrManifestInconsistent", entry.Path));
            if (chunks.Length > 0) files.Add(new ManifestFile(entry.Path, entry.Size, entry.Locales, chunks));
        }

        return new RiotManifest(id, bundleIds, files);
    }

    private static string DirectoryPath(Dictionary<ulong, (ulong Parent, string Name)> directories, ulong id)
    {
        var path = string.Empty;
        // The depth limit guards against a cycle in corrupted data.
        for (var depth = 0; id != 0 && depth < 64 && directories.TryGetValue(id, out var directory); depth++)
        {
            if (directory.Name.Length > 0) path = directory.Name + "/" + path;
            id = directory.Parent;
        }
        return path;
    }

    private static IReadOnlyList<string> Locales(string?[] names, ulong flags)
    {
        if (flags == 0) return Array.Empty<string>();
        var locales = new List<string>();
        for (var bit = 0; bit < 64; bit++)
            if ((flags & (1UL << bit)) != 0 && names[bit] is { } name)
                locales.Add(name);
        return locales;
    }

    private readonly record struct ChunkLocation(int Bundle, uint Offset, int CompressedSize, int UncompressedSize)
    {
        public static readonly ChunkLocation Unresolved = new(-1, 0, 0, 0);
    }

    /// <summary>
    ///     Minimal FlatBuffer reader: a table starts with the signed distance to its vtable, which lists the offset
    ///     of each field (0 when absent); vectors and strings are reached through an unsigned offset.
    /// </summary>
    private readonly struct FlatBuffer(byte[] data)
    {
        public int Root => Offset(0);

        private int Int32(int position) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(position));
        private int Offset(int position) => checked(position + Int32(position));

        private int Field(int table, int field)
        {
            var vtable = checked(table - Int32(table));
            var vtableSize = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(vtable));
            var entry = 4 + 2 * field;
            if (entry + 2 > vtableSize) return 0;
            var offset = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(vtable + entry));
            return offset == 0 ? 0 : table + offset;
        }

        public byte Byte(int table, int field) => Field(table, field) is var p and > 0 ? data[p] : (byte) 0;

        public uint UInt32(int table, int field) =>
            Field(table, field) is var p and > 0 ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p)) : 0;

        public ulong UInt64(int table, int field) =>
            Field(table, field) is var p and > 0 ? BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(p)) : 0;

        public string? String(int table, int field)
        {
            if (Field(table, field) is not (var p and > 0)) return null;
            var start = Offset(p);
            return Encoding.UTF8.GetString(data, start + 4, Int32(start));
        }

        private (int Count, int First) Vector(int table, int field)
        {
            if (Field(table, field) is not (var p and > 0)) return (0, 0);
            var start = Offset(p);
            var count = Int32(start);
            if (count < 0 || count > data.Length) throw new InvalidDataException(LocalizationManager.Get("ErrManifestCorrupted"));
            return (count, start + 4);
        }

        public IReadOnlyList<int> Tables(int table, int field)
        {
            var (count, first) = Vector(table, field);
            var tables = new int[count];
            for (var i = 0; i < count; i++) tables[i] = Offset(first + 4 * i);
            return tables;
        }

        public ulong[] UInt64s(int table, int field)
        {
            var (count, first) = Vector(table, field);
            return MemoryMarshal.Cast<byte, ulong>(data.AsSpan(first, checked(count * 8))).ToArray();
        }
    }
}
