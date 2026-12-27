using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;

namespace ValorantPorting.Infrastructure.Streaming;

/// <summary>
///     A release file read through a <see cref="ChunkStore" />. It tracks the read pattern: CUE4Parse loads a
///     package as a series of contiguous 64 KB blocks, so a read continuing the previous one grows the read-ahead
///     window (up to a few MB), while a scattered read only gets a small one.
/// </summary>
internal sealed class StreamedFile
{
    private const long InitialReadAhead = 128 << 10;
    private const long MaxReadAhead = 4 << 20;
    // Compression blocks are padded to 16 bytes and readers skip small headers: close enough counts as contiguous.
    private const long SequentialSlack = 64 << 10;
    // Several threads may read the same container at once, each with its own pattern.
    private const int Streams = 8;

    private readonly long[] _ends = new long[Streams];
    private readonly long[] _windows = new long[Streams];
    private int _nextStream;

    public StreamedFile(ManifestFile manifest, ChunkStore store)
    {
        Manifest = manifest;
        Store = store;
        Array.Fill(_ends, -1);
    }

    public ManifestFile Manifest { get; }
    public ChunkStore Store { get; }

    /// <summary>Records a read and returns how many bytes after it are worth fetching ahead.</summary>
    public long ReadAheadAfter(long position, int count)
    {
        lock (_ends)
        {
            for (var i = 0; i < Streams; i++)
            {
                if (_ends[i] < 0 || position < _ends[i] - 4096 || position > _ends[i] + SequentialSlack) continue;
                _ends[i] = position + count;
                return _windows[i] = Math.Min(_windows[i] * 2, MaxReadAhead);
            }
            var stream = _nextStream;
            _nextStream = (_nextStream + 1) % Streams;
            _ends[stream] = position + count;
            return _windows[stream] = InitialReadAhead;
        }
    }
}

/// <summary>
///     CUE4Parse archive over a <see cref="StreamedFile" />. Clones share the file and only own their position, the
///     same contract as CUE4Parse's archives over local files.
/// </summary>
internal sealed class StreamedArchive : FArchive
{
    private readonly StreamedFile _file;

    public StreamedArchive(StreamedFile file, VersionContainer? versions = null) : base(versions)
    {
        _file = file;
    }

    public override string Name => _file.Manifest.Path;
    public override bool CanSeek => true;
    public override long Length => _file.Manifest.Size;
    public override long Position { get; set; }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var read = ReadAt(Position, buffer);
        Position += read;
        return read;
    }

    public override int ReadAt(long position, byte[] buffer, int offset, int count) =>
        ReadAt(position, buffer.AsSpan(offset, count));

    public override int ReadAt(long position, Span<byte> buffer) => _file.Store.Read(_file, position, buffer);

    // Reads block on the download anyway; running them inline avoids a thread-pool hop per block.
    public override Task<int> ReadAtAsync(long position, byte[] buffer, int offset, int count,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(ReadAt(position, buffer, offset, count));

    public override ValueTask<int> ReadAtAsync(long position, Memory<byte> memory,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(ReadAt(position, memory.Span));

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            SeekOrigin.End => Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        return Position;
    }

    public override object Clone() => new StreamedArchive(_file, Versions) { Position = Position };
}
