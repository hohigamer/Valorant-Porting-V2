using System;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CUE4Parse.UE4.Versions;
using ValorantPorting.AppUtils;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Features.Settings;

public class SettingsViewModel(AppSettings settings) : ObservableObject
{
    private EGameSource _gameSource = settings.GameSource;
    private string _archivePath = settings.ArchivePath ?? string.Empty;
    private ELanguage _language = settings.Language;
    private string _gameKey = settings.AesResponse?.MainKey ?? string.Empty;
    private EGameSource _loadedSource = settings.GameSource;
    private string _loadedPath = settings.ArchivePath ?? string.Empty;
    private string _loadedKey = settings.AesResponse?.MainKey ?? string.Empty;
    private ELanguage _loadedLanguage = settings.Language;
    private EAppLanguage _appLanguage = settings.AppLanguage;
    private string _accentColor = settings.AccentColor;
    private bool _autoCheckUpdates = settings.AutoCheckUpdates;
    private bool _disableAnimations = settings.DisableAnimations;
    private ECharacterRig _characterRig = settings.CharacterRig;
    private int _boneSize = Math.Clamp(settings.BoneSize, MinBoneSize, MaxBoneSize);
    private bool _importAgentTools = settings.ImportAgentTools;
    private bool _importAnimations = settings.ImportAnimations;
    private string _animationFolder = settings.AnimationFolder ?? string.Empty;
    // Null while it is being measured.
    private long? _streamingCacheBytes;
    private bool _isClearingStreamingCache;

    public bool IsDirty => GameSource != settings.GameSource
        || ArchivePath != (settings.ArchivePath ?? string.Empty)
        || Language != settings.Language
        || GameKey != (settings.AesResponse?.MainKey ?? string.Empty)
        || AppLanguage != settings.AppLanguage
        || AccentColor != settings.AccentColor
        || AutoCheckUpdates != settings.AutoCheckUpdates
        || DisableAnimations != settings.DisableAnimations
        || CharacterRig != settings.CharacterRig
        || BoneSize != settings.BoneSize
        || ImportAgentTools != settings.ImportAgentTools
        || ImportAnimations != settings.ImportAnimations
        || AnimationFolder != (settings.AnimationFolder ?? string.Empty);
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
            UiLanguage.Apply(value);
            OnPropertyChanged(nameof(StreamingCacheText));
            NotifyState();
        }
    }
    public bool AutoCheckUpdates
    {
        get => _autoCheckUpdates;
        set { if (SetProperty(ref _autoCheckUpdates, value)) NotifyState(); }
    }
    /// <summary>Previewed as soon as it is ticked, like the accent color.</summary>
    public bool DisableAnimations
    {
        get => _disableAnimations;
        set
        {
            if (!SetProperty(ref _disableAnimations, value)) return;
            Motion.Off = value;
            NotifyState();
        }
    }
    public string AccentColor
    {
        get => _accentColor;
        set
        {
            if (!SetProperty(ref _accentColor, value)) return;
            Appearance.Apply(value);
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
        GameSource = settings.GameSource;
        ArchivePath = settings.ArchivePath ?? string.Empty;
        Language = settings.Language;
        GameKey = settings.AesResponse?.MainKey ?? string.Empty;
        AppLanguage = settings.AppLanguage;
        AccentColor = settings.AccentColor;
        AutoCheckUpdates = settings.AutoCheckUpdates;
        DisableAnimations = settings.DisableAnimations;
        CharacterRig = settings.CharacterRig;
        BoneSize = settings.BoneSize;
        ImportAgentTools = settings.ImportAgentTools;
        ImportAnimations = settings.ImportAnimations;
        AnimationFolder = settings.AnimationFolder ?? string.Empty;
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
        var previousSource = settings.GameSource;
        var previousPath = settings.ArchivePath;
        var previousLanguage = settings.Language;
        var previousAppLanguage = settings.AppLanguage;
        var previousAccentColor = settings.AccentColor;
        var previousAutoCheck = settings.AutoCheckUpdates;
        var previousDisableAnimations = settings.DisableAnimations;
        var previousRig = (settings.CharacterRig, settings.BoneSize, settings.ImportAgentTools, settings.ImportAnimations, settings.AnimationFolder);
        var previousKey = settings.AesResponse?.MainKey;
        Services.GameKey.Store(settings, GameKey);
        GameKey = settings.AesResponse?.MainKey ?? string.Empty;
        settings.GameSource = GameSource;
        settings.ArchivePath = ArchivePath;
        settings.Language = Language;
        settings.AppLanguage = AppLanguage;
        settings.AccentColor = AccentColor;
        settings.AutoCheckUpdates = AutoCheckUpdates;
        settings.DisableAnimations = DisableAnimations;
        settings.CharacterRig = CharacterRig;
        settings.BoneSize = BoneSize;
        settings.ImportAgentTools = ImportAgentTools;
        settings.ImportAnimations = ImportAnimations;
        settings.AnimationFolder = AnimationFolder;
        try { settings.Save(); }
        catch
        {
            settings.GameSource = previousSource;
            settings.ArchivePath = previousPath;
            settings.Language = previousLanguage;
            settings.AppLanguage = previousAppLanguage;
            settings.AccentColor = previousAccentColor;
            settings.AutoCheckUpdates = previousAutoCheck;
            settings.DisableAnimations = previousDisableAnimations;
            (settings.CharacterRig, settings.BoneSize, settings.ImportAgentTools, settings.ImportAnimations, settings.AnimationFolder) = previousRig;
            if (settings.AesResponse is not null) settings.AesResponse.MainKey = previousKey;
            throw;
        }
        finally
        {
            // The page still shows the edited values after a failed save, so their preview stays applied.
            UiLanguage.Apply(AppLanguage);
            Appearance.Apply(AccentColor);
            Motion.Off = DisableAnimations;
            NotifyState();
        }
    }
}
