using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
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
        Assert.False(settings.DisableAnimations);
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
        settings.DisableAnimations = true;
        settings.BlenderInstallations.Add(new(@"C:\Blender\blender.exe", "5.1.2", true));
        settings.Save();

        var loaded = AppSettings.Load();

        Assert.Equal(25000, loaded.BlenderPort);
        Assert.Equal(EAppLanguage.French, loaded.AppLanguage);
        Assert.Equal("#00FF00", loaded.AccentColor);
        Assert.Equal(250, loaded.BoneSize);
        Assert.Equal(ECharacterPerspective.FirstPerson, loaded.CharacterPerspective);
        Assert.True(loaded.DisableAnimations);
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

    private const string Saved = "{\"BlenderPort\": 25000, \"BoneSize\": 250}";

    private static void AssertUnchanged(string content)
    {
        Assert.Equal(content, File.ReadAllText(FilePath));
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    // Holds the file like an editor or a scan that shares nothing, for the given time.
    private static Task Lock(string path, int milliseconds)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        return Task.Delay(milliseconds).ContinueWith(_ => stream.Dispose());
    }

    [Fact]
    public async Task A_briefly_locked_file_is_read_once_released()
    {
        File.WriteAllText(FilePath, Saved);
        var release = Lock(FilePath, 300);

        AppSettings settings;
        try { settings = AppSettings.Load(); }
        finally { await release; }

        Assert.Equal(25000, settings.BlenderPort);
    }

    [Fact]
    public async Task A_file_locked_at_startup_is_never_replaced_without_a_copy()
    {
        File.WriteAllText(FilePath, Saved);
        var stream = new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        AppSettings settings;
        try
        {
            settings = AppSettings.Load();
            Assert.Equal(24283, settings.BlenderPort);
            Assert.ThrowsAny<IOException>(settings.Save);
        }
        finally { await stream.DisposeAsync(); }
        AssertUnchanged(Saved);

        settings.Save();

        Assert.Equal(Saved, File.ReadAllText(Assert.Single(Directory.GetFiles(Folder, "AppSettings.json.*.unread"))));
        Assert.Equal(24283, AppSettings.Load().BlenderPort);
    }

    [Fact]
    public async Task A_save_waits_for_a_brief_lock()
    {
        File.WriteAllText(FilePath, Saved);
        var settings = AppSettings.Load();
        settings.BlenderPort = 26000;
        var release = Lock(FilePath, 300);

        try { settings.Save(); }
        finally { await release; }

        Assert.Equal(26000, AppSettings.Load().BlenderPort);
    }

    [Fact]
    public async Task A_save_blocked_by_a_lock_leaves_the_file_untouched()
    {
        File.WriteAllText(FilePath, Saved);
        var settings = AppSettings.Load();
        settings.BlenderPort = 26000;
        var release = Lock(FilePath, 3000);

        try { Assert.ThrowsAny<IOException>(settings.Save); }
        finally { await release; }

        AssertUnchanged(Saved);
        settings.Save();
        Assert.Equal(26000, AppSettings.Load().BlenderPort);
    }

    [Fact]
    public void A_read_only_file_is_reported_and_left_untouched()
    {
        File.WriteAllText(FilePath, Saved);
        var settings = AppSettings.Load();
        settings.BlenderPort = 26000;
        File.SetAttributes(FilePath, FileAttributes.ReadOnly);
        try
        {
            Assert.ThrowsAny<UnauthorizedAccessException>(settings.Save);
            AssertUnchanged(Saved);
        }
        finally { File.SetAttributes(FilePath, FileAttributes.Normal); }
    }

    [Fact]
    public void A_file_without_read_permission_is_kept()
    {
        if (!OperatingSystem.IsWindows()) return;
        File.WriteAllText(FilePath, Saved);
        DenyReading(FilePath, true);
        try
        {
            var settings = AppSettings.Load();
            Assert.Equal(24283, settings.BlenderPort);
            Assert.ThrowsAny<UnauthorizedAccessException>(settings.Save);
        }
        finally { DenyReading(FilePath, false); }
        AssertUnchanged(Saved);
    }

    [SupportedOSPlatform("windows")]
    private static void DenyReading(string path, bool deny)
    {
        var file = new FileInfo(path);
        var security = file.GetAccessControl();
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData, AccessControlType.Deny);
        if (deny) security.AddAccessRule(rule);
        else security.RemoveAccessRule(rule);
        file.SetAccessControl(security);
    }

    [Fact]
    public void A_failed_write_leaves_the_file_untouched()
    {
        File.WriteAllText(FilePath, Saved);
        var settings = AppSettings.Load();
        settings.BlenderPort = 26000;
        // The temporary file cannot be created, as when the disk is full or the folder refuses writes.
        Directory.CreateDirectory(FilePath + ".tmp");
        try
        {
            Assert.ThrowsAny<UnauthorizedAccessException>(settings.Save);
            Assert.Equal(Saved, File.ReadAllText(FilePath));
        }
        finally { Directory.Delete(FilePath + ".tmp"); }
        Assert.Equal(25000, AppSettings.Load().BlenderPort);
    }

    [Fact]
    public void A_save_keeps_the_previous_file_as_backup()
    {
        File.WriteAllText(FilePath, Saved);
        var settings = AppSettings.Load();
        settings.BlenderPort = 26000;

        settings.Save();

        Assert.Equal(Saved, File.ReadAllText(AppSettings.BackupPath));
        Assert.Equal(26000, AppSettings.Load().BlenderPort);
    }

    [Fact]
    public void An_interrupted_temporary_file_is_ignored()
    {
        File.WriteAllText(FilePath, Saved);
        File.WriteAllText(FilePath + ".tmp", "{\"BlenderPort\": 26");

        var settings = AppSettings.Load();
        Assert.Equal(25000, settings.BlenderPort);

        settings.Save();
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{\"BlenderPort\": 26")]
    public void The_backup_is_used_when_the_file_is_missing_or_damaged(string? content)
    {
        File.WriteAllText(AppSettings.BackupPath, Saved);
        if (content != null) File.WriteAllText(FilePath, content);

        Assert.Equal(25000, AppSettings.Load().BlenderPort);
        if (content is { Length: > 0 })
            Assert.Equal(content, File.ReadAllText(Assert.Single(Directory.GetFiles(Folder, "AppSettings.json.*.invalid"))));
    }

    [Fact]
    public void Preferences_restored_from_the_backup_keep_it_after_the_next_save()
    {
        File.WriteAllText(AppSettings.BackupPath, Saved);
        File.WriteAllText(FilePath, "{\"BlenderPort\": 26");
        var settings = AppSettings.Load();
        settings.BoneSize = 300;

        settings.Save();

        Assert.Equal(Saved, File.ReadAllText(AppSettings.BackupPath));
        File.WriteAllText(FilePath, "{\"BlenderPort\": 27");
        Assert.Equal(25000, AppSettings.Load().BlenderPort);
    }

    [Fact]
    public async Task Saves_succeed_while_another_program_keeps_reading_the_file()
    {
        var settings = AppSettings.Load();
        settings.Save();
        using var stop = new CancellationTokenSource();
        var reads = 0;
        var reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    // Opened like a viewer that only shares reading: saves have to wait for it.
                    using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    JObject.Parse(new StreamReader(stream).ReadToEnd());
                    reads++;
                }
                catch (IOException) { }
            }
        });

        try
        {
            for (var port = 25000; port < 25100; port++)
            {
                settings.BlenderPort = port;
                settings.Save();
            }
        }
        finally
        {
            await stop.CancelAsync();
            await reader;
        }

        Assert.True(reads > 0);
        Assert.Equal(25099, AppSettings.Load().BlenderPort);
    }
}
