using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ValorantPorting.AppUtils;

namespace ValorantPorting.Features.Files;

/// <summary>The Files page: the index of every file exported under one folder, filtered by kind and text,
/// and refreshed when the folder changes on disk.</summary>
public sealed partial class FilesViewModel : ObservableObject, IDisposable
{
    private readonly string _root;
    private FileSystemWatcher? _watcher;
    // Set by the watcher and cleared once the list has been read again from disk.
    private volatile bool _dirty = true;

    public FilesViewModel(string root)
    {
        _root = root;
        LocalizationManager.LanguageChanged += Relabel;
    }

    [ObservableProperty] private ObservableCollection<ExportFileItem> exportFiles = new();
    // Every exported file is listed at once: the list is virtualized, so only visible rows cost anything.
    private ExportFileItem[] _index = Array.Empty<ExportFileItem>();
    [ObservableProperty] private string fileFilter = "";
    [ObservableProperty] private FileKind fileKind = FileKind.All;
    [ObservableProperty] private ExportFileItem? selectedFile;
    [ObservableProperty] private string fileSummary = "";
    [ObservableProperty] private bool hasExports;
    public ObservableCollection<FileKindChip> FileKinds { get; } = new();

    partial void OnFileFilterChanged(string value) => Filter();
    partial void OnFileKindChanged(FileKind value) => Filter();

    /// <summary>Marks the index stale when anything changes in the folder. The folder may not exist yet:
    /// the first export creates it, and opening the page reads it again anyway.</summary>
    public void Watch()
    {
        if (_watcher != null || !Directory.Exists(_root)) return;
        try
        {
            var watcher = new FileSystemWatcher(_root) { IncludeSubdirectories = true };
            FileSystemEventHandler changed = (_, _) => _dirty = true;
            watcher.Changed += changed;
            watcher.Created += changed;
            watcher.Deleted += changed;
            watcher.Renamed += (_, _) => _dirty = true;
            watcher.Error += (_, _) => _dirty = true;
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException) { Log.Warning(ex, "File monitoring unavailable"); }
    }

    /// <summary>Reads the folder again if it changed since the last read.</summary>
    public Task RefreshIfChanged() => _dirty && !RefreshCommand.IsRunning ? RefreshCommand.ExecuteAsync(null) : Task.CompletedTask;

    [RelayCommand]
    private async Task Refresh()
    {
        _dirty = false;
        try
        {
            Show(await Task.Run(() => Directory.Exists(_root)
                ? Directory.EnumerateFiles(_root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
                    .Select(path => new FileInfo(path)).OrderByDescending(file => file.LastWriteTimeUtc)
                    .Select(file => new ExportFileItem(file.Name, Path.GetRelativePath(_root, file.FullName).Replace('\\', '/'),
                        file.FullName, file.Length, file.LastWriteTime)).ToArray()
                : Array.Empty<ExportFileItem>()));
            Watch();
        }
        catch (Exception ex)
        {
            AppLog.Error($"Could not list exported files: {ex.Message}");
        }
    }

    /// <summary>Replaces the index, keeping the filters and the selected file when it is still listed.</summary>
    public void Show(ExportFileItem[] files)
    {
        _index = files;
        IndexKinds();
        Filter();
    }

    [RelayCommand]
    private void OpenFolder() => AppHelper.Launch(_root);

    private void Relabel()
    {
        IndexKinds();
        Filter();
    }

    private void Filter()
    {
        var files = _index.Where(f => (FileKind == FileKind.All || f.Kind == FileKind) &&
            (FileFilter.Length == 0 || f.RelativePath.Contains(FileFilter, StringComparison.OrdinalIgnoreCase))).ToArray();
        var selected = SelectedFile;
        ExportFiles = new ObservableCollection<ExportFileItem>(files);
        SelectedFile = selected is not null ? files.FirstOrDefault(f => f.FullPath == selected.FullPath) : null;
        FileSummary = string.Format(LocalizationManager.Get("FilesSummary"), files.Length, ExportFileItem.Format(files.Sum(f => f.Bytes)));
    }

    private void IndexKinds()
    {
        var chips = Enum.GetValues<FileKind>()
            .Select(kind => new FileKindChip(kind, LocalizationManager.Get("FileKind" + kind),
                kind == FileKind.All ? _index.Length : _index.Count(f => f.Kind == kind)))
            .Where(chip => chip.Kind == FileKind.All || chip.Count > 0).ToArray();
        // Replace the chips only when something changed, so a background refresh never resets the selection.
        if (!chips.SequenceEqual(FileKinds))
        {
            var kind = FileKind;
            FileKinds.Clear();
            foreach (var chip in chips) FileKinds.Add(chip);
            FileKind = chips.Any(c => c.Kind == kind) ? kind : FileKind.All;
        }
        HasExports = _index.Length > 0;
    }

    public void Dispose()
    {
        LocalizationManager.LanguageChanged -= Relabel;
        _watcher?.Dispose();
        _watcher = null;
    }
}
