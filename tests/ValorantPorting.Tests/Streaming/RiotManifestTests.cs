using ValorantPorting.Core.Localization;
using ValorantPorting.Infrastructure.Streaming;
using static ValorantPorting.Tests.Streaming.TestManifest;
using File = ValorantPorting.Tests.Streaming.TestManifest.File;
using Directory = ValorantPorting.Tests.Streaming.TestManifest.Directory;

namespace ValorantPorting.Tests.Streaming;

public sealed class RiotManifestTests
{
    private static readonly Bundle[] Bundles =
    [
        new(0xB1, new Chunk(0xC1, 40, 100), new Chunk(0xC2, 30, 50)),
        new(0xB2, new Chunk(0xC9, 70, 999), new Chunk(0xC3, 20, 25))
    ];

    private static readonly Directory[] Directories =
    [
        new(1, 0, ""), new(2, 1, "ShooterGame"), new(3, 2, "Content"), new(4, 3, "Paks")
    ];

    private static readonly Language[] Languages = [new(1, "en_US"), new(3, "fr_FR")];

    private static byte[] Sample(ulong id = 0x1234ABCD) => Wrap(id, Body(Bundles,
    [
        new File("pakchunk0-WindowsClient.pak", 4, 175, 0, 0xC1, 0xC2, 0xC3),
        new File("pakchunk0_fr_FR-WindowsClient.pak", 4, 25, 0b101, 0xC3),
        new File("Readme.txt", 1, 50, 0, 0xC2),
        new File("", 1, 0, 0)
    ], Languages, Directories));

    [Fact]
    public void Files_get_their_full_path_locales_and_chunk_locations()
    {
        var manifest = RiotManifest.Parse(Sample(), _ => true);

        Assert.Equal(0x1234ABCDUL, manifest.Id);
        Assert.Equal([0xB1UL, 0xB2UL], manifest.BundleIds);
        Assert.Equal(["ShooterGame/Content/Paks/pakchunk0-WindowsClient.pak", "ShooterGame/Content/Paks/pakchunk0_fr_FR-WindowsClient.pak", "Readme.txt"],
            manifest.Files.Select(f => f.Path));

        var pak = manifest.Files[0];
        Assert.Equal(175, pak.Size);
        Assert.Empty(pak.Locales);
        Assert.Equal(
        [
            new ManifestChunk(0xC1, 0, 100, 0, 0, 40),
            new ManifestChunk(0xC2, 100, 50, 0, 40, 30),
            new ManifestChunk(0xC3, 150, 25, 1, 70, 20)
        ], pak.Chunks);
        Assert.Equal(["en_US", "fr_FR"], manifest.Files[1].Locales);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(99, 0)]
    [InlineData(100, 1)]
    [InlineData(149, 1)]
    [InlineData(150, 2)]
    [InlineData(174, 2)]
    public void ChunkAt_finds_the_chunk_holding_a_byte(long offset, int chunk) =>
        Assert.Equal(chunk, RiotManifest.Parse(Sample(), _ => true).Files[0].ChunkAt(offset));

    [Fact]
    public void Only_selected_files_are_resolved()
    {
        var seen = new List<ManifestEntry>();

        var manifest = RiotManifest.Parse(Sample(), entry =>
        {
            seen.Add(entry);
            return entry.Path.EndsWith(".txt");
        });

        Assert.Equal("Readme.txt", Assert.Single(manifest.Files).Path);
        Assert.Equal(3, seen.Count);
        Assert.Equal(["en_US", "fr_FR"], seen[1].Locales);
    }

    [Fact]
    public void ReadId_reads_the_header_only()
    {
        var data = Sample(0xFEEDUL);
        data[^1] ^= 0xFF;

        Assert.Equal(0xFEEDUL, RiotManifest.ReadId(data));
    }

    private static void AssertRejected(byte[] data, string message) =>
        Assert.Equal(message, Assert.Throws<InvalidDataException>(() => RiotManifest.Parse(data, _ => true)).Message);

    [Fact]
    public void Other_files_are_not_taken_for_a_manifest()
    {
        AssertRejected([], LocalizationManager.Get("ErrManifestNotRiot"));
        AssertRejected(new byte[100], LocalizationManager.Get("ErrManifestNotRiot"));
        AssertRejected("RMAN"u8.ToArray(), LocalizationManager.Get("ErrManifestNotRiot"));
    }

    [Fact]
    public void Another_manifest_version_is_reported()
    {
        var data = Wrap(1, Body(Bundles, []), version: 3);

        AssertRejected(data, LocalizationManager.Format("ErrManifestVersion", 3, 0));
    }

    [Theory]
    [InlineData(8, 4)]        // body before the end of the header
    [InlineData(8, 100000)]   // body after the end of the file
    [InlineData(12, 0)]       // empty body
    [InlineData(24, 0)]       // no decompressed size
    [InlineData(24, 1 << 30)] // decompressed size beyond the limit
    public void Inconsistent_headers_are_rejected(int field, int value)
    {
        var data = Sample();
        BitConverter.GetBytes(value).CopyTo(data, field);

        AssertRejected(data, LocalizationManager.Get("ErrManifestCorrupted"));
    }

    [Fact]
    public void A_damaged_body_is_rejected()
    {
        var data = Sample();
        for (var i = 40; i < data.Length - 8; i += 3) data[i] ^= 0x5A;

        AssertRejected(data, LocalizationManager.Get("ErrManifestCorrupted"));
    }

    [Fact]
    public void A_file_whose_chunk_is_in_no_bundle_is_reported()
    {
        var data = Wrap(1, Body(Bundles, [new File("Game.pak", 0, 10, 0, 0xDEAD)]));

        AssertRejected(data, LocalizationManager.Format("ErrManifestPart", "Game.pak"));
    }

    [Fact]
    public void A_file_whose_chunks_do_not_add_up_is_reported()
    {
        var data = Wrap(1, Body(Bundles, [new File("Game.pak", 0, 101, 0, 0xC1)]));

        AssertRejected(data, LocalizationManager.Format("ErrManifestInconsistent", "Game.pak"));
    }

    // Untrusted bytes reach the FlatBuffer reader: whatever they hold, the result is a manifest or a clear error.
    [Fact]
    public void Random_damage_to_the_tables_never_escapes_as_another_exception()
    {
        var body = Body(Bundles,
        [
            new File("pakchunk0-WindowsClient.pak", 4, 175, 0, 0xC1, 0xC2, 0xC3),
            new File("Readme.txt", 1, 50, 0b11, 0xC2)
        ], Languages, Directories);
        var random = new Random(1234);
        var unexpected = new List<string>();

        for (var round = 0; round < 3000; round++)
        {
            var damaged = (byte[])body.Clone();
            for (var flips = random.Next(1, 4); flips > 0; flips--)
                damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            try { RiotManifest.Parse(Wrap(1, damaged), _ => true); }
            catch (InvalidDataException) { }
            catch (Exception e) { unexpected.Add($"round {round}: {e.GetType().Name}: {e.Message}"); }
        }

        Assert.Empty(unexpected);
    }
}
