using System.Net;
using Newtonsoft.Json.Linq;
using ValorantPorting.Core.Localization;
using ValorantPorting.Infrastructure.Streaming;

namespace ValorantPorting.Tests.Streaming;

public sealed class ReleaseTests
{
    private static HttpClient Config(params (string Patch, string Bundles)[] configurations)
    {
        var json = new JObject
        {
            ["keystone.products.valorant.patchlines.live"] = new JObject
            {
                ["platforms"] = new JObject
                {
                    ["win"] = new JObject
                    {
                        ["configurations"] = new JArray(configurations.Select(c =>
                            new JObject { ["patch_url"] = c.Patch, ["bundles_url"] = c.Bundles }))
                    }
                }
            }
        };
        return new HttpClient(new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json.ToString()) }));
    }

    [Fact]
    public async Task The_live_release_comes_from_the_first_trusted_configuration()
    {
        var release = await RiotRelease.GetLiveAsync(Config(
            ("http://valorant.secure.dyn.riotcdn.net/channels/public/releases/1111111111111111.manifest", "https://valorant.dyn.riotcdn.net/channels/public/bundles"),
            ("https://evil.example/2222222222222222.manifest", "https://valorant.dyn.riotcdn.net/channels/public/bundles"),
            ("https://valorant.secure.dyn.riotcdn.net/channels/public/releases/3333333333333333.manifest", "https://riotcdn.net.evil.example/bundles"),
            ("https://valorant.secure.dyn.riotcdn.net/channels/public/releases/0F0E0D0C0B0A0908.manifest", "https://valorant.dyn.riotcdn.net/channels/public/bundles")));

        Assert.Equal(0x0F0E0D0C0B0A0908UL, release.ManifestId);
        Assert.Equal(new Uri("https://valorant.dyn.riotcdn.net/channels/public/bundles/00000000000000AB.bundle"), release.BundleUrl(0xAB));
    }

    [Fact]
    public async Task No_trusted_release_is_an_error()
    {
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => RiotRelease.GetLiveAsync(Config(
            ("https://evil.example/1111111111111111.manifest", "https://evil.example/bundles"),
            ("https://valorant.secure.dyn.riotcdn.net/releases/not-hex.manifest", "https://valorant.dyn.riotcdn.net/bundles"))));

        Assert.Equal(LocalizationManager.Get("ErrRiotNoRelease"), error.Message);
    }

    [Fact]
    public async Task An_unexpected_configuration_is_an_error()
    {
        var http = new HttpClient(new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"other\":1}") }));

        await Assert.ThrowsAsync<InvalidDataException>(() => RiotRelease.GetLiveAsync(http));
    }

    [Fact]
    public void Bundle_urls_tolerate_a_trailing_slash() =>
        Assert.Equal(new RiotRelease(1, new Uri("https://a.riotcdn.net/m"), new Uri("https://b.riotcdn.net/bundles/")).BundleUrl(1),
            new RiotRelease(1, new Uri("https://a.riotcdn.net/m"), new Uri("https://b.riotcdn.net/bundles")).BundleUrl(1));
}

public sealed class StreamedFileTests
{
    private static StreamedFile NewFile() => new(null!, null!);

    [Fact]
    public void Sequential_reads_double_the_read_ahead_up_to_4_MB()
    {
        var file = NewFile();
        var windows = new List<long>();

        for (long position = 0; position < 64L << 20; position += 64 << 10)
            windows.Add(file.ReadAheadAfter(position, 64 << 10));

        Assert.Equal([128L << 10, 256L << 10, 512L << 10, 1L << 20, 2L << 20, 4L << 20, 4L << 20], windows.Take(7));
        Assert.All(windows, window => Assert.True(window <= 4L << 20));
    }

    [Fact]
    public void A_scattered_read_only_gets_the_initial_window()
    {
        var file = NewFile();
        file.ReadAheadAfter(0, 65536);
        file.ReadAheadAfter(65536, 65536);

        Assert.Equal(128L << 10, file.ReadAheadAfter(500L << 20, 4096));
    }

    [Fact]
    public void Small_gaps_and_overlaps_still_count_as_sequential()
    {
        var file = NewFile();
        file.ReadAheadAfter(0, 65536);

        Assert.Equal(256L << 10, file.ReadAheadAfter(65536 + 1000, 65536));
        Assert.Equal(512L << 10, file.ReadAheadAfter(2 * 65536 + 1000 - 2000, 65536));
    }

    [Fact]
    public void Interleaved_readers_keep_their_own_window()
    {
        var file = NewFile();
        var a = 0L;
        var b = 300L << 20;

        for (var i = 0; i < 3; i++)
        {
            file.ReadAheadAfter(a, 65536);
            file.ReadAheadAfter(b, 65536);
            a += 65536;
            b += 65536;
        }

        Assert.Equal(1L << 20, file.ReadAheadAfter(a, 65536));
        Assert.Equal(1L << 20, file.ReadAheadAfter(b, 65536));
    }
}
