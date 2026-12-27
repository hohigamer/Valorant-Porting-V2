using ValorantPorting.Core.Models;
using ValorantPorting.Infrastructure.Catalogs;

namespace ValorantPorting.Tests.Catalogs;

public sealed class CosmeticScannerTests
{
    [Theory]
    [InlineData("/Game/Characters/Wushu/Wushu_PrimaryAsset", "Wushu")]
    [InlineData("ShooterGame/Content/characters/Clay/S0/Clay_S0", "Clay")]
    [InlineData("/Game/Equippables/Guns/Rifles/AK/AK_PrimaryAsset", null)]
    [InlineData("/Game/Characters/", null)]
    public void Agent_codename_is_the_folder_after_Characters(string path, string? codename) =>
        Assert.Equal(codename, CosmeticScanner.GetAgentCodename(path));

    [Theory]
    [InlineData("/Game/Equippables/Melee/Knife/Knife_PrimaryAsset", true)]
    [InlineData("/Game/equippables/melee/Axe/Axe", true)]
    [InlineData("/Game/Equippables/Guns/Rifles/AK/AK", false)]
    [InlineData(null, false)]
    public void Melee_skins_are_recognised_by_path(string? path, bool melee) =>
        Assert.Equal(melee, CosmeticScanner.IsMeleePath(path));

    [Theory]
    [InlineData("EEquippableCategory::Melee", true)]
    [InlineData("EEquippableCategory.Melee", true)]
    [InlineData("  Melee  (2)", true)]
    [InlineData("EEquippableCategory::Rifle", false)]
    [InlineData("EEquippableCategory::MeleeBlade", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Melee_category_reads_the_enum_value(string? value, bool melee) =>
        Assert.Equal(melee, CosmeticScanner.IsMeleeCategory(value));

    [Fact]
    public void Every_category_has_one_scanner_and_props_wait_for_agents()
    {
        var scanners = CosmeticScanner.All();

        Assert.Equal(
            new[] { EAssetType.Character, EAssetType.Weapon, EAssetType.Melee, EAssetType.GunBuddy, EAssetType.Map,
                EAssetType.Spray, EAssetType.AbilityProp, EAssetType.Flex, EAssetType.Card }.Order(),
            scanners.Keys.Order());
        Assert.All(scanners, pair => Assert.Equal(pair.Key, pair.Value.Type));
        Assert.Same(scanners[EAssetType.Character], scanners[EAssetType.AbilityProp].Prerequisite);
        Assert.All(scanners.Where(pair => pair.Key != EAssetType.AbilityProp), pair => Assert.Null(pair.Value.Prerequisite));
        Assert.All(scanners.Values, scanner =>
        {
            Assert.False(scanner.HasStarted);
            Assert.False(scanner.IsLoaded);
            Assert.False(scanner.Gate.IsPaused);
            Assert.Empty(scanner.Agents);
        });
    }

    [Fact]
    public void Each_call_creates_independent_scanners()
    {
        var first = CosmeticScanner.All();
        var second = CosmeticScanner.All();

        first[EAssetType.Weapon].Gate.Pause();

        Assert.NotSame(first[EAssetType.Weapon], second[EAssetType.Weapon]);
        Assert.False(second[EAssetType.Weapon].Gate.IsPaused);
    }
}
