using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CUE4Parse.UE4.Versions;
using ValorantPorting.AppUtils;

namespace ValorantPorting.ViewModels;

public class SettingsViewModel : ObservableObject
{
    private string _archivePath = AppSettings.Current.ArchivePath ?? string.Empty;
    private ELanguage _language = AppSettings.Current.Language;
    private string _gameKey = AppSettings.Current.AesResponse?.MainKey ?? string.Empty;
    private string _loadedPath = AppSettings.Current.ArchivePath ?? string.Empty;
    private string _loadedKey = AppSettings.Current.AesResponse?.MainKey ?? string.Empty;
    private ELanguage _loadedLanguage = AppSettings.Current.Language;
    private EAppLanguage _appLanguage = AppSettings.Current.AppLanguage;
    private string _accentColor = AppSettings.Current.AccentColor;
    private bool _autoCheckUpdates = AppSettings.Current.AutoCheckUpdates;
    private ECharacterRig _characterRig = AppSettings.Current.CharacterRig;
    private int _boneSize = Math.Clamp(AppSettings.Current.BoneSize, MinBoneSize, MaxBoneSize);
    private bool _importAgentTools = AppSettings.Current.ImportAgentTools;
    private bool _importAnimations = AppSettings.Current.ImportAnimations;
    private string _animationFolder = AppSettings.Current.AnimationFolder ?? string.Empty;

    public bool IsDirty => ArchivePath != (AppSettings.Current.ArchivePath ?? string.Empty)
        || Language != AppSettings.Current.Language
        || GameKey != (AppSettings.Current.AesResponse?.MainKey ?? string.Empty)
        || AppLanguage != AppSettings.Current.AppLanguage
        || AccentColor != AppSettings.Current.AccentColor
        || AutoCheckUpdates != AppSettings.Current.AutoCheckUpdates
        || CharacterRig != AppSettings.Current.CharacterRig
        || BoneSize != AppSettings.Current.BoneSize
        || ImportAgentTools != AppSettings.Current.ImportAgentTools
        || ImportAnimations != AppSettings.Current.ImportAnimations
        || AnimationFolder != (AppSettings.Current.AnimationFolder ?? string.Empty);
    public bool IsRestartRequired => ArchivePath != _loadedPath || Language != _loadedLanguage || GameKey != _loadedKey;

    public string ArchivePath
    {
        get => _archivePath;
        set { if (SetProperty(ref _archivePath, value)) NotifyState(); }
    }

    public string GameKey
    {
        get => _gameKey;
        set { if (SetProperty(ref _gameKey, value ?? string.Empty)) NotifyState(); }
    }

    public ELanguage Language
    {
        get => _language;
        set { if (SetProperty(ref _language, value)) NotifyState(); }
    }

    public EAppLanguage AppLanguage
    {
        get => _appLanguage;
        set
        {
            if (!SetProperty(ref _appLanguage, value)) return;
            LocalizationManager.Apply(value);
            NotifyState();
        }
    }
    public bool AutoCheckUpdates
    {
        get => _autoCheckUpdates;
        set { if (SetProperty(ref _autoCheckUpdates, value)) NotifyState(); }
    }
    public string AccentColor
    {
        get => _accentColor;
        set
        {
            if (!SetProperty(ref _accentColor, value)) return;
            AppSettings.ApplyAppearance(value);
            NotifyState();
        }
    }
    public ECharacterRig CharacterRig { get => _characterRig; set { if (SetProperty(ref _characterRig, value)) NotifyState(); } }
    // The add-on accepts 10% to 500%; outside that range bones are either invisible or swallow the mesh.
    public const int MinBoneSize = 10, MaxBoneSize = 500;
    public int BoneSize
    {
        get => _boneSize;
        set
        {
            if (value is < MinBoneSize or > MaxBoneSize)
                throw new ArgumentOutOfRangeException(nameof(value), $"Use a size between {MinBoneSize}% and {MaxBoneSize}%.");
            if (SetProperty(ref _boneSize, value)) NotifyState();
        }
    }
    public bool ImportAgentTools { get => _importAgentTools; set { if (SetProperty(ref _importAgentTools, value)) NotifyState(); } }
    public bool ImportAnimations { get => _importAnimations; set { if (SetProperty(ref _importAnimations, value)) NotifyState(); } }
    public string AnimationFolder { get => _animationFolder; set { if (SetProperty(ref _animationFolder, value)) NotifyState(); } }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(IsRestartRequired));
    }

    public void RefreshInstallation() => Discard();

    public void Discard()
    {
        ArchivePath = AppSettings.Current.ArchivePath ?? string.Empty;
        Language = AppSettings.Current.Language;
        GameKey = AppSettings.Current.AesResponse?.MainKey ?? string.Empty;
        AppLanguage = AppSettings.Current.AppLanguage;
        AccentColor = AppSettings.Current.AccentColor;
        AutoCheckUpdates = AppSettings.Current.AutoCheckUpdates;
        CharacterRig = AppSettings.Current.CharacterRig;
        BoneSize = AppSettings.Current.BoneSize;
        ImportAgentTools = AppSettings.Current.ImportAgentTools;
        ImportAnimations = AppSettings.Current.ImportAnimations;
        AnimationFolder = AppSettings.Current.AnimationFolder ?? string.Empty;
        NotifyState();
    }

    public void AcceptLoadedSettings()
    {
        _loadedPath = ArchivePath;
        _loadedLanguage = Language;
        _loadedKey = GameKey;
        NotifyState();
    }

    public void Save()
    {
        var previousPath = AppSettings.Current.ArchivePath;
        var previousLanguage = AppSettings.Current.Language;
        var previousAppLanguage = AppSettings.Current.AppLanguage;
        var previousAccentColor = AppSettings.Current.AccentColor;
        var previousAutoCheck = AppSettings.Current.AutoCheckUpdates;
        var previousKey = AppSettings.Current.AesResponse?.MainKey;
        Services.GameKey.Store(GameKey);
        GameKey = AppSettings.Current.AesResponse!.MainKey ?? string.Empty;
        AppSettings.Current.ArchivePath = ArchivePath;
        AppSettings.Current.Language = Language;
        AppSettings.Current.AppLanguage = AppLanguage;
        AppSettings.Current.AccentColor = AccentColor;
        AppSettings.Current.AutoCheckUpdates = AutoCheckUpdates;
        AppSettings.Current.CharacterRig = CharacterRig;
        AppSettings.Current.BoneSize = BoneSize;
        AppSettings.Current.ImportAgentTools = ImportAgentTools;
        AppSettings.Current.ImportAnimations = ImportAnimations;
        AppSettings.Current.AnimationFolder = AnimationFolder;
        try { AppSettings.Save(); }
        catch
        {
            AppSettings.Current.ArchivePath = previousPath;
            AppSettings.Current.Language = previousLanguage;
            AppSettings.Current.AppLanguage = previousAppLanguage;
            AppSettings.Current.AccentColor = previousAccentColor;
            AppSettings.Current.AutoCheckUpdates = previousAutoCheck;
            AppSettings.Current.AesResponse!.MainKey = previousKey;
            LocalizationManager.Apply(previousAppLanguage);
            throw;
        }
        finally
        {
            LocalizationManager.Apply(AppLanguage);
            AppSettings.ApplyAppearance();
            NotifyState();
        }
    }
}
