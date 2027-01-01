using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Enumeration;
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
    // Logged once per failure streak: a folder that stays unreadable is retried on every tick.
    private bool _failing;
    // Set when the watcher stopped for good (the folder was deleted, the drive went away): it is rebuilt on the next tick.
    private volatile bool _watcherLost;

    public FilesViewModel(string root)
    {
        _root = root;
        LocalizationManager.LanguageChanged += Relabel;
    }

    [ObservableProperty] private ObservableCollection<ExportFileItem> exportFiles = new();
    // Every exported file is listed at once: the list is virtualized, so only visible rows cost anything.
    private ExportFileItem[] _index = Array.Empty<ExportFileItem>();
    private bool _listed;
    [ObservableProperty] private string fileFilter = "";
    [ObservableProperty] private FileKind fileKind = FileKind.All;
    [ObservableProperty] private ExportFileItem? selectedFile;
    [ObservableProperty] private string fileSummary = "";
    [ObservableProperty] private bool hasExports;
    public ObservableCollection<FileKindChip> FileKinds { get; } = new();

    partial void OnFileFilterChanged(string value) => Filter();
    partial void OnFileKindChanged(FileKind value) => Filter();

    /// <summary>Marks the index stale when anything changes in the folder. The folder may not exist yet:
    /// the first export creates it, and opening the page reads it again then.</summary>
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
            watcher.Error += (_, e) =>
            {
                _dirty = true;
                // An overflow only drops events; the watcher keeps running.
                if (e.GetException() is not InternalBufferOverflowException) _watcherLost = true;
            };
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException) { Log.Warning(ex, "File monitoring unavailable"); }
    }

    /// <summary>Reads the folder again if it changed since the last read, or if it appeared since and is not watched yet.</summary>
    public Task RefreshIfChanged()
    {
        if (_watcherLost)
        {
            _watcherLost = false;
            _watcher?.Dispose();
            _watcher = null;
        }
        if (_watcher == null && Directory.Exists(_root)) _dirty = true;
        return _dirty && !RefreshCommand.IsRunning ? RefreshCommand.ExecuteAsync(null) : Task.CompletedTask;
    }

    [RelayCommand]
    private async Task Refresh()
    {
        _dirty = false;
        try
        {
            Show(await Task.Run(() => Directory.Exists(_root)
                ? List().OrderByDescending(file => file.Modified).ToArray()
                : Array.Empty<ExportFileItem>()));
            Watch();
            _failing = false;
        }
        catch (Exception ex)
        {
            // Read again on the next tick instead of waiting for another change on disk.
            _dirty = true;
            if (!_failing) AppLog.Error($"Could not list exported files: {ex.Message}");
            _failing = true;
        }
    }

    // Name, size and date come from the directory listing itself, so a file deleted meanwhile (an export
    // replacing it) cannot make the read fail halfway. Inaccessible subfolders are skipped, but an unreadable
    // root must fail the read rather than look like an empty folder.
    private IEnumerable<ExportFileItem> List()
    {
        _ = Directory.EnumerateFileSystemEntries(_root).Any();
        return new FileSystemEnumerable<ExportFileItem>(_root,
            (ref FileSystemEntry entry) =>
            {
                var path = entry.ToFullPath();
                return new ExportFileItem(entry.FileName.ToString(), Path.GetRelativePath(_root, path).Replace('\\', '/'),
                    path, entry.Length, entry.LastWriteTimeUtc.LocalDateTime);
            },
            new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory
        };
    }

    /// <summary>Replaces the index, keeping the filters and the selected file when it is still listed.</summary>
    public void Show(ExportFileItem[] files)
    {
        // an unchanged folder keeps the list as it is, rows and scroll included
        if (_listed && files.SequenceEqual(_index)) return;
        _listed = true;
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
        // The kind chips already count every file, so the count only adds something while a search narrows the list.
        var size = ExportFileItem.Format(files.Sum(f => f.Bytes));
        FileSummary = FileFilter.Length == 0 ? size : string.Format(LocalizationManager.Get("FilesSummary"), files.Length, size);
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
