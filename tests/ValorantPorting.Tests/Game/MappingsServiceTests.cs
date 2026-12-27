using ValorantPorting.Infrastructure.Game;

namespace ValorantPorting.Tests.Game;

public sealed class MappingsServiceTests
{
    [Fact]
    public void Usmap_files_are_recognised_by_their_magic()
    {
        var usmap = new byte[64];
        usmap[0] = 0xC4;
        usmap[1] = 0x30;

        Assert.True(MappingsService.IsUsmap(usmap));
        Assert.False(MappingsService.IsUsmap(usmap[..15]));
        Assert.False(MappingsService.IsUsmap(new byte[64]));
        Assert.False(MappingsService.IsUsmap("<html>not mappings</html>"u8.ToArray()));
    }

    [Theory]
    [InlineData("https://media.valorant-api.com/mappings/12.0.usmap", true)]
    [InlineData("https://MEDIA.valorant-api.com/x/Release.USMAP", true)]
    [InlineData("http://media.valorant-api.com/mappings/12.0.usmap", false)]
    [InlineData("https://media.valorant-api.com.evil.example/12.0.usmap", false)]
    [InlineData("https://evil.example/media.valorant-api.com/12.0.usmap", false)]
    [InlineData("https://media.valorant-api.com/mappings/12.0.exe", false)]
    [InlineData("media.valorant-api.com/12.0.usmap", false)]
    [InlineData(null, false)]
    public void Mappings_are_only_downloaded_from_valorant_api(string? url, bool expected) =>
        Assert.Equal(expected, MappingsService.IsTrustedMappingsUrl(url));
}
