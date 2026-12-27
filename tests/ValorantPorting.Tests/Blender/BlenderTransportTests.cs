using System.Text;
using Newtonsoft.Json.Linq;
using ValorantPorting.Core.Export;
using ValorantPorting.Core.Export.Blender;
using ValorantPorting.Core.Localization;
using ValorantPorting.Infrastructure;
using ValorantPorting.Infrastructure.Blender;

namespace ValorantPorting.Tests.Blender;

public sealed class BlenderTransportTests
{
    [Fact]
    public void Ping_is_answered_by_a_listening_addon()
    {
        using var blender = new FakeBlender();

        Assert.True(SocketServiceBase.Ping(blender.Port));
        Assert.True(BlenderService.IsListening(blender.Port));
    }

    [Fact]
    public void Ping_fails_fast_when_nothing_listens()
    {
        var started = DateTime.UtcNow;

        Assert.False(SocketServiceBase.Ping(FakeBlender.ClosedPort()));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task A_large_message_arrives_whole_in_4096_byte_packets()
    {
        using var blender = new FakeBlender();
        // Multi-byte characters straddle packet boundaries: the add-on decodes only the whole message.
        var message = "{\"Name\":\"" + string.Concat(Enumerable.Repeat("Jett é 日本 ", 3000)) + "\"}";

        SocketServiceBase.SendMessage(blender.Port, message);

        Assert.Equal(message, await blender.Received.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.All(blender.PacketSizes.SkipLast(1), size => Assert.Equal(4096, size));
        Assert.Equal(Encoding.UTF8.GetByteCount(message), blender.PacketSizes.Sum());
    }

    [Theory]
    [InlineData(FakeBlender.Receipt.Reject)]
    [InlineData(FakeBlender.Receipt.WrongDigest)]
    public void A_refused_or_mismatched_receipt_is_an_error(FakeBlender.Receipt receipt)
    {
        using var blender = new FakeBlender(receipt);

        var error = Assert.Throws<IOException>(() => SocketServiceBase.SendMessage(blender.Port, "{}"));
        Assert.Equal(LocalizationManager.Get("ErrBlenderRejected"), error.Message);
    }

    [Fact]
    public void Sending_to_a_closed_port_reports_no_receipt()
    {
        var error = Assert.Throws<IOException>(() => SocketServiceBase.SendMessage(FakeBlender.ClosedPort(), "{}"));

        Assert.Equal(LocalizationManager.Get("ErrBlenderNoReceipt"), error.Message);
    }

    [Fact]
    public async Task Export_payload_has_the_fields_the_addon_reads()
    {
        using var blender = new FakeBlender();
        var data = new ExportData
        {
            Name = "Jett",
            Type = "Character",
            Parts =
            [
                new ExportPart
                {
                    MeshName = "Body", MeshPath = "ShooterGame/Content/Characters/Wushu/Body",
                    Attatchments = [new ExportAttatchment { AttatchmentName = "Knife", BoneName = "R_Hand" }],
                    SectionMaterials = [0, 1]
                }
            ]
        };
        var settings = new BlenderExportSettings { BoneSize = 150, TextureLimit = 1024 };
        var session = Guid.NewGuid().ToString("N");

        BlenderService.Send(data, settings, new BlenderTarget("", blender.Port, session, null), "0123456789abcdef0123456789abcdef");

        var payload = JObject.Parse(await blender.Received.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(["JobId", "TargetSession", "Data", "Settings", "AssetsRoot"], payload.Properties().Select(p => p.Name));
        Assert.Equal("0123456789abcdef0123456789abcdef", (string?)payload["JobId"]);
        Assert.Equal(session, (string?)payload["TargetSession"]);
        Assert.Equal(AppFolders.Assets.FullName.Replace('\\', '/'), (string?)payload["AssetsRoot"]);
        Assert.Equal("Jett", (string?)payload["Data"]!["Name"]);
        var part = payload["Data"]!["Parts"]![0]!;
        Assert.Equal("ShooterGame/Content/Characters/Wushu/Body", (string?)part["MeshPath"]);
        // The misspelling is part of the protocol.
        Assert.Equal("R_Hand", (string?)part["Attatchments"]![0]!["BoneName"]);
        Assert.Null(part["SectionMaterials"]);
        Assert.Null(part["MeshMaterials"]);
        Assert.Equal(150, (int?)payload["Settings"]!["BoneSize"]);
        Assert.Equal(1024, (int?)payload["Settings"]!["TextureLimit"]);
    }

    [Fact]
    public async Task Query_returns_the_info_json()
    {
        using var blender = new FakeBlender(info: "{\"version\":\"1.0.0\",\"protocol\":1,\"pid\":42}");

        var info = await BlenderService.Query(blender.Port, "info");

        Assert.Equal(42, (int?)info?["pid"]);
        Assert.Equal(["info"], blender.Queries);
    }

    [Fact]
    public async Task Query_returns_null_for_a_silent_or_invalid_addon()
    {
        using var silent = new FakeBlender();
        using var garbage = new FakeBlender(info: "not json");

        Assert.Null(await BlenderService.Query(silent.Port, "info"));
        Assert.Null(await BlenderService.Query(garbage.Port, "info"));
        Assert.Null(await BlenderService.Query(FakeBlender.ClosedPort(), "info"));
    }

    [Fact]
    public async Task Manual_target_keeps_the_port_of_an_old_addon()
    {
        using var old = new FakeBlender();

        var targets = await BlenderService.Resolve(null, old.Port);

        var target = Assert.Single(targets);
        Assert.Equal(old.Port, target.Port);
        Assert.Null(target.Session);
        Assert.Equal($"UDP {old.Port}", target.Label);
    }

    [Fact]
    public async Task Manual_target_reads_the_session_of_a_current_addon()
    {
        var session = Guid.NewGuid().ToString("N");
        using var blender = new FakeBlender(info: $"{{\"session\":\"{session}\",\"pid\":7,\"blender\":\"5.1.2\"}}");

        var target = Assert.Single(await BlenderService.Resolve(null, blender.Port));

        Assert.Equal(session, target.Session);
        Assert.Equal("Blender 5.1.2 · 7", target.Label);
    }

    [Fact]
    public async Task No_target_when_nothing_listens_or_nothing_is_selected()
    {
        Assert.Empty(await BlenderService.Resolve(null, FakeBlender.ClosedPort()));
        Assert.Empty(await BlenderService.Resolve([], BlenderService.DefaultPort));
    }

    [Theory]
    [InlineData(24283, 24283)]
    [InlineData(1024, 1024)]
    [InlineData(65535, 65535)]
    [InlineData(1023, BlenderService.DefaultPort)]
    [InlineData(65536, BlenderService.DefaultPort)]
    [InlineData(0, BlenderService.DefaultPort)]
    [InlineData(-5, BlenderService.DefaultPort)]
    public void Ports_outside_the_user_range_fall_back_to_the_default(int port, int expected) =>
        Assert.Equal(expected, BlenderService.ValidPort(port));
}
