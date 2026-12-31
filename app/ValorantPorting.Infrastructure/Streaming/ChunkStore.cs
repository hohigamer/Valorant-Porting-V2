using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using ZstdSharp;

namespace ValorantPorting.Infrastructure.Streaming;

/// <summary>Traffic counters of a streaming session.</summary>
public sealed class StreamStatistics
{
    internal long DownloadedBytes, Requests, Retries, ChunksDownloaded, ChunksFromDisk;

    public long BytesDownloaded => Interlocked.Read(ref DownloadedBytes);
    public long RequestCount => Interlocked.Read(ref Requests);
    public long RetryCount => Interlocked.Read(ref Retries);
    public long DownloadedChunkCount => Interlocked.Read(ref ChunksDownloaded);
    public long DiskChunkCount => Interlocked.Read(ref ChunksFromDisk);

    public override string ToString() =>
        $"{BytesDownloaded / 1048576d:F1} MB in {RequestCount} requests ({RetryCount} retries), " +
        $"{DownloadedChunkCount} chunks downloaded, {DiskChunkCount} read from the disk cache";
}

/// <summary>
///     Serves byte ranges of release files from, in order: recently used chunks in memory, the disk cache, the CDN.
///     <para>
///         CUE4Parse reads synchronously from many threads, so downloads run on the thread that needs the data (or
///         on dedicated read-ahead threads), never on thread-pool continuations that blocked readers could starve.
///     </para>
///     <list type="bullet">
///         <item>A chunk is downloaded once, however many threads want it at the same time.</item>
///         <item>Neighbouring chunks of a bundle are fetched with one HTTP range request.</item>
///         <item>Sequential reads are detected per file and the following chunks are fetched ahead of time.</item>
///     </list>
/// </summary>
internal sealed class ChunkStore : IDisposable
{
    private const int MaxRequestBytes = 2 << 20;
    // Downloading a small gap between two wanted chunks is cheaper than a second request.
    private const int MaxGapBytes = 64 << 10;
    private const int MaxAttempts = 4;
    private const int ReadAheadThreads = 4;
    // Read-ahead is dropped rather than queued without bound while the user scrolls quickly.
    private const int MaxQueuedReadAhead = 32;
    private const int ParallelFetches = 12;

    private readonly HttpClient _http;
    private readonly RiotRelease _release;
    private readonly IReadOnlyList<ulong> _bundleIds;
    private readonly ChunkCache _disk;
    private readonly RecentChunks _memory = new(48 << 20);
    private readonly ConcurrentDictionary<ulong, Download> _pending = new();
    private readonly BlockingCollection<Download> _readAhead = new(new ConcurrentQueue<Download>());
    private readonly CancellationTokenSource _disposed = new();
    [ThreadStatic] private static Decompressor? _zstd;

    public ChunkStore(HttpClient http, RiotRelease release, RiotManifest manifest, ChunkCache disk)
    {
        _http = http;
        _release = release;
        _bundleIds = manifest.BundleIds;
        _disk = disk;
        for (var i = 0; i < ReadAheadThreads; i++)
            new Thread(ReadAheadLoop) { IsBackground = true, Name = $"Stream read-ahead {i + 1}" }.Start();
    }

    public StreamStatistics Statistics { get; } = new();

    /// <summary>Copies the bytes of <paramref name="file" /> at <paramref name="position" /> into the buffer.</summary>
    /// <returns>The number of bytes copied, less than the buffer only at the end of the file.</returns>
    /// <exception cref="IOException">The data could not be downloaded.</exception>
    public int Read(StreamedFile file, long position, Span<byte> buffer)
    {
        if (position < 0) throw new ArgumentOutOfRangeException(nameof(position));
        var manifest = file.Manifest;
        if (position >= manifest.Size || buffer.IsEmpty) return 0;
        var count = (int) Math.Min(buffer.Length, manifest.Size - position);
        var chunks = manifest.Chunks;
        var first = manifest.ChunkAt(position);
        var last = manifest.ChunkAt(position + count - 1);

        var downloads = Schedule(chunks, first, last);
        RunAll(downloads);
        // A failed download is reported, not started again below: it already went through its retries.
        foreach (var download in downloads) download.ThrowIfFailed();

        var readAhead = file.ReadAheadAfter(position, count);
        var end = last;
        for (long ahead = 0; end + 1 < chunks.Length && ahead < readAhead; ahead += chunks[end].UncompressedSize) end++;
        if (end > last && _readAhead.Count < MaxQueuedReadAhead && !_disposed.IsCancellationRequested)
        {
            try
            {
                foreach (var download in Schedule(chunks, last + 1, end)) _readAhead.Add(download);
            }
            // Disposed meanwhile: readers start whatever was scheduled themselves.
            catch (InvalidOperationException) { }
        }

        var copied = 0;
        for (var i = first; i <= last; i++)
        {
            var chunk = chunks[i];
            var data = Get(chunk);
            var start = (int) Math.Max(0, position + copied - chunk.FileOffset);
            var length = Math.Min(data.Length - start, count - copied);
            data.AsSpan(start, length).CopyTo(buffer[copied..]);
            copied += length;
        }
        return copied;
    }

    /// <summary>Fetches the missing chunks of a whole file in parallel. Best effort: what fails is read again on demand.</summary>
    public void Fetch(ManifestFile file) => RunAll(Schedule(file.Chunks, 0, file.Chunks.Length - 1));

    private byte[] Get(ManifestChunk chunk)
    {
        while (true)
        {
            if (_memory.TryGet(chunk.Id) is { } recent) return recent;
            if (_pending.TryGetValue(chunk.Id, out var pending))
            {
                // Read-ahead still waiting in the queue is done here instead of waiting for a free thread.
                if (pending.TryStart()) Run(pending);
                return pending.Result(chunk.Id);
            }
            if (_disk.TryRead(chunk.Id, chunk.UncompressedSize) is { } cached)
            {
                Interlocked.Increment(ref Statistics.ChunksFromDisk);
                _memory.Add(chunk.Id, cached);
                return cached;
            }
            // Evicted, deleted or unreadable since it was scheduled: download it again, alone.
            var download = new Download([chunk]);
            if (!_pending.TryAdd(chunk.Id, download)) continue;
            download.TryStart();
            Run(download);
            return download.Result(chunk.Id);
        }
    }

    /// <summary>Registers downloads for the chunks of the range that are not available yet.</summary>
    private List<Download> Schedule(ManifestChunk[] chunks, int first, int last)
    {
        var downloads = new List<Download>();
        var run = new List<ManifestChunk>();
        for (var i = first; i <= last; i++)
        {
            var chunk = chunks[i];
            if (_memory.Contains(chunk.Id) || _pending.ContainsKey(chunk.Id) || _disk.Contains(chunk.Id, chunk.UncompressedSize)
                || run.Exists(other => other.Id == chunk.Id))
                continue;
            if (run.Count > 0 && !Extends(run, chunk)) Flush();
            run.Add(chunk);
        }
        Flush();
        return downloads;

        void Flush()
        {
            if (run.Count == 0) return;
            var download = new Download(run.ToArray());
            run.Clear();
            var claimed = false;
            foreach (var chunk in download.Chunks)
                claimed |= _pending.TryAdd(chunk.Id, download);
            // Chunks another thread scheduled in the meantime are fetched twice at worst; the range stays valid.
            if (claimed) downloads.Add(download);
        }
    }

    private static bool Extends(List<ManifestChunk> run, ManifestChunk next)
    {
        var start = run[0];
        var end = run[^1];
        var runEnd = (long) end.BundleOffset + end.CompressedSize;
        return next.BundleIndex == start.BundleIndex && next.BundleOffset >= runEnd
            && next.BundleOffset - runEnd <= MaxGapBytes
            && (long) next.BundleOffset + next.CompressedSize - start.BundleOffset <= MaxRequestBytes;
    }

    private void RunAll(List<Download> downloads)
    {
        if (downloads.Count == 1)
        {
            if (downloads[0].TryStart()) Run(downloads[0]);
        }
        else if (downloads.Count > 1)
        {
            // The calling thread takes part, so this completes even when no pool thread is free.
            Parallel.ForEach(downloads, new ParallelOptions { MaxDegreeOfParallelism = ParallelFetches },
                download => { if (download.TryStart()) Run(download); });
        }
    }

    private void ReadAheadLoop()
    {
        try
        {
            foreach (var download in _readAhead.GetConsumingEnumerable(_disposed.Token))
                if (download.TryStart()) Run(download);
        }
        catch (OperationCanceledException) { }
    }

    private void Run(Download download)
    {
        var chunks = download.Chunks;
        try
        {
            var start = chunks[0].BundleOffset;
            var length = checked((int) (chunks[^1].BundleOffset + (long) chunks[^1].CompressedSize - start));
            var bytes = FetchRange(_release.BundleUrl(_bundleIds[chunks[0].BundleIndex]), start, length);

            var zstd = _zstd ??= new Decompressor();
            var results = new byte[chunks.Length][];
            for (var i = 0; i < chunks.Length; i++)
            {
                var chunk = chunks[i];
                var data = GC.AllocateUninitializedArray<byte>(chunk.UncompressedSize);
                if (!zstd.TryUnwrap(bytes.AsSpan((int) (chunk.BundleOffset - start), chunk.CompressedSize), data,
                        out var written) || written != data.Length)
                    throw new InvalidDataException(LocalizationManager.Format("ErrChunkCorrupted", chunk.Id));
                _disk.Write(chunk.Id, data);
                _memory.Add(chunk.Id, data);
                results[i] = data;
            }
            Interlocked.Add(ref Statistics.ChunksDownloaded, chunks.Length);
            download.Complete(results);
        }
        catch (Exception e)
        {
            download.Fail(e as IOException ?? new IOException(LocalizationManager.Format("ErrRiotDownload", e.Message), e));
        }
        finally
        {
            // Only after the data reached the caches, so a chunk is always found somewhere.
            foreach (var chunk in chunks) _pending.TryRemove(new(chunk.Id, download));
        }
    }

    private byte[] FetchRange(Uri url, long start, int length)
    {
        for (var attempt = 1;; attempt++)
        {
            TimeSpan? retryAfter = null;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Range = new RangeHeaderValue(start, start + length - 1);
                Interlocked.Increment(ref Statistics.Requests);
                using var response = _http.Send(request, HttpCompletionOption.ResponseContentRead, _disposed.Token);
                if (response.StatusCode is HttpStatusCode.PartialContent or HttpStatusCode.OK)
                {
                    using var body = response.Content.ReadAsStream();
                    var data = GC.AllocateUninitializedArray<byte>(length);
                    if (response.StatusCode == HttpStatusCode.PartialContent)
                    {
                        if (response.Content.Headers.ContentRange?.From != start)
                            throw new IOException(LocalizationManager.Get("ErrRiotWrongRange"));
                        body.ReadExactly(data);
                    }
                    else
                    {
                        // A server that ignores the range sends the whole bundle: keep the wanted part.
                        using var whole = new MemoryStream();
                        body.CopyTo(whole);
                        if (whole.Length < start + length) throw new EndOfStreamException();
                        whole.GetBuffer().AsSpan((int) start, length).CopyTo(data);
                    }
                    Interlocked.Add(ref Statistics.DownloadedBytes, response.Content.Headers.ContentLength ?? length);
                    return data;
                }

                var status = (int) response.StatusCode;
                if (status is not (408 or 429) && status < 500)
                    throw new IOException(LocalizationManager.Format("ErrRiotReleaseChanged", status, response.ReasonPhrase));
                retryAfter = response.Headers.RetryAfter?.Delta;
                if (attempt >= MaxAttempts)
                    throw new IOException(LocalizationManager.Format("ErrRiotStatus", status, response.ReasonPhrase));
            }
            catch (Exception e) when (attempt < MaxAttempts && !_disposed.IsCancellationRequested
                                      && e is HttpRequestException or TaskCanceledException or EndOfStreamException)
            {
                // Network hiccup or timeout: retried below.
            }

            Interlocked.Increment(ref Statistics.Retries);
            // Exponential backoff with jitter, so the many readers of a stalled connection do not retry together.
            var delay = retryAfter ?? TimeSpan.FromMilliseconds(250 * (1 << (attempt - 1)) * (0.75 + Random.Shared.NextDouble() / 2));
            if (_disposed.Token.WaitHandle.WaitOne(delay < TimeSpan.FromSeconds(10) ? delay : TimeSpan.FromSeconds(10)))
                throw new OperationCanceledException(_disposed.Token);
        }
    }

    public void Dispose()
    {
        _disposed.Cancel();
        _readAhead.CompleteAdding();
    }

    /// <summary>One range request covering consecutive chunks of a bundle.</summary>
    private sealed class Download(ManifestChunk[] chunks)
    {
        private readonly TaskCompletionSource<byte[][]> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _started;

        public ManifestChunk[] Chunks { get; } = chunks;

        public bool TryStart() => Interlocked.Exchange(ref _started, 1) == 0;
        public void Complete(byte[][] results) => _done.TrySetResult(results);
        public void Fail(Exception exception) => _done.TrySetException(exception);

        public void ThrowIfFailed()
        {
            if (_done.Task.IsFaulted) _done.Task.GetAwaiter().GetResult();
        }

        /// <summary>Blocks until the download ends, then returns the chunk.</summary>
        public byte[] Result(ulong id)
        {
            var results = _done.Task.GetAwaiter().GetResult();
            return results[Array.FindIndex(Chunks, chunk => chunk.Id == id)];
        }
    }

    /// <summary>
    ///     Small memory cache of the last chunks used: CUE4Parse reads 64 KB blocks that often fall in the chunk
    ///     read just before, and freshly downloaded data should not need a disk read.
    /// </summary>
    private sealed class RecentChunks(long capacity)
    {
        private readonly Dictionary<ulong, LinkedListNode<(ulong Id, byte[] Data)>> _nodes = new();
        private readonly LinkedList<(ulong Id, byte[] Data)> _order = new();
        private long _size;

        public bool Contains(ulong id)
        {
            lock (_nodes) return _nodes.ContainsKey(id);
        }

        public byte[]? TryGet(ulong id)
        {
            lock (_nodes)
            {
                if (!_nodes.TryGetValue(id, out var node)) return null;
                _order.Remove(node);
                _order.AddFirst(node);
                return node.Value.Data;
            }
        }

        public void Add(ulong id, byte[] data)
        {
            lock (_nodes)
            {
                if (_nodes.ContainsKey(id)) return;
                _nodes[id] = _order.AddFirst((id, data));
                _size += data.Length;
                while (_size > capacity && _order.Last is { } oldest)
                {
                    _order.RemoveLast();
                    _nodes.Remove(oldest.Value.Id);
                    _size -= oldest.Value.Data.Length;
                }
            }
        }
    }
}
