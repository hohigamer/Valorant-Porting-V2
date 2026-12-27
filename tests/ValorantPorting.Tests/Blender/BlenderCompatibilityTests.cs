using Newtonsoft.Json.Linq;
using ValorantPorting.Core.Localization;
using ValorantPorting.Infrastructure.Blender;

namespace ValorantPorting.Tests.Blender;

public sealed class BlenderCompatibilityTests
{
    private static JObject Info(string json) => JObject.Parse(json);

    [Fact]
    public void Meshes_import_into_any_addon() =>
        Assert.Null(BlenderCompatibility.Problem(null, animation: false, prop: false, tastyRig: false));

    [Fact]
    public void Animations_need_animation_revision_1()
    {
        Assert.Equal(LocalizationManager.Get("ErrAddonAnimations"), BlenderCompatibility.Problem(null, true, false, false));
        Assert.Equal(LocalizationManager.Get("ErrAddonAnimations"),
            BlenderCompatibility.Problem(Info("{\"animation_revision\":2}"), true, false, false));
        Assert.Null(BlenderCompatibility.Problem(Info("{\"animation_revision\":1}"), true, false, false));
    }

    [Theory]
    [InlineData("{\"prop_revision\":1}", true)]
    [InlineData("{\"prop_revision\":3}", true)]
    [InlineData("{\"version\":\"2.2.0\"}", true)]
    [InlineData("{\"version\":\"2.10.1\"}", true)]
    [InlineData("{\"version\":\"2.1.9\"}", false)]
    [InlineData("{\"version\":\"1.0.0\",\"prop_revision\":0}", false)]
    [InlineData("{\"version\":\"not a version\"}", false)]
    [InlineData("{}", false)]
    public void Props_need_a_prop_revision_or_a_legacy_2_2_addon(string info, bool supported) =>
        Assert.Equal(supported ? null : LocalizationManager.Get("ErrAddonProps"),
            BlenderCompatibility.Problem(Info(info), false, true, false));

    [Fact]
    public void Props_cannot_go_to_an_addon_that_does_not_answer() =>
        Assert.Equal(LocalizationManager.Get("ErrAddonProps"), BlenderCompatibility.Problem(null, false, true, false));

    [Theory]
    [InlineData("{}", false)]
    [InlineData("{\"tasty_revision\":1}", false)]
    [InlineData("{\"tasty_revision\":2}", true)]
    public void The_tasty_rig_needs_tasty_revision_2(string info, bool supported) =>
        Assert.Equal(supported ? null : LocalizationManager.Get("BlenderRigOutdated"),
            BlenderCompatibility.Problem(Info(info), false, false, true));

    // Without an "info" answer the rig cannot be checked, and the import is not blocked.
    [Fact]
    public void The_tasty_rig_is_not_blocked_for_a_silent_addon() =>
        Assert.Null(BlenderCompatibility.Problem(null, false, false, true));

    [Fact]
    public void The_first_missing_feature_is_reported() =>
        Assert.Equal(LocalizationManager.Get("ErrAddonAnimations"), BlenderCompatibility.Problem(Info("{}"), true, true, true));
}
