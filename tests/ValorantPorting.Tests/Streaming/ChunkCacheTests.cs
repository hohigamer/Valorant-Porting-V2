using ValorantPorting.Infrastructure.Streaming;

namespace ValorantPorting.Tests.Streaming;

public sealed class ChunkCacheTests : IDisposable
{
    private readonly TempFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    private ChunkCache NewCache(TimeSpan? lifetime = null) => new(_folder.Path, lifetime ?? TimeSpan.FromDays(7));

    private static byte[] Data(int size, int seed = 1)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        return data;
    }

    private string[] Files() => Directory.GetFiles(_folder.Path, "*", SearchOption.AllDirectories);

    [Fact]
    public void A_written_chunk_reads_back_in_a_later_session()
    {
        var data = Data(5000);
        NewCache().Write(0xAB00000000000001, data);

        var cache = NewCache();

        Assert.True(cache.Contains(0xAB00000000000001, data.Length));
        Assert.Equal(data, cache.TryRead(0xAB00000000000001, data.Length));
        var file = Assert.Single(Files());
        Assert.Equal(Path.Combine(_folder.Path, "AB", "AB00000000000001"), file);
    }

    [Fact]
    public void A_missing_chunk_is_not_found()
    {
        var cache = NewCache();

        Assert.False(cache.Contains(42, 10));
        Assert.Null(cache.TryRead(42, 10));
    }

    [Fact]
    public void A_chunk_of_the_wrong_size_is_discarded()
    {
        NewCache().Write(7, Data(100));
        var cache = NewCache();

        Assert.Null(cache.TryRead(7, 101));
        Assert.Empty(Files());
        Assert.False(cache.Contains(7, 100));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(500)]
    [InlineData(999)]
    [InlineData(1003)]
    public void A_damaged_chunk_of_the_right_size_is_discarded(int position)
    {
        NewCache().Write(9, Data(1000));
        var file = Assert.Single(Files());
        var bytes = File.ReadAllBytes(file);
        bytes[position] ^= 0x01;
        File.WriteAllBytes(file, bytes);
        var cache = NewCache();

        Assert.True(cache.Contains(9, 1000));
        Assert.Null(cache.TryRead(9, 1000));
        Assert.Empty(Files());
        Assert.Equal(1, cache.DamagedCount);

        cache.Write(9, Data(1000));
        Assert.Equal(Data(1000), cache.TryRead(9, 1000));
    }

    [Fact]
    public void A_zeroed_chunk_left_by_a_power_loss_is_discarded()
    {
        NewCache().Write(9, Data(1000));
        var file = Assert.Single(Files());
        File.WriteAllBytes(file, new byte[new FileInfo(file).Length]);

        Assert.Null(NewCache().TryRead(9, 1000));
        Assert.Empty(Files());
    }

    [Fact]
    public void A_chunk_cached_without_checksum_by_an_earlier_build_is_downloaded_again()
    {
        var file = Path.Combine(_folder.Path, "00", 9UL.ToString("X16"));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, Data(1000));
        var cache = NewCache();

        Assert.False(cache.Contains(9, 1000));
        Assert.Null(cache.TryRead(9, 1000));
        Assert.Empty(Files());
        Assert.Equal(0, cache.DamagedCount);
    }

    [Fact]
    public void A_truncated_chunk_from_an_interrupted_session_is_discarded()
    {
        var cache = NewCache();
        cache.Write(9, Data(1000));
        var file = Assert.Single(Files());
        using (var stream = File.OpenWrite(file)) stream.SetLength(10);

        Assert.Null(NewCache().TryRead(9, 1000));
        Assert.Empty(Files());
    }

    [Fact]
    public void Concurrent_writes_of_a_chunk_leave_one_complete_copy()
    {
        var data = Data(256 << 10);

        Parallel.For(0, 16, _ => NewCache().Write(0x55, data));

        Assert.Equal(data, NewCache().TryRead(0x55, data.Length));
        Assert.Single(Files());
    }

    [Fact]
    public async Task Reads_while_writing_only_see_complete_chunks()
    {
        var data = Data(1 << 20);
        var writer = Task.Run(() =>
        {
            for (ulong id = 1; id <= 40; id++) NewCache().Write(id, data);
        });
        var reader = Task.Run(() =>
        {
            var cache = NewCache();
            while (!writer.IsCompleted)
                for (ulong id = 1; id <= 40; id++)
                    if (cache.TryRead(id, data.Length) is { } read)
                        Assert.Equal(data, read);
        });

        await Task.WhenAll(writer, reader);
        Assert.Equal(40, Files().Length);
    }

    [Fact]
    public void Trim_removes_expired_chunks_and_abandoned_writes()
    {
        var cache = NewCache(TimeSpan.FromDays(7));
        cache.Write(1, Data(100));
        cache.Write(2, Data(200));
        var expired = Path.Combine(_folder.Path, "00", 1UL.ToString("X16"));
        File.SetLastWriteTimeUtc(expired, DateTime.UtcNow.AddDays(-8));
        var abandoned = Path.Combine(_folder.Path, "00", "0000000000000003.12.tmp");
        var writing = Path.Combine(_folder.Path, "00", "0000000000000004.13.tmp");
        File.WriteAllBytes(abandoned, Data(50));
        File.WriteAllBytes(writing, Data(60));
        File.SetLastWriteTimeUtc(abandoned, DateTime.UtcNow.AddHours(-2));

        var (files, bytes) = cache.Trim();

        Assert.Equal(2, files);
        Assert.Equal(50 + 100 + sizeof(ulong), bytes);
        Assert.False(File.Exists(expired));
        Assert.False(File.Exists(abandoned));
        Assert.True(File.Exists(writing));
        Assert.NotNull(cache.TryRead(2, 200));
    }

    [Fact]
    public void Reading_an_old_chunk_keeps_it_from_the_trim()
    {
        NewCache().Write(5, Data(100));
        var file = Assert.Single(Files());
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-6));
        var cache = NewCache(TimeSpan.FromDays(7));

        Assert.NotNull(cache.TryRead(5, 100));

        Assert.True(File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddDays(-1));
        Assert.Equal(0, cache.Trim().Files);
    }

    [Fact]
    public void Clear_deletes_every_chunk_and_measure_counts_them()
    {
        var cache = NewCache();
        cache.Write(1, Data(100));
        cache.Write(0xFF00000000000000, Data(300));

        Assert.Equal(400 + 2 * sizeof(ulong), cache.MeasureBytes());
        cache.Clear();

        Assert.Equal(0, cache.MeasureBytes());
        Assert.False(cache.Contains(1, 100));
        Assert.Null(cache.TryRead(1, 100));
    }
}
