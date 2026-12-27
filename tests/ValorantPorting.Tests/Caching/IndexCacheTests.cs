using ValorantPorting.Infrastructure;
using ValorantPorting.Infrastructure.Caching;

namespace ValorantPorting.Tests.Caching;

[Collection(AppFoldersCollection.Name)]
public sealed class IndexCacheTests
{
    public sealed record Entry(string Path, int Size);

    private static readonly Entry[] Items = [new("A/One", 1), new("B/Two", 2), new("C/Trois é", 3)];

    private static string NewFile() => $"Test-{Guid.NewGuid():N}.json.gz";
    private static string PathOf(string file) => Path.Combine(AppFolders.Data.FullName, file);

    [Fact]
    public void Saved_items_load_back_for_the_same_build()
    {
        var file = NewFile();

        IndexCache.Save(file, "build-1", Items);

        Assert.Equal(Items, IndexCache.Load<Entry>(file, "build-1"));
        Assert.False(File.Exists(PathOf(file) + ".tmp"));
    }

    [Fact]
    public void Another_build_invalidates_the_index()
    {
        var file = NewFile();
        IndexCache.Save(file, "build-1", Items);

        Assert.Null(IndexCache.Load<Entry>(file, "build-2"));
        Assert.Null(IndexCache.Load<Entry>(file, null));
    }

    [Fact]
    public void A_newer_save_replaces_the_previous_index()
    {
        var file = NewFile();
        IndexCache.Save(file, "build-1", Items);

        IndexCache.Save(file, "build-2", Items[..1]);

        Assert.Equal(Items[..1], IndexCache.Load<Entry>(file, "build-2"));
        Assert.Null(IndexCache.Load<Entry>(file, "build-1"));
    }

    [Fact]
    public void Nothing_is_written_without_a_build_or_items()
    {
        var unknownBuild = NewFile();
        var empty = NewFile();

        IndexCache.Save(unknownBuild, null, Items);
        IndexCache.Save(empty, "build-1", Array.Empty<Entry>());

        Assert.False(File.Exists(PathOf(unknownBuild)));
        Assert.False(File.Exists(PathOf(empty)));
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 1, 2, 3, 4, 5 })]
    [InlineData(new byte[] { 0x1f, 0x8b, 8, 0, 0, 0, 0, 0 })]
    public void A_damaged_index_is_rebuilt_instead_of_failing(byte[] content)
    {
        var file = NewFile();
        File.WriteAllBytes(PathOf(file), content);

        Assert.Null(IndexCache.Load<Entry>(file, "build-1"));
    }

    [Fact]
    public void A_truncated_index_is_rebuilt()
    {
        var file = NewFile();
        IndexCache.Save(file, "build-1", Enumerable.Range(0, 2000).Select(i => new Entry($"Path/{i}", i)).ToArray());
        var bytes = File.ReadAllBytes(PathOf(file));
        File.WriteAllBytes(PathOf(file), bytes[..(bytes.Length / 2)]);

        Assert.Null(IndexCache.Load<Entry>(file, "build-1"));
    }

    [Fact]
    public void Ordered_keeps_the_source_order_and_counts_every_source()
    {
        var sources = Enumerable.Range(0, 500).ToArray();
        var counter = new WorkCounter();

        var results = IndexCache.Ordered(sources, source =>
        {
            Thread.SpinWait(source % 7 * 1000);
            return new List<int> { source * 2, source * 2 + 1 };
        }, counter).ToArray();

        Assert.Equal(Enumerable.Range(0, 1000), results);
        Assert.Equal(500, counter.Total);
        Assert.Equal(500, counter.Done);
        Assert.Equal(1, counter.Fraction);
    }

    [Fact]
    public void Ordered_counts_a_source_that_failed()
    {
        var counter = new WorkCounter();

        Assert.ThrowsAny<Exception>(() => IndexCache.Ordered<int, int>([1, 2, 3], source =>
            source == 2 ? throw new InvalidDataException() : [source], counter).ToArray());
        Assert.True(counter.Done >= 1);
    }

    [Fact]
    public void Work_counter_fraction_stays_between_0_and_1()
    {
        var counter = new WorkCounter();
        Assert.Equal(0, counter.Fraction);

        counter.Total = 4;
        Parallel.For(0, 6, _ => counter.Add());

        Assert.Equal(6, counter.Done);
        Assert.Equal(1, counter.Fraction);
    }
}
