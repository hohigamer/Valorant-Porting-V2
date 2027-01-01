using System;
using System.IO;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CUE4Parse.UE4.Versions;
using Newtonsoft.Json;

namespace ValorantPorting.Infrastructure.Settings;

public sealed record BlenderRegistration(string Path, string Version, bool Selected);

public partial class AppSettings : ObservableObject
{
    public static readonly DirectoryInfo FilePath = new(Path.Combine(AppFolders.Root.FullName, "AppSettings.json"));

    [ObservableProperty] private AesResponse? aesResponse;

    [ObservableProperty] private EGameSource gameSource = EGameSource.Installed;

    [ObservableProperty] private string? archivePath;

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
    [ObservableProperty] private bool disableAnimations;

    [ObservableProperty] private ECharacterPerspective characterPerspective = ECharacterPerspective.ThirdPerson;
    // Earlier builds persisted first person even when the user never selected it.
    public bool DetailedCharacterDefaultApplied { get; set; }

    [ObservableProperty] private ECharacterRig characterRig = ECharacterRig.Normal;

    // Length of imported bones in Blender, in percent of the importer's default.
    [ObservableProperty] private int boneSize = 100;

    [ObservableProperty] private bool importAgentTools = true;

    [ObservableProperty] private bool importAnimations;

    [ObservableProperty] private string animationFolder = string.Empty;

    /// <summary>The preferences before the last save, used when the current file is missing or damaged.</summary>
    public static string BackupPath => FilePath.FullName + ".bak";
    private static string TemporaryPath => FilePath.FullName + ".tmp";
    private static readonly object FileLock = new();

    // Set when the file exists but could not be read: it is copied aside before the first save replaces it.
    private bool _preserveExistingFile;

    // Set when the preferences came from the backup: the damaged file must not replace it at the next save.
    private bool _keepBackup;

    public static AppSettings Load()
    {
        AppSettings? settings;
        lock (FileLock)
        {
            settings = Read(FilePath.FullName, out var preserve);
            if (settings is null && Read(BackupPath, out _) is { } previous)
            {
                Log.Warning("Preferences restored from the previous save");
                settings = previous;
                settings._keepBackup = true;
            }
            settings ??= new AppSettings();
            settings._preserveExistingFile = preserve;
        }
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

    /// <summary>
    ///     Replaces the file only once the new content is complete on disk, keeping the previous one as
    ///     <see cref="BackupPath" />. A failure leaves the existing file untouched and is thrown to the caller.
    /// </summary>
    public void Save()
    {
        var json = JsonConvert.SerializeObject(this, Formatting.Indented);
        lock (FileLock)
        {
            AppFolders.Root.Create();
            var path = FilePath.FullName;
            if (_preserveExistingFile && File.Exists(path))
            {
                // Throws while the file is still unreadable, so it is never replaced without a copy.
                var copy = path + "." + Guid.NewGuid().ToString("N") + ".unread";
                WithRetry(() => File.Copy(path, copy));
                Log.Warning("Preferences that could not be read were kept as {Copy}", copy);
            }
            _preserveExistingFile = false;

            try
            {
                using (var stream = new FileStream(TemporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var bytes = new UTF8Encoding(false).GetBytes(json);
                    stream.Write(bytes);
                    stream.Flush(true);
                }
                WithRetry(() =>
                {
                    // Replace can stop after moving the old file to the backup: the next attempt then only moves.
                    if (File.Exists(path)) File.Replace(TemporaryPath, path, _keepBackup ? null : BackupPath, true);
                    else File.Move(TemporaryPath, path);
                });
                _keepBackup = false;
            }
            catch
            {
                try { File.Delete(TemporaryPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                throw;
            }
        }
    }

    /// <summary>
    ///     The preferences in <paramref name="path" />, or null when the file is missing, empty or invalid. Invalid
    ///     content is copied aside first; <paramref name="preserve" /> is set when the file could not be read or copied.
    /// </summary>
    private static AppSettings? Read(string path, out bool preserve)
    {
        preserve = false;
        string text;
        try
        {
            text = WithRetry(() =>
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            });
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Preferences {Path} could not be read", path);
            preserve = true;
            return null;
        }

        // An empty file was left by an interrupted save of an older build and holds nothing to keep.
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            if (JsonConvert.DeserializeObject<AppSettings>(text) is { } settings) return settings;
        }
        catch (JsonException ex) { Log.Warning(ex, "Invalid preferences {Path}", path); }

        try { File.WriteAllText(path + "." + Guid.NewGuid().ToString("N") + ".invalid", text); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Invalid preferences {Path} could not be backed up", path);
            preserve = true;
        }
        return null;
    }

    private static void WithRetry(Action action) => WithRetry(() => { action(); return true; });

    /// <summary>Retries while another program (an editor, a backup or antivirus scan) briefly holds the file.</summary>
    private static T WithRetry<T>(Func<T> action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return action(); }
            catch (IOException ex) when (attempt < 10 && IsSharingConflict(ex)) { Thread.Sleep(100); }
        }
    }

    // Sharing and lock violations, and ReplaceFile failing to remove or rename a file held by another program.
    private static bool IsSharingConflict(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33 or 1175 or 1176;
}
