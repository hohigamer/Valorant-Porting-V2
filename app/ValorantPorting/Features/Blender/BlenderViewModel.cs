using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using ValorantPorting.AppUtils;
using ValorantPorting.Services;

namespace ValorantPorting.Features.Blender;

public sealed partial class BlenderInstallation : ObservableObject
{
    public required string Path { get; init; }
    [ObservableProperty] private string version = "";
    [ObservableProperty] private bool selected;
    [ObservableProperty] private bool connected;
    [ObservableProperty] private string sessions = "";
    [ObservableProperty] private string status = "CHECKING";
    [ObservableProperty] private string message = "";
}

public sealed partial class BlenderViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private int _port;
    public ObservableCollection<BlenderInstallation> Installations { get; } = new();
    [ObservableProperty] private string notice = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Idle))]
    private bool isInstallingAddon;
    public bool Idle => !IsInstallingAddon;
    public bool IsDirty => Port != _settings.BlenderPort;
    public string[]? SelectedPaths => Installations.Count == 0 && ManualTarget ? null :
        Installations.Where(i => i.Selected).Select(i => i.Path).ToArray();
    public string Summary => Installations.Count == 0
        ? LocalizationManager.Get(ManualTarget ? "BlenderManualConnection" : "BlenderNoTargets")
        : string.Format(LocalizationManager.Get("BlenderSelectedCount"), Installations.Count(i => i.Selected), Installations.Count);
    public bool ManualTarget
    {
        get => _settings.ManualBlenderTarget;
        set { _settings.ManualBlenderTarget = value; Persist(); OnPropertyChanged(); }
    }
    public bool AutoSync
    {
        get => _settings.AutoSyncBlender;
        set { _settings.AutoSyncBlender = value; Persist(); OnPropertyChanged(); }
    }

    public int Port
    {
        get => _port;
        set
        {
            if (value is < 1024 or > 65535)
                throw new ArgumentOutOfRangeException(nameof(value), "Use a port between 1024 and 65535.");
            if (SetProperty(ref _port, value)) OnPropertyChanged(nameof(IsDirty));
        }
    }

    private readonly BlenderAddonInstaller _installer;

    public BlenderViewModel(AppSettings settings, BlenderAddonInstaller installer)
    {
        _settings = settings;
        _port = BlenderService.ValidPort(settings.BlenderPort);
        _installer = installer;
        foreach (var item in _settings.BlenderInstallations.DistinctBy(i => i.Path, StringComparer.OrdinalIgnoreCase))
            AddRow(item);
        LocalizationManager.LanguageChanged += () => OnPropertyChanged(nameof(Summary));
    }

    private void AddRow(BlenderRegistration registration)
    {
        var item = new BlenderInstallation { Path = registration.Path, Version = registration.Version, Selected = registration.Selected };
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BlenderInstallation.Selected)) Persist();
        };
        Installations.Add(item);
        OnPropertyChanged(nameof(Summary));
    }

    public void Discard() => Port = BlenderService.ValidPort(_settings.BlenderPort);
    public void Save()
    {
        var old = _settings.BlenderPort;
        _settings.BlenderPort = Port;
        try { _settings.Save(); }
        catch { _settings.BlenderPort = old; throw; }
        finally { OnPropertyChanged(nameof(IsDirty)); }
    }

    private void Persist()
    {
        _settings.BlenderInstallations = Installations.Select(i =>
            new BlenderRegistration(i.Path, i.Version, i.Selected)).ToList();
        _settings.BlenderExecutablePath = Installations.FirstOrDefault(i => i.Selected)?.Path ?? "";
        OnPropertyChanged(nameof(Summary));
        try { _settings.Save(); }
        catch (Exception ex) { Notice = LocalizationManager.Get("BlenderSaveFailed") + ex.Message; }
    }

    public async Task<BlenderTarget[]> RefreshConnections()
    {
        var paths = Installations.Select(i => i.Path).ToArray();
        var manual = paths.Length == 0 && ManualTarget;
        var targets = await Task.Run(() => BlenderService.Resolve(manual ? null : paths, BlenderService.ValidPort(_settings.BlenderPort)));
        foreach (var item in Installations)
        {
            var sessions = targets.Where(t => string.Equals(t.Path, item.Path, StringComparison.OrdinalIgnoreCase)).ToArray();
            item.Connected = sessions.Length != 0;
            item.Sessions = string.Join("    /    ", sessions.Select(t => $"PID {t.Info?["pid"]} · UDP {t.Port}"));
        }
        return targets;
    }

    public Task InitializeAsync() => Manage(async () =>
    {
        var changed = false;
        foreach (var item in Installations)
        {
            var previous = item.Version;
            await Inspect(item, refreshVersion: true);
            if (AutoSync && item.Status is "UPDATE AVAILABLE" or "NOT SYNCED")
                await Sync(item, Version.Parse(item.Version));
            changed |= previous != item.Version;
        }
        if (changed) Persist();
    });

    private async Task Inspect(BlenderInstallation item, bool refreshVersion = false)
    {
        try
        {
            if (!File.Exists(item.Path)) { item.Status = "EXE MISSING"; return; }
            if (!Version.TryParse(item.Version, out var version) || refreshVersion)
            {
                version = await BlenderAddonInstaller.DetectVersionAsync(item.Path);
                item.Version = version.ToString();
            }
            item.Status = await Task.Run(() => _installer.Status(version));
        }
        catch (Exception ex) { item.Status = "CHECK FAILED"; item.Message = ex.Message; }
    }

    private async Task Manage(Func<Task> action)
    {
        if (!Idle) return;
        IsInstallingAddon = true;
        Notice = "";
        try { await action(); await RefreshConnections(); }
        catch (Exception ex) { Notice = ex.Message; Serilog.Log.Warning(ex, "Blender management"); }
        finally { IsInstallingAddon = false; }
    }

    public Task AddAsync(string? path) => Manage(async () =>
    {
        var root = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Blender Foundation");
        var candidates = path != null ? new[] { path } : Directory.Exists(root)
            ? Directory.GetDirectories(root, "Blender *").Select(d => System.IO.Path.Combine(d, "blender.exe"))
                .Where(File.Exists).Order().ToArray() : Array.Empty<string>();
        var errors = new List<string>();
        var added = 0;
        foreach (var candidate in candidates)
        {
            var full = System.IO.Path.GetFullPath(candidate);
            if (Installations.Any(i => i.Path.Equals(full, StringComparison.OrdinalIgnoreCase))) continue;
            try
            {
                var version = await BlenderAddonInstaller.DetectVersionAsync(full);
                AddRow(new(full, version.ToString(), Installations.Count == 0));
                added++;
                Persist();
                await Sync(Installations.Last(), version);
            }
            catch (Exception ex) { errors.Add(ex.Message); }
        }
        if (errors.Count > 0) Notice = string.Join(" ", errors);
        else if (added == 0) Notice = LocalizationManager.Get(path != null ? "BlenderAlreadyRegistered" : "BlenderNoneFound");
    });

    public Task SyncAsync(BlenderInstallation? single = null) => Manage(async () =>
    {
        foreach (var item in Installations.Where(i => single == null || single == i))
            await Sync(item);
        Persist();
        if (Installations.Count == 0) Notice = LocalizationManager.Get("BlenderAddFirst");
    });

    private async Task Sync(BlenderInstallation item, Version? detected = null)
    {
        item.Message = "";
        item.Status = "SYNCING";
        try
        {
            var port = BlenderService.ValidPort(_settings.BlenderPort);
            var version = await Task.Run(() => _installer.InstallAsync(item.Path, port, detected));
            item.Version = version.ToString();
            await Inspect(item);
        }
        catch (Exception ex)
        {
            await Inspect(item);
            item.Message = ex.Message;
            if (item.Status == "SYNCED" && ex is not BlenderRunningException) item.Status = "CHECK ENABLEMENT";
        }
    }

    public Task RemoveAsync(BlenderInstallation item, bool uninstall) => Manage(async () =>
    {
        if (uninstall)
        {
            var version = await BlenderAddonInstaller.DetectVersionAsync(item.Path);
            if (Installations.Any(i => i != item && Version.TryParse(i.Version, out var v)
                && v.ToString(2) == version.ToString(2)))
                throw new InvalidOperationException(LocalizationManager.Get("ErrBlenderSharedProfile"));
            await Task.Run(() => BlenderAddonInstaller.UninstallAsync(item.Path));
        }
        Installations.Remove(item);
        if (Installations.Count == 0) ManualTarget = false;
        else Persist();
    });

    public void Launch(BlenderInstallation item)
    {
        try
        {
            if (!File.Exists(item.Path) || !System.IO.Path.GetFileName(item.Path).Equals("blender.exe", StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException(LocalizationManager.Get("ErrBlenderExeMissing"));
            Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = false, WorkingDirectory = System.IO.Path.GetDirectoryName(item.Path)! })?.Dispose();
            item.Message = "";
        }
        catch (Exception ex) { item.Message = ex.Message; }
    }
}
