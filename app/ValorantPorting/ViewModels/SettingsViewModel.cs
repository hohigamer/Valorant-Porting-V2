using System;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CUE4Parse.UE4.Versions;
using ValorantPorting.AppUtils;
using ValorantPorting.Services.Streaming;

namespace ValorantPorting.ViewModels;

public class SettingsViewModel : ObservableObject
{
    private EGameSource _gameSource = AppSettings.Current.GameSource;
    private string _archivePath = AppSettings.Current.ArchivePath ?? string.Empty;
    private ELanguage _language = AppSettings.Current.Language;
    private string _gameKey = AppSettings.Current.AesResponse?.MainKey ?? string.Empty;
    private EGameSource _loadedSource = AppSettings.Current.GameSource;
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
    // Null while it is being measured.
    private long? _streamingCacheBytes;
    private bool _isClearingStreamingCache;

    public bool IsDirty => GameSource != AppSettings.Current.GameSource
        || ArchivePath != (AppSettings.Current.ArchivePath ?? string.Empty)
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
    public bool IsRestartRequired => GameSource != _loadedSource || ArchivePath != _loadedPath || Language != _loadedLanguage || GameKey != _loadedKey;

    public EGameSource GameSource
    {
        get => _gameSource;
        set
        {
            if (!SetProperty(ref _gameSource, value)) return;
            OnPropertyChanged(nameof(ShowStreamingCache));
            NotifyState();
        }
    }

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
            OnPropertyChanged(nameof(StreamingCacheText));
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

    /// <summary>Shown while streaming is chosen, and afterwards as long as downloaded data is left to remove.</summary>
    public bool ShowStreamingCache => GameSource == EGameSource.Online || _streamingCacheBytes > 0;
    public bool CanClearStreamingCache => _streamingCacheBytes > 0 && !_isClearingStreamingCache;

    public string StreamingCacheText => _isClearingStreamingCache
        ? LocalizationManager.Get("StreamingCacheClearing")
        : _streamingCacheBytes switch
        {
            null => LocalizationManager.Get("StreamingCacheMeasuring"),
            0 => LocalizationManager.Get("StreamingCacheEmpty"),
            < 1L << 30 => (_streamingCacheBytes.Value / 1048576d).ToString("N0", CultureInfo.CurrentCulture) + " MB",
            _ => (_streamingCacheBytes.Value / 1073741824d).ToString("N1", CultureInfo.CurrentCulture) + " GB"
        };

    public async Task RefreshStreamingCacheAsync()
    {
        long bytes;
        try { bytes = await Task.Run(StreamedGame.MeasureCache); }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { bytes = 0; }
        SetStreamingCache(bytes);
    }

    /// <param name="running">The release being streamed this session, if any: its manifest is kept.</param>
    public async Task ClearStreamingCacheAsync(StreamedGame? running)
    {
        _isClearingStreamingCache = true;
        OnPropertyChanged(nameof(CanClearStreamingCache));
        OnPropertyChanged(nameof(StreamingCacheText));
        try { await Task.Run(() => StreamedGame.ClearCache(running)); }
        finally
        {
            _isClearingStreamingCache = false;
            await RefreshStreamingCacheAsync();
        }
    }

    private void SetStreamingCache(long? bytes)
    {
        _streamingCacheBytes = bytes;
        OnPropertyChanged(nameof(StreamingCacheText));
        OnPropertyChanged(nameof(ShowStreamingCache));
        OnPropertyChanged(nameof(CanClearStreamingCache));
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(IsRestartRequired));
    }

    public void RefreshInstallation() => Discard();

    public void Discard()
    {
        GameSource = AppSettings.Current.GameSource;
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
        _loadedSource = GameSource;
        _loadedPath = ArchivePath;
        _loadedLanguage = Language;
        _loadedKey = GameKey;
        NotifyState();
    }

    public void Save()
    {
        var previousSource = AppSettings.Current.GameSource;
        var previousPath = AppSettings.Current.ArchivePath;
        var previousLanguage = AppSettings.Current.Language;
        var previousAppLanguage = AppSettings.Current.AppLanguage;
        var previousAccentColor = AppSettings.Current.AccentColor;
        var previousAutoCheck = AppSettings.Current.AutoCheckUpdates;
        var previousKey = AppSettings.Current.AesResponse?.MainKey;
        Services.GameKey.Store(GameKey);
        GameKey = AppSettings.Current.AesResponse!.MainKey ?? string.Empty;
        AppSettings.Current.GameSource = GameSource;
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
            AppSettings.Current.GameSource = previousSource;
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
