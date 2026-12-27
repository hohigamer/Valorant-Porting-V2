using ValorantPorting.Core.Export;

namespace ValorantPorting.Tests.Core;

public sealed class MaterialRulesTests
{
    [Theory]
    [InlineData("Diffuse", "/Game/Weapons/T_Vandal_DF", true)]
    [InlineData("Albedo", "/Game/Weapons/T_Vandal_Albedo", true)]
    [InlineData("Base Color", "/Game/Weapons/T_Vandal_BC", true)]
    [InlineData("Normal", "/Game/Weapons/T_Vandal_NM", false)]
    [InlineData("Mask", "/Game/Weapons/T_Vandal_MRA", false)]
    // Named only by its file: the role suffix decides, before any copy number.
    [InlineData("Texture A", "/Game/Weapons/T_Vandal_DF_2", true)]
    [InlineData("Texture A", "/Game/Weapons/T_Vandal_NM_2", false)]
    // Overlays and detail maps are never the colour map of the surface.
    [InlineData("Decal Texture", "/Game/Weapons/T_Vandal_DF", false)]
    [InlineData("Diffuse", "/Game/Weapons/T_Vandal_Overlay_DF", false)]
    [InlineData("Secondary Diffuse", "/Game/Weapons/T_Vandal_DF", false)]
    [InlineData("Detail Diffuse", "/Game/Weapons/T_Vandal_DF", false)]
    [InlineData("Diffuse", "", false)]
    public void The_colour_map_of_a_surface_is_recognised(string parameter, string path, bool expected) =>
        Assert.Equal(expected, MaterialRules.IsPrimaryDiffuse(parameter, path));

    [Theory]
    [InlineData("Decal Texture", "/Game/Buddies/T_Sticker_Decal", true)]
    [InlineData("Decal NM", "/Game/Buddies/T_Sticker_Decal_NM", false)]
    [InlineData("Texture", "/Game/Buddies/T_SeasonLogo", true)]
    [InlineData("Season Logo", "/Game/Buddies/T_SeasonLogo", true)]
    public void On_a_sticker_its_decal_maps_are_its_own(string parameter, string path, bool expected) =>
        Assert.Equal(expected, MaterialRules.IsPrimaryDiffuse(parameter, path, decalSurface: true));

    [Theory]
    [InlineData("MI_Vandal_Decal", true)]
    [InlineData("MI_Sticker_Overlay_2", true)]
    [InlineData("MI_Vandal_Body", false)]
    [InlineData(null, false)]
    public void Sticker_surfaces_are_named_after_decals(string? material, bool expected) =>
        Assert.Equal(expected, MaterialRules.IsDecalSurface(material));

    private static ExportMaterial Material(string parent, string name = "MI_Part", float? appear = null, params string[] textures) => new()
    {
        ParentName = parent, MaterialName = name, BlendMode = "Opaque",
        Scalars = appear is { } value ? [new ScalarParameter("_Appear_", value)] : [],
        Textures = textures.Select(t => new TextureParameter(t, "/Game/T_" + t)).ToList()
    };

    [Fact]
    public void The_empty_transparent_material_hides_a_part() =>
        Assert.True(MaterialRules.IsHiddenAtRest(Material("M_Cheap_Transparent")));

    [Fact]
    public void A_transparent_material_with_textures_is_shown() =>
        Assert.False(MaterialRules.IsHiddenAtRest(Material("M_Cheap_Transparent", textures: "Mask")));

    [Fact]
    public void An_effect_shell_that_has_not_appeared_is_hidden() =>
        Assert.True(MaterialRules.IsHiddenAtRest(Material("M_Weapon_VFX", appear: 0, textures: "Noise")));

    [Theory]
    [InlineData(1f, "Noise")]
    [InlineData(null, "Noise")]
    [InlineData(0f, "Albedo")]
    public void Effects_that_show_something_at_rest_are_kept(float? appear, string texture) =>
        Assert.False(MaterialRules.IsHiddenAtRest(Material("M_Weapon_VFX", appear: appear, textures: texture)));

    [Fact]
    public void Ordinary_materials_are_shown() =>
        Assert.False(MaterialRules.IsHiddenAtRest(Material("M_Weapon_Master", appear: 0)));
}
