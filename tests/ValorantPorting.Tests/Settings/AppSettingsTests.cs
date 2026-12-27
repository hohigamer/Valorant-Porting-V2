using Newtonsoft.Json.Linq;
using ValorantPorting.Core.Models;
using ValorantPorting.Infrastructure.Settings;

namespace ValorantPorting.Tests.Settings;

[Collection(AppFoldersCollection.Name)]
public sealed class AppSettingsTests : IDisposable
{
    private static string FilePath => AppSettings.FilePath.FullName;
    private static string Folder => Path.GetDirectoryName(FilePath)!;

    public AppSettingsTests() => Clean();
    public void Dispose() => Clean();

    private static void Clean()
    {
        foreach (var file in Directory.EnumerateFiles(Folder, "AppSettings.json*")) File.Delete(file);
    }

    [Fact]
    public void Defaults_without_a_file()
    {
        var settings = AppSettings.Load();

        Assert.Equal(24283, settings.BlenderPort);
        Assert.Equal("#FF4655", settings.AccentColor);
        Assert.Equal(ECharacterPerspective.ThirdPerson, settings.CharacterPerspective);
        Assert.Empty(settings.BlenderInstallations);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void Saved_preferences_load_back()
    {
        var settings = AppSettings.Load();
        settings.BlenderPort = 25000;
        settings.AppLanguage = EAppLanguage.French;
        settings.AccentColor = "#00FF00";
        settings.BoneSize = 250;
        settings.CharacterPerspective = ECharacterPerspective.FirstPerson;
        settings.BlenderInstallations.Add(new(@"C:\Blender\blender.exe", "5.1.2", true));
        settings.Save();

        var loaded = AppSettings.Load();

        Assert.Equal(25000, loaded.BlenderPort);
        Assert.Equal(EAppLanguage.French, loaded.AppLanguage);
        Assert.Equal("#00FF00", loaded.AccentColor);
        Assert.Equal(250, loaded.BoneSize);
        Assert.Equal(ECharacterPerspective.FirstPerson, loaded.CharacterPerspective);
        Assert.Equal(new BlenderRegistration(@"C:\Blender\blender.exe", "5.1.2", true), Assert.Single(loaded.BlenderInstallations));
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public void Computed_properties_are_not_saved()
    {
        AppSettings.Load().Save();

        Assert.Null(JObject.Parse(File.ReadAllText(FilePath))["HasGame"]);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{\"BlenderPort\": \"abc\"}")]
    public void Invalid_preferences_are_kept_aside_and_defaults_used(string content)
    {
        File.WriteAllText(FilePath, content);

        var settings = AppSettings.Load();

        Assert.Equal(24283, settings.BlenderPort);
        var backup = Assert.Single(Directory.GetFiles(Folder, "AppSettings.json.*.invalid"));
        Assert.Equal(content, File.ReadAllText(backup));
    }

    [Fact]
    public void An_empty_or_null_file_gives_defaults()
    {
        File.WriteAllText(FilePath, "null");
        Assert.Equal(24283, AppSettings.Load().BlenderPort);

        File.WriteAllText(FilePath, "");
        Assert.Equal(24283, AppSettings.Load().BlenderPort);
    }

    [Fact]
    public void The_single_blender_path_of_older_builds_becomes_a_selected_installation()
    {
        File.WriteAllText(FilePath, "{\"BlenderExecutablePath\": \"D:\\\\Blender\\\\blender.exe\", \"BlenderInstallations\": [null, {\"Path\": \" \"}]}");

        var settings = AppSettings.Load();

        Assert.Equal(new BlenderRegistration(@"D:\Blender\blender.exe", "", true), Assert.Single(settings.BlenderInstallations));
    }

    [Fact]
    public void First_person_saved_by_older_builds_is_reset_once()
    {
        File.WriteAllText(FilePath, "{\"CharacterPerspective\": " + (int)ECharacterPerspective.FirstPerson + "}");

        var migrated = AppSettings.Load();
        Assert.Equal(ECharacterPerspective.ThirdPerson, migrated.CharacterPerspective);
        Assert.True(migrated.DetailedCharacterDefaultApplied);

        migrated.CharacterPerspective = ECharacterPerspective.FirstPerson;
        migrated.Save();
        Assert.Equal(ECharacterPerspective.FirstPerson, AppSettings.Load().CharacterPerspective);
    }

    [Fact]
    public void An_unknown_perspective_falls_back_to_third_person()
    {
        File.WriteAllText(FilePath, "{\"DetailedCharacterDefaultApplied\": true, \"CharacterPerspective\": 99}");

        Assert.Equal(ECharacterPerspective.ThirdPerson, AppSettings.Load().CharacterPerspective);
    }

    [Fact]
    public void The_old_accent_color_is_replaced()
    {
        File.WriteAllText(FilePath, "{\"AccentColor\": \"#ff294f\"}");

        Assert.Equal("#FF4655", AppSettings.Load().AccentColor);
    }
}
