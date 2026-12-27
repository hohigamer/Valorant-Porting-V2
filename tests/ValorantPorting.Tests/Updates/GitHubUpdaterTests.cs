using System.Net;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using ValorantPorting.Core.Localization;
using ValorantPorting.Infrastructure.Updates;

namespace ValorantPorting.Tests.Updates;

public sealed class GitHubUpdaterTests
{
    private const string Download = "https://github.com/hohigamer/Valorant-Porting-V2/releases/download/";

    // A real executable: the test host itself.
    private static readonly byte[] Exe = System.IO.File.ReadAllBytes(Environment.ProcessPath!);

    [Theory]
    [InlineData("2.4.0", "2.4.0")]
    [InlineData("v2.4.1", "2.4.1")]
    [InlineData(" V_10.0.3 ", "10.0.3")]
    [InlineData("Valorant_Porting_V_2.5.0_Setup.exe", "2.5.0")]
    public void Versions_are_read_from_tags_and_setup_names(string value, string expected) =>
        Assert.Equal(Version.Parse(expected), GitHubUpdater.ParseVersion(value));

    [Theory]
    [InlineData("2.4")]
    [InlineData("2.4.0-beta")]
    [InlineData("latest")]
    [InlineData("Valorant_Porting_V_2.5.0_Setup.exe.zip")]
    public void Other_tags_are_rejected(string value) =>
        Assert.Equal(LocalizationManager.Get("ErrUpdateVersion"),
            Assert.Throws<InvalidDataException>(() => GitHubUpdater.ParseVersion(value)).Message);

    private static JObject Asset(string name, string? url = null, long size = 100) => new()
    {
        ["name"] = name, ["size"] = size, ["digest"] = "sha256:00",
        ["browser_download_url"] = url ?? Download + "v2.5.0/" + name
    };

    private static GitHubUpdater Latest(string tag, params JObject[] assets) => new(new HttpClient(new FakeHttp(request =>
    {
        Assert.Equal("https://api.github.com/repos/hohigamer/Valorant-Porting-V2/releases/latest", request.RequestUri!.AbsoluteUri);
        Assert.NotEmpty(request.Headers.UserAgent);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(new JObject
            {
                ["tag_name"] = tag, ["html_url"] = "https://evil.example/", ["assets"] = new JArray(assets.Cast<object>().ToArray())
            }.ToString())
        };
    })));

    [Fact]
    public async Task The_setup_of_the_released_version_is_preferred()
    {
        var release = await Latest("v2.5.0",
            Asset("ValorantPorting.exe"), Asset("Valorant_Porting_V_2.5.0_Setup.exe"), Asset("Notes.txt")).LatestAsync(default);

        Assert.NotNull(release);
        Assert.Equal(new Version(2, 5, 0), release.Version);
        Assert.True(release.IsSetup);
        Assert.Equal("Valorant_Porting_V_2.5.0_Setup.exe", release.Filename);
        // A page outside the repository is never offered.
        Assert.Equal("https://github.com/hohigamer/Valorant-Porting-V2/releases/tag/v2.5.0", release.Page.AbsoluteUri);
    }

    [Fact]
    public async Task A_setup_for_another_version_is_never_chosen()
    {
        var release = await Latest("v2.5.0", Asset("Valorant_Porting_V_2.4.0_Setup.exe"), Asset("ValorantPorting.exe"))
            .LatestAsync(default);

        Assert.False(release!.IsSetup);
        Assert.Equal("ValorantPorting.exe", release.Filename);
    }

    [Fact]
    public async Task A_release_without_an_executable_has_nothing_to_download()
    {
        var release = await Latest("v2.5.0", Asset("ValorantPorting.zip")).LatestAsync(default);

        Assert.Null(release!.Download);
    }

    [Theory]
    [InlineData("https://evil.example/ValorantPorting.exe")]
    [InlineData(Download + "v2.4.0/ValorantPorting.exe")]
    [InlineData(Download + "v2.5.0/Other.exe")]
    public async Task Assets_outside_the_release_are_rejected(string url)
    {
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            Latest("v2.5.0", Asset("ValorantPorting.exe", url)).LatestAsync(default));

        Assert.Equal(LocalizationManager.Get("ErrUpdateLocation"), error.Message);
    }

    [Fact]
    public async Task No_release_yet_is_not_an_error()
    {
        var updater = new GitHubUpdater(new HttpClient(new FakeHttp(_ => FakeHttp.Status(HttpStatusCode.NotFound))));

        Assert.Null(await updater.LatestAsync(default));
    }

    private static AppRelease Release(byte[] data, string? digest = null, long? size = null) =>
        new(new Version(2, 5, 0), new Uri("https://github.com/"), new Uri(Download + "v2.5.0/ValorantPorting.exe"),
            "ValorantPorting.exe", size ?? data.Length, digest ?? "sha256:" + Convert.ToHexString(SHA256.HashData(data)), false);

    private static HttpResponseMessage Ok(byte[] data) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };

    private static HttpResponseMessage Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location);
        return response;
    }

    private sealed class Reports : IProgress<(long Received, long Total)>
    {
        public List<(long Received, long Total)> Values { get; } = [];
        public void Report((long Received, long Total) value) => Values.Add(value);
    }

    private static string[] DownloadFolders() =>
        System.IO.Directory.GetDirectories(Path.GetTempPath(), "ValorantPorting-*");

    private static async Task<T> AssertNoFolderLeft<T>(Func<Task<T>> action)
    {
        var before = DownloadFolders();
        try { return await action(); }
        finally { Assert.Empty(DownloadFolders().Except(before)); }
    }

    [Fact]
    public async Task A_verified_executable_is_downloaded_through_the_github_redirect()
    {
        var http = new FakeHttp(request => request.RequestUri!.Host == "github.com"
            ? Redirect("https://release-assets.githubusercontent.com/asset/1?sig=x")
            : Ok(Exe));
        var reports = new Reports();

        var path = await new GitHubUpdater(new HttpClient(http)).DownloadAsync(Release(Exe), reports, default);
        try
        {
            Assert.Equal(Exe, await System.IO.File.ReadAllBytesAsync(path));
            Assert.Equal("ValorantPorting-2.5.0.exe", Path.GetFileName(path));
            Assert.Equal((Exe.LongLength, Exe.LongLength), reports.Values[^1]);
            Assert.Equal(2, http.Requests);
        }
        finally
        {
            GitHubUpdater.Discard(path);
        }
        Assert.False(System.IO.Directory.Exists(Path.GetDirectoryName(path)));
    }

    [Theory]
    [InlineData("http://release-assets.githubusercontent.com/asset")]
    [InlineData("https://evil.example/asset")]
    [InlineData("https://release-assets.githubusercontent.com:8443/asset")]
    [InlineData("https://user@release-assets.githubusercontent.com/asset")]
    public async Task Redirects_away_from_github_storage_are_refused(string location)
    {
        var updater = new GitHubUpdater(new HttpClient(new FakeHttp(_ => Redirect(location))));

        var error = await AssertNoFolderLeft(() => Assert.ThrowsAsync<InvalidDataException>(() =>
            updater.DownloadAsync(Release(Exe), new Reports(), default)));

        Assert.Equal(LocalizationManager.Get("ErrUpdateRedirect"), error.Message);
    }

    [Fact]
    public async Task Endless_redirects_give_up()
    {
        var http = new FakeHttp(_ => Redirect("https://objects.githubusercontent.com/again"));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            new GitHubUpdater(new HttpClient(http)).DownloadAsync(Release(Exe), new Reports(), default));
        Assert.Equal(5, http.Requests);
    }

    [Fact]
    public async Task A_wrong_checksum_is_refused_and_the_file_removed()
    {
        var updater = new GitHubUpdater(new HttpClient(new FakeHttp(_ => Ok(Exe))));

        var error = await AssertNoFolderLeft(() => Assert.ThrowsAsync<InvalidDataException>(() =>
            updater.DownloadAsync(Release(Exe, digest: "sha256:" + new string('0', 64)), new Reports(), default)));

        Assert.Equal(LocalizationManager.Get("ErrUpdateCorrupted"), error.Message);
    }

    [Fact]
    public async Task A_missing_checksum_is_refused()
    {
        var updater = new GitHubUpdater(new HttpClient(new FakeHttp(_ => Ok(Exe))));
        var release = Release(Exe) with { Digest = null };

        await AssertNoFolderLeft(() => Assert.ThrowsAsync<InvalidDataException>(() =>
            updater.DownloadAsync(release, new Reports(), default)));
    }

    [Fact]
    public async Task A_size_other_than_announced_is_refused()
    {
        var updater = new GitHubUpdater(new HttpClient(new FakeHttp(_ => Ok(Exe))));

        var error = await AssertNoFolderLeft(() => Assert.ThrowsAsync<InvalidDataException>(() =>
            updater.DownloadAsync(Release(Exe, size: Exe.Length + 1), new Reports(), default)));

        Assert.Equal(LocalizationManager.Get("ErrUpdateSize"), error.Message);
    }

    [Fact]
    public async Task A_file_that_is_not_an_executable_is_refused()
    {
        var text = "MZ but not really an executable"u8.ToArray();
        var updater = new GitHubUpdater(new HttpClient(new FakeHttp(_ => Ok(text))));

        var error = await AssertNoFolderLeft(() => Assert.ThrowsAsync<InvalidDataException>(() =>
            updater.DownloadAsync(Release(text), new Reports(), default)));

        Assert.Equal(LocalizationManager.Get("ErrUpdateExecutable"), error.Message);
    }

    [Fact]
    public async Task Downloads_outside_the_repository_are_never_started()
    {
        var http = new FakeHttp(_ => Ok(Exe));
        var release = Release(Exe) with { Download = new Uri("https://evil.example/ValorantPorting.exe") };

        await Assert.ThrowsAsync<InvalidDataException>(() => new GitHubUpdater(new HttpClient(http)).DownloadAsync(release, new Reports(), default));
        Assert.Equal(0, http.Requests);
    }

    [Fact]
    public async Task A_cancelled_download_leaves_nothing_behind()
    {
        using var cancel = new CancellationTokenSource();
        var slow = new SlowContent(Exe, cancel);
        var updater = new GitHubUpdater(new HttpClient(new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = slow })));

        await AssertNoFolderLeft(() => Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            updater.DownloadAsync(Release(Exe), new Reports(), cancel.Token)));
    }

    /// <summary>Sends half of the data, then cancels the download.</summary>
    private sealed class SlowContent(byte[] data, CancellationTokenSource cancel) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            await stream.WriteAsync(data);

        protected override Task<Stream> CreateContentReadStreamAsync() =>
            Task.FromResult<Stream>(new HalfStream(data, cancel));

        protected override bool TryComputeLength(out long length)
        {
            length = data.Length;
            return true;
        }
    }

    private sealed class HalfStream(byte[] data, CancellationTokenSource cancel) : MemoryStream(data)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position >= Length / 2) await cancel.CancelAsync();
            token.ThrowIfCancellationRequested();
            return await base.ReadAsync(buffer, token);
        }
    }
}
