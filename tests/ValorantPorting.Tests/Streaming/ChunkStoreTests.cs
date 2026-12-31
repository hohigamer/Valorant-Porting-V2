using System.Net;
using System.Net.Http.Headers;
using ValorantPorting.Core.Localization;
using ValorantPorting.Infrastructure.Streaming;
using ZstdSharp;
using static ValorantPorting.Tests.Streaming.TestManifest;
using File = ValorantPorting.Tests.Streaming.TestManifest.File;

namespace ValorantPorting.Tests.Streaming;

/// <summary>Streams a small synthetic release from a fake CDN: two files over two bundles.</summary>
public sealed class ChunkStoreTests : IDisposable
{
    private const ulong BundleA = 0xA1, BundleB = 0xB2;
    private static readonly RiotRelease Release =
        new(1, new Uri("https://valorant.secure.dyn.riotcdn.net/x/m/1.manifest"), new Uri("https://cdn.test/bundles/"));

    private readonly TempFolder _folder = new();
    private readonly Dictionary<string, byte[]> _bundles = new();
    private readonly byte[] _pak;
    private readonly byte[] _small;
    private readonly RiotManifest _manifest;
    private readonly List<ChunkStore> _stores = [];

    public ChunkStoreTests()
    {
        var random = new Random(7);
        byte[] Chunk(int size)
        {
            var data = new byte[size];
            random.NextBytes(data);
            return data;
        }
        // pak: chunks 1, 2, 3 in bundle A (3 separated from 2 by an unrelated chunk), small: chunk 4 in bundle B.
        var plain = new Dictionary<ulong, byte[]>
        {
            [1] = Chunk(70_000), [2] = Chunk(10_000), [9] = Chunk(5_000), [3] = Chunk(30_000), [4] = Chunk(1_000)
        };
        var compressed = plain.ToDictionary(pair => pair.Key, pair => new Compressor().Wrap(pair.Value).ToArray());
        _bundles[Release.BundleUrl(BundleA).AbsoluteUri] = [.. compressed[1], .. compressed[2], .. compressed[9], .. compressed[3]];
        _bundles[Release.BundleUrl(BundleB).AbsoluteUri] = compressed[4];
        _pak = [.. plain[1], .. plain[2], .. plain[3]];
        _small = plain[4];

        Chunk Entry(ulong id) => new(id, compressed[id].Length, plain[id].Length);
        _manifest = RiotManifest.Parse(Wrap(1, Body(
            [new Bundle(BundleA, Entry(1), Entry(2), Entry(9), Entry(3)), new Bundle(BundleB, Entry(4))],
            [new File("Game.pak", 0, _pak.Length, 0, 1, 2, 3), new File("Small.sig", 0, _small.Length, 0, 4)])), _ => true);
    }

    public void Dispose()
    {
        foreach (var store in _stores) store.Dispose();
        _folder.Dispose();
    }

    private ManifestFile Pak => _manifest.Files[0];
    private ManifestFile Small => _manifest.Files[1];

    /// <summary>Serves byte ranges of the bundles, like the CDN.</summary>
    private HttpResponseMessage Serve(HttpRequestMessage request)
    {
        if (!_bundles.TryGetValue(request.RequestUri!.AbsoluteUri, out var bundle)) return FakeHttp.Status(HttpStatusCode.NotFound);
        var range = request.Headers.Range!.Ranges.Single();
        var from = (int)range.From!.Value;
        var to = (int)range.To!.Value;
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(bundle[from..(to + 1)]) };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, bundle.Length);
        return response;
    }

    private (ChunkStore Store, FakeHttp Http) NewStore(Func<HttpRequestMessage, HttpResponseMessage>? respond = null)
    {
        var http = new FakeHttp(respond ?? Serve);
        var store = new ChunkStore(new HttpClient(http), Release, _manifest, new ChunkCache(_folder.Path, TimeSpan.FromDays(7)));
        _stores.Add(store);
        return (store, http);
    }

    private static byte[] ReadAll(ChunkStore store, ManifestFile file)
    {
        var buffer = new byte[file.Size];
        Assert.Equal(file.Size, store.Read(new StreamedFile(file, store), 0, buffer));
        return buffer;
    }

    [Fact]
    public void A_file_is_read_with_one_range_request_per_bundle_run()
    {
        var (store, http) = NewStore();

        Assert.Equal(_pak, ReadAll(store, Pak));

        // The unrelated 5 KB chunk between 2 and 3 is cheaper to download than a second request.
        Assert.Equal(1, http.Requests);
        Assert.Equal(Release.BundleUrl(BundleA), Assert.Single(http.Urls));
        Assert.Equal(3, store.Statistics.DownloadedChunkCount);
    }

    [Fact]
    public void Reads_inside_and_across_chunks_return_the_right_bytes()
    {
        var (store, _) = NewStore();
        var file = new StreamedFile(Pak, store);

        foreach (var (position, count) in new[] { (0L, 10), (69_990L, 20), (75_000L, 40_000), (109_000L, 5000), (109_999L, 1) })
        {
            var buffer = new byte[count];
            var read = store.Read(file, position, buffer);
            var expected = (int)Math.Min(count, _pak.Length - position);
            Assert.Equal(expected, read);
            Assert.Equal(_pak.AsSpan((int)position, expected).ToArray(), buffer[..read]);
        }
        Assert.Equal(0, store.Read(file, _pak.Length, new byte[10]));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Read(file, -1, new byte[10]));
    }

    [Fact]
    public void A_later_session_reads_from_the_disk_cache_without_downloading()
    {
        ReadAll(NewStore().Store, Pak);

        var (store, http) = NewStore();

        Assert.Equal(_pak, ReadAll(store, Pak));
        Assert.Equal(0, http.Requests);
        Assert.Equal(3, store.Statistics.DiskChunkCount);
    }

    [Fact]
    public void A_damaged_cached_chunk_is_downloaded_again_and_replaced()
    {
        ReadAll(NewStore().Store, Pak);
        // Chunk 2 keeps its size but one byte changes, like a bad sector would.
        var file = Path.Combine(_folder.Path, "00", 2UL.ToString("X16"));
        var bytes = System.IO.File.ReadAllBytes(file);
        bytes[1234] ^= 0x40;
        System.IO.File.WriteAllBytes(file, bytes);

        var (store, http) = NewStore();

        Assert.Equal(_pak, ReadAll(store, Pak));
        Assert.Equal(1, http.Requests);
        Assert.Equal(1, store.Statistics.DownloadedChunkCount);
        Assert.Equal(2, store.Statistics.DiskChunkCount);
        var (later, laterHttp) = NewStore();
        Assert.Equal(_pak, ReadAll(later, Pak));
        Assert.Equal(0, laterHttp.Requests);
    }

    [Fact]
    public void Fetch_caches_a_whole_file()
    {
        var (store, http) = NewStore();

        store.Fetch(Small);

        Assert.Equal(1, http.Requests);
        Assert.Equal(_small, ReadAll(NewStore().Store, Small));
    }

    [Fact]
    public void Many_readers_of_the_same_data_share_one_download()
    {
        var (store, http) = NewStore(request =>
        {
            Thread.Sleep(100);
            return Serve(request);
        });
        var file = new StreamedFile(Pak, store);

        Parallel.For(0, 24, new ParallelOptions { MaxDegreeOfParallelism = 24 }, _ =>
        {
            var buffer = new byte[_pak.Length];
            store.Read(file, 0, buffer);
            Assert.Equal(_pak, buffer);
        });

        Assert.Equal(1, http.Requests);
        Assert.Equal(3, store.Statistics.DownloadedChunkCount);
    }

    [Fact]
    public void Server_errors_and_timeouts_are_retried()
    {
        var failures = 0;
        var (store, http) = NewStore(request =>
        {
            switch (Interlocked.Increment(ref failures))
            {
                case 1: throw new HttpRequestException("connection reset");
                case 2:
                    var busy = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                    busy.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
                    return busy;
                default: return Serve(request);
            }
        });

        Assert.Equal(_small, ReadAll(store, Small));
        Assert.Equal(3, http.Requests);
        Assert.Equal(2, store.Statistics.RetryCount);
    }

    [Fact]
    public void A_release_that_disappeared_is_reported_without_retrying()
    {
        var (store, http) = NewStore(_ => FakeHttp.Status(HttpStatusCode.NotFound));

        var error = Assert.Throws<IOException>(() => ReadAll(store, Small));

        Assert.Equal(LocalizationManager.Format("ErrRiotReleaseChanged", 404, "Not Found"), error.Message);
        Assert.Equal(1, http.Requests);
    }

    [Fact]
    public void A_server_that_keeps_failing_gives_up_after_four_attempts()
    {
        var (store, http) = NewStore(_ =>
        {
            var busy = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            busy.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
            return busy;
        });

        var error = Assert.Throws<IOException>(() => ReadAll(store, Small));

        Assert.Equal(LocalizationManager.Format("ErrRiotStatus", 429, "Too Many Requests"), error.Message);
        Assert.Equal(4, http.Requests);
    }

    [Fact]
    public void A_range_answer_for_other_bytes_is_rejected()
    {
        var (store, _) = NewStore(request =>
        {
            var response = Serve(request);
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(1, 2, 3);
            return response;
        });

        Assert.Equal(LocalizationManager.Get("ErrRiotWrongRange"), Assert.Throws<IOException>(() => ReadAll(store, Small)).Message);
    }

    [Fact]
    public void A_server_that_ignores_ranges_still_works()
    {
        var (store, _) = NewStore(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(_bundles[request.RequestUri!.AbsoluteUri])
        });

        Assert.Equal(_pak, ReadAll(store, Pak));
    }

    [Fact]
    public void A_cut_connection_is_retried()
    {
        var cut = 0;
        var (store, http) = NewStore(request =>
        {
            if (Interlocked.Increment(ref cut) > 1) return Serve(request);
            // The body ends before the requested length.
            var bundle = _bundles[request.RequestUri!.AbsoluteUri];
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bundle[..10]) };
        });

        Assert.Equal(_small, ReadAll(store, Small));
        Assert.Equal(2, http.Requests);
    }

    [Fact]
    public void Corrupted_data_is_never_cached_and_a_later_read_downloads_it_again()
    {
        var corrupt = true;
        var (store, http) = NewStore(request =>
        {
            var response = Serve(request);
            if (!corrupt) return response;
            // Breaks the zstd frame header; flipped bytes inside a stored block are not detectable (no checksum).
            var bytes = response.Content.ReadAsByteArrayAsync().Result;
            bytes[0] ^= 0xFF;
            var damaged = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(bytes) };
            damaged.Content.Headers.ContentRange = response.Content.Headers.ContentRange;
            return damaged;
        });

        var error = Assert.Throws<IOException>(() => ReadAll(store, Small));
        Assert.Equal(0, new ChunkCache(_folder.Path, TimeSpan.FromDays(7)).MeasureBytes());
        Assert.Equal(0, store.Statistics.DownloadedChunkCount);

        corrupt = false;
        Assert.Equal(_small, ReadAll(store, Small));
        Assert.Equal(2, http.Requests);
        Assert.NotNull(error.Message);
    }

    [Fact]
    public void Disposing_the_store_stops_a_reader_waiting_to_retry()
    {
        var (store, _) = NewStore(_ =>
        {
            var busy = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            busy.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            return busy;
        });
        var reader = Task.Run(() => ReadAll(store, Small));
        Thread.Sleep(300);

        var started = DateTime.UtcNow;
        store.Dispose();

        var error = Assert.Throws<IOException>(() => reader.GetAwaiter().GetResult());
        Assert.IsAssignableFrom<OperationCanceledException>(error.InnerException);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Sequential_reads_fetch_the_following_chunks_ahead()
    {
        var (store, http) = NewStore();
        var file = new StreamedFile(Pak, store);

        store.Read(file, 0, new byte[4096]);

        // The read-ahead threads download the rest of the file without being asked.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (store.Statistics.DownloadedChunkCount < 3 && DateTime.UtcNow < deadline) Thread.Sleep(10);
        Assert.Equal(3, store.Statistics.DownloadedChunkCount);
        var requests = http.Requests;
        Assert.Equal(_pak[70_000..80_000], Read(store, file, 70_000, 10_000));
        Assert.Equal(requests, http.Requests);
    }

    private static byte[] Read(ChunkStore store, StreamedFile file, long position, int count)
    {
        var buffer = new byte[count];
        store.Read(file, position, buffer);
        return buffer;
    }
}
