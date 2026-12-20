using System.IO;
using System.Text.RegularExpressions;
using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CUE4Parse.UE4.Versions;
using ValorantPorting.AppUtils;

namespace ValorantPorting.ViewModels;

public class StartupViewModel : ObservableObject
{
    private EGameSource _gameSource = AppSettings.Current.GameSource;
    private string _archivePath = AppSettings.Current.ArchivePath ?? string.Empty;
    private ELanguage _language = AppSettings.Current.Language;
    private string _gameKey = AppSettings.Current.AesResponse?.MainKey ?? string.Empty;
    private string _errorMessage = string.Empty;

    public EGameSource GameSource
    {
        get => _gameSource;
        set => SetProperty(ref _gameSource, value);
    }

    public string ArchivePath
    {
        get => _archivePath;
        set => SetProperty(ref _archivePath, value ?? string.Empty);
    }

    public ELanguage Language
    {
        get => _language;
        set => SetProperty(ref _language, value);
    }

    public string GameKey
    {
        get => _gameKey;
        set => SetProperty(ref _gameKey, value ?? string.Empty);
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        set => SetProperty(ref _errorMessage, value);
    }

    public void Save()
    {
        var settings = AppSettings.Current;
        var previous = (settings.GameSource, settings.ArchivePath, settings.Language, settings.AesResponse?.MainKey);
        try
        {
            settings.GameSource = GameSource;
            settings.ArchivePath = ArchivePath;
            settings.Language = Language;
            Services.GameKey.Store(GameKey);
            AppSettings.Save();
        }
        catch
        {
            (settings.GameSource, settings.ArchivePath, settings.Language) = (previous.GameSource, previous.ArchivePath, previous.Language);
            if (settings.AesResponse is not null) settings.AesResponse.MainKey = previous.MainKey;
            throw;
        }
    }

    public static bool HasArchives(string? folder)
    {
        if (!Directory.Exists(folder)) return false;
        try
        {
            return Directory.EnumerateFiles(folder).Any(file =>
                file.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) ||
                file.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public async Task CheckForInstallationAsync()
    {
        var detected = await Task.Run(FindInstallation);
        if (detected == null)
        {
            // Nothing to point at: streaming is the choice that works as is, unless a folder was already set.
            if (!HasArchives(ArchivePath)) GameSource = EGameSource.Online;
            return;
        }
        ArchivePath = detected;
        Log.Information("Detected VALORANT installation at {0}", detected);
    }

    private static string? FindInstallation()
    {
        try
        {
            var roots = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed).Select(d => d.Name).ToArray();
            var metadata = roots.Select(root => Path.Combine(root, "ProgramData"))
                .Prepend(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var directory in metadata)
            {
                var file = Path.Combine(directory, @"Riot Games\Metadata\valorant.live\valorant.live.product_settings.yaml");
                if (!File.Exists(file)) continue;
                var match = Regex.Match(File.ReadAllText(file), @"(?m)^\s*product_install_full_path:\s*(.+)$");
                if (!match.Success) continue;
                var path = Path.Combine(match.Groups[1].Value.Trim().Trim('"', '\''), @"ShooterGame\Content\Paks");
                if (HasArchives(path)) return Path.GetFullPath(path);
            }
            return roots.Select(root => Path.Combine(root, @"Riot Games\VALORANT\live\ShooterGame\Content\Paks"))
                .FirstOrDefault(HasArchives);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warning(ex, "Unable to detect VALORANT automatically");
            return null;
        }
    }
}
