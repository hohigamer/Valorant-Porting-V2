using System;
using System.IO;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CUE4Parse.UE4.Versions;
using Newtonsoft.Json;

namespace ValorantPorting.Infrastructure.Settings;

public sealed record BlenderRegistration(string Path, string Version, bool Selected);

public partial class AppSettings : ObservableObject
{
    public static readonly DirectoryInfo FilePath = new(Path.Combine(AppFolders.Root.FullName, "AppSettings.json"));

    [ObservableProperty] private AesResponse aesResponse;

    [ObservableProperty] private EGameSource gameSource = EGameSource.Installed;

    [ObservableProperty] private string archivePath;

    /// <summary>Whether the chosen game source can be loaded: streamed from Riot, or an existing installation.</summary>
    [JsonIgnore]
    public bool HasGame => GameSource == EGameSource.Online || Directory.Exists(ArchivePath);

    [ObservableProperty] private ELanguage language;

    [ObservableProperty] private int blenderPort = BlenderService.DefaultPort;

    [ObservableProperty] private string blenderExecutablePath = string.Empty;
    public List<BlenderRegistration> BlenderInstallations { get; set; } = new();
    public bool AutoSyncBlender { get; set; }
    public bool ManualBlenderTarget { get; set; } = true;

    [ObservableProperty] private bool showNames = true;

    [ObservableProperty] private EMapParts mapParts = EMapParts.None;

    [ObservableProperty] private EAppLanguage appLanguage = EAppLanguage.English;

    [ObservableProperty] private string accentColor = "#FF4655";
    [ObservableProperty] private bool autoCheckUpdates;

    [ObservableProperty] private ECharacterPerspective characterPerspective = ECharacterPerspective.ThirdPerson;
    // Earlier builds persisted first person even when the user never selected it.
    public bool DetailedCharacterDefaultApplied { get; set; }

    [ObservableProperty] private ECharacterRig characterRig = ECharacterRig.Normal;

    // Length of imported bones in Blender, in percent of the importer's default.
    [ObservableProperty] private int boneSize = 100;

    [ObservableProperty] private bool importAgentTools = true;

    [ObservableProperty] private bool importAnimations;

    [ObservableProperty] private string animationFolder = string.Empty;

    public static AppSettings Load()
    {
        AppSettings? settings = null;
        if (File.Exists(FilePath.FullName))
        {
            try { settings = JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(FilePath.FullName)); }
            catch (JsonException ex)
            {
                File.Copy(FilePath.FullName, FilePath.FullName + "." + Guid.NewGuid().ToString("N") + ".invalid");
                Log.Warning(ex,"Invalid preferences backed up");
            }
        }

        settings ??= new AppSettings();
        settings.BlenderInstallations ??= new();
        settings.BlenderInstallations.RemoveAll(x => x == null || string.IsNullOrWhiteSpace(x.Path));
        if (settings.BlenderInstallations.Count == 0 && !string.IsNullOrWhiteSpace(settings.BlenderExecutablePath))
            settings.BlenderInstallations.Add(new(settings.BlenderExecutablePath, "", true));
        if (!settings.DetailedCharacterDefaultApplied || settings.CharacterPerspective is not (ECharacterPerspective.FirstPerson or ECharacterPerspective.ThirdPerson))
            settings.CharacterPerspective = ECharacterPerspective.ThirdPerson;
        settings.DetailedCharacterDefaultApplied = true;
        if (string.Equals(settings.AccentColor, "#FF294F", StringComparison.OrdinalIgnoreCase))
            settings.AccentColor = "#FF4655";
        return settings;
    }

    public void Save()
    {
        AppFolders.Root.Create();
        var temporary = FilePath.FullName + ".tmp";
        File.WriteAllText(temporary, JsonConvert.SerializeObject(this, Formatting.Indented));
        File.Move(temporary,FilePath.FullName,true);
    }
}
