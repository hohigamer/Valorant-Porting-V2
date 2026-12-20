using System;
using System.IO;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CUE4Parse.UE4.Versions;
using Newtonsoft.Json;
using ValorantPorting.Services.Endpoints.Models;
using System.Windows.Media;

namespace ValorantPorting.AppUtils;

public sealed record BlenderRegistration(string Path, string Version, bool Selected);

public partial class AppSettings : ObservableObject
{
    public static AppSettings Current;

    public static readonly DirectoryInfo DirectoryPath =
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ValorantPorting"));

    public static readonly DirectoryInfo FilePath = new(Path.Combine(DirectoryPath.FullName, "AppSettings.json"));

    [ObservableProperty] private AesResponse aesResponse;

    [ObservableProperty] private EGameSource gameSource = EGameSource.Installed;

    [ObservableProperty] private string archivePath;

    /// <summary>Whether the chosen game source can be loaded: streamed from Riot, or an existing installation.</summary>
    [JsonIgnore]
    public bool HasGame => GameSource == EGameSource.Online || Directory.Exists(ArchivePath);

    [ObservableProperty] private ELanguage language;

    [ObservableProperty] private int blenderPort = Globals.BLENDER_PORT;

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

    public static void Load()
    {
        if (File.Exists(FilePath.FullName))
        {
            try { Current = JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(FilePath.FullName)); }
            catch (JsonException ex)
            {
                File.Copy(FilePath.FullName, FilePath.FullName + "." + Guid.NewGuid().ToString("N") + ".invalid");
                Log.Warning(ex,"Invalid preferences backed up");
            }
        }

        Current ??= new AppSettings();
        Current.BlenderInstallations ??= new();
        Current.BlenderInstallations.RemoveAll(x => x == null || string.IsNullOrWhiteSpace(x.Path));
        if (Current.BlenderInstallations.Count == 0 && !string.IsNullOrWhiteSpace(Current.BlenderExecutablePath))
            Current.BlenderInstallations.Add(new(Current.BlenderExecutablePath, "", true));
        if (!Current.DetailedCharacterDefaultApplied || Current.CharacterPerspective is not (ECharacterPerspective.FirstPerson or ECharacterPerspective.ThirdPerson))
            Current.CharacterPerspective = ECharacterPerspective.ThirdPerson;
        Current.DetailedCharacterDefaultApplied = true;
        if (string.Equals(Current.AccentColor, "#FF294F", StringComparison.OrdinalIgnoreCase))
            Current.AccentColor = "#FF4655";
    }

    public static void Save()
    {
        DirectoryPath.Create();
        var temporary = FilePath.FullName + ".tmp";
        File.WriteAllText(temporary, JsonConvert.SerializeObject(Current, Formatting.Indented));
        File.Move(temporary,FilePath.FullName,true);
    }

    public static void ApplyAppearance(string? accentColor = null)
    {
        var accent = (Color)ColorConverter.ConvertFromString(accentColor ?? Current.AccentColor ?? "#FF4655");
        var application = System.Windows.Application.Current;
        if (application is null) return;

        var hover = Blend(accent, Colors.White, .18);
        var pressed = Blend(accent, Colors.Black, .16);
        var selectedStart = Blend(accent, Color.FromRgb(27, 39, 51), .73);
        var selectedEnd = Blend(accent, Color.FromRgb(15, 25, 35), .90);
        var edgeEnd = Blend(accent, Colors.Black, .38);
        var gradientEnd = Blend(accent, Colors.White, .08);

        // Choose a readable foreground for light presets and dark custom accents.
        static double Linear(double c) => c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
        var luminance = .2126 * Linear(accent.R / 255d) + .7152 * Linear(accent.G / 255d) + .0722 * Linear(accent.B / 255d);
        application.Resources["OnAccentBrush"] = new SolidColorBrush(luminance > .19 ? Color.FromRgb(8,15,22) : Colors.White);
        application.Resources["AccentRedColor"] = accent;
        application.Resources["AccentRedBrush"] = new SolidColorBrush(accent);
        application.Resources["AccentRedHoverBrush"] = new SolidColorBrush(hover);
        application.Resources["AccentRedPressedBrush"] = new SolidColorBrush(pressed);
        application.Resources["AccentRedSoftBrush"] = new SolidColorBrush(Color.FromArgb(0x33, accent.R, accent.G, accent.B));
        application.Resources["AccentGradient"] = new LinearGradientBrush(accent, gradientEnd, 45);
        application.Resources["SelectedGradient"] = new LinearGradientBrush(selectedStart, selectedEnd, 45);
        application.Resources["SelectedEdge"] = new LinearGradientBrush(accent, edgeEnd, 0);

        application.Resources[AdonisUI.Colors.AccentColor] = accent;
        application.Resources[AdonisUI.Colors.AccentHighlightColor] = hover;
        application.Resources[AdonisUI.Colors.AccentIntenseHighlightColor] = gradientEnd;
        application.Resources[AdonisUI.Colors.AccentIntenseHighlightBorderColor] = gradientEnd;
        application.Resources[AdonisUI.Colors.AccentInteractionColor] = pressed;
        application.Resources[AdonisUI.Colors.AccentInteractionBorderColor] = pressed;
    }

    private static Color Blend(Color color, Color other, double amount) => Color.FromRgb(
        (byte)(color.R * (1 - amount) + other.R * amount),
        (byte)(color.G * (1 - amount) + other.G * amount),
        (byte)(color.B * (1 - amount) + other.B * amount));
}
